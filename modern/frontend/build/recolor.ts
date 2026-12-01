import type { Plugin } from "vite";

/**
 * JourneyOS theme bridge for the vendored legacy stylesheets (src/styles/legacy/*.css, kept verbatim and diffable).
 * At build/serve time every colour literal in the inherited blue–indigo–violet hue band (the previous product's
 * signature palette) is rewritten to hsl(var(--jo-hue) ...) with its original saturation, lightness and alpha kept.
 * Tints, borders, shadows and gradients therefore follow the configurable brand hue at runtime (brand.json), while
 * neutral greys and semantic colours (success / warning / danger) are left untouched.
 */
const BAND = { from: 200, to: 290, minSat: 0.35 } as const;
const PIVOT = 230; // centre of the legacy band; hue offsets around it are compressed so gradients stay coherent

function rgbToHsl(r: number, g: number, b: number): [number, number, number] {
  r /= 255; g /= 255; b /= 255;
  const max = Math.max(r, g, b), min = Math.min(r, g, b), l = (max + min) / 2;
  if (max === min) return [0, 0, l];
  const d = max - min, s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
  const h = max === r ? (g - b) / d + (g < b ? 6 : 0) : max === g ? (b - r) / d + 2 : (r - g) / d + 4;
  return [h * 60, s, l];
}

export function recolor(r: number, g: number, b: number, a = 1): string | null {
  const [h, s, l] = rgbToHsl(r, g, b);
  if (h < BAND.from || h > BAND.to || s < BAND.minSat) return null;
  const off = Math.round((h - PIVOT) * 0.4);
  const hue = off === 0 ? "var(--jo-hue)" : `calc(var(--jo-hue) ${off < 0 ? "-" : "+"} ${Math.abs(off)})`;
  const sat = `calc(${Math.round(s * 100)}% * var(--jo-sat))`;
  return `hsl(${hue} ${sat} ${Math.round(l * 1000) / 10}%${a < 1 ? ` / ${a}` : ""})`;
}

const HEX = /#([0-9a-f]{6}|[0-9a-f]{3})\b/gi;
const RGBA = /rgba?\(\s*(\d+)\s*,\s*(\d+)\s*,\s*(\d+)\s*(?:,\s*([\d.]+)\s*)?\)/gi;

export function recolorCss(css: string): string {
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
