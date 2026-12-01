import { expect, test, type Page } from "@playwright/test";

/**
 * CI visual regression (React self-baselines, Linux-rendered — see playwright.visual.config.ts).
 * Determinism: the API is seeded from data/db.json with a fixed import date (2026-11-18) and the browser clock is frozen
 * at 2026-11-20 09:00 IST, so every screen requests the same data. Remaining volatile regions (generated ids, the signed-in
 * user, relative timestamps) are masked. These baselines guard layout/styling regressions; they say nothing about legacy parity.
 */
const API = process.env.JOURNEYOS_API ?? "http://127.0.0.1:5080";
const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const PASSWORD = "visual-password-123";
const FROZEN = new Date("2026-11-20T09:00:00+05:30");

const SCREENS: [string, string][] = [
  ["trips", "#/trips"], ["schedules", "#/gds/schedules"], ["routes", "#/gds/routes"], ["crm", "#/crm"],
  ["vehicles", "#/fleet/vehicles"], ["coaches", "#/fleet/coaches"], ["staff", "#/fleet/staff"],
  ["accounts-analytics", "#/accounts/analytics"], ["accounts-reports", "#/accounts/reports"], ["accounts-receivables", "#/accounts/receivables"],
  ["dailyops", "#/dailyops"], ["settings-about", "#/settings/about"], ["settings-configuration", "#/settings/configuration"],
  ["settings-team-access", "#/settings/team-access/office-staff"],
];

const volatile = (page: Page) => [
  page.getByTestId("whoami"), page.locator("time"), page.locator("[data-volatile]"),
  page.locator("text=/\\b\\d{1,2}:\\d{2}\\s?(AM|PM|am|pm)?\\b.*ago|just now|seconds? ago|minutes? ago/"),
];

let phone = "";
test.beforeAll(async ({ request }) => {
  phone = "6" + String(Math.floor(Math.random() * 1e9)).padStart(9, "0");
  const u = await request.post(`${API}/api/admin/iam/users`, { headers: { "X-Admin-Key": KEY }, data: { phone, name: "Visual Owner", role: "owner", status: "ACTIVE" } });
  expect(u.ok(), await u.text()).toBeTruthy();
  const pw = await request.post(`${API}/api/admin/iam/users/${(await u.json()).id}/password`, { headers: { "X-Admin-Key": KEY }, data: { password: PASSWORD } });
  expect(pw.ok(), await pw.text()).toBeTruthy();
  const li = await request.post(`${API}/api/auth/login`, { data: { tenant: "demo", phone, password: PASSWORD } });
  expect(li.ok(), await li.text()).toBeTruthy();
  token = (await li.json()).token;
});

let token = "";
async function signIn(page: Page) {
  await page.clock.install({ time: FROZEN });
  await page.addInitScript((t) => sessionStorage.setItem("journeyos.adminKey", t), token);
  await page.goto("/");
  await expect(page.locator(".iconic-app-header")).toBeVisible();
}

test("visual: sign-in card", async ({ page }) => {
  await page.clock.install({ time: FROZEN });
  await page.goto("/");
  await expect(page.locator("form.auth-card")).toHaveScreenshot("signin.png");
});

for (const [name, hash] of SCREENS) {
  test(`visual: ${name}`, async ({ page }) => {
    await signIn(page);
    await page.evaluate((h) => { location.hash = h; }, hash);
    await page.waitForLoadState("networkidle");
    await expect(page.locator("text=/^Loading…?$/")).toHaveCount(0, { timeout: 15_000 });
    await page.evaluate(() => document.fonts.ready);
    await page.waitForTimeout(300);
    await expect(page).toHaveScreenshot(`${name}.png`, { fullPage: false, mask: volatile(page) });
  });
}
