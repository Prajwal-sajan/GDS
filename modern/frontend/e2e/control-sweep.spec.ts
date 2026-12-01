import { expect, test, type Page } from "@playwright/test";
import { appendFileSync, mkdirSync } from "node:fs";
import { join } from "node:path";

/**
 * UI control sweep: on every screen, exercise every distinct visible control (click buttons/tabs/links, type into inputs,
 * pick select options, toggle checkboxes), including controls revealed by earlier interactions (dialogs, drawers, tabs).
 * Mutating API calls (non-GET) are intercepted and answered with a synthetic 409, so Save/Delete/Pay can be exercised
 * against the live API without changing data, and the UI's error handling is exercised at the same time.
 * Fails on: uncaught page errors, any 5xx from a real (GET) request, or the app shell disappearing.
 * Evidence: one JSON line per exercised control in qa/evidence/ui-control-exercise.jsonl (consumed by qa/scripts/ui-inventory.mjs).
 */
const API = process.env.JOURNEYOS_API ?? "http://localhost:5080";
const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const PASSWORD = "e2e-password-123";
const EVIDENCE_DIR = join(process.cwd(), "..", "qa", "evidence");
const EVIDENCE = join(EVIDENCE_DIR, "ui-control-exercise.jsonl");
const SEL = "button, a[href], input, select, textarea, [role=tab], [role=button], [role=switch]";
const MAX_STEPS = Number(process.env.SWEEP_MAX_STEPS ?? 160);

const PAGES = [
  "#/trips", "#/gds/schedules", "#/gds/deleted", "#/gds/routes", "#/gds/routes/:route", "#/crm",
  "#/fleet/vehicles", "#/fleet/coaches", "#/fleet/staff", "#/fleet/attendance", "#/fleet/advances", "#/fleet/reimbursements", "#/fleet/payouts",
  "#/accounts/analytics", "#/accounts/transactions", "#/accounts/reports", "#/accounts/receivables", "#/accounts/invoices",
  "#/accounts/agent-settings", "#/accounts/coupons", "#/accounts/reconciliation",
  "#/dailyops", "#/sarathi", "#/chats", "#/calls",
  "#/settings/about", "#/settings/loyalty-program/miles", "#/settings/loyalty-program/upgrades", "#/settings/configuration",
  "#/settings/configuration/office", "#/settings/configuration/vehicle", "#/settings/configuration/expenses", "#/settings/configuration/seats",
  "#/settings/configuration/monitoring", "#/settings/configuration/notifications", "#/settings/configuration/calling", "#/settings/configuration/bot",
  "#/settings/branding", "#/settings/change-password", "#/settings/my-devices", "#/settings/whatsapp", "#/settings/switch-user",
  "#/settings/team-access/office-staff", "#/settings/team-access/access", "#/settings/team-access/branches",
  "#/settings/integrations", "#/settings/integrations/outbox",
];

type Desc = { i: number; tag: string; type: string; hooks: string[]; name: string; aria: string; text: string; href: string; target: string; sig: string };

async function describe(page: Page): Promise<Desc[]> {
  return page.locator(SEL).evaluateAll((els) => els.map((el, i) => {
    const e = el as HTMLElement;
    const r = e.getBoundingClientRect(); const cs = getComputedStyle(e);
    const visible = r.width > 0 && r.height > 0 && cs.visibility !== "hidden" && cs.display !== "none" && !e.closest("[aria-hidden=true]");
    const disabled = (e as HTMLButtonElement).disabled || e.getAttribute("aria-disabled") === "true";
    if (!visible || disabled) return null;
    const hooks = [...e.attributes].filter((a) => a.name.startsWith("data-")).map((a) => `${a.name}=${a.value}`);
    const text = (e.innerText || (e as HTMLInputElement).value || "").replace(/\s+/g, " ").trim().slice(0, 60);
    const d = {
      i, tag: e.tagName.toLowerCase(), type: (e.getAttribute("type") ?? "").toLowerCase(), hooks, name: e.getAttribute("name") ?? "",
      aria: e.getAttribute("aria-label") ?? "", text: e.tagName === "INPUT" || e.tagName === "TEXTAREA" ? "" : text,
      href: e.getAttribute("href") ?? "", target: e.getAttribute("target") ?? "", sig: "",
    };
    d.sig = [d.tag, d.type, hooks.join(" "), d.name, d.aria, d.text, d.href, e.getAttribute("placeholder") ?? ""].join("|");
    return d;
  }).filter(Boolean) as never);
}

const SKIP_TEXT = /sign ?out|log ?out|switch to|view as|print|download|export/i;

// Not serial: one page's failure must not hide the other pages' results.

