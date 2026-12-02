import type { ReactNode } from "react";
import { svgNodes } from "./SvgMarkup";
// JourneyOS original glyph set for feature-level icon maps (markup strings rendered via svgNodes).
// Same drawing rules as icons.tsx: 24px grid, round caps/joins, 1.5px corner radii, open geometry.
// Feature maps keep their keys (and therefore every call site / test hook); `withJoIcons` swaps the
// inherited geometry for these glyphs wherever a key (or alias) matches. Unmatched keys are left as-is
// and are tracked in the Phase 3 icon inventory.

const G: Record<string, string> = {
  // actions
  search: '<circle cx="10.75" cy="10.75" r="6.25"/><path d="m15.5 15.5 4.5 4.5"/>',
  plus: '<path d="M12 5v14M5 12h14"/>',
  edit: '<path d="M4.5 19.5h4l10-10a2.1 2.1 0 0 0-4-4l-10 10z"/><path d="m13.5 6.5 4 4"/>',
  trash: '<path d="M4.5 7h15M9.5 7V5.5A1.5 1.5 0 0 1 11 4h2a1.5 1.5 0 0 1 1.5 1.5V7M6.5 7l.8 11.6A1.5 1.5 0 0 0 8.8 20h6.4a1.5 1.5 0 0 0 1.5-1.4L17.5 7M10.25 11v5M13.75 11v5"/>',
  check: '<path d="M5 12.5 9.5 17 19 7.5"/>',
  checkCircle: '<circle cx="12" cy="12" r="8.5"/><path d="m8.25 12.25 2.5 2.5 5-5"/>',
  close: '<path d="M6.5 6.5l11 11M17.5 6.5l-11 11"/>',
  download: '<path d="M12 4.5v10M7.75 10.5 12 14.75l4.25-4.25M5 19.5h14"/>',
  upload: '<path d="M12 15V5M7.75 9 12 4.75 16.25 9M5 19.5h14"/>',
  print: '<path d="M7 9V4.5h10V9M7 17H5.5A1.5 1.5 0 0 1 4 15.5v-5A1.5 1.5 0 0 1 5.5 9h13a1.5 1.5 0 0 1 1.5 1.5v5a1.5 1.5 0 0 1-1.5 1.5H17M7 14h10v5.5H7z"/>',
  share: '<circle cx="17.5" cy="6" r="2.25"/><circle cx="6.5" cy="12" r="2.25"/><circle cx="17.5" cy="18" r="2.25"/><path d="m8.5 10.9 7-3.8M8.5 13.1l7 3.8"/>',
  copy: '<rect x="8.5" y="8.5" width="11" height="11" rx="1.5"/><path d="M15.5 8.5V6A1.5 1.5 0 0 0 14 4.5H6A1.5 1.5 0 0 0 4.5 6v8A1.5 1.5 0 0 0 6 15.5h2.5"/>',
  filter: '<path d="M4.5 6.5h15M7.5 12h9M10.5 17.5h3"/>',
  sort: '<path d="M8 5v14M4.75 8.25 8 5l3.25 3.25M16 19V5M12.75 15.75 16 19l3.25-3.25"/>',
  more: '<path d="M6 12h.01M12 12h.01M18 12h.01" stroke-width="2.75"/>',
  eye: '<path d="M2.75 12S6.25 5.75 12 5.75 21.25 12 21.25 12 17.75 18.25 12 18.25 2.75 12 2.75 12z"/><circle cx="12" cy="12" r="2.75"/>',
  power: '<path d="M12 4v7.5M7.2 7.1a7 7 0 1 0 9.6 0"/>',
  play: '<path d="M8 5.5v13l10.5-6.5z"/>',
  pause: '<path d="M8.5 5.5v13M15.5 5.5v13"/>',
  stop: '<rect x="6" y="6" width="12" height="12" rx="1.5"/>',
  ban: '<circle cx="12" cy="12" r="8.5"/><path d="m6 6 12 12"/>',
  repeat: '<path d="M4.5 11V9.5A2.5 2.5 0 0 1 7 7h12.5M16.5 4l3 3-3 3M19.5 13v1.5A2.5 2.5 0 0 1 17 17H4.5M7.5 20l-3-3 3-3"/>',
  // navigation
  chevron: '<path d="M6.5 9.5 12 15l5.5-5.5"/>',
  back: '<path d="M14.5 6 8.5 12l6 6"/>',
  arrow: '<path d="M4.5 12h15M13.5 6l6 6-6 6"/>',
  // objects
  calendar: '<rect x="3.5" y="5.5" width="17" height="15" rx="1.5"/><path d="M3.5 10h17M8 3.5v4M16 3.5v4"/>',
  clock: '<circle cx="12" cy="12" r="8.5"/><path d="M12 7.5V12l3 2"/>',
  user: '<circle cx="12" cy="8.5" r="3.5"/><path d="M5 20a7 7 0 0 1 14 0"/>',
  users: '<circle cx="9" cy="8.5" r="3.25"/><path d="M3.5 19.5a5.5 5.5 0 0 1 11 0M16 5.25a3.1 3.1 0 0 1 0 6.2M17.5 14.2a5 5 0 0 1 3 4.8"/>',
  wallet: '<path d="M4 7A1.5 1.5 0 0 1 5.5 5.5H16V8"/><path d="M4 7v11A1.5 1.5 0 0 0 5.5 19.5h13A1.5 1.5 0 0 0 20 18V9.5A1.5 1.5 0 0 0 18.5 8h-13A1.5 1.5 0 0 1 4 7zM20 12h-3.5a1.75 1.75 0 0 0 0 3.5H20"/>',
  cash: '<rect x="3" y="6.5" width="18" height="11" rx="1.5"/><circle cx="12" cy="12" r="2.5"/><path d="M6.5 9.5v5M17.5 9.5v5"/>',
  coin: '<circle cx="12" cy="12" r="8.5"/><path d="M9 8.5h6M9 11.5h6M12 8.5c2.5 0 2.5 3 0 3H9.5l4.5 4.5"/>',
  bank: '<path d="M3.5 9.5 12 4.5l8.5 5M5 9.5h14M6.5 12v5M10 12v5M14 12v5M17.5 12v5M4 19.5h16"/>',
  bus: '<path d="M6 4.5h12a2 2 0 0 1 2 2v9.5H4V6.5a2 2 0 0 1 2-2zM4 12h16M8 16v2.5M16 16v2.5M7.5 8h9"/>',
  pin: '<path d="M12 21s-6.5-5.6-6.5-11a6.5 6.5 0 0 1 13 0c0 5.4-6.5 11-6.5 11z"/><circle cx="12" cy="10" r="2.25"/>',
  location: '<path d="M12 21s-6.5-5.6-6.5-11a6.5 6.5 0 0 1 13 0c0 5.4-6.5 11-6.5 11z"/><circle cx="12" cy="10" r="2.25"/>',
  route: '<circle cx="6" cy="18" r="2.25"/><circle cx="18" cy="6" r="2.25"/><path d="M8.25 18H15a3 3 0 0 0 0-6H9a3 3 0 0 1 0-6h6.75"/>',
  map: '<path d="M3.5 6.5 9 4.5l6 2 5.5-2v13l-5.5 2-6-2-5.5 2zM9 4.5v13M15 6.5v13"/>',
  clipboard: '<rect x="5" y="5" width="14" height="15.5" rx="1.5"/><path d="M9 5V3.5h6V5M8.5 10.5h7M8.5 14h7M8.5 17.5h4"/>',
  file: '<path d="M6.5 3.5h7.5l4.5 4.5v11a1.5 1.5 0 0 1-1.5 1.5h-10.5A1.5 1.5 0 0 1 5 19V5a1.5 1.5 0 0 1 1.5-1.5z"/><path d="M14 3.5V8h4.5M8.5 12.5h7M8.5 16h5"/>',
  reports: '<path d="M6.5 3.5h7.5l4.5 4.5v11a1.5 1.5 0 0 1-1.5 1.5h-10.5A1.5 1.5 0 0 1 5 19V5a1.5 1.5 0 0 1 1.5-1.5z"/><path d="M14 3.5V8h4.5M8.5 17v-3M12 17v-5M15.5 17v-2"/>',
  list: '<path d="M9 6.5h11M9 12h11M9 17.5h11M4.5 6.5h.01M4.5 12h.01M4.5 17.5h.01"/>',
  mail: '<rect x="3.5" y="5.5" width="17" height="13" rx="1.5"/><path d="m4 6.5 8 6 8-6"/>',
  phone: '<path d="M6.5 4h3l1.5 4-2 1.25a9.5 9.5 0 0 0 5.75 5.75L16 13l4 1.5v3A2 2 0 0 1 18 19.5 14.5 14.5 0 0 1 4.5 6 2 2 0 0 1 6.5 4z"/>',
  bell: '<path d="M6 16.5V11a6 6 0 0 1 12 0v5.5l1.5 1.5h-15zM10 20.5a2.2 2.2 0 0 0 4 0"/>',
  alert: '<path d="M10.7 4.25 3 18a1.5 1.5 0 0 0 1.3 2.25h15.4A1.5 1.5 0 0 0 21 18L13.3 4.25a1.5 1.5 0 0 0-2.6 0z"/><path d="M12 9.5v4.5M12 17h.01"/>',
  target: '<circle cx="12" cy="12" r="8.5"/><circle cx="12" cy="12" r="4.5"/><path d="M12 12h.01"/>',
  activity: '<path d="M3.5 12h4l2.5-6 4 12 2.5-6h4"/>',
  layers: '<path d="m12 4 8.5 4.5L12 13 3.5 8.5z"/><path d="m3.5 12.5 8.5 4.5 8.5-4.5M3.5 16.5 12 21l8.5-4.5"/>',
  gift: '<rect x="4" y="8.5" width="16" height="4" rx="1"/><path d="M5.5 12.5v7h13v-7M12 8.5v11M12 8.5S10.5 4 8 4.5 7 8.5 12 8.5zM12 8.5S13.5 4 16 4.5 17 8.5 12 8.5z"/>',
  zap: '<path d="M13 3.5 5.5 13.5H12l-1 7 7.5-10H12z"/>',
  star: '<path d="m12 4 2.4 5 5.35.6-4 3.65 1.1 5.25L12 15.8l-4.85 2.7 1.1-5.25-4-3.65L9.6 9z"/>',
  settings: '<circle cx="12" cy="12" r="3"/><path d="M12 2.5v3M12 18.5v3M2.5 12h3M18.5 12h3M5.3 5.3l2.1 2.1M16.6 16.6l2.1 2.1M5.3 18.7l2.1-2.1M16.6 7.4l2.1-2.1"/>',
  globe: '<circle cx="12" cy="12" r="9"/><path d="M3.5 9h17M3.5 15h17M12 3c-2.6 2.6-3.5 5.8-3.5 9s.9 6.4 3.5 9c2.6-2.6 3.5-5.8 3.5-9S14.6 5.6 12 3z"/>',
  shield: '<path d="M12 3.5 5 6v5.5c0 4.3 3 7.6 7 9 4-1.4 7-4.7 7-9V6z"/><path d="m9 12 2 2 4-4"/>',
  refresh: '<path d="M19.5 11A7.5 7.5 0 0 0 6 7.2L4.5 9M4.5 4.5V9H9M4.5 13A7.5 7.5 0 0 0 18 16.8l1.5-1.8M19.5 19.5V15H15"/>',
  chat: '<path d="M5 5.5h14a1.5 1.5 0 0 1 1.5 1.5v8.5A1.5 1.5 0 0 1 19 17h-8l-4.5 3.5V17H5a1.5 1.5 0 0 1-1.5-1.5V7A1.5 1.5 0 0 1 5 5.5z"/>',
  rupee: '<path d="M7 4.5h10M7 9h10M8.5 4.5c5.5 0 5.5 9 0 9H7l7.5 6.5"/>',
  receipt: '<path d="M6 3.5h12v17l-2.5-1.5-2 1.5-1.5-1.5-1.5 1.5-2-1.5L6 20.5z"/><path d="M9 8.5h6M9 12h6M9 15.5h3.5"/>',
  ticket: '<path d="M4 9.5v-3A1.5 1.5 0 0 1 5.5 5h13A1.5 1.5 0 0 1 20 6.5v3a2.5 2.5 0 0 0 0 5v3a1.5 1.5 0 0 1-1.5 1.5h-13A1.5 1.5 0 0 1 4 17.5v-3a2.5 2.5 0 0 0 0-5z"/><path d="M14.5 5v2.5M14.5 10.75v2.5M14.5 16.5V19"/>',
  spark: '<path d="M12 3.5l1.8 5.2 5.2 1.8-5.2 1.8-1.8 5.2-1.8-5.2L5 10.5l5.2-1.8z"/>',
  sparkle: '<path d="M12 3.5l1.8 5.2 5.2 1.8-5.2 1.8-1.8 5.2-1.8-5.2L5 10.5l5.2-1.8z"/>',
  save: '<path d="M5.5 4h10l4 4v10.5a1.5 1.5 0 0 1-1.5 1.5H5.5A1.5 1.5 0 0 1 4 18.5v-13A1.5 1.5 0 0 1 5.5 4z"/><path d="M8 4v4.5h7V4M8 20v-6h8v6"/>',
  grid: '<rect x="4" y="4" width="6.5" height="6.5" rx="1.5"/><rect x="13.5" y="4" width="6.5" height="6.5" rx="1.5"/><rect x="4" y="13.5" width="6.5" height="6.5" rx="1.5"/><rect x="13.5" y="13.5" width="6.5" height="6.5" rx="1.5"/>',
  layout: '<rect x="3.5" y="4.5" width="17" height="15" rx="1.5"/><path d="M3.5 9.5h17M9.5 9.5v10"/>',
  link: '<path d="M10 14a4 4 0 0 0 5.7 0l3-3a4 4 0 0 0-5.7-5.7l-1 1M14 10a4 4 0 0 0-5.7 0l-3 3a4 4 0 0 0 5.7 5.7l1-1"/>',
  chart: '<path d="M4 20h16M6.5 16.5v-4M10.5 16.5v-8M14.5 16.5v-6M18.5 16.5V5.5"/>',
  info: '<circle cx="12" cy="12" r="8.5"/><path d="M12 11v5.5M12 7.75h.01"/>',
  minus: '<path d="M5 12h14"/>',
  tag: '<path d="M4 4.5h7l8.5 8.5-6.5 6.5L4.5 11z"/><circle cx="8.25" cy="8.25" r="1.25"/>',
  history: '<path d="M4.5 12a7.5 7.5 0 1 0 2.2-5.3L4.5 9M4.5 4.5V9H9"/><path d="M12 8v4l2.75 1.75"/>',
  send: '<path d="m4 11.5 16-7-7 16-2-7z"/><path d="m11 13.5 9-9"/>',
  warning: '<path d="M10.7 4.25 3 18a1.5 1.5 0 0 0 1.3 2.25h15.4A1.5 1.5 0 0 0 21 18L13.3 4.25a1.5 1.5 0 0 0-2.6 0z"/><path d="M12 9.5v4.5M12 17h.01"/>',
  circlex: '<circle cx="12" cy="12" r="8.5"/><path d="m9 9 6 6M15 9l-6 6"/>',
  userPlus: '<circle cx="10" cy="8.5" r="3.5"/><path d="M3.5 20a6.5 6.5 0 0 1 11.5-4.2M18 14v6M15 17h6"/>',
  userX: '<circle cx="10" cy="8.5" r="3.5"/><path d="M3.5 20a6.5 6.5 0 0 1 11.5-4.2M16 15l4.5 4.5M20.5 15 16 19.5"/>',
  percent: '<path d="M18.5 5.5l-13 13"/><circle cx="7.5" cy="7.5" r="2"/><circle cx="16.5" cy="16.5" r="2"/>',
  archive: '<rect x="3.5" y="4.5" width="17" height="4.5" rx="1"/><path d="M5 9v9.5A1.5 1.5 0 0 0 6.5 20h11a1.5 1.5 0 0 0 1.5-1.5V9M10 12.5h4"/>',
  arrowUp: '<path d="M12 19.5v-15M6 10.5l6-6 6 6"/>',
  arrowDown: '<path d="M12 4.5v15M6 13.5l6 6 6-6"/>',
  pie: '<path d="M20.5 13A8.5 8.5 0 1 1 11 3.5V13z"/><path d="M14.5 3.75A8.5 8.5 0 0 1 20.25 9.5H14.5z"/>',
  table: '<rect x="3.5" y="4.5" width="17" height="15" rx="1.5"/><path d="M3.5 9.5h17M3.5 14.5h17M10 9.5v10"/>',
  flag: '<path d="M5.5 20.5v-16M5.5 4.5h11l-2 4 2 4h-11"/>',
  book: '<path d="M5 4.5h5.5A2.5 2.5 0 0 1 13 7v13a2 2 0 0 0-2-2H5zM19 4.5h-3.5A2.5 2.5 0 0 0 13 7v13a2 2 0 0 1 2-2h4z"/>',
  building: '<rect x="5" y="3.5" width="14" height="17" rx="1.5"/><path d="M9 7.5h.01M12 7.5h.01M15 7.5h.01M9 11h.01M12 11h.01M15 11h.01M10 20.5v-4h4v4"/>',
  credit: '<rect x="3" y="5.5" width="18" height="13" rx="1.5"/><path d="M3 10h18M7 14.5h3"/>',
  doc: '<path d="M6.5 3.5h7.5l4.5 4.5v11a1.5 1.5 0 0 1-1.5 1.5h-10.5A1.5 1.5 0 0 1 5 19V5a1.5 1.5 0 0 1 1.5-1.5z"/><path d="M14 3.5V8h4.5M8.5 12.5h7M8.5 16h5"/>',
  document: '<path d="M6.5 3.5h7.5l4.5 4.5v11a1.5 1.5 0 0 1-1.5 1.5h-10.5A1.5 1.5 0 0 1 5 19V5a1.5 1.5 0 0 1 1.5-1.5z"/><path d="M14 3.5V8h4.5M8.5 12.5h7M8.5 16h5"/>',
  people: '<circle cx="9" cy="8.5" r="3.25"/><path d="M3.5 19.5a5.5 5.5 0 0 1 11 0M16 5.25a3.1 3.1 0 0 1 0 6.2M17.5 14.2a5 5 0 0 1 3 4.8"/>',
  fleet: '<path d="M6 4.5h12a2 2 0 0 1 2 2v9.5H4V6.5a2 2 0 0 1 2-2zM4 12h16M8 16v2.5M16 16v2.5M7.5 8h9"/>',
};
const ALIAS: Record<string, string> = { pencil: "edit", down: "chevron", x: "close", invoices: "file", loyalty: "gift", trend: "activity", bars: "chart", reports: "reports", staff: "users", agent: "userPlus", hash: "tag" };

