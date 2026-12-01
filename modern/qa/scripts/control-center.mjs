// Builds modern/qa/QA_CONTROL_CENTER.html from evidence files only (no numbers are typed by hand).
// Dev-only artefact: a static file, never served by the API or bundled into the frontend.
import { readFileSync, writeFileSync, existsSync } from "node:fs";
import { join } from "node:path";

const qa = new URL("../", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
const csv = (f) => {
  const p = join(qa, f);
  if (!existsSync(p)) return [];
  const [head, ...lines] = readFileSync(p, "utf8").trim().split(/\r?\n/);
  const split = (l) => [...l.matchAll(/("([^"]|"")*"|[^,]*)(,|$)/g)].map((m) => m[1].replace(/^"|"$/g, "").replaceAll('""', '"')).slice(0, -1);
  const cols = split(head);
  return lines.map((l) => Object.fromEntries(split(l).map((v, i) => [cols[i], v])));
};
const count = (rows, k) => rows.reduce((a, r) => ((a[r[k]] = (a[r[k]] ?? 0) + 1), a), {});
const esc = (s) => String(s ?? "").replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);

const api = csv("evidence/api-endpoints.csv");
const ui = csv("COMPLETE_UI_TEST_INVENTORY.csv");
const defects = csv("DEFECT_AND_REMEDIATION_REGISTER.csv");
const runs = csv("evidence/test-runs.csv");
const uiCov = ui.filter((r) => r.status === "Referenced-by-e2e").length;
const policies = count(api, "policy");
const dStatus = count(defects, "status");

const table = (rows, cols) => `<table><thead><tr>${cols.map((c) => `<th>${esc(c)}</th>`).join("")}</tr></thead><tbody>${rows.map((r) => `<tr>${cols.map((c) => `<td class="${esc(c)}-${esc(r[c])}">${esc(r[c])}</td>`).join("")}</tr>`).join("")}</tbody></table>`;
const kpi = (l, v, sub = "") => `<div class="k"><small>${esc(l)}</small><b>${esc(v)}</b><span>${esc(sub)}</span></div>`;

const html = `<!doctype html><html lang="en"><meta charset="utf-8"><title>JourneyOS GDS — QA Control Center</title>
<meta name="robots" content="noindex"><style>
body{font:14px/1.45 Poppins,system-ui,sans-serif;margin:0;background:#f4f7fc;color:#14213d}
header{background:#0b2a6f;color:#fff;padding:18px 28px}header h1{margin:0;font-size:20px}header p{margin:4px 0 0;opacity:.8;font-size:12px}
main{padding:20px 28px;display:grid;gap:18px}.ks{display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:12px}
.k{background:#fff;border:1px solid #dde5f3;border-radius:12px;padding:12px 14px;display:grid}.k small{color:#61708f}.k b{font-size:22px}.k span{font-size:12px;color:#61708f}
section{background:#fff;border:1px solid #dde5f3;border-radius:12px;padding:14px 16px;overflow:auto}h2{font-size:15px;margin:0 0 10px}
table{border-collapse:collapse;width:100%;font-size:12px}th,td{border-bottom:1px solid #edf1f8;padding:6px 8px;text-align:left;vertical-align:top}th{background:#f6f8fc}
.status-Open{color:#b42318;font-weight:600}.status-Fixed{color:#067647;font-weight:600}.status-Passed{color:#067647;font-weight:600}.status-Failed{color:#b42318;font-weight:600}
</style><header><h1>QA Control Center</h1><p>Generated ${new Date().toISOString()} from modern/qa evidence files. Dev-only static report.</p></header><main>
<div class="ks">${kpi("API endpoints (runtime)", api.length, Object.entries(policies).map(([k, v]) => `${k}:${v}`).join(" · "))}
${kpi("UI controls", ui.length, `${uiCov} referenced by e2e (${ui.length ? ((uiCov * 100) / ui.length).toFixed(1) : 0}%)`)}
${kpi("Defects", defects.length, Object.entries(dStatus).map(([k, v]) => `${k}:${v}`).join(" · "))}
${kpi("Recorded test runs", runs.length, runs.at(-1) ? `last: ${runs.at(-1).suite} ${runs.at(-1).result}` : "")}</div>
<section><h2>Test execution evidence</h2>${table(runs, ["date", "suite", "scope", "passed", "failed", "status", "result", "log"])}</section>
<section><h2>Defect & remediation register</h2>${table(defects, ["defect_id", "severity", "area", "summary", "status", "fix_ref"])}</section>
<section><h2>Uncovered UI controls by module</h2>${table(Object.entries(count(ui.filter((r) => r.status !== "Referenced-by-e2e"), "module")).sort((a, b) => b[1] - a[1]).map(([module, n]) => ({ module, uncovered: n })), ["module", "uncovered"])}</section>
</main></html>`;
writeFileSync(join(qa, "QA_CONTROL_CENTER.html"), html);
console.log(`control center: api=${api.length} ui=${ui.length} defects=${defects.length} runs=${runs.length}`);
