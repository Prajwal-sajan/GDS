// Phase 3 icon evidence: renders the JourneyOS glyph set as a contact sheet and reports per-file replacement
// coverage of the keyed feature icon maps (wrapped with withJoIcons). Usage (from modern/frontend):
//   npx tsx ../qa/scripts/icon-coverage.ts
import { mkdirSync, readFileSync, readdirSync, statSync, writeFileSync } from "node:fs";
import { join, relative } from "node:path";
import { JO_GLYPH_NAMES, hasJoGlyph, withJoIcons } from "../../frontend/src/components/ui/joGlyphs";

const SRC = join(process.cwd(), "src");
const OUT = join(process.cwd(), "..", "qa", "evidence", "icons");
mkdirSync(OUT, { recursive: true });

const files: string[] = [];
const walk = (d: string) => { for (const n of readdirSync(d)) { const p = join(d, n); if (statSync(p).isDirectory()) walk(p); else if (p.endsWith(".tsx")) files.push(p); } };
walk(SRC);

const rows = ["file,map_keys,replaced,inherited,inherited_keys"];
let tot = 0, rep = 0;
const inlineRows = ["file,inline_path_elements"];
for (const f of files) {
  const t = readFileSync(f, "utf8");
  const rel = relative(SRC, f).replace(/\\/g, "/");
  const maps = [...t.matchAll(/withJo(?:Icons|Jsx)\(\{([\s\S]*?)\n\}\);/g)];
  if (maps.length) {
    const keys = maps.flatMap((m) => [...m[1].matchAll(/(?:^\s*|,\s*)([A-Za-z][\w]*|"[\w-]+")\s*:\s*['"`<]/gm)].map((x) => x[1].replace(/"/g, "")));
    const inherited = keys.filter((k) => !hasJoGlyph(k));
    tot += keys.length; rep += keys.length - inherited.length;
    rows.push([rel, keys.length, keys.length - inherited.length, inherited.length, `"${inherited.join(" ")}"`].join(","));
  } else {
    const n = (t.match(/<path d=/g) ?? []).length;
    if (n > 3 && !rel.endsWith("icons.tsx")) inlineRows.push(`${rel},${n}`);
  }
}
rows.push(`TOTAL,${tot},${rep},${tot - rep},`);
writeFileSync(join(OUT, "icon-coverage.csv"), rows.join("\n") + "\n");
writeFileSync(join(OUT, "icon-inline-inherited.csv"), inlineRows.join("\n") + "\n");

const sample = withJoIcons(Object.fromEntries(JO_GLYPH_NAMES.map((k) => [k, "<i/>"])));
const cells = JO_GLYPH_NAMES.map((k) => `<figure><svg viewBox="0 0 24 24" width="32" height="32" fill="none" stroke="currentColor" stroke-width="1.75" stroke-linecap="round" stroke-linejoin="round">${sample[k]}</svg><figcaption>${k}</figcaption></figure>`).join("");
writeFileSync(join(OUT, "glyphs.html"), `<!doctype html><meta charset="utf-8"><title>JourneyOS glyphs</title><style>body{font:13px Inter,system-ui;color:#0f2e2c;margin:24px}main{display:grid;grid-template-columns:repeat(auto-fill,96px);gap:12px}figure{margin:0;padding:12px;border:1px solid #dfe7e6;border-radius:10px;text-align:center}figcaption{margin-top:6px;color:#4b5b6b}</style><h1>JourneyOS glyph set (${JO_GLYPH_NAMES.length})</h1><main>${cells}</main>\n`);
console.log(`keyed maps: ${rep}/${tot} replaced; inline-inherited files: ${inlineRows.length - 1}; glyphs: ${JO_GLYPH_NAMES.length}`);
