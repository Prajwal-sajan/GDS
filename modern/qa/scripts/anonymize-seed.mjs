// Builds the committed, anonymised seed fixture from the local-only legacy export (data/db.json, gitignored: it may
// contain personal data). Deterministic: same input -> byte-identical output, so test results stay reproducible.
//
// Rules
// - Business data is preserved exactly: ids, routes, stages, schedules, fares, seats, dates, statuses, amounts, cities,
//   coaches, vehicles' registration/model, operator name ("Demo Travels"), branch and stage addresses.
// - Every person identifier is replaced consistently (same original -> same replacement everywhere, so CRM merges,
//   repeat-customer counts and phone search behave identically):
//     phone/mobile/SIM -> 90001xxxxx sequence      names -> synthetic "First Last" from fixed lists
//     email -> <slug>@example.test                Aadhaar -> 0000xxxxxxxx (invalid by construction: Aadhaar never starts with 0)
//     PAN -> "", bank account -> 000000xxxxxx, IFSC -> TEST0000001, UPI -> <slug>@upi.test, licence -> TEST-DL-xxxx
//     recording/file URLs -> "", free text (messages, comments, notes) -> known phones/names substituted, digit runs masked
// - auth_sessions keep only ids/timestamps (user agents dropped).
// Usage: node qa/scripts/anonymize-seed.mjs [in=../data/db.json] [out=qa/fixtures/seed/journeyos-demo.anon.json]
import { readFileSync, writeFileSync, mkdirSync } from "node:fs";
import { dirname, join } from "node:path";