const num = (s: string | null) => Number(s ?? 0);
/** Flatten glyph markup into a single path `d` (for maps that store bare `d` strings, e.g. `<path d={P[k]}/>`). */
function toD(markup: string): string {
  const out: string[] = [];
  for (const m of markup.matchAll(/<(path|circle|rect)\b([^>]*)\/>/g)) {
    const a = (n: string) => new RegExp(`\\b${n}="([^"]*)"`).exec(m[2])?.[1] ?? null;
    if (m[1] === "path") {
      // A leading relative moveto is only origin-relative inside its own element; make it absolute before
      // concatenating, and keep its implicit follow-on pairs relative (`m x y a b` == `M x y l a b`).
      const raw = (a("d") ?? "").trim();
      const mm = /^m\s*(-?[\d.]+)[\s,]*(-?[\d.]+)\s*/.exec(raw);
      const rest = mm ? raw.slice(mm[0].length) : "";
      const d = mm ? `M${mm[1]} ${mm[2]}${/^[-\d.]/.test(rest) ? "l" : ""}${rest}` : raw;
      out.push(d);
    }
    else if (m[1] === "circle") {
      const cx = num(a("cx")), cy = num(a("cy")), r = num(a("r"));
      out.push(`M${cx - r} ${cy}a${r} ${r} 0 1 0 ${2 * r} 0a${r} ${r} 0 1 0 ${-2 * r} 0`);
    } else {
      const x = num(a("x")), y = num(a("y")), w = num(a("width")), h = num(a("height")), r = Math.min(num(a("rx")), w / 2, h / 2);
      out.push(`M${x + r} ${y}h${w - 2 * r}a${r} ${r} 0 0 1 ${r} ${r}v${h - 2 * r}a${r} ${r} 0 0 1 ${-r} ${r}h${-(w - 2 * r)}a${r} ${r} 0 0 1 ${-r} ${-r}v${-(h - 2 * r)}a${r} ${r} 0 0 1 ${r} ${-r}z`);
    }
  }
  return out.join("");
}

