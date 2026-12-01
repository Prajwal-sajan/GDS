// Use-case discovery: extracts every backend endpoint (Map{Get,Post,Put,Patch,Delete} incl. group prefixes) and every frontend
// route from source, assigns stable IDs and writes the master register. Re-runnable; existing status/evidence columns are preserved.
import { readdirSync, readFileSync, statSync, writeFileSync, existsSync, mkdirSync } from "node:fs";
import { join, relative } from "node:path";

const root = new URL("../../", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
const walk = (d, ext, out = []) => { for (const f of readdirSync(d)) { const p = join(d, f); if (["bin", "obj", "node_modules", "dist"].includes(f)) continue; if (statSync(p).isDirectory()) walk(p, ext, out); else if (ext.some((e) => p.endsWith(e))) out.push(p); } return out; };

const rows = [];
// ---- backend endpoints
for (const f of walk(join(root, "backend/src"), [".cs"])) {
  const src = readFileSync(f, "utf8");
  const groups = {}; // var name -> prefix
  for (const m of src.matchAll(/(?:var|RouteGroupBuilder)\s+(\w+)\s*=\s*(\w+)\.MapGroup\("([^"]*)"\)/g)) groups[m[1]] = (groups[m[2]] ?? "") + m[3];
  const lines = src.split("\n");
  lines.forEach((line, i) => {
    for (const m of line.matchAll(/\b(\w+)\.Map(Get|Post|Put|Patch|Delete)\("([^"]*)"/g)) {
      const policy = (lines.slice(i, i + 80).join("\n").match(/RequireAuthorization\(([^)]*)\)/) || [])[1] || "";
      const file = relative(root, f).replace(/\\/g, "/");
      const mod = file.split("/").slice(-2, -1)[0];
      rows.push({ kind: "API", module: mod, method: m[2].toUpperCase(), path: (groups[m[1]] ?? `{${m[1]}}`) + m[3], policy: policy.trim(), source: `${file}:${i + 1}` });
    }
  });
}
// ---- frontend routes (App.tsx route table) + nav
const app = readFileSync(join(root, "frontend/src/App.tsx"), "utf8");
for (const m of app.matchAll(/\[\/\^([^/]+(?:\\\/[^/]*)*)\$\/,\s*([^,]+),/g)) rows.push({ kind: "UI-ROUTE", module: m[1].split("\\/")[0], method: "VIEW", path: "#/" + m[1].replace(/\\\//g, "/"), policy: m[2].trim(), source: "frontend/src/App.tsx" });
// ---- background workers
for (const f of walk(join(root, "backend/src"), [".cs"])) { const s = readFileSync(f, "utf8"); for (const m of s.matchAll(/class\s+(\w+)\s*(?:\([^)]*\))?\s*:\s*BackgroundService/g)) rows.push({ kind: "WORKER", module: "Workers", method: "RUN", path: m[1], policy: "system", source: relative(root, f).replace(/\\/g, "/") }); }

const prefix = { API: "UC-API", "UI-ROUTE": "UC-UI", WORKER: "UC-JOB" };
const counters = {};
rows.sort((a, b) => a.kind.localeCompare(b.kind) || a.module.localeCompare(b.module) || a.path.localeCompare(b.path) || a.method.localeCompare(b.method));
const out = join(root, "qa"); if (!existsSync(out)) mkdirSync(out, { recursive: true });
const regPath = join(out, "MASTER_USE_CASE_REGISTER.csv");
const prev = new Map();
if (existsSync(regPath)) for (const l of readFileSync(regPath, "utf8").split("\n").slice(1)) { const c = l.split(","); if (c.length > 8) prev.set(`${c[1]}|${c[3]}|${c[4]}`, c); }
const esc = (v) => (/[",\n]/.test(v) ? `"${String(v).replace(/"/g, '""')}"` : v);
const header = "use_case_id,kind,module,method,path,policy,source,test_refs,status";
const body = rows.map((r) => {
  const n = (counters[r.kind] = (counters[r.kind] ?? 0) + 1);
  const p = prev.get(`${r.kind}|${r.method}|${r.path}`);
  return [`${prefix[r.kind]}-${String(n).padStart(4, "0")}`, r.kind, r.module, r.method, r.path, r.policy, r.source, p?.[7] ?? "", p?.[8] ?? "UNVERIFIED"].map(esc).join(",");
});
writeFileSync(regPath, [header, ...body].join("\n") + "\n");
console.log(`register: ${rows.length} use cases (${Object.entries(counters).map(([k, v]) => `${k}=${v}`).join(", ")})`);
