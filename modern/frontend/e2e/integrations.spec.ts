import { expect, test } from "@playwright/test";
import { open } from "./nav";

const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const API = process.env.JOURNEYOS_API ?? "http://127.0.0.1:5080";

async function signIn(page: import("@playwright/test").Page, key = KEY) {
  await page.goto("/");
  await page.getByRole("button", { name: "Service key" }).click();
  await page.getByLabel("Admin key").fill(key);
  await page.getByRole("button", { name: "Sign in" }).click();
}

test("rejects an invalid admin key", async ({ page }) => {
  await signIn(page, "not-a-key");
  await expect(page.getByRole("button", { name: "Sign in" })).toBeVisible();
});

test("RedBus status is honest about verification and outbound state", async ({ page }) => {
  await signIn(page);
  await open(page, "integrations");
  await expect(page.getByTestId("verification")).toContainText("Not RedBus-certified");
  await expect(page.getByTestId("outbound")).toHaveText(/Enabled|Disabled/);
  await expect(page.getByText("Published inventories")).toBeVisible();
});

test("outbox list filters and opens message details", async ({ page }) => {
  await signIn(page);
  await open(page, "outbox");
  await page.getByLabel("Status filter").selectOption("Pending");
  await expect(page.locator("tbody tr").first()).toBeVisible();
  const details = page.getByRole("button", { name: "Details" }).first();
  if (await details.count()) {
    await details.click();
    await expect(page.getByRole("dialog", { name: "Message details" })).toContainText("action_type");
  } else {
    await expect(page.getByText("No messages")).toBeVisible();
  }
});

test("trips view lists services for a date", async ({ page }) => {
  await signIn(page);
  await page.goto("/#/trips/services");
  const d = new Date(Date.now() + 5.5 * 3600_000 + 86_400_000).toISOString().slice(0, 10);
  await page.getByLabel("Travel date").fill(d);
  await expect(page.locator("tbody tr").first()).toBeVisible();
});

test("trip sheet shows crew, tabs and passenger boards", async ({ page, request }) => {
  // DEF-003: never hardcode a calendar date; pick the nearest date (upcoming first, then recent past, since the
  // committed anonymised seed is a fixed snapshot) that has a trip with passengers.
  let date = "", sid = "";
  const offsets = [...Array(15).keys(), ...Array.from({ length: 120 }, (_, k) => -(k + 1))];
  for (const i of offsets) {
    if (date) break;
    const d = new Date(Date.now() + 5.5 * 3600_000 + i * 86_400_000).toISOString().slice(0, 10);
    const r = await request.get(`${API}/api/admin/legacy/trips?date=${d}`, { headers: { "X-Admin-Key": KEY } });
    const body = await r.json() as { trips?: { id: number; pnr_count?: number }[] };
    const hit = (body.trips ?? []).find((t) => (t.pnr_count ?? 0) > 0);
    if (hit) { date = d; sid = String(hit.id); }
  }
  expect(date, "a date with booked passengers within -120..+14 days").not.toBe("");
  await signIn(page);
  await page.goto(`/#/trips?date=${date}&sid=${sid}`);
  await expect(page.locator(".tp13-crew")).toBeVisible({ timeout: 15000 });
  await expect(page.locator(".tp13-stop.pickup").first()).toBeVisible();
  for (const tab of ["drop", "timings", "docs"]) {
    await page.locator(`[data-trip-tab=${tab}]`).click();
    await expect(page.locator(`[data-trip-tab=${tab}]`)).toHaveAttribute("aria-selected", "true");
  }
  await expect(page.locator(".tp13-docrow")).toHaveCount(8);
});
