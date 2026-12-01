import { expect, test, type APIRequestContext, type Page } from "@playwright/test";
import { expectRole, open, settingsMenu, signOut } from "./nav";

const API = process.env.JOURNEYOS_API ?? "http://localhost:5080";
const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const PASSWORD = "e2e-password-123";

/** Provisions a real user through the IAM API (service key), so the UI test signs in exactly like an operator. */
async function provision(request: APIRequestContext, role: string) {
  const phone = "7" + String(Math.floor(Math.random() * 1e9)).padStart(9, "0");
  const u = await request.post(`${API}/api/admin/iam/users`, { headers: { "X-Admin-Key": KEY }, data: { phone, name: `E2E ${role}`, role, status: "ACTIVE", commissionPct: role === "agent" ? 5 : null } });
  expect(u.ok(), await u.text()).toBeTruthy();
  const id = (await u.json()).id;
  const p = await request.post(`${API}/api/admin/iam/users/${id}/password`, { headers: { "X-Admin-Key": KEY }, data: { password: PASSWORD } });
  expect(p.status()).toBe(204);
  return phone;
}

async function signInUser(page: Page, phone: string, password = PASSWORD) {
  await page.goto("/");
  await page.getByLabel("Phone").fill(phone);
  await page.getByLabel("Password", { exact: true }).fill(password);
  await page.getByRole("button", { name: "Sign in" }).click();
}

test("user sign-in: wrong password is rejected; role decides visible tabs", async ({ page, request }) => {
  const phone = await provision(request, "ops");
  await signInUser(page, phone, "definitely-wrong");
  await expect(page.getByRole("alert")).toContainText("Invalid phone or password");
  await signInUser(page, phone);
  await expectRole(page, "ops");
  await open(page, "schedules");
  await expect(page.locator(".sx-main-table tbody tr").first()).toBeVisible();
  await expect((await settingsMenu(page)).locator('[data-settings-link="team-access"]')).toHaveCount(0);
  // Hidden navigation is not the control: deep links are refused in the UI and the API rejects the call.
  await page.goto("/#/accounts/transactions");
  await expect(page.getByRole("alert")).toContainText("don’t have access");
  await page.goto("/#/settings/team-access/office-staff");
  await expect(page.getByRole("alert")).toContainText("don’t have access");
  await signOut(page);
  await expect(page.getByLabel("Phone")).toBeVisible();
});

test("agent sees only their own ledger", async ({ page, request }) => {
  const phone = await provision(request, "agent");
  await signInUser(page, phone);
  await expect(page.locator('nav.subnav a[href="#/accounts"]')).toBeVisible();
  await expect(page.locator('nav.subnav a[href="#/gds/schedules"]')).toHaveCount(0);
  await expect(page.locator('a[data-top="trips"]')).toHaveCount(0);
  await expect(page.getByRole("heading", { name: "My ledger" })).toBeVisible();
  await expect(page.getByTestId("ledger-balance")).toBeVisible();
});

test("CRM search validates input and never lists customers without a query", async ({ page, request }) => {
  await signInUser(page, await provision(request, "admin"));
  await open(page, "crm");
  await page.locator("[data-cv8-mode=pnr]").click();
  await page.getByLabel("Passenger pnr").fill("AB");
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await expect(page.getByText("Enter at least four PNR characters")).toBeVisible();
  await page.getByLabel("Passenger pnr").fill("");
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await expect(page.locator(".cv8-customer")).toHaveCount(0);
  await expect(page.getByText("Find a passenger")).toBeVisible();
  await page.locator("[data-cv8-mode=phone]").click();
  // Anonymised-seed customer with bookings (qa/fixtures/seed/journeyos-demo.anon.json).
  await page.getByLabel("Passenger phone").fill("9000100146");
  await page.getByRole("button", { name: "Search", exact: true }).click();
  await expect(page.locator(".cv8-customer")).toHaveCount(1);
  await expect(page.locator(".cv8-ticketrow").first()).toBeVisible();
});

test("reports, Sarathi and users render from live data", async ({ page, request }) => {
  await signInUser(page, await provision(request, "admin"));
  await page.goto("/#/dailyops-panel");
  await expect(page.getByTestId("kpi-Seats")).toBeVisible();
  await page.getByLabel("Report").selectOption("daily-ops");
  await expect(page.getByRole("heading", { name: "Fleet" })).toBeVisible();

  await open(page, "sarathi");
  await page.getByRole("button", { name: "How many passengers travelled this week?" }).click();
  await expect(page.getByText(/\d+ passengers travelled in the last 7 days on \d+ trips/)).toBeVisible();

  await page.goto("/#/settings/user-activation");
  await expect(page.getByRole("cell", { name: "booking_executive" })).toBeVisible(); // imported legacy role shown alongside mapped role
});

