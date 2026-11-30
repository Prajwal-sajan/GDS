// RedBus field-level conformance: every key listed in docs/redbus/sample-integration-docs.txt must be present
// in the live GDS response with the documented JSON type. Usage: node modern/scripts/redbus-conformance.mjs [base] [secret]
const BASE = (process.argv[2] || "http://localhost:5080") + "/redbus";
const H = { "Content-Type": "application/json", ...(process.argv[3] ? { "X-GDS-Key": process.argv[3] } : {}) };
const get = async (p) => { const r = await fetch(BASE + p, { headers: H }); return [r.status, await r.json().catch(() => null)]; };
const post = async (p, b) => { const r = await fetch(BASE + p, { method: "POST", headers: H, body: JSON.stringify(b) }); return [r.status, await r.json().catch(() => null)]; };
let fails = 0;
const typeOf = (v) => (v === null ? "null" : Array.isArray(v) ? "array" : typeof v);
// spec: key -> expected type ("string" | "number" | "boolean" | "array" | "object"), "?" suffix = nullable
function check(name, obj, spec) {
  const bad = [];
  for (const [k, t] of Object.entries(spec)) {
    const nullable = t.endsWith("?"), want = t.replace("?", "");
    if (!(k in (obj ?? {}))) { bad.push(`missing ${k}`); continue; }
    const got = typeOf(obj[k]);
    if (!(got === want || (nullable && got === "null"))) bad.push(`${k}: ${got} (want ${t})`);
  }
  if (bad.length) { fails++; console.log(`FAIL ${name}: ${bad.join("; ")}`); } else console.log(`PASS ${name} (${Object.keys(spec).length} fields)`);
}
const point = { bpId: "number", bpName: "string", location: "string", time: "string", prime: "boolean", address: "string", contactNumber: "string", landmark: "string", latitude: "number?", longitude: "number?" };
const header = { travels: "string", busType: "string", operator: "number", routeId: "number", doj: "string", departureTime: "string", arrivalTime: "string",
  boardingTimes: "array", droppingTimes: "array", cancellationPolicy: "string", maxSeatsPerTicket: "number", avlWindowSeats: "number", busRoutes: "string",
  ac: "boolean", nonAC: "boolean", seater: "boolean", sleeper: "boolean", primaryPaxCancellable: "boolean", AC: "boolean" };
const dt = /^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$/;
const fmt = (name, v, re) => { if (!re.test(String(v))) { fails++; console.log(`FAIL ${name} format: ${v}`); } };

// 6. Cities / SD
const [, cities] = await get("/cities");
check("cities", cities, { cities: "array" });
check("cities[0]", cities.cities[0], { id: "number", name: "string", countryId: "number", countryName: "string", locationType: "string" });
// 1. Search — first bookable trip in the next 10 days
let trip, doj;
outer: for (const c of cities.cities) {
  const [, d] = await get(`/destinationBySource?source=${c.id}`);
  for (const x of d.cities) for (let i = 1; i <= 10; i++) {
    const day = new Date(Date.now() + i * 864e5).toISOString().slice(0, 10);
    const [, s] = await get(`/search?source=${c.id}&destination=${x.id}&doj=${day}`);
    trip = s.availableTrips.find((t) => t.bookable && t.availableSeats >= 2); if (trip) { doj = day; check("destinationBySource", d, { cities: "array" }); break outer; }
  }
}
check("search.availableTrips[0]", trip, { id: "number", vehicleType: "string", ...header, availableSeats: "number", fares: "array", fareDetails: "array",
  partialCancellationAllowed: "boolean", source: "number", destination: "number", bookable: "boolean", serviceId: "string", singleLadies: "boolean" });
