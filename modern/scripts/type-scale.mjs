// Type-scale normaliser: snaps every px font-size / numeric font-weight in the frontend stylesheets onto the
// product type scale (taken from the schedule Bookings tab) so every screen and popup shares one hierarchy.
//   Scale: 10 (micro tag) · 11 (meta/caption) · 12 (label/table) · 13 (body/control) · 15 (emphasis) · 17 (title) · 20 (display) · 24 (hero KPI / glyph)
// Idempotent: values already expressed as var(--fs-*) are left alone.
import { readdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

const root = new URL("../frontend/src/", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
const files = readdirSync(join(root, "styles/legacy")).filter((f) => f.endsWith(".css")).map((f) => join(root, "styles/legacy", f));

const size = (px) => (px < 10.5 ? 10 : px < 11.5 ? 11 : px < 12.5 ? 12 : px < 14 ? 13 : px < 16 ? 15 : px < 18.5 ? 17 : px < 23 ? 20 : 24);
const weight = (w) => (w < 450 ? 400 : w < 550 ? 500 : w < 650 ? 600 : w < 750 ? 700 : 800);
const stats = { size: 0, weight: 0 };

for (const p of files) {
  const src = readFileSync(p, "utf8");
  let out = src.replace(/font-size\s*:\s*([\d.]+)px/gi, (_m, v) => { stats.size++; return `font-size:var(--fs-${size(+v)})`; });
  // font shorthand e.g. `font:600 14px/1.4 inherit`
  out = out.replace(/(\bfont\s*:\s*(?:\d{3}\s+)?)([\d.]+)px/gi, (_m, pre, v) => { stats.size++; return `${pre}var(--fs-${size(+v)})`; });
  out = out.replace(/font-weight\s*:\s*(\d{3})\b/gi, (m, v) => { const n = weight(+v); if (n === +v) return m; stats.weight++; return `font-weight:${n}`; });
  out = out.replace(/(\bfont\s*:\s*)(\d{3})(\s)/gi, (m, pre, v, sp) => { const n = weight(+v); if (n === +v) return m; stats.weight++; return `${pre}${n}${sp}`; });
  if (out !== src) writeFileSync(p, out);
}
console.log(`font-size → tokens: ${stats.size}; font-weight normalised: ${stats.weight}`);
