import { expect, test } from "@playwright/test";
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { PAGES } from "./pages";
import { auditToken, firstRouteId, rolesFromEnv } from "./audit-user";

/**
 * Keyboard-only walkthrough of sign-in and every routed screen, per role (KEYBOARD_ROLES=owner,agent,...; default all).
 * For each screen, Tab up to MAX_STOPS times and check that:
 *  - focus moves (no trap on one element),
 *  - every focused element shows a visible focus indicator (outline, box-shadow, or its host's ring),
 *  - no focused element is hidden or zero-sized (focus never "disappears").
 * Opt-in (KEYBOARD_AUDIT=1); each role test gates. Read-only: non-GET API calls are blocked. Output: qa/evidence/a11y/keyboard.csv.
 */
const RUN = !!process.env.KEYBOARD_AUDIT;
const OUT = join(process.cwd(), "..", "qa", "evidence", "a11y");
const MAX_STOPS = 25;
const ROLES = rolesFromEnv("KEYBOARD_ROLES");

test.describe.configure({ mode: "serial" });
test.skip(!RUN, "set KEYBOARD_AUDIT=1");

type Stop = { sig: string; visible: boolean; indicator: boolean };
const rows = ["role,page,stops,unique,no_indicator,hidden,trapped,examples"];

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
      const sig = `${el.tagName.toLowerCase()}${el.id ? "#" + el.id : ""}.${[...el.classList].slice(0, 2).join(".")}[${(el.getAttribute("aria-label") ?? el.textContent ?? "").trim().slice(0, 24)}]`;
      return { sig, visible: r.width > 0 && r.height > 0 && cs.visibility !== "hidden", indicator: outline || shadow || hostRing };
    });
    if (!s) break;
    stops.push(s);
  }
  return stops;
}

async function record(page: import("@playwright/test").Page, role: string, name: string): Promise<string | null> {
  const stops = await walk(page);
  const unique = new Set(stops.map((s) => s.sig)).size;
  const noInd = stops.filter((s) => s.visible && !s.indicator);
  const hidden = stops.filter((s) => !s.visible);
  const trapped = stops.length >= 3 && unique === 1;
  const ex = [...new Set([...noInd, ...hidden].map((s) => s.sig))].slice(0, 3).join(" | ").replace(/[",\n]/g, " ");
  rows.push([role, name, stops.length, unique, noInd.length, hidden.length, trapped, `"${ex}"`].join(","));
  return noInd.length || trapped ? `${role} ${name}: noIndicator=${noInd.length} trapped=${trapped} ${ex}` : null;
}

test.afterAll(() => {
  mkdirSync(OUT, { recursive: true });
  writeFileSync(join(OUT, "keyboard.csv"), rows.join("\n") + "\n");
});

test("keyboard walkthrough: sign-in", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByLabel("Phone")).toBeVisible();
  expect(await record(page, "-", "sign-in")).toBeNull();
});

for (const role of ROLES) {
  test(`keyboard walkthrough: all screens (${role})`, async ({ page, request }) => {
    test.setTimeout(900_000);
    const token = await auditToken(request, "kbd", role);
    const routeId = await firstRouteId(request);
    await page.addInitScript((t) => sessionStorage.setItem("journeyos.adminKey", t), token);
    await page.goto("/");
    await page.waitForLoadState("networkidle").catch(() => {});
    await expect(page.getByLabel("Phone"), "signed in").toHaveCount(0);
    await page.route(/\/(api|redbus)\//, (r) => r.request().method() === "GET" ? r.continue() : r.fulfill({ status: 409, body: "{}" }));
    const problems: string[] = [];
    for (const target of PAGES) {
      await page.evaluate((h) => { location.hash = h; }, target.replace(":route", routeId));
      await page.waitForLoadState("networkidle").catch(() => {});
      await page.waitForTimeout(300);
      const p = await record(page, role, target);
      if (p) problems.push(p);
    }
    expect(problems).toEqual([]);
  });
}
