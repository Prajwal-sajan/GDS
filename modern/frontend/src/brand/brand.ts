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

export function applyBrand(b: Brand) {
  current = b;
  const s = document.documentElement.style;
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
