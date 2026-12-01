// Generates modern/qa/COMPLETE_UI_TEST_INVENTORY.csv: every interactive control (button, a[href], input, select,
// textarea, role=tab, data-* action hooks) found in the React sources, with a reference to any e2e spec that targets it.
// Static evidence only: "covered" means a selector/label for the control appears in an e2e spec, not that its behaviour is verified.
import { readFileSync, writeFileSync, readdirSync, statSync } from "node:fs";
import { join, relative } from "node:path";

const root = new URL("../../", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
const src = join(root, "frontend", "src");
const e2e = join(root, "frontend", "e2e");
const walk = (d, ext) => readdirSync(d).flatMap((f) => { const p = join(d, f); return statSync(p).isDirectory() ? walk(p, ext) : ext.test(f) ? [p] : []; });

const specs = walk(e2e, /\.ts$/).map((p) => ({ p: relative(root, p).replaceAll("\\", "/"), s: readFileSync(p, "utf8") }));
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
const esc = (v) => `"${String(v).replaceAll('"', '""')}"`;
const head = "control_id,module,file,line,tag,data_hooks,name,label,href,e2e_refs,status";
const body = rows.map((r) => [r.id, r.module, r.file, r.line, r.tag, r.hooks, r.name, r.label, r.href, r.e2e, r.e2e ? "Referenced-by-e2e" : "Not-covered"].map(esc).join(","));
writeFileSync(join(root, "qa", "COMPLETE_UI_TEST_INVENTORY.csv"), [head, ...body].join("\n") + "\n");
const cov = rows.filter((r) => r.e2e).length;
console.log(`ui controls: ${rows.length}, referenced by e2e: ${cov} (${((cov * 100) / rows.length).toFixed(1)}%)`);
