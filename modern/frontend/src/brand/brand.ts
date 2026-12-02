/**
 * Configurable brand. Defaults are the JourneyOS codename; a deployment overrides them without a rebuild by serving
 * /brand.json (public/brand.json, or an S3 object next to index.html), or at build time with VITE_BRAND_* variables.
 * Only presentation is configurable: names, logo, colours and support contacts. Nothing here affects permissions or data.
 */
export type Brand = {
  productName: string;   // shown in the header, sign-in, document title
  companyName: string;   // legal / copyright line
  tagline: string;
  logoUrl?: string;      // square mark (SVG/PNG); falls back to the built-in mark
  hue: number;           // 0..360 primary hue; every brand tint derives from it. Hues ~45-75 (yellows) fall below
                         // 4.5:1 for the primary on the canvas; check contrast before shipping such a brand.
  saturation: number;    // 0..1 multiplier
  accentHue: number;     // 0..360 accent hue
  supportEmail?: string;
  domain?: string;
};

const env = import.meta.env;
const num = (v: unknown, d: number) => (v === undefined || v === "" || Number.isNaN(Number(v)) ? d : Number(v));

export const DEFAULT_BRAND: Brand = {
  productName: env.VITE_BRAND_PRODUCT || "JourneyOS",
  companyName: env.VITE_BRAND_COMPANY || "JourneyOS",
  tagline: env.VITE_BRAND_TAGLINE || "Run every departure from one place.",
  logoUrl: env.VITE_BRAND_LOGO || undefined,
  hue: num(env.VITE_BRAND_HUE, 174),
  saturation: num(env.VITE_BRAND_SAT, 1),
  accentHue: num(env.VITE_BRAND_ACCENT_HUE, 32),
  supportEmail: env.VITE_BRAND_SUPPORT_EMAIL || undefined,
  domain: env.VITE_BRAND_DOMAIN || undefined,
};

let current: Brand = DEFAULT_BRAND;
export const brand = () => current;

const clampHue = (h: number) => ((Math.round(h) % 360) + 360) % 360;

// --- OKLCH helpers: the legacy palette is remapped in OKLCH (build/recolor.ts), so the brand's HSL hue is converted to
// its OKLCH hue, and the chroma is scaled so the most saturated legacy colour (C 0.215 at L 0.55) stays inside sRGB.
const lin = (c: number) => (c <= 0.04045 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4);
function hslToRgb(h: number, s: number, l: number): [number, number, number] {
  const k = (n: number) => (n + h / 30) % 12, a = s * Math.min(l, 1 - l);
  const f = (n: number) => l - a * Math.max(-1, Math.min(k(n) - 3, 9 - k(n), 1));
  return [f(0), f(8), f(4)];
}
function okHue(r: number, g: number, b: number): number {
  const R = lin(r), G = lin(g), B = lin(b);
  const l = Math.cbrt(0.4122214708 * R + 0.5363325363 * G + 0.0514459929 * B);
  const m = Math.cbrt(0.2119034982 * R + 0.6806995451 * G + 0.1073969566 * B);
  const s = Math.cbrt(0.0883024619 * R + 0.2817188376 * G + 0.6299787005 * B);
  const a = 1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s;
  const bb = 0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s;
  return ((Math.atan2(bb, a) * 180) / Math.PI + 360) % 360;
}
function inGamut(L: number, C: number, hDeg: number): boolean {
  const h = (hDeg * Math.PI) / 180, a = C * Math.cos(h), b = C * Math.sin(h);
  const l = (L + 0.3963377774 * a + 0.2158037573 * b) ** 3, m = (L - 0.1055613458 * a - 0.0638541728 * b) ** 3, s = (L - 0.0894841775 * a - 1.291485548 * b) ** 3;
  const rgb = [4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s, -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s, -0.0041960863 * l - 0.7034186147 * m + 1.707614701 * s];
  return rgb.every((v) => v >= -0.001 && v <= 1.001);
}
export function okBrand(hue: number, saturation: number): { okHue: number; chroma: number } {
  const h = okHue(...hslToRgb(clampHue(hue), 0.76, 0.4));
  let lo = 0, hi = 1; // largest factor k with 0.215*k in gamut at L .55 (the legacy primary) and L .45 / .65 neighbours
  for (let i = 0; i < 20; i++) { const k = (lo + hi) / 2; if ([0.45, 0.55, 0.65].every((L) => inGamut(L, 0.215 * k, h))) lo = k; else hi = k; }
  return { okHue: Math.round(h), chroma: +(lo * Math.min(1, Math.max(0, saturation))).toFixed(3) };
}

export function applyBrand(b: Brand) {
  current = b;
  const s = document.documentElement.style;
  const ok = okBrand(b.hue, b.saturation);
  s.setProperty("--jo-ok-hue", String(ok.okHue));
  s.setProperty("--jo-chroma", String(ok.chroma));
  s.setProperty("--jo-hue", String(clampHue(b.hue)));
  s.setProperty("--jo-sat", String(Math.min(1, Math.max(0, b.saturation))));
  s.setProperty("--jo-accent-hue", String(clampHue(b.accentHue)));
  document.querySelector('meta[name="theme-color"]')?.setAttribute("content", `hsl(${clampHue(b.hue)} 76% 25%)`);
  document.title = b.productName;
}

/** Loads /brand.json (optional). Unknown keys are ignored; invalid values keep the defaults. Never blocks start-up for long. */
export async function loadBrand(): Promise<Brand> {
  let merged = DEFAULT_BRAND;
  try {
    const ctl = new AbortController();
    const t = setTimeout(() => ctl.abort(), 1500);
    const r = await fetch("/brand.json", { cache: "no-cache", signal: ctl.signal });
    clearTimeout(t);
    if (r.ok && (r.headers.get("content-type") ?? "").includes("json")) {
      const j = (await r.json()) as Partial<Brand>;
      const str = (v: unknown, d?: string) => (typeof v === "string" && v.trim() ? v.trim() : d);
      merged = {
        productName: str(j.productName, DEFAULT_BRAND.productName)!,
        companyName: str(j.companyName, DEFAULT_BRAND.companyName)!,
        tagline: str(j.tagline, DEFAULT_BRAND.tagline)!,
        logoUrl: str(j.logoUrl, DEFAULT_BRAND.logoUrl),
        hue: num(j.hue, DEFAULT_BRAND.hue),
        saturation: num(j.saturation, DEFAULT_BRAND.saturation),
        accentHue: num(j.accentHue, DEFAULT_BRAND.accentHue),
        supportEmail: str(j.supportEmail, DEFAULT_BRAND.supportEmail),
        domain: str(j.domain, DEFAULT_BRAND.domain),
      };
    }
  } catch { /* offline / not configured: defaults */ }
  applyBrand(merged);
  return merged;
}