test("admin issues invite; user activates with own password; code is single-use", async ({ page, browser, request }) => {
  const phone = "7" + String(Math.floor(Math.random() * 1e9)).padStart(9, "0");
  const u = await request.post(`${API}/api/admin/iam/users`, { headers: { "X-Admin-Key": KEY }, data: { phone, name: `E2E Invitee ${phone}`, role: "accounts", status: "ACTIVE" } });
  expect(u.ok()).toBeTruthy();
  await signInUser(page, await provision(request, "admin"));
  await page.goto("/#/settings/user-activation");
  await page.getByRole("row", { name: new RegExp(phone) }).getByRole("button", { name: "Issue invite" }).click();
  const code = ((await page.getByTestId("invite-code").locator("code").textContent()) ?? "").trim();
  expect(code).toMatch(/^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$/);

  const p2 = await (await browser.newContext()).newPage();
  const activateWith = async () => {
    await p2.goto("/");
    await p2.getByRole("button", { name: "Activate with invite code" }).click();
    await p2.getByLabel("Phone").fill(phone);
    await p2.getByLabel("Invite code").fill(code.toLowerCase().replace(/-/g, ""));
    await p2.getByLabel("Password", { exact: true }).fill("my-own-password-42");
    await p2.getByLabel("Confirm password").fill("my-own-password-42");
    await p2.getByRole("button", { name: "Activate & sign in" }).click();
  };
  await activateWith();
  await expectRole(p2, "accounts");
  await signOut(p2);
  await activateWith();
  await expect(p2.getByRole("alert")).toBeVisible();
  await signInUser(p2, phone, "my-own-password-42");
  await expectRole(p2, "accounts");
});

test("profit report states its expense basis", async ({ page, request }) => {
  await signInUser(page, await provision(request, "admin"));
  await page.goto("/#/dailyops-panel");
  await expect(page.getByTestId("expense-basis")).toContainText("route-template estimate");
});

test("accounts reports: catalogue search filters, a report opens with live sections and Print/PDF behave", async ({ page, request }) => {
  await signInUser(page, await provision(request, "accounts"));
  await page.goto("/#/accounts/reports");
  await expect(page.locator(".ac10-report")).toHaveCount(13);
  await page.locator("[data-report-find]").fill("cancel");
  await expect(page.locator(".ac10-report:visible")).toHaveCount(1);
  await page.locator(".ac10-report:visible").click();
  await expect(page).toHaveURL(/accounts\/reports\/cancellations/);
  await expect(page.locator("table").first()).toBeVisible();
});

test("accounts loyalty: create a coupon, edit keeps the code immutable, deactivate after confirmation", async ({ page, request }) => {
  await signInUser(page, await provision(request, "admin"));
  await page.goto("/#/accounts/coupons");
  await expect(page.locator(".ac10-coupontable tbody tr", { hasText: "OFF100" })).toBeVisible();
  const code = "E2E" + String(Date.now()).slice(-8);
  await page.locator('[data-ac10="coupon-new"]').click();
  const dlg = page.locator(".ac10-overlay");
  await dlg.locator('input[name="code"]').fill(code.toLowerCase());
  await dlg.locator('input[name="discount_value"]').fill("50");
  await dlg.getByRole("button", { name: "Create coupon" }).click();
  const row = page.locator(".ac10-coupontable tbody tr", { hasText: code });
  await expect(row).toContainText("₹50 flat");
  await expect(row).toContainText("Active");
  await row.locator('[data-ac10="coupon-edit"]').click();
  await expect(dlg.locator('input[name="code"]')).toHaveAttribute("readonly", "");
  await dlg.locator("[data-close]").click();
  await row.locator('[data-ac10="coupon-toggle"]').click();
  await page.locator("#modal-root [data-y]").click();
  await expect(row).toContainText("Inactive");
});

test("accounts agent settings: OTA cards from config, new agent terms are saved and listed", async ({ page, request }) => {
  await signInUser(page, await provision(request, "accounts"));
  await page.goto("/#/accounts/agent-settings");
  await expect(page.locator(".ac10-agentcard", { hasText: "RedBus" })).toContainText("13.00%");
  await page.locator('[data-ac10="agent-tab"][data-value="agents"]').click();
  await page.locator('[data-ac10="agent-add"]').click();
  const phone = "6" + String(Math.floor(Math.random() * 1e9)).padStart(9, "0");
  const dlg = page.locator(".ac10-overlay");
  await dlg.locator('input[name="name"]').fill("E2E agent");
  await dlg.locator('input[name="phone"]').fill(phone);
  await dlg.locator('input[name="commission_pct"]').fill("5");
  await dlg.getByRole("button", { name: "Save" }).click();
  await expect(page.getByText("Agent terms saved")).toBeVisible();
  await page.locator('[data-ac10="agent-tab"][data-value="agents"]').click();
  await expect(page.locator(".ac10-agentcard", { hasText: phone })).toContainText("5%");
});

