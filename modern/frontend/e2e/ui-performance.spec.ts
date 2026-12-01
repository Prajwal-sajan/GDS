import { expect, test } from "@playwright/test";

const API = process.env.JOURNEYOS_API ?? "http://localhost:5080";
const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const PASSWORD = "e2e-password-123";
const TABS = ["#/trips", "#/gds/schedules", "#/gds/routes", "#/crm", "#/fleet/vehicles", "#/accounts", "#/fleet/staff", "#/dailyops", "#/sarathi"];

// Revisiting a tab must paint its content from cache with no "Loading…" state, and the whole app uses one typeface.
test("tabs reopen instantly and fonts are uniform", async ({ page, request }) => {
  const phone = "7" + String(Math.floor(Math.random() * 1e9)).padStart(9, "0");
  const u = await request.post(`${API}/api/admin/iam/users`, { headers: { "X-Admin-Key": KEY }, data: { phone, name: "E2E perf", role: "owner", status: "ACTIVE" } });
  expect(u.ok(), await u.text()).toBeTruthy();
  await request.post(`${API}/api/admin/iam/users/${(await u.json()).id}/password`, { headers: { "X-Admin-Key": KEY }, data: { password: PASSWORD } });
  await page.goto("/");
  await page.getByLabel("Phone").fill(phone);
  await page.getByLabel("Password", { exact: true }).fill(PASSWORD);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.locator(".iconic-app-header")).toBeVisible();

  const loading = page.locator("text=/^Loading…?$/");
  for (const t of TABS) { await page.evaluate((h) => { location.hash = h; }, t); await expect(loading).toHaveCount(0, { timeout: 15_000 }); }

  const timings: Record<string, number> = {};
  for (const t of TABS) {
    const start = Date.now();
    await page.evaluate((h) => { location.hash = h; }, t);
    await expect(loading).toHaveCount(0, { timeout: 1_000 });
    timings[t] = Date.now() - start;
  }
  console.log("revisit ms", JSON.stringify(timings));

  const families = await page.evaluate(() => {
    const set = new Set<string>();
    document.querySelectorAll("body *:not(svg *)").forEach((el) => {
      const f = getComputedStyle(el).fontFamily;
      if (!/mono|consolas/i.test(f)) set.add(f.split(",")[0].replace(/"/g, "").trim());
    });
    return [...set];
  });
  expect(families).toEqual(["Poppins"]);
});