check("search.boardingTimes[0]", trip.boardingTimes[0], point);
check("search.droppingTimes[0]", trip.droppingTimes[0], point);
check("search.fareDetails[0]", trip.fareDetails[0], { baseFare: "number", totalFare: "number" });
fmt("search.departureTime", trip.departureTime, dt); fmt("search.boardingTimes.time", trip.boardingTimes[0].time, dt);
fmt("search.cancellationPolicy", trip.cancellationPolicy, /^(-?\d+:-?\d+:\d+(\.\d+)?:\d+;?)+$/);
// 2. Seat layout
const [, lay] = await get(`/seatlayout?id=${trip.id}&doj=${doj}`);
check("seatlayout", lay, { seats: "array", ...header });
check("seatlayout.seats[0]", lay.seats[0], { name: "string", row: "number", column: "number", zIndex: "number", length: "number", width: "number", fare: "number", baseFare: "number", available: "boolean", ladiesSeat: "boolean", malesSeat: "boolean" });
// 3. Tentative booking
const seats = lay.seats.filter((s) => s.available && !s.ladiesSeat && !s.malesSeat).slice(0, 2);
const items = seats.map((s, i) => ({ seatName: s.name, fare: s.fare, ladiesSeat: false, passenger: { name: `Conf Pax ${i + 1}`, mobile: "9000000000", title: "Mr", email: "c@example.test", age: 30, gender: "MALE", address: "x", idType: "PAN", idNumber: "ABCDE1234F", primary: i === 0 } }));
const [bs, block] = await post("/blockticket", { Inventoryid: trip.id, boardingPointId: trip.boardingTimes[0].bpId, droppingPointId: trip.droppingTimes.at(-1).bpId, source: trip.source, destination: trip.destination, inventoryItems: items });
if (bs !== 200) { console.log("FAIL blockticket", bs, JSON.stringify(block)); process.exit(1); }
check("blockticket", block, { blockKey: "string", currency: "string", totalFare: "string", fareBreakupList: "array" });
check("blockticket.fareBreakupList[0]", block.fareBreakupList[0], { fare: "number", baseFare: "number", gst: "number", passenger_type: "string" });
// 4. Confirm
const confirmSpec = { pnr: "string", status: "string", dateOfIssue: "string", travels: "string", busType: "string", refundAmount: "number", cancellationCharges: "number", cancellationPolicy: "string" };
const [, conf] = await post("/confirmticket", { Blockkey: block.blockKey, Fare: Number(block.totalFare) });
check("confirmticket", conf, confirmSpec); fmt("confirmticket.dateOfIssue", conf.dateOfIssue, dt);
// 8. Check PNR
const [, cp] = await get(`/checkpnr?blockkey=${encodeURIComponent(block.blockKey)}`);
check("checkpnr", cp, confirmSpec);
// 7. Ticket
const [, tk] = await get(`/ticket?pnr=${conf.pnr}`);
check("ticket", tk, { pnr: "string", inventoryItems: "array", inventoryId: "number", doj: "string", sourceCityId: "number", pickupLocationId: "number", pickupLocation: "string",
  pickUpLocationAddress: "string", pickupLocationLandmark: "string", pickUpContactNo: "string", pickupTime: "number", dropLocationId: "number", dropLocation: "string",
  dropLocationAddress: "string", dropLocationLandmark: "string", dropTime: "number", destinationCityId: "number", cancellationPolicy: "string", partialCancellationAllowed: "boolean",
  status: "string", dateOfIssue: "string", travels: "string", busType: "string", refundAmount: "number", cancellationCharges: "number", dateOfCancellation: "string?",
  primeDepartureTime: "number", sourceCity: "string", destinationCity: "string", totalFare: "number" });
check("ticket.inventoryItems[0]", tk.inventoryItems[0], { seatName: "string", fare: "number", ladiesSeat: "boolean", passenger: "object" });
check("ticket.inventoryItems[0].passenger", tk.inventoryItems[0].passenger, { name: "string", mobile: "string?", title: "string?", email: "string?", age: "number", gender: "string",
  idType: "string?", idNumber: "string?", address: "string?", primary: "boolean", nationality: "string?", passengerType: "string" });
// 9. Update
const [, up] = await post("/updateticket", { pnr: conf.pnr, mobile_number: "9111111111", boarding_at: trip.boardingTimes[0].bpId, drop_off: trip.droppingTimes.at(-1).bpId });
check("updateticket", up, { status: "boolean", message: "string" });
// 10. Trip status
const [, ts] = await post("/tripstatus", { pnr: conf.pnr, Operator_id: "x" });
if (!Array.isArray(ts) || ts.length !== seats.length) { fails++; console.log("FAIL tripstatus: expected one row per seat", JSON.stringify(ts)); }
else { check("tripstatus[0]", ts[0], { pnr_number: "string", status: "string", seat_number: "string", time: "string?" });
  if (!ts.every((r) => ["Boarded", "No-Show", "Yet-To-Board"].includes(r.status))) { fails++; console.log("FAIL tripstatus status values", JSON.stringify(ts)); } }
// 5. Cancel (partial, then full)
const cancelSpec = { cancellationCharge: "number", refundAmount: "number", pnr: "string", Dateofcancel: "string", cancellationPolicy: "string" };
const [, c1] = await post("/cancelticket", { pnr: conf.pnr, seatsToCancel: [seats[1].name], notes: "conformance" });
check("cancelticket (partial)", c1, cancelSpec); fmt("cancelticket.Dateofcancel", c1.Dateofcancel, dt);
const [, c2] = await post("/cancelticket", { pnr: conf.pnr, seatsToCancel: [seats[0].name], notes: "conformance" });
check("cancelticket (rest)", c2, cancelSpec);
const [, tk2] = await get(`/ticket?pnr=${conf.pnr}`);
if (!tk2.dateOfCancellation) { fails++; console.log("FAIL ticket after cancel: dateOfCancellation empty"); } else console.log("PASS ticket after cancel: dateOfCancellation set, status", tk2.status);
console.log(fails ? `${fails} check(s) failed` : "ALL CONFORMANT");
process.exit(fails ? 1 : 0);
