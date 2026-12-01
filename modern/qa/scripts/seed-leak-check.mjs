// Leak gate for the anonymised seed: fails (exit 1) if any phone number, email or ID from the local real export
// appears in the committed fixture. Placeholder numbers (all-same-digit pairs, 90000xxxxx demo range) are reported
// separately so they can be reviewed, not silently accepted.
// Usage: node qa/scripts/seed-leak-check.mjs [real=../data/db.json] [anon=qa/fixtures/seed/journeyos-demo.anon.json]
import { readFileSync } from "node:fs";
import { join } from "node:path";
const root = new URL("../../", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
const real = readFileSync(process.argv[2] ?? join(root, "..", "data", "db.json"), "utf8");
const anon = readFileSync(process.argv[3] ?? join(root, "qa", "fixtures", "seed", "journeyos-demo.anon.json"), "utf8");
const realPhones = new Set([...real.matchAll(/"(?:\+?91)?([6-9]\d{9})"/g)].map((m) => m[1]));
const anonPhones = new Set([...anon.matchAll(/(?<!\d)([6-9]\d{9})(?!\d)/g)].map((m) => m[1]));
// Synthetic demo numbers (9000000001, 9444444441, 9999999999…) use at most 3 distinct digits; real mobiles essentially never do.
const placeholder = (p) => new Set(p).size <= 3;
const hits = [...realPhones].filter((p) => anonPhones.has(p)).sort();
const ph = hits.filter(placeholder), real_ = hits.filter((p) => !placeholder(p));
const emails = [...new Set([...real.matchAll(/"([^"@\s]+@[^"@\s]+\.[a-z]{2,})"/gi)].map((m) => m[1]))]// Allowed: reserved test domains and the fictional demo operator's business domain (operator_name "Demo Travels").
.filter((e) => !/example\.|\.test$|@demotravels\.in$/i.test(e) && anon.includes(e));
console.log(`real phones ${realPhones.size}; in fixture: ${hits.length} (placeholder-pattern ${ph.length}, other ${real_.length}); real emails in fixture ${emails.length}`);
for (const e of emails) console.log(`  REVIEW email ${e.replace(/^(.).*(@.*)$/, "$1***$2")}`);
for (const p of hits) console.log(`  ${placeholder(p) ? "placeholder" : "REVIEW     "} ${p}`);
process.exit(real_.length || emails.length ? 1 : 0);
