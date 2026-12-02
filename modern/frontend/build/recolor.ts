import type { Plugin } from "vite";

/**
 * JourneyOS theme bridge for the vendored legacy stylesheets (src/styles/legacy/*.css, kept verbatim and diffable).
 * Every colour literal in the inherited blue–indigo–violet band is rewritten in OKLCH to
 *   oklch(L  C*var(--jo-chroma)  var(--jo-ok-hue)+offset / alpha)
 * keeping the ORIGINAL perceptual lightness L. Lightness is what drives WCAG contrast, so text that met contrast in
 * the legacy palette still meets it under any brand hue (HSL lightness does not have this property: teal at the same
 * HSL lightness as blue is far brighter, which produced 1.7k axe colour-contrast failures in the first Phase 3 pass).
 * --jo-ok-hue / --jo-chroma are derived from the configured brand at runtime (src/brand/brand.ts).
 * Neutral greys and semantic colours (success / warning / danger) are left untouched.
 */
const BAND = { from: 225, to: 315, minChroma: 0.05 } as const;
const PIVOT = 263; // OKLCH hue of the legacy primary (#2563eb)

const lin = (c: number) => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);

export function toOklch(r: number, g: number, b: number): [number, number, number] {
  const R = lin(r / 255), G = lin(g / 255), B = lin(b / 255);
  const l = Math.cbrt(0.4122214708 * R + 0.5363325363 * G + 0.0514459929 * B);
  const m = Math.cbrt(0.2119034982 * R + 0.6806995451 * G + 0.1073969566 * B);
  const s = Math.cbrt(0.0883024619 * R + 0.2817188376 * G + 0.6299787005 * B);
  const L = 0.2104542553 * l + 0.793617785 * m - 0.0040720468 * s;
  const a = 1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s;
  const bb = 0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s;
  return [L, Math.hypot(a, bb), ((Math.atan2(bb, a) * 180) / Math.PI + 360) % 360];
}

export function recolor(r: number, g: number, b: number, alpha = 1): string | null {
  const [L, C, h] = toOklch(r, g, b);
  if (C < BAND.minChroma || h < BAND.from || h > BAND.to) return null;
  const off = Math.round((h - PIVOT) * 0.4);
  const hue = off === 0 ? "var(--jo-ok-hue)" : `calc(var(--jo-ok-hue) ${off < 0 ? "-" : "+"} ${Math.abs(off)})`;
  return `oklch(${(L * 100).toFixed(1)}% calc(${C.toFixed(3)} * var(--jo-chroma)) ${hue}${alpha < 1 ? ` / ${alpha}` : ""})`;
}

const HEX = /#([0-9a-f]{6}|[0-9a-f]{3})\b/gi;
const RGBA = /rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*(?:,\s*([\d.]+)\s*)?\)/gi;

/**
 * Text-contrast floor (WCAG 1.4.3): inherited secondary-text colours (light slate greys, pastel status inks) sit at
 * OKLCH L 0.50-0.86 and fail 4.5:1 on white or tinted rows. For `color:` declarations only, such values are darkened to
 * L 0.47 (about 6:1 on white, >= 4.8:1 on the palest tints) keeping their hue and chroma. Near-white text (L > 0.86, used on dark
 * fills) and already-dark text are left alone. Backgrounds, borders and fills are never touched.
 */
const TEXT_L = { from: 0.5, to: 0.86, target: 0.47 } as const;
function floorText(r: number, g: number, b: number, alpha: number): string | null {
  const [L, C, h] = toOklch(r, g, b);
  if (L <= TEXT_L.from || L >= TEXT_L.to) return null;
  const brand = C >= BAND.minChroma && h >= BAND.from && h <= BAND.to;
  const off = Math.round((h - PIVOT) * 0.4);
  const hue = brand ? (off === 0 ? "var(--jo-ok-hue)" : `calc(var(--jo-ok-hue) ${off < 0 ? "-" : "+"} ${Math.abs(off)})`) : h.toFixed(1);
  const chroma = brand ? `calc(${C.toFixed(3)} * var(--jo-chroma))` : C.toFixed(3);
  return `oklch(${TEXT_L.target * 100}% ${chroma} ${hue}${alpha < 1 ? ` / ${alpha}` : ""})`;
}
const parse = (v: string): [number, number, number, number] | null => {
  const hx = /^#([0-9a-f]{6}|[0-9a-f]{3})$/i.exec(v);
  if (hx) { const f = hx[1].length === 3 ? hx[1].split("").map((c) => c + c).join("") : hx[1]; return [parseInt(f.slice(0, 2), 16), parseInt(f.slice(2, 4), 16), parseInt(f.slice(4, 6), 16), 1]; }
  const m = /^rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*(?:,\s*([\d.]+)\s*)?\)$/i.exec(v);
  return m ? [+m[1], +m[2], +m[3], m[4] === undefined ? 1 : +m[4]] : null;
};
const TEXT_DECL = /(^|[;{\s])color\s*:\s*(#[0-9a-f]{3,6}\b|rgba?\([^)]*\))/gi;

export function recolorCss(css: string): string {
  css = css.replace(TEXT_DECL, (m, pre: string, val: string) => {
    const p = parse(val);
    const out = p && p[3] >= 0.6 ? floorText(...p) : null; // translucent text is decorative/placeholder; leave it
    return out ? `${pre}color:${out}` : m;
  });
  return css
    .replace(HEX, (m, hex: string) => {
      const f = hex.length === 3 ? hex.split("").map((c) => c + c).join("") : hex;
      return recolor(parseInt(f.slice(0, 2), 16), parseInt(f.slice(2, 4), 16), parseInt(f.slice(4, 6), 16)) ?? m;
    })
    .replace(RGBA, (m, r, g, b, a) => recolor(+r, +g, +b, a === undefined ? 1 : +a) ?? m);
}

export function journeyOsRecolor(): Plugin {
  return {
    name: "journeyos-recolor",
    enforce: "pre",
    transform(code, id) {
      if (!/[\\/]styles[\\/]legacy[\\/][^\\/]+\.css(\?.*)?$/.test(id)) return null;
      return { code: recolorCss(code), map: null };
    },
  };
}