let phone = "";
let routeId = "";
let token = "";
test.beforeAll(async ({ request }) => {
  phone = "7" + String(Math.floor(Math.random() * 1e9)).padStart(9, "0");
  const u = await request.post(`${API}/api/admin/iam/users`, { headers: { "X-Admin-Key": KEY }, data: { phone, name: "E2E control sweep", role: "owner", status: "ACTIVE" } });
  expect(u.ok(), await u.text()).toBeTruthy();
  await request.post(`${API}/api/admin/iam/users/${(await u.json()).id}/password`, { headers: { "X-Admin-Key": KEY }, data: { password: PASSWORD } });
  const routes = await (await request.get(`${API}/api/admin/route-list`, { headers: { "X-Admin-Key": KEY } })).json();
  routeId = String((Array.isArray(routes) ? routes : routes.routes ?? [])[0]?.id ?? "");
  // One real sign-in for the whole sweep (47 UI logins trip the per-IP login limiter); each page reuses the session token.
  const li = await request.post(`${API}/api/auth/login`, { data: { tenant: "demo", phone, password: PASSWORD } });
  expect(li.ok(), await li.text()).toBeTruthy();
  token = (await li.json()).token;
  mkdirSync(EVIDENCE_DIR, { recursive: true });
});

for (const target of PAGES) {
  test(`control sweep ${target}`, async ({ page }) => {
    test.setTimeout(240_000);
    const hash = target.replace(":route", routeId);
    test.skip(hash.endsWith("/"), "no route available");
    const failures: string[] = [];
    page.on("pageerror", (e) => failures.push(`pageerror: ${e.message}`));
    page.on("response", (r) => { if (r.status() >= 500 && r.request().method() === "GET") failures.push(`${r.status()} ${r.url()}`); });
    page.on("dialog", (d) => void d.dismiss().catch(() => {}));

    await page.addInitScript((t) => sessionStorage.setItem("journeyos.adminKey", t), token);
    await page.goto("/");
    await expect(page.locator(".iconic-app-header")).toBeVisible();
    // From here on, nothing the sweep clicks can change server state.
    await page.route(/\/(api|redbus)\//, (route) => route.request().method() === "GET"
      ? route.continue()
      : route.fulfill({ status: 409, contentType: "application/json", body: JSON.stringify({ status: "FAILED", errorCode: "SWEEP_READ_ONLY", message: "Blocked by UI control sweep" }) }));
    await page.evaluate((h) => { location.hash = h; }, hash);
    await page.waitForLoadState("networkidle").catch(() => {});

    const done = new Set<string>();
    const lines: string[] = [];
    const deadline = Date.now() + 150_000; // per-page budget: unvisited controls simply stay Not-covered in the inventory
    for (let step = 0; step < MAX_STEPS && Date.now() < deadline; step++) {
      const all = await describe(page);
      const next = all.find((d) => !done.has(d.sig));
      if (!next) break;
      done.add(next.sig);
      const el = page.locator(SEL).nth(next.i);
      let action = "";
      try {
        if (next.tag === "a" && (/^(https?:|mailto:|tel:)/i.test(next.href) || next.target === "_blank")) action = "external-link-checked";
        else if (SKIP_TEXT.test(`${next.text} ${next.aria}`)) action = "skipped-session";
        else if (next.tag === "input" && next.type === "file") action = "file-input-present";
        else if (next.tag === "select") {
          const n = await el.locator("option").count();
          if (n > 1) await el.selectOption({ index: n - 1 }, { timeout: 1500 });
          action = "select";
        } else if (next.tag === "input" && ["checkbox", "radio"].includes(next.type)) { await el.click({ timeout: 1500 }); action = "toggle"; }
        else if ((next.tag === "input" && !["button", "submit", "reset", "image", "hidden"].includes(next.type)) || next.tag === "textarea") {
          const v = next.type === "number" ? "1" : next.type === "date" ? "2026-12-15" : next.type === "time" ? "10:30" : next.type === "email" ? "qa@example.com"
            : next.type === "tel" ? "9876543210" : next.type === "month" ? "2026-12" : "QA sweep";
          await el.fill(v, { timeout: 1500 }); action = "fill";
        } else { await el.click({ timeout: 1500 }); action = "click"; }
      } catch { action = action || "not-interactable"; }
      await page.waitForTimeout(action === "click" ? 250 : 50);
      // Switch User is a full-screen page by design (legacy su34 layout hides the header); its root counts as the shell.
      if ((await page.locator(".iconic-app-header, [data-su34-root]").filter({ visible: true }).count()) === 0) { failures.push(`app shell disappeared after ${action} on ${next.sig}`); break; }
      if ((await page.evaluate(() => location.hash)) !== hash) {
        await page.evaluate((h) => { location.hash = h; }, hash);
        await page.waitForTimeout(300);
      }
      if (["click", "fill", "select", "toggle"].includes(action)) {
        lines.push(JSON.stringify({ page: hash.replace(/\/\d+$/, "/:id"), tag: next.tag, type: next.type, hooks: next.hooks, name: next.name, aria: next.aria, text: next.text, href: next.href, action }));
      }
    }
    if (lines.length) appendFileSync(EVIDENCE, lines.join("\n") + "\n");
    console.log(`${hash}: exercised ${lines.length}, distinct controls seen ${done.size}`);
    expect(failures, failures.join("\n")).toEqual([]);
  });
}