/**
 * Return `map` with inherited glyphs replaced by JourneyOS glyphs for every key that has one. Keys are preserved.
 * Each entry keeps its storage format: SVG child markup stays markup, a bare path `d` string stays a `d` string.
 */
export function withJoIcons<T extends Record<string, string>>(map: T): T {
  const out: Record<string, string> = { ...map };
  for (const k of Object.keys(out)) {
    const g = G[k] ?? G[ALIAS[k] ?? ""];
    if (g) out[k] = out[k].trimStart().startsWith("<") ? g : toD(g);
  }
  return out as T;
}

export const JO_GLYPH_NAMES = Object.keys(G);

const ALIAS_JSX: Record<string, string> = { "building-2": "building", headset: "phone", call: "phone", stations: "route", pickups: "pin", chevronDown: "chevron", upgrade: "arrowUp" };
/** Same as withJoIcons, for maps of JSX SVG children (`Record<string, ReactNode>`). Keys are preserved. */
export function withJoJsx<T extends Record<string, ReactNode>>(map: T): T {
  const out: Record<string, ReactNode> = { ...map };
  for (const k of Object.keys(out)) {
    const g = G[k] ?? G[ALIAS[k] ?? ""] ?? G[ALIAS_JSX[k] ?? ""];
    if (g) out[k] = svgNodes(g);
  }
  return out as T;
}
/** Key coverage probe for evidence scripts (no DOM needed). */
export const hasJoGlyph = (k: string) => !!(G[k] ?? G[ALIAS[k] ?? ""] ?? G[ALIAS_JSX[k] ?? ""]);