const root = new URL("../../", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
const IN = process.argv[2] ?? join(root, "..", "data", "db.json");
const OUT = process.argv[3] ?? join(root, "qa", "fixtures", "seed", "journeyos-demo.anon.json");
const src = JSON.parse(readFileSync(IN, "utf8"));

const FIRST = ["Aarav", "Diya", "Kabir", "Meera", "Rohan", "Anika", "Vihaan", "Isha", "Arjun", "Sara", "Dev", "Nila", "Kiran", "Tara", "Neel",
  "Riya", "Om", "Asha", "Yash", "Leela", "Ravi", "Uma", "Manav", "Gauri", "Sahil", "Pooja", "Nikhil", "Alka", "Varun", "Hema"];
const LAST = ["Rao", "Shetty", "Iyer", "Nair", "Kulkarni", "Patil", "Menon", "Joshi", "Hegde", "Pillai", "Desai", "Kamath", "Bhat", "Reddy", "Gowda"];

const phoneMap = new Map(), nameMap = new Map(), emailMap = new Map();
const synthetic = new Set();
const originals = new Set();
(function collect(o) {
  if (Array.isArray(o)) return o.forEach(collect);
  if (o && typeof o === "object") return Object.values(o).forEach(collect);
  for (const m of String(o ?? "").matchAll(/(?<!\d)(?:\+?91)?([6-9]\d{9})(?!\d)/g)) originals.add(m[1]);
})(src);
let nextPhone = 9000100000;
const BUSINESS_RE = /\b(travels?|tours?|agency|agencies|holidays|bus(es)?|pvt|ltd|llp|enterprises?|services|transports?|logistics|booking|counter|branch|office|depot)\b/i;
// Every real person name in the source (from person-bearing records), so actor/agent/by fields that copy them are caught.
const realNames = new Set();
const PERSON_PATHS = [["bookings", (b) => [b.contact?.name, b.booked_by?.name, ...(b.passengers ?? []).map((p) => p.name)]],
  ...["customers", "staff", "users", "edit_history", "calls", "ota_ratings", "invoices", "speed_dials", "notification_subscriptions"]
    .map((c) => [c, (r) => [r.name, r.passenger_name, r.display_name, r.bank?.account_name, r.emergency_contact?.name]])];
for (const [coll, pick] of PERSON_PATHS) for (const r of src[coll] ?? []) for (const n of pick(r)) {
  if (typeof n === "string" && n.trim() && !/^(admin|owner|system|walk-?in|guest|n\/a|-)$/i.test(n.trim()) && !BUSINESS_RE.test(n)) realNames.add(n.trim());
}
const PHONE_RE = /^(\+?91)?[6-9]\d{9}$/;
const phone = (v) => {
  const s = String(v ?? "").trim();
  if (!s) return v;
  const key = s.replace(/^\+?91/, "");
  if (synthetic.has(key)) return key;
  // Obvious placeholders (9999999999, 9666666666, 9000000001, 9444444441 …) are demo log-ins the suites use; they are not
  // personal data, so they are kept verbatim. Rule: at most 3 distinct digits.
  if (new Set(key).size <= 3) { synthetic.add(key); originals.delete(key); return key; }
  if (!phoneMap.has(key)) {
    while (originals.has(String(nextPhone))) nextPhone++; // a replacement must never equal any real number in the source
    const r = String(nextPhone++); phoneMap.set(key, r); synthetic.add(r);
  }
  return phoneMap.get(key);
};
const syntheticNames = new Set();
// Organisation names (agents/agencies/operators) are business data, not personal data, and are kept verbatim.
const BUSINESS = /\b(travels?|tours?|agency|agencies|holidays|bus(es)?|pvt|ltd|llp|enterprises?|services|transports?|logistics|booking|counter|branch|office|depot)\b/i;
let nameSeq = 0;
const name = (v) => {
  const s = String(v ?? "").trim();
  if (!s || /^(admin|owner|system|walk-?in|guest|n\/a|-)$/i.test(s) || syntheticNames.has(s) || BUSINESS.test(s)) return v;
  if (!nameMap.has(s)) {
    let cand;
    do {
      const i = nameSeq++;
      const cycle = Math.floor(i / (FIRST.length * LAST.length));
      cand = `${FIRST[i % FIRST.length]} ${LAST[Math.floor(i / FIRST.length) % LAST.length]}${cycle ? " " + (cycle + 1) : ""}`;
    } while (realNames.has(cand)); // a replacement must never equal a real person's name in the source
    nameMap.set(s, cand); syntheticNames.add(cand);
  }
  return nameMap.get(s);
};
const slug = (s) => String(s).toLowerCase().replace(/[^a-z0-9]+/g, ".").replace(/^\.|\.$/g, "");
const email = (v, who) => {
  const s = String(v ?? "").trim();
  if (!s) return v;
  if (!emailMap.has(s)) emailMap.set(s, `${slug(who ?? "user")}.${emailMap.size + 1}@example.test`);
  return emailMap.get(s);
};
let seq = 0;
const counter = (prefix, width) => `${prefix}${String(++seq).padStart(width, "0")}`;

// Field-level rules by key name (applied anywhere in the tree), with the person name resolved first for emails/UPI.
const PHONE_KEYS = /^(phone|mobile|agent_phone|contact_number|phone_number|sim_number|emergency_phone)$/i;
const NAME_KEYS = /^(name|passenger_name|account_name|display_name)$/i;
const PERSON_CONTAINERS = /(bookings\[\]\.(booked_by|contact|passengers\[\])|customers\[\]|staff\[\]|staff\[\]\.emergency_contact|staff\[\]\.bank|users\[\]|edit_history\[\]|calls\[\]|ota_ratings\[\]|notification_subscriptions\[\]|invoices\[\]|speed_dials\[\])$/;

function scrubText(t) {
  let s = String(t);
  for (const [orig, rep] of nameMap) if (orig.length > 3) s = s.split(orig).join(rep);
  s = s.replace(/(\+?91[\s-]?)?\b[6-9]\d{9}\b/g, (m) => phone(m.replace(/\D/g, "").slice(-10)));
  s = s.replace(/\b\d{11,}\b/g, (m) => "0".repeat(m.length)); // account / Aadhaar-like digit runs in free text
  s = s.replace(/[^\s@]+@[^\s@]+\.[a-z]{2,}/gi, (m) => email(m, "contact"));
  return s;
}

function walk(o, path) {
  if (Array.isArray(o)) return o.map((v) => walk(v, path + "[]"));
  if (!o || typeof o !== "object") return o;
  const out = {};
  const personName = PERSON_CONTAINERS.test(path) && typeof o.name === "string" ? name(o.name) : undefined;
  for (const [k, v] of Object.entries(o)) {
    const p = `${path}.${k}`;
    if (typeof v === "string" || typeof v === "number") {
      if (PHONE_KEYS.test(k) && PHONE_RE.test(String(v).replace(/[\s-]/g, ""))) { out[k] = phone(String(v).replace(/[\s-]/g, "")); continue; }
      if (NAME_KEYS.test(k) && PERSON_CONTAINERS.test(path)) { out[k] = name(v); continue; }
      if (/^(passenger_name)$/.test(k)) { out[k] = name(v); continue; }
      if (/^email$/i.test(k)) { out[k] = email(v, personName ?? "user"); continue; }
      if (/^aadhaa?r$/i.test(k)) { out[k] = v ? "0000" + String(++seq).padStart(8, "0") : v; continue; }
      if (/^pan$/i.test(k)) { out[k] = ""; continue; }
      if (/^account_number$/i.test(k)) { out[k] = v ? counter("000000", 6) : v; continue; }
      if (/^ifsc$/i.test(k)) { out[k] = v ? "TEST0000001" : v; continue; }
      if (/^upi$/i.test(k)) { out[k] = v ? `${slug(personName ?? "staff")}@upi.test` : v; continue; }
      if (/^license_number$/i.test(k)) { out[k] = v ? counter("TEST-DL-", 4) : v; continue; }
      if (/^(recording_url|file_url)$/i.test(k)) { out[k] = ""; continue; }
      if (/^user_agent$/i.test(k)) { out[k] = "anonymised"; continue; }
      if (/^(text|note|comment|body|message)$/i.test(k) && typeof v === "string") { out[k] = v; continue; } // second pass
    }
    out[k] = walk(v, p);
  }
  return out;
}

// Pass 1: structured fields (builds the phone/name maps). Pass 2: free text, using the complete maps.
const anon = walk(src, "");
const freeText = (o) => {
  if (Array.isArray(o)) return o.map(freeText);
  if (!o || typeof o !== "object") return typeof o === "string" ? o : o;
  for (const [k, v] of Object.entries(o)) {
    if (typeof v === "string" && /^(text|note|comment|body|message)$/i.test(k)) o[k] = scrubText(v);
    else if (k === "comments" && Array.isArray(v)) o[k] = v.map((c) => (typeof c === "string" ? scrubText(c) : freeText(c)));
    else freeText(v);
  }
  return o;
};
freeText(anon);
// Pass 3: phone numbers embedded in ANY other string (conversation ids, ledger channel keys, operator contacts, ...)
// get the same consistent mapping, so joins on those keys still line up.
const embedded = (o) => {
  if (Array.isArray(o)) { for (let i = 0; i < o.length; i++) o[i] = typeof o[i] === "string" ? sub(o[i]) : (embedded(o[i]), o[i]); return; }
  if (!o || typeof o !== "object") return;
  for (const [k, v] of Object.entries(o)) {
    if (typeof v === "string") o[k] = sub(v);
    else if (typeof v === "number" && /^[6-9]\d{9}$/.test(String(v))) o[k] = Number(phone(String(v)));
    else embedded(v);
  }
};
const sub = (s) => (realNames.has(s.trim()) ? name(s) : s).replace(/(?<!\d)(\+?91)?([6-9]\d{9})(?!\d)/g, (_m, _cc, d) => phone(d));
embedded(anon);
anon._meta = { ...anon._meta, anonymised: { generator: "qa/scripts/anonymize-seed.mjs", phones: phoneMap.size, names: nameMap.size, emails: emailMap.size } };

const json = JSON.stringify(anon);
mkdirSync(dirname(OUT), { recursive: true });
writeFileSync(OUT, json);
// Private crosswalk (original -> replacement) for maintainers re-pointing a test at a specific record. Written next to the
// private source export (data/, gitignored), NEVER into the repository tree.
writeFileSync(join(dirname(IN), "anon-crosswalk.local.json"), JSON.stringify({ phones: Object.fromEntries(phoneMap), names: Object.fromEntries(nameMap) }, null, 1));

// Leak gate: no original person identifier may survive anywhere in the output.
const leaks = [];
for (const k of originals) if (new RegExp(`(?<!\\d)${k}(?!\\d)`).test(json)) leaks.push(`phone ${k.slice(0, 2)}…${k.slice(-2)}`);
for (const k of realNames) if (k.length > 3 && json.includes(`"${k}"`)) leaks.push(`name ${k[0]}…`);
for (const k of emailMap.keys()) if (json.includes(k)) leaks.push(`email ${k[0]}…`);
console.log(`anonymised seed -> ${OUT} (${(json.length / 1e6).toFixed(2)} MB): phones=${phoneMap.size} names=${nameMap.size} emails=${emailMap.size} leaks=${leaks.length}`);
if (leaks.length) { console.error(leaks.slice(0, 20).join("\n")); process.exit(1); }
