import { expect, test } from "@playwright/test";
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { PAGES } from "./pages";

/**
 * Screen inventory (Phase 1 "before" set, re-run after the redesign as the "after" set): every page x every role,
 * one viewport screenshot plus a row describing the state (rendered / access-denied / redirected) and control counts.
 * Opt-in (CAPTURE_INVENTORY=before|after) because it is evidence capture, not a pass/fail gate. Run only against
 * cert-env (anonymised seed). Read-only: all non-GET API calls are blocked.
 */
const LABEL = process.env.CAPTURE_INVENTORY ?? "";
const API = process.env.JOURNEYOS_API ?? "http://localhost:5080";
const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const PASSWORD = "e2e-password-123";
const ROLES = ["owner", "admin", "ops", "accounts", "viewer", "agent"];
const OUT = join(process.cwd(), "..", "qa", "baseline", "screens", LABEL);

test.describe.configure({ mode: "serial" });
test.skip(!LABEL, "set CAPTURE_INVENTORY=before|after");

const rows: string[] = ["role,page,state,heading,controls,file"];
let routeId = "";

test.beforeAll(async ({ request }) => {
  const routes = await (await request.get(`${API}/api/admin/route-list`, { headers: { "X-Admin-Key": KEY } })).json();
  routeId = String((Array.isArray(routes) ? routes : routes.routes ?? [])[0]?.id ?? "");
  mkdirSync(OUT, { recursive: true });
});
test.afterAll(() => writeFileSync(join(OUT, "inventory.csv"), rows.join("\n") + "\n"));

for (const role of ROLES) {
  test(`inventory ${role}`, async ({ page, request }) => {
    test.setTimeout(600_000);
    const phone = "7" + String(Math.floor(Math.random() * 1e9)).padStart(9, "0");
    const u = await request.post(`${API}/api/admin/iam/users`, { headers: { "X-Admin-Key": KEY }, data: { phone, name: `Inventory ${role}`, role, status: "ACTIVE", commissionPct: role === "agent" ? 5 : null } });
    expect(u.ok(), await u.text()).toBeTruthy();
    await request.post(`${API}/api/admin/iam/users/${(await u.json()).id}/password`, { headers: { "X-Admin-Key": KEY }, data: { password: PASSWORD } });
    const li = await request.post(`${API}/api/auth/login`, { data: { tenant: "demo", phone, password: PASSWORD } });
    expect(li.ok()).toBeTruthy();
    const token = (await li.json()).token as string;

    await page.setViewportSize({ width: 1440, height: 900 });
    await page.addInitScript((t) => sessionStorage.setItem("journeyos.adminKey", t), token);
    await page.goto("/");
    await page.route(/\/(api|redbus)\//, (r) => r.request().method() === "GET" ? r.continue() : r.fulfill({ status: 409, body: "{}" }));
    mkdirSync(join(OUT, role), { recursive: true });
    for (const target of PAGES) {
      const hash = target.replace(":route", routeId);
      await page.evaluate((h) => { location.hash = h; }, hash);
      await page.waitForLoadState("networkidle").catch(() => {});
      await page.waitForTimeout(400);
      const final = await page.evaluate(() => location.hash);
      const denied = await page.getByRole("alert").filter({ hasText: /have access/i }).count();
      const state = denied ? "access-denied" : final !== hash ? `redirected:${final}` : "rendered";
      const hs = page.locator("h1:visible, h2:visible");
      const heading = ((await hs.count()) ? (await hs.first().textContent({ timeout: 1000 }).catch(() => "")) ?? "" : "").replace(/[",\n]/g, " ").trim().slice(0, 50);
      const controls = await page.locator("button:visible, a[href]:visible, input:visible, select:visible, textarea:visible").count();
      const file = `${role}/${target.replace(/^#\//, "").replace(/[/:]/g, "_")}.jpg`;
      await page.screenshot({ path: join(OUT, file), type: "jpeg", quality: 55 });
      rows.push([role, target, state, `"${heading}"`, controls, file].join(","));
    }
  });
}
