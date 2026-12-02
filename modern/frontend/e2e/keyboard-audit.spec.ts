import { expect, test } from "@playwright/test";
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { PAGES } from "./pages";

/**
 * Keyboard-only walkthrough of sign-in and every routed screen (owner).
 * For each screen, Tab up to MAX_STOPS times and check that:
 *  - focus moves (no trap on one element),
 *  - every focused element shows a visible focus indicator (outline or box-shadow),
 *  - no focused element is hidden or zero-sized (focus never "disappears").
 * Opt-in (KEYBOARD_AUDIT=1). Read-only: non-GET API calls are blocked. Output: qa/evidence/a11y/keyboard.csv.
 */
const RUN = !!process.env.KEYBOARD_AUDIT;
const API = process.env.JOURNEYOS_API ?? "http://localhost:5080";
const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const PASSWORD = "e2e-password-123";
const OUT = join(process.cwd(), "..", "qa", "evidence", "a11y");
const MAX_STOPS = 25;

test.skip(!RUN, "set KEYBOARD_AUDIT=1");

type Stop = { sig: string; visible: boolean; indicator: boolean };

async function walk(page: import("@playwright/test").Page): Promise<Stop[]> {
  await page.evaluate(() => (document.activeElement as HTMLElement | null)?.blur());
  await page.locator("body").focus().catch(() => {});
  const stops: Stop[] = [];
  for (let i = 0; i < MAX_STOPS; i++) {
    await page.keyboard.press("Tab");
    const s = await page.evaluate(() => {
      const el = document.activeElement as HTMLElement | null;
      if (!el || el === document.body) return null;
      const r = el.getBoundingClientRect();
      const cs = getComputedStyle(el);
      const outline = cs.outlineStyle !== "none" && parseFloat(cs.outlineWidth) > 0;
      const shadow = cs.boxShadow !== "none";
      // Inputs styled as part of a larger control delegate the indicator to their visible host
      // (focus-within) or, for NiceDate's visually-hidden native input, to the adjacent picker button.
      const ringed = (n: Element | null) => { if (!n) return false; const s = getComputedStyle(n); return s.outlineStyle !== "none" && parseFloat(s.outlineWidth) > 0; };
      const hostRing = ringed(el.parentElement) || (parseFloat(cs.opacity) === 0 && ringed(el.nextElementSibling));
      const sig = `${el.tagName.toLowerCase()}${el.id ? "#" + el.id : ""}.${[...el.classList].slice(0, 2).join(".")}[${(el.getAttribute("aria-label") ?? el.textContent ?? "").trim().slice(0, 24)}]` +
        (!(outline || shadow || hostRing) ? `{f=${el.matches(":focus")} nx=${el.nextElementSibling?.outerHTML.slice(0, 60)} nxo=${el.nextElementSibling ? getComputedStyle(el.nextElementSibling).outlineStyle : ""} root=${el.closest("[class*=root]")?.className}}` : "");
      return { sig, visible: r.width > 0 && r.height > 0 && cs.visibility !== "hidden", indicator: outline || shadow || hostRing };
    });
    if (!s) break;
    stops.push(s);
  }
  return stops;
}

test("keyboard walkthrough: sign-in + all screens (owner)", async ({ page, request }) => {
  test.setTimeout(900_000);
  mkdirSync(OUT, { recursive: true });
  const rows = ["page,stops,unique,no_indicator,hidden,trapped,examples"];
  const problems: string[] = [];
  const record = async (name: string) => {
    const stops = await walk(page);
    const unique = new Set(stops.map((s) => s.sig)).size;
    const noInd = stops.filter((s) => s.visible && !s.indicator);
    const hidden = stops.filter((s) => !s.visible);
    const trapped = stops.length >= 3 && unique === 1;
    const ex = [...new Set([...noInd, ...hidden].map((s) => s.sig))].slice(0, 3).join(" | ").replace(/[",\n]/g, " ");
    rows.push([name, stops.length, unique, noInd.length, hidden.length, trapped, `"${ex}"`].join(","));
    if (noInd.length || trapped) problems.push(`${name}: noIndicator=${noInd.length} trapped=${trapped} ${ex}`);
  };

  await page.goto("/");
  await expect(page.getByLabel("Phone")).toBeVisible();
  await record("sign-in");

  const phone = "7000000102";
  const u = await request.post(`${API}/api/admin/iam/users`, { headers: { "X-Admin-Key": KEY }, data: { phone, name: "Keyboard audit", role: "owner", status: "ACTIVE" } });
  const all = await (await request.get(`${API}/api/admin/iam/users`, { headers: { "X-Admin-Key": KEY } })).json();
  const id = u.ok() ? (await u.json()).id : ((Array.isArray(all) ? all : all.users) as { id: string; phone: string }[]).find((x) => x.phone?.endsWith(phone))?.id;
  expect(id, await u.text()).toBeTruthy();
  await request.post(`${API}/api/admin/iam/users/${id}/password`, { headers: { "X-Admin-Key": KEY }, data: { password: PASSWORD } });
  const token = (await (await request.post(`${API}/api/auth/login`, { data: { tenant: "demo", phone, password: PASSWORD } })).json()).token as string;
  const routes = await (await request.get(`${API}/api/admin/route-list`, { headers: { "X-Admin-Key": KEY } })).json();
  const routeId = String((Array.isArray(routes) ? routes : routes.routes ?? [])[0]?.id ?? "");

  await page.addInitScript((t) => sessionStorage.setItem("journeyos.adminKey", t), token);
  await page.goto("/");
  await expect(page.locator(".iconic-app-header")).toBeVisible();
  await page.route(/\/(api|redbus)\//, (r) => r.request().method() === "GET" ? r.continue() : r.fulfill({ status: 409, body: "{}" }));
  for (const target of PAGES) {
    await page.evaluate((h) => { location.hash = h; }, target.replace(":route", routeId));
    await page.waitForLoadState("networkidle").catch(() => {});
    await page.waitForTimeout(300);
    await record(target);
  }
  writeFileSync(join(OUT, "keyboard.csv"), rows.join("\n") + "\n");
  console.log("keyboard problems\n" + problems.join("\n"));
  expect(problems).toEqual([]);
});
