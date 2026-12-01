// One-off: replace hard-coded font stacks in frontend CSS with the shared --font-ui / --font-mono variables.
import { readdirSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

const dir = new URL("../frontend/src/styles/legacy/", import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, "$1");
let changed = 0;
for (const f of readdirSync(dir).filter((n) => n.endsWith(".css"))) {
  const p = join(dir, f);
  const src = readFileSync(p, "utf8");
  const out = src.replace(/font-family\s*:\s*([^;}]+)/gi, (m, v) => {
    if (/var\(--font-/.test(v) || /inherit/i.test(v)) return m;
    const mono = /mono|consolas|courier|menlo/i.test(v);
    changed++;
    return `font-family:${mono ? "var(--font-mono)" : "var(--font-ui)"}${/!important/.test(v) ? " !important" : ""}`;
  });
  if (out !== src) writeFileSync(p, out);
}
console.log(`replaced ${changed} font-family declarations`);
