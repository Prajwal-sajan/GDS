import { expect, test, type Page } from "@playwright/test";
import { open } from "./nav";

const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const API = process.env.JOURNEYOS_API ?? "http://127.0.0.1:5080";
const day = (offset: number) => new Date(Date.now() + 5.5 * 3600_000 + offset * 86_400_000).toISOString().slice(0, 10);

async function signIn(page: Page) {
  await page.goto("/");
  await page.getByRole("button", { name: "Service key" }).click();
  await page.getByLabel("Admin key").fill(KEY);
  await page.getByRole("button", { name: "Sign in" }).click();
}

test("fleet and staff lists render imported legacy data", async ({ page }) => {
  await signIn(page);
  await open(page, "vehicles");
  await expect(page.locator(".vp37-vehicle-card").first()).toBeVisible();
  await page.locator('.vp-areas a[href="#/fleet/coaches"]').click();
  await expect(page.locator(".vp37-coach-card").first()).toBeVisible();
  await open(page, "staff");
  await expect(page.locator("[data-staff-rows] tr").first()).toBeVisible();
});

test("dispatch: seat block then release round-trips through the schedule Block workspace", async ({ page, request }) => {
  await signIn(page);
  await open(page, "schedules");
  const d = day(5);
  await page.locator(`[data-sx-date="${d}"]`).click();
  // Trip ids embed yyMMdd; open the Block workspace on that exact departure.
  const row = page.locator(`.sx-main-table tbody tr[data-sx-row^="1000${d.slice(2).replaceAll("-", "")}"]`).first();
  const tripId = await row.getAttribute("data-sx-row");
  await row.getByRole("button", { name: /^Block \(/ }).click();
  const free = page.locator("[data-sx-seat].available").first();
  await expect(free).toBeVisible({ timeout: 15_000 });
  const code = (await free.getAttribute("data-sx-seat"))!;
  const seat = page.locator(`[data-sx-seat="${code}"]`);
  await seat.click();
  await page.locator('[data-sx-block="block"]').click();
  await page.getByRole("dialog").getByRole("button", { name: "Confirm" }).click();
  await expect(page.locator("#toasts")).toContainText("Seat block update saved");
  await expect(seat).toHaveClass(/\bblocked\b/);
  // Independent server-side check: the seat is blocked in the authoritative seat list.
  const seats = async () => (await (await request.get(`${API}/api/admin/trips/${tripId}/seats`, { headers: { "X-Admin-Key": KEY } })).json()) as { seatCode: string; state: string }[];
  expect((await seats()).find((s) => s.seatCode === code)?.state).toBe("blocked");
  await seat.click();
  await page.locator('[data-sx-block="unblock"]').click();
  await page.getByRole("dialog").getByRole("button", { name: "Confirm" }).click();
  await expect(seat).toHaveClass(/\bavailable\b/, { timeout: 10_000 });
  expect((await seats()).find((s) => s.seatCode === code)?.state).toBe("free");
});

test("OTA invoice verifier: ledger renders, upload dialog accepts only PDF and the server rejects an unparseable advice", async ({ page }) => {
  await signIn(page);
  await page.goto("/#/accounts/reconciliation");
  await expect(page.locator(".ota43-ledger")).toBeVisible();
  await page.locator('[data-ota43="upload"]').click();
  const dlg = page.locator(".ota43-upload-dialog");
  await dlg.locator("[data-upload-submit]").click();
  await expect(page.locator("#toasts")).toContainText("Choose a PDF");
  await dlg.locator("[data-upload-pdf]").setInputFiles({ name: "statement.csv", mimeType: "text/csv", buffer: Buffer.from("pnr,fare\n") });
  await dlg.locator("[data-upload-submit]").click();
  await expect(page.locator("#toasts")).toContainText("PDF required, max 7MB");
  await dlg.locator("[data-upload-pdf]").setInputFiles({ name: "advice.pdf", mimeType: "application/pdf", buffer: Buffer.from("not a pdf") });
  await dlg.locator("[data-upload-submit]").click();
  await expect(page.locator("#toasts .toast.bad").last()).toBeVisible();
  await expect(dlg.locator("[data-upload-submit]")).toHaveText("Upload & Verify"); // re-enabled after the failure
  await expect(page).toHaveURL(/accounts\/reconciliation$/);
});