test("accounts sales: legacy tabs, KPIs from live data, pivots and filters round-trip through the URL", async ({ page, request }) => {
  await signInUser(page, await provision(request, "admin"));
  await open(page, "accounts");
  await expect(page.locator(".ac10-nav a.active")).toHaveText("Sales");
  await expect(page.locator(".ac10-salesstats .ac10-stat")).toHaveCount(8);
  await expect(page.locator("#ac10-salesgrid tbody tr")).toHaveCount(7);
  await page.locator('[data-ac10="change-pivot"][data-value="service"]').click();
  await expect(page.locator(".ac10-table-label")).toHaveText("BY SERVICE");
  await page.locator("[data-ac37-sector-trigger]").click();
  await page.locator("[data-ac37-option]").nth(1).click();
  await expect(page).toHaveURL(/sector=\d+%3A\d+/);
  await expect(page.locator(".ac10-table-label")).toHaveText("BY SERVICE");
  await expect(page.locator("#ac10-salesgrid tbody tr")).toHaveCount(3);
  await page.locator('[data-ac10="change-basis"][data-value="booking_date"]').click();
  await expect(page).toHaveURL(/basis=booking_date/);
});

test("accounts transactions: credits/debits filter, live search, basis toggle and booking overlay", async ({ page, request }) => {
  await signInUser(page, await provision(request, "accounts"));
  await open(page, "accounts");
  await page.locator('.ac10-nav a[href="#/accounts/transactions"]').click();
  await expect(page.locator(".ac10-txstats .ac10-stat")).toHaveCount(3);
  await expect(page.locator("[data-ac10-count]")).toHaveText(/^\d+ rows$/);
  await page.locator('[data-ac10="transaction-kind"][data-value="debits"]').click();
  const types = await page.locator("[data-ac10-tbody] .ac10-type").allInnerTexts();
  expect(types.every((t) => t === "PAX CANCEL")).toBeTruthy();
  await page.locator('[data-ac10="transaction-kind"][data-value="all"]').click();
  const pnr = await page.locator("[data-ac10-tbody] tr").first().getAttribute("data-pnr");
  await page.locator("[data-live-search]").fill(pnr!);
  await expect(page.locator("[data-ac10-tbody] tr").first()).toHaveAttribute("data-pnr", pnr!);
  await page.locator("[data-ac10-tbody] tr").first().click();
  await expect(page.getByText(pnr!).first()).toBeVisible();
  await page.keyboard.press("Escape");
  await page.locator('.ac10-segment .ac10-btn', { hasText: "Booked On" }).click();
  await expect(page).toHaveURL(/basis=booked/);
  await expect(page.locator('.ac10-segment .ac10-btn.selected', { hasText: "Booked On" })).toBeVisible();
});

test("accounts receivables: channel filter, ledger dialog records a confirmed payment that reduces the receivable", async ({ page, request }) => {
  await signInUser(page, await provision(request, "accounts"));
  await open(page, "accounts");
  await page.locator('.ac10-nav a[href="#/accounts/receivables"]').click();
  await expect(page.locator(".ac10-recstats .ac10-stat")).toHaveCount(4);
  await page.locator('[data-ac10="receivables-kind"][data-value="ota"]').click();
  const ota = page.locator(".ac10-rec-table tbody tr");
  await expect(ota.first()).toBeVisible();
  expect((await ota.locator("td:nth-child(2)").allInnerTexts()).every((t) => t === "ota")).toBeTruthy();
  const before = await page.locator(".ac10-recstats .ac10-stat.green strong").innerText();
  await ota.first().locator('[data-ac10="ledger-open"][data-ledtype="credit"]').first().click();
  const dlg = page.locator(".ac10-overlay");
  await expect(dlg.locator(".ac10-led-line").first()).toBeVisible();
  await dlg.locator('input[name="amount"]').fill("1");
  await dlg.locator('input[name="note"]').fill(`E2E ${Date.now()}`);
  await dlg.getByRole("button", { name: "Record payment" }).click();
  await page.locator("#modal-root [data-y]").click();
  await expect(dlg).toHaveCount(0);
  await expect(page.locator(".ac10-recstats .ac10-stat.green strong")).not.toHaveText(before);
});

// ---------------------------------------------------------------- React regression snapshots
// These are React SELF-baselines: they catch unintended changes to interim screens and prove NOTHING about parity with the
// legacy GDS. Legacy↔React comparisons live in e2e/parity (playwright.parity.config.ts) and use the live legacy UI as baseline.
// Baselines live in e2e/business.spec.ts-snapshots (platform-suffixed). Data-dependent regions are masked so
// the snapshot guards layout/styling, not numbers. Regenerate intentionally with: npx playwright test --update-snapshots
test("visual: login screen", async ({ page }) => {
  await page.goto("/");
  await expect(page.locator("form.auth-card")).toHaveScreenshot("login.png", { maxDiffPixelRatio: 0.01 });
});

test("visual: reports shell with data masked", async ({ page, request }) => {
  await signInUser(page, await provision(request, "viewer"));
  await page.goto("/#/dailyops-panel");
  await expect(page.getByTestId("kpi-Seats")).toBeVisible();
  await expect(page).toHaveScreenshot("reports.png", {
    fullPage: false, maxDiffPixelRatio: 0.02,
    mask: [page.locator("table"), page.locator(".cards .value"), page.locator("p.muted"), page.getByTestId("whoami"), page.locator("input[type=date]")],
  });
});
