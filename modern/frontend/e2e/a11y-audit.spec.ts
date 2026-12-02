import { expect, test } from "@playwright/test";
import AxeBuilder from "@axe-core/playwright";
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { PAGES } from "./pages";

/**
 * Automated accessibility audit (axe-core, WCAG 2.0/2.1 A + AA) of every routed screen as an owner, plus sign-in.
 * Opt-in (A11Y_AUDIT=1): it reports, it does not gate, until the baseline violation count is driven down.
 * Output: qa/evidence/a11y/axe-summary.json (per rule: impact, pages, node count) and axe-pages.csv.
 * Read-only: all non-GET API calls are blocked. Run against cert-env (anonymised seed) only.
 */
const RUN = !!process.env.A11Y_AUDIT;
const API = process.env.JOURNEYOS_API ?? "http://localhost:5080";
const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const PASSWORD = "e2e-password-123";
const OUT = join(process.cwd(), "..", "qa", "evidence", "a11y");
const TAGS = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];

test.skip(!RUN, "set A11Y_AUDIT=1");

test("axe audit: sign-in + all screens (owner)", async ({ page, request }) => {
  test.setTimeout(900_000);
  mkdirSync(OUT, { recursive: true });
  const rules = new Map<string, { impact: string; help: string; pages: Set<string>; nodes: number; targets: Map<string, number> }>();
  const rows = ["page,violations,nodes,critical,serious"];
  const record = async (name: string) => {
    const r = await new AxeBuilder({ page }).withTags(TAGS).analyze();
    let nodes = 0, critical = 0, serious = 0;
    for (const v of r.violations) {
      const e = rules.get(v.id) ?? { impact: v.impact ?? "", help: v.help, pages: new Set<string>(), nodes: 0, targets: new Map<string, number>() };
      e.pages.add(name); e.nodes += v.nodes.length; rules.set(v.id, e);
      for (const n of v.nodes) {
        // Group by the element's class signature so the summary points at reusable components, not single instances.
        const t = String(n.target[0] ?? "").replace(/:nth-child\(\d+\)/g, "").replace(/\[data-[^\]]+\]/g, "").slice(-90);
        const extra = v.id === "color-contrast" ? ` ${/foreground color: (#\w+)/.exec(n.failureSummary ?? "")?.[1] ?? ""}/${/background color: (#\w+)/.exec(n.failureSummary ?? "")?.[1] ?? ""}`
          : v.id === "label" ? ` ${n.html.slice(0, 110)} @${name}` : "";
        e.targets.set(t + extra, (e.targets.get(t + extra) ?? 0) + 1);
      }
      nodes += v.nodes.length;
      if (v.impact === "critical") critical++;
      if (v.impact === "serious") serious++;
    }
    rows.push([name, r.violations.length, nodes, critical, serious].join(","));
  };

  await page.goto("/");
  await expect(page.getByLabel("Phone")).toBeVisible();
  await record("sign-in");

  // Fixed, reused account so repeated audits do not grow the cert dataset (inventory counts stay comparable).
  const phone = "7000000101";
  const u = await request.post(`${API}/api/admin/iam/users`, { headers: { "X-Admin-Key": KEY }, data: { phone, name: "A11y audit", role: "owner", status: "ACTIVE" } });
  const all = await (await request.get(`${API}/api/admin/iam/users`, { headers: { "X-Admin-Key": KEY } })).json();
  const id = u.ok() ? (await u.json()).id : ((Array.isArray(all) ? all : all.users) as { id: string; phone: string }[]).find((x) => x.phone?.endsWith(phone))?.id;
  expect(id, await u.text()).toBeTruthy();
  await request.post(`${API}/api/admin/iam/users/${id}/password`, { headers: { "X-Admin-Key": KEY }, data: { password: PASSWORD } });
  const li = await request.post(`${API}/api/auth/login`, { data: { tenant: "demo", phone, password: PASSWORD } });
  const token = (await li.json()).token as string;
  const routes = await (await request.get(`${API}/api/admin/route-list`, { headers: { "X-Admin-Key": KEY } })).json();
  const routeId = String((Array.isArray(routes) ? routes : routes.routes ?? [])[0]?.id ?? "");

  await page.addInitScript((t) => sessionStorage.setItem("journeyos.adminKey", t), token);
  await page.goto("/");
  await expect(page.locator(".iconic-app-header")).toBeVisible();
  await page.route(/\/(api|redbus)\//, (r) => r.request().method() === "GET" ? r.continue() : r.fulfill({ status: 409, body: "{}" }));
  for (const target of PAGES) {
    await page.evaluate((h) => { location.hash = h; }, target.replace(":route", routeId));
    await page.waitForLoadState("networkidle").catch(() => {});
    await page.waitForTimeout(400);
    await record(target);
  }

  const summary = [...rules.entries()]
    .map(([id, e]) => ({ id, impact: e.impact, help: e.help, pages: e.pages.size, nodes: e.nodes, examplePages: [...e.pages].slice(0, 5),
      topTargets: [...e.targets.entries()].sort((a, b) => b[1] - a[1]).slice(0, 25).map(([t, c]) => `${c}x ${t}`) }))
    .sort((a, b) => b.nodes - a.nodes);
  writeFileSync(join(OUT, "axe-summary.json"), JSON.stringify({ tags: TAGS, screens: rows.length - 1, rules: summary }, null, 2) + "\n");
  writeFileSync(join(OUT, "axe-pages.csv"), rows.join("\n") + "\n");
  console.log("axe rules", summary.map((s) => `${s.id}:${s.impact}:${s.pages}p/${s.nodes}n`).join(" "));
  // Gate: baseline driven to zero WCAG 2.1 AA violations (Phase 3); any regression fails the run.
  expect(summary.map((s) => `${s.id}:${s.nodes}`)).toEqual([]);
});
