// Load test against a running JourneyOS API (default http://127.0.0.1:5080). Node 20 (global fetch), no dependencies.
// Read scenarios: OTA search, seat layout, admin list GETs. Write scenario: block -> confirm -> cancel (each booking it makes is
// cancelled again, but rows remain in the target DB; passengers are named "Load Test"). Never run against production.
// Usage: node qa/scripts/load.mjs [baseUrl] [seconds] [concurrency]
import { writeFileSync, mkdirSync } from "node:fs";
import { join } from "node:path";

const BASE = process.argv[2] ?? "http://127.0.0.1:5080";
const SECS = Number(process.argv[3] ?? 20);
const CONC = Number(process.argv[4] ?? 16);
const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const qa = new URL("../", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
const day = (o) => new Date(Date.now() + 5.5 * 3600e3 + o * 864e5).toISOString().slice(0, 10);
const j = async (u, init) => { const r = await fetch(BASE + u, init); const t = await r.text(); let b = null; try { b = t ? JSON.parse(t) : null; } catch { /* non-JSON error body */ } return { s: r.status, b }; };

// Discover a real offering (route pair + inventory) through the public contract.
const cities = (await j("/redbus/cities")).b.cities.map((c) => c.id);
let offer;
outer: for (const s of cities) for (const d of (await j(`/redbus/destinationBySource?source=${s}`)).b.cities.map((c) => c.id))
  for (let o = 2; o < 10; o++) {
    const r = await j(`/redbus/search?source=${s}&destination=${d}&doj=${day(o)}`);
    const t = r.b?.availableTrips?.find((x) => x.bookable && x.availableSeats > 20);
    if (t) { offer = { s, d, doj: day(o), id: t.id, bp: t.boardingTimes[0].bpId, dp: t.droppingTimes.at(-1).bpId }; break outer; }
  }
if (!offer) throw new Error("no bookable offering with >20 seats");

const pct = (a, p) => a.length ? a[Math.min(a.length - 1, Math.floor((p / 100) * a.length))] : NaN;
async function run(name, conc, secs, fn) {
  const lat = []; const codes = {}; let errs = 0, throttled = 0;
  const end = performance.now() + secs * 1000;
  await Promise.all(Array.from({ length: conc }, async (_, w) => {
    let i = 0;
    while (performance.now() < end) {
      const t0 = performance.now();
      let s;
      try { s = await fn(w, i++); codes[s] = (codes[s] ?? 0) + 1; if (s >= 500 || s === 0) errs++; }
      catch (e) { codes.ERR = (codes.ERR ?? 0) + 1; errs++; if (!codes.firstError) codes.firstError = String(e).slice(0, 120); }
      // Throttled requests are reported separately; they would otherwise make latency look artificially good.
      if (s === 429) throttled++; else lat.push(performance.now() - t0);
    }
  }));
  lat.sort((a, b) => a - b);
  const n = lat.length;
  const row = { scenario: name, concurrency: conc, seconds: secs, requests: n, rps: +(n / secs).toFixed(1), p50_ms: +pct(lat, 50).toFixed(1), p95_ms: +pct(lat, 95).toFixed(1), p99_ms: +pct(lat, 99).toFixed(1), max_ms: +(lat.at(-1) ?? NaN).toFixed(1), errors_5xx: errs, throttled_429: throttled, status_codes: JSON.stringify(codes) };
  console.log(JSON.stringify(row));
  return row;
}

const admin = { headers: { "X-Admin-Key": KEY } };
const rows = [];
rows.push(await run("ota_search", CONC, SECS, async () => (await fetch(`${BASE}/redbus/search?source=${offer.s}&destination=${offer.d}&doj=${offer.doj}`)).status));
rows.push(await run("ota_seatlayout", CONC, SECS, async () => (await fetch(`${BASE}/redbus/seatlayout?id=${offer.id}&doj=${offer.doj}`)).status));
rows.push(await run("admin_trips_list", CONC, SECS, async (w, i) => (await fetch(`${BASE}/api/admin/legacy/trips?date=${day(i % 7)}`, admin)).status));
rows.push(await run("admin_trip_sheets", CONC, SECS, async (w, i) => (await fetch(`${BASE}/api/admin/trip-sheets?date=${day(i % 7)}`, admin)).status));

// Write path: concurrent workers race for free seats on the same trip (exercises the trip lock + exclusion constraint).
let made = 0, conflicts = 0;
rows.push(await run("ota_block_confirm_cancel", Math.min(CONC, 8), Math.min(SECS, 15), async () => {
  const lay = await j(`/redbus/seatlayout?id=${offer.id}&doj=${offer.doj}`);
  if (lay.s !== 200) return lay.s;
  const free = lay.b.seats.filter((x) => x.available && !x.ladiesSeat && !x.malesSeat);
  if (!free.length) return 409;
  const seat = free[Math.floor(Math.random() * free.length)];
  const body = { Inventoryid: offer.id, boardingPointId: offer.bp, droppingPointId: offer.dp, source: offer.s, destination: offer.d,
    inventoryItems: [{ seatName: seat.name, fare: seat.fare, ladiesSeat: false, passenger: { name: "Load Test", mobile: "9000000000", title: "Mr", email: "load@example.test", age: 30, gender: "MALE", address: "x", idType: "PAN", idNumber: "ABCDE1234F", primary: true } }] };
  const post = (u, b) => j(u, { method: "POST", headers: { "content-type": "application/json" }, body: JSON.stringify(b) });
  const blk = await post("/redbus/blockticket", body);
  if (blk.s !== 200) { conflicts++; return blk.s; }
  const cf = await post("/redbus/confirmticket", { Blockkey: blk.b.blockKey, Fare: Number(blk.b.totalFare) });
  if (cf.s !== 200) return cf.s;
  made++;
  const cn = await post("/redbus/cancelticket", { pnr: cf.b.pnr, seatsToCancel: [seat.name] });
  return cn.s;
}));

const dir = join(qa, "evidence"); mkdirSync(dir, { recursive: true });
const head = Object.keys(rows[0]);
writeFileSync(join(dir, "performance.csv"), [head.join(","), ...rows.map((r) => head.map((k) => `"${String(r[k]).replaceAll('"', '""')}"`).join(","))].join("\n") + "\n");
console.log(`write flow: bookings made+cancelled=${made}, block conflicts=${conflicts}; offering=${JSON.stringify(offer)}`);
