import { expect, test, type Page } from "@playwright/test";
import { open } from "./nav";

// Product type scale (reference: Schedule › Bookings). 20/24 are reserved for page display and hero KPI figures.
const POPUP_SCALE = [10, 11, 12, 13, 15, 17, 20];
const PAGE_SCALE = [10, 11, 12, 13, 15, 17, 20, 24];

async function sizesIn(page: Page, selector: string) {
  return page.evaluate((sel) => {
    const out = new Map<number, string>();
    document.querySelectorAll(sel).forEach((root) => root.querySelectorAll("*").forEach((el) => {
      if (el.closest("svg") || !(el as HTMLElement).offsetParent) return;
      if (![...el.childNodes].some((n) => n.nodeType === 3 && n.textContent!.trim())) return;
      const px = Math.round(parseFloat(getComputedStyle(el).fontSize) * 100) / 100;
      if (!out.has(px)) out.set(px, `${el.tagName.toLowerCase()}.${(el as HTMLElement).className || ""}`.slice(0, 80));
    }));
    return [...out.entries()];
  }, selector);
}
const offScale = (found: [number, string][], scale: number[]) => found.filter(([px]) => !scale.includes(px));

test.beforeEach(async ({ page }) => {
  await page.goto("/");
  await page.getByRole("button", { name: "Service key" }).click();
  await page.getByLabel("Admin key").fill(process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key");
  await page.getByRole("button", { name: "Sign in" }).click();
});

test("typography: every schedule workspace tab uses the Bookings type scale", async ({ page }) => {
  test.setTimeout(120_000);
  await open(page, "schedules");
  await page.locator(".sx-main-table tbody tr").first().getByRole("button", { name: "Manage" }).click();
  const bad: Record<string, [number, string][]> = {};
  for (const t of ["bookings", "block", "update", "cities", "pickups", "drops", "fares", "pnl", "history"]) {
    await page.locator(`[data-sx-tab="${t}"]`).click();
    await page.waitForTimeout(800);
    const o = offScale(await sizesIn(page, ".sx-modal"), POPUP_SCALE);
    if (o.length) bad[t] = o;
  }
  expect(bad).toEqual({});
});

test("typography: main screens use the product type scale", async ({ page }) => {
  test.setTimeout(120_000);
  const bad: Record<string, [number, string][]> = {};
  for (const h of ["#/trips", "#/gds/schedules", "#/gds/routes", "#/crm", "#/fleet/vehicles", "#/fleet/coaches", "#/accounts", "#/fleet/staff", "#/dailyops", "#/sarathi", "#/chats", "#/calls", "#/settings/configuration", "#/settings/team-access/office-staff", "#/settings/loyalty-program", "#/settings/whatsapp", "#/settings/about"]) {
    await page.evaluate((x) => { location.hash = x; }, h);
    await page.waitForTimeout(1200);
    const o = offScale(await sizesIn(page, "body"), PAGE_SCALE);
    if (o.length) bad[h] = o;
  }
  expect(bad).toEqual({});
});
