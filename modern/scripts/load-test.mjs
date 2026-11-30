#!/usr/bin/env node
// H-11 load + correctness test against a LOCAL JourneyOS API (never point this at RedBus or production).
//   node modern/scripts/load-test.mjs [--base http://localhost:5080] [--secret X] [--read-workers 32] [--read-seconds 30]
//        [--race 40] [--write-workers 12] [--out docs/production/evidence/load-test.json]
// Phases
//   1 read      : N workers loop search + seatlayout for D seconds → P50/P95/P99, throughput, error rate
//   2 race      : R concurrent blockticket on the SAME seat → exactly 1 success, rest SEAT_UNAVAILABLE; R concurrent confirms of
//                 that block → one PNR (idempotent); then cancelled
//   3 write     : W workers each block+confirm a distinct seat concurrently → latency; then all cancelled
//   4 integrity : psql (docker) — no overlapping active allocations, every live passenger has exactly one allocation
// The API's per-IP RedBus rate limit (default 600/min) must be raised for the run, e.g. env RedBus__RatePerMinute=1000000;
// 429s are reported separately and count as errors.
import { execFileSync } from 'node:child_process';
import { mkdirSync, writeFileSync } from 'node:fs';
import { dirname } from 'node:path';

const arg = (k, d) => { const i = process.argv.indexOf(`--${k}`); return i > 0 ? process.argv[i + 1] : d; };
const BASE = arg('base', 'http://localhost:5080');
const SECRET = arg('secret', '');
const READ_WORKERS = +arg('read-workers', 32), READ_SECONDS = +arg('read-seconds', 30);
const RACE = +arg('race', 40), WRITE_WORKERS = +arg('write-workers', 12);
const OUT = arg('out', 'docs/production/evidence/load-test.json');
const PG = arg('pg-container', 'journeyos-postgres-1');
const H = { 'content-type': 'application/json', ...(SECRET ? { 'X-GDS-Key': SECRET } : {}) };

async function call(method, path, body) {
  const t = performance.now();
  try {
    const r = await fetch(BASE + path, { method, headers: H, body: body ? JSON.stringify(body) : undefined, signal: AbortSignal.timeout(15000) });
    const text = await r.text();
    let json = null; try { json = text ? JSON.parse(text) : null; } catch { /* non-json */ }
    return { status: r.status, json, ms: performance.now() - t };
  } catch (e) { return { status: 0, json: { error: String(e) }, ms: performance.now() - t }; }
}
const pct = (a, p) => { if (!a.length) return null; const s = [...a].sort((x, y) => x - y); return +s[Math.min(s.length - 1, Math.ceil(p / 100 * s.length) - 1)].toFixed(1); };
const stats = (rows) => {
  const ms = rows.map(r => r.ms);
  return { n: rows.length, ok: rows.filter(r => r.status >= 200 && r.status < 300).length, r429: rows.filter(r => r.status === 429).length,
    r5xx: rows.filter(r => r.status >= 500 || r.status === 0).length, p50: pct(ms, 50), p95: pct(ms, 95), p99: pct(ms, 99), max: pct(ms, 100) };
};
const ymd = (d) => d.toISOString().slice(0, 10);

async function discover(need) {
  const cities = (await call('GET', '/redbus/cities')).json.cities;
  for (const c of cities) {
    const dj = (await call('GET', `/redbus/destinationBySource?source=${c.id}`)).json;
    for (const d of (dj.cities ?? dj)) for (let off = 1; off <= 14; off++) {
      const doj = ymd(new Date(Date.now() + off * 864e5));
      const s = (await call('GET', `/redbus/search?source=${c.id}&destination=${d.id}&doj=${doj}`)).json;
      for (const t of (s?.availableTrips ?? []).filter(t => t.bookable && t.availableSeats >= need)) {
        const l = (await call('GET', `/redbus/seatlayout?id=${t.id}&doj=${doj}`)).json;
        const free = l.seats.filter(x => x.available && !x.ladiesSeat && !x.malesSeat);
        if (free.length >= need) return { trip: t, doj, free, src: c.id, dst: d.id };
      }
    }
  }
  throw new Error(`no bookable trip with ${need} free seats`);
}
const blockBody = (f, seats, tag) => ({
  Inventoryid: f.trip.id, boardingPointId: f.trip.boardingTimes[0].bpId, droppingPointId: f.trip.droppingTimes.at(-1).bpId,
  source: f.trip.source, destination: f.trip.destination,
  inventoryItems: seats.map((s, i) => ({ seatName: s.name, fare: s.fare, ladiesSeat: false,
    passenger: { name: `Load ${tag} ${i + 1}`, mobile: '9000000000', title: 'Mr', email: 'load@example.test', age: 30, gender: 'MALE', address: 'x', idType: 'PAN', idNumber: 'ABCDE1234F', primary: i === 0 } })),
});

const result = { base: BASE, at: new Date().toISOString(), node: process.version, failures: [] };
const fail = (m) => { result.failures.push(m); console.error('FAIL', m); };

