// Builds modern/qa/REQUIREMENTS_TEST_TRACEABILITY_MATRIX.csv: each runtime endpoint (qa/evidence/api-endpoints.csv)
// mapped to the backend tests and e2e specs whose source references its path. Path params match any literal/interpolation.
// "Referenced" is static evidence that a test calls the route; it does not prove every branch is asserted.
import { readFileSync, writeFileSync, readdirSync, statSync } from "node:fs";
import { join, relative } from "node:path";

const root = new URL("../../", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
const walk = (d, ext) => readdirSync(d).flatMap((f) => { const p = join(d, f); return statSync(p).isDirectory() ? (f === "bin" || f === "obj" || f === "node_modules" ? [] : walk(p, ext)) : ext.test(f) ? [p] : []; });
const csvRows = (p) => {
  const [head, ...lines] = readFileSync(p, "utf8").trim().split(/\r?\n/);
  const split = (l) => [...l.matchAll(/("([^"]|"")*"|[^,]*)(,|$)/g)].map((m) => m[1].replace(/^"|"$/g, "").replaceAll('""', '"')).slice(0, -1);
  const cols = split(head);
  return lines.map((l) => Object.fromEntries(split(l).map((v, i) => [cols[i], v])));
};

// Split sources into per-test units so references are attributed to a test name, not just a file.
const units = [];
for (const f of walk(join(root, "backend", "tests"), /\.cs$/)) {
  let text = readFileSync(f, "utf8"); const cls = f.split(/[\\/]/).pop().replace(/\.cs$/, "");
  // Expand interpolated path constants (e.g. const string V26 = "/api/admin/team-access/v26") so $"{V26}/users" is attributed.
  for (const decl of text.matchAll(/const string ([^;]+);/g))
    for (const m of decl[1].matchAll(/(\w+)\s*=\s*"(\/[^"]*)"/g)) text = text.replaceAll(`{${m[1]}}`, m[2]);
  // ...and local URL variables (var u = $"/api/admin/vehicles/{id}/documents"; ... $"{u}/{sid}/file"), each scoped
  // from its declaration to the next re-declaration of the same name.
  const decls = [...text.matchAll(/var (\w+) = \$?"(\/[^"]*)";/g)];
  if (decls.length) {
    let out = text.slice(0, decls[0].index);
    decls.forEach((d, i) => {
      const end = decls[i + 1]?.index ?? text.length;
      let seg = text.slice(d.index, end);
      for (let j = i; j >= 0; j--) { // nearest preceding declaration of each name wins
        const p = decls[j];
        if (decls.slice(j + 1, i + 1).some((q) => q[1] === p[1])) continue;
        seg = seg.replaceAll(`{${p[1]}}`, p[2]);
      }
      out += seg;
    });
    text = out;
  }
  const re = /\[(Fact|Theory)[^\]]*\][\s\S]*?public async Task (\w+)|\[(Fact|Theory)[^\]]*\][\s\S]*?public void (\w+)/g;
  const marks = [...text.matchAll(re)].map((m) => ({ name: m[2] || m[4], at: m.index }));
  marks.forEach((m, i) => units.push({ id: `${cls}.${m.name}`, kind: "backend", body: text.slice(m.at, marks[i + 1]?.at ?? text.length) }));
}
for (const f of walk(join(root, "frontend", "e2e"), /\.ts$/)) {
  const text = readFileSync(f, "utf8"); const rel = relative(root, f).replaceAll("\\", "/");
  const marks = [...text.matchAll(/\btest\(\s*["'`]([^"'`]+)["'`]/g)].map((m) => ({ name: m[1], at: m.index }));
  marks.forEach((m, i) => units.push({ id: `${rel}::${m.name}`, kind: "e2e", body: text.slice(m.at, marks[i + 1]?.at ?? text.length) }));
}

const api = csvRows(join(root, "qa", "evidence", "api-endpoints.csv"));
const toRe = (path) => {
  // Group-root endpoints are inventoried with a trailing "/" (e.g. /reconciliation/invoices/) but called without it.
  const parts = path.replace(/^\//, "").replace(/\/$/, "").split("/").map((s) => /^\{.*\}$/.test(s) ? "(?:\\{[^}]*\\}|[^/\"'`?\\s{}])+" : s.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"));
  return new RegExp(`/${parts.join("/")}(?=[?"'\`/\\s]|$)`);
};
const out = ["requirement_id,method,path,policy,backend_tests,e2e_tests,coverage"];
let covered = 0;
for (const r of api) {
  // Pages call /api/admin routes through api.admin("/x"); strip that prefix as an alternative match.
  const res = [toRe(r.path)];
  if (r.path.startsWith("/api/admin/")) res.push(toRe(r.path.slice("/api/admin".length)));
  const hits = units.filter((u) => res.some((re) => re.test(u.body)));
  const be = hits.filter((h) => h.kind === "backend").map((h) => h.id), ui = hits.filter((h) => h.kind === "e2e").map((h) => h.id);
  const cov = be.length && ui.length ? "API+E2E" : be.length ? "API" : ui.length ? "E2E" : "NONE";
  if (cov !== "NONE") covered++;
  const q = (v) => `"${String(v).replaceAll('"', '""')}"`;
  out.push([r.use_case_id, r.method, r.path, r.policy, be.join(" | "), ui.join(" | "), cov].map(q).join(","));
}
writeFileSync(join(root, "qa", "REQUIREMENTS_TEST_TRACEABILITY_MATRIX.csv"), out.join("\n") + "\n");
console.log(`traceability: ${api.length} endpoints, ${covered} referenced by >=1 test (${((covered * 100) / api.length).toFixed(1)}%), units=${units.length}`);
