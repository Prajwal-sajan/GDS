// Generates modern/qa/COMPLETE_UI_TEST_INVENTORY.csv: every interactive control (button, a[href], input, select,
// textarea, role=tab, data-* action hooks) found in the React sources, with a reference to any e2e spec that targets it.
// Static evidence only: "covered" means a selector/label for the control appears in an e2e spec, not that its behaviour is verified.
import { readFileSync, writeFileSync, readdirSync, statSync, existsSync } from "node:fs";
import { join, relative } from "node:path";

const root = new URL("../../", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
const src = join(root, "frontend", "src");
const e2e = join(root, "frontend", "e2e");
const walk = (d, ext) => readdirSync(d).flatMap((f) => { const p = join(d, f); return statSync(p).isDirectory() ? walk(p, ext) : ext.test(f) ? [p] : []; });

const specs = walk(e2e, /\.ts$/).filter((p) => !/control-sweep|visual-baselines/.test(p)).map((p) => ({ p: relative(root, p).replaceAll("\\", "/"), s: readFileSync(p, "utf8") }));
const rows = [];
const tagRe = /<(button|a|input|select|textarea|Bt|B38)\b([^>]*?)(\/?)>/gs;
for (const file of walk(src, /\.tsx$/)) {
  const text = readFileSync(file, "utf8");
  const rel = relative(root, file).replaceAll("\\", "/");
  const module = rel.split("/")[3]?.replace(/\.tsx$/, "") ?? "app";
  let m;
  while ((m = tagRe.exec(text))) {
    const [, tag, attrs] = m;
    const line = text.slice(0, m.index).split("\n").length;
    const hooks = [...attrs.matchAll(/(data-[\w-]+)(?:=\{?["'`]?([\w-]*)?)?/g)].map((x) => x[1]);
    const name = attrs.match(/name="([^"]+)"/)?.[1] ?? "";
    const aria = attrs.match(/aria-label="([^"]+)"/)?.[1] ?? "";
    const label = attrs.match(/label="([^"]+)"/)?.[1] ?? "";
    const href = attrs.match(/href="([^"]+)"/)?.[1] ?? "";
    const after = text.slice(m.index + m[0].length, m.index + m[0].length + 80).replace(/\s+/g, " ");
    const visible = tag === "button" ? (after.match(/^([^<{]{2,40})</)?.[1] ?? "").trim() : "";
    const keys = [...hooks, name && `name=${name}`, aria, label, visible, href].filter(Boolean);
    const covered = specs.filter(({ s }) => keys.some((k) => k.length > 2 && s.includes(k.replace(/^name=/, "name="))));
    rows.push({ id: "", module, file: rel, line, tag, hooks: hooks.join(" "), name, label: aria || label || visible, href, e2e: covered.map((c) => c.p).join(" ") });
  }
}
rows.forEach((r, i) => { r.id = `UC-UI-CTL-${String(i + 1).padStart(5, "0")}`; });
// Runtime evidence from e2e/control-sweep.spec.ts: the control was rendered and actually clicked/filled/toggled with no page error,
// no GET 5xx and the shell intact (mutations answered with a synthetic 409). This is "exercised without error", NOT behaviour-verified.
const evPath = join(root, "qa", "evidence", "ui-control-exercise.jsonl");
const ev = existsSync(evPath) ? readFileSync(evPath, "utf8").split("\n").filter(Boolean).map((l) => JSON.parse(l)).filter((e) => !String(e.action).startsWith("skipped")) : [];
const hookUse = new Map();
rows.forEach((r) => r.hooks.split(" ").filter(Boolean).forEach((h) => hookUse.set(h, (hookUse.get(h) ?? 0) + 1)));
const ex = { aria: new Set(), name: new Set(), href: new Set(), text: new Set(), hook: new Set() };
for (const e of ev) {
  if (e.aria) ex.aria.add(e.aria); if (e.name) ex.name.add(e.name); if (e.href) ex.href.add(e.href); if (e.text) ex.text.add(e.text.trim());
  (e.hooks ?? []).forEach((h) => ex.hook.add(h.split("=")[0]));
}
for (const r of rows) {
  const distinct = r.hooks.split(" ").filter((h) => h && (hookUse.get(h) ?? 0) <= 3 && ex.hook.has(h));
  r.swept = (r.label && (ex.aria.has(r.label) || ex.text.has(r.label))) || (r.name && ex.name.has(r.name)) || (r.href && ex.href.has(r.href)) || distinct.length > 0;
}
const esc = (v) => `"${String(v).replaceAll('"', '""')}"`;
const head = "control_id,module,file,line,tag,data_hooks,name,label,href,e2e_refs,status";
const body = rows.map((r) => [r.id, r.module, r.file, r.line, r.tag, r.hooks, r.name, r.label, r.href, r.e2e, r.e2e ? "Referenced-by-e2e" : r.swept ? "Exercised-by-sweep" : "Not-covered"].map(esc).join(","));
writeFileSync(join(root, "qa", "COMPLETE_UI_TEST_INVENTORY.csv"), [head, ...body].join("\n") + "\n");
const cov = rows.filter((r) => r.e2e).length;
const sw = rows.filter((r) => !r.e2e && r.swept).length;
const pct = (n) => ((n * 100) / rows.length).toFixed(1);
console.log(`ui controls: ${rows.length}, referenced by e2e: ${cov} (${pct(cov)}%), exercised by sweep only: ${sw}, total exercised: ${cov + sw} (${pct(cov + sw)}%), sweep evidence lines: ${ev.length}`);