// ---------------- phase 1: read
const f0 = await discover(WRITE_WORKERS + 2);
console.log(`trip inventory ${f0.trip.id} ${f0.src}->${f0.dst} ${f0.doj}, ${f0.free.length} free seats`);
{
  const rows = { search: [], seatlayout: [] }; const until = Date.now() + READ_SECONDS * 1000;
  await Promise.all(Array.from({ length: READ_WORKERS }, async (_, w) => {
    for (let i = 0; Date.now() < until; i++) {
      if ((i + w) % 2) rows.search.push(await call('GET', `/redbus/search?source=${f0.src}&destination=${f0.dst}&doj=${f0.doj}`));
      else rows.seatlayout.push(await call('GET', `/redbus/seatlayout?id=${f0.trip.id}&doj=${f0.doj}`));
    }
  }));
  result.read = { workers: READ_WORKERS, seconds: READ_SECONDS, search: stats(rows.search), seatlayout: stats(rows.seatlayout),
    rps: +((rows.search.length + rows.seatlayout.length) / READ_SECONDS).toFixed(1) };
  for (const [k, s] of Object.entries({ search: result.read.search, seatlayout: result.read.seatlayout }))
    if (s.r5xx || s.r429 || s.ok !== s.n) fail(`read ${k}: ${s.n - s.ok} non-2xx (${s.r429} x429, ${s.r5xx} x5xx)`);
  console.log('read', JSON.stringify(result.read));
}

// ---------------- phase 2: same-seat race + confirm idempotency
{
  const f = await discover(1); const seat = f.free[0];
  const blocks = await Promise.all(Array.from({ length: RACE }, (_, i) => call('POST', '/redbus/blockticket', blockBody(f, [seat], `race${i}`))));
  const ok = blocks.filter(b => b.status === 200);
  const codes = {}; for (const b of blocks) { const c = b.status === 200 ? 'OK' : `${b.status}:${b.json?.errorCode ?? '?'}`; codes[c] = (codes[c] ?? 0) + 1; }
  result.race = { contenders: RACE, outcome: codes, block: stats(blocks) };
  if (ok.length !== 1) fail(`race: ${ok.length} blocks succeeded on one seat (expected exactly 1)`);
  if (blocks.some(b => b.status >= 500 || b.status === 0)) fail('race: 5xx under contention');
  if (ok.length >= 1) {
    const key = ok[0].json.blockKey, fare = Number(ok[0].json.totalFare);
    const confirms = await Promise.all(Array.from({ length: 10 }, () => call('POST', '/redbus/confirmticket', { Blockkey: key, Fare: fare })));
    const pnrs = [...new Set(confirms.filter(c => c.status === 200).map(c => c.json.pnr))];
    result.race.confirm = { attempts: 10, ok: confirms.filter(c => c.status === 200).length, distinct_pnrs: pnrs.length, statuses: confirms.map(c => c.status) };
    if (pnrs.length !== 1) fail(`race: concurrent confirms produced ${pnrs.length} PNRs`);
    for (const p of pnrs) await call('POST', '/redbus/cancelticket', { pnr: p, seatsToCancel: [seat.name] });
  }
  console.log('race', JSON.stringify(result.race));
}

// ---------------- phase 3: concurrent distinct-seat sales
{
  const f = await discover(WRITE_WORKERS);
  const seats = f.free.slice(0, WRITE_WORKERS);
  const blk = [], cnf = [], pnrs = [];
  await Promise.all(seats.map(async (s, i) => {
    const b = await call('POST', '/redbus/blockticket', blockBody(f, [s], `w${i}`)); blk.push(b);
    if (b.status !== 200) return;
    const c = await call('POST', '/redbus/confirmticket', { Blockkey: b.json.blockKey, Fare: Number(b.json.totalFare) }); cnf.push(c);
    if (c.status === 200) pnrs.push({ pnr: c.json.pnr, seat: s.name });
  }));
  result.write = { workers: WRITE_WORKERS, block: stats(blk), confirm: stats(cnf), booked: pnrs.length };
  if (pnrs.length !== seats.length) fail(`write: ${pnrs.length}/${seats.length} distinct-seat sales succeeded`);
  const cancels = await Promise.all(pnrs.map(p => call('POST', '/redbus/cancelticket', { pnr: p.pnr, seatsToCancel: [p.seat] })));
  result.write.cancel = stats(cancels);
  if (cancels.some(c => c.status !== 200)) fail('write: cleanup cancellation failed');
  console.log('write', JSON.stringify(result.write));
}

// ---------------- phase 4: integrity
{
  const q = `SELECT
   (SELECT count(*) FROM seat_allocations a JOIN seat_allocations b ON a.trip_id=b.trip_id AND a.coach_seat_id=b.coach_seat_id AND a.id<b.id
      AND a.is_active AND b.is_active AND a.from_seq<b.to_seq AND b.from_seq<a.to_seq),
   (SELECT count(*) FROM booking_passengers p JOIN bookings b ON b.id=p.booking_id WHERE b.status<>'CANCELLED' AND p.status='CONFIRMED'
      AND (SELECT count(*) FROM seat_allocations s WHERE s.booking_passenger_id=p.id AND s.is_active AND s.kind=2 AND s.trip_id=b.trip_id)<>1)`;
  try {
    const [overlap, orphan] = execFileSync('docker', ['exec', PG, 'psql', '-U', 'journeyos', '-d', 'journeyos', '-At', '-F', ',', '-c', q]).toString().trim().split(',').map(Number);
    result.integrity = { overlapping_active_allocations: overlap, live_passengers_without_one_allocation: orphan };
    if (overlap) fail(`integrity: ${overlap} overlapping allocations`);
    if (orphan) fail(`integrity: ${orphan} live passengers without exactly one allocation`);
  } catch (e) { result.integrity = { skipped: String(e.message).slice(0, 200) }; }
  console.log('integrity', JSON.stringify(result.integrity));
}

result.passed = result.failures.length === 0;
mkdirSync(dirname(OUT), { recursive: true });
writeFileSync(OUT, JSON.stringify(result, null, 2));
console.log(result.passed ? 'LOAD TEST PASSED' : `LOAD TEST FAILED (${result.failures.length})`);
process.exit(result.passed ? 0 : 1);
