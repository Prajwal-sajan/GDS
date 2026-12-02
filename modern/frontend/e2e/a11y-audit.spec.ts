import { expect, test } from "@playwright/test";
import AxeBuilder from "@axe-core/playwright";
import { mkdirSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { PAGES } from "./pages";
import { auditToken, firstRouteId, rolesFromEnv } from "./audit-user";

/**
 * Automated accessibility audit (axe-core, WCAG 2.0/2.1 A + AA): sign-in plus every routed screen, per role
 * (A11Y_ROLES=owner,agent,... ; default all six). Pages a role may not open are audited as that role sees them
 * (access-denied state). Opt-in (A11Y_AUDIT=1); each role test GATES on zero violations.
 * Output: qa/evidence/a11y/axe-summary.json (per rule: impact, roles, pages, nodes, top targets) and axe-pages.csv.
 * Read-only: all non-GET API calls are blocked. Run against cert-env (anonymised seed) only.
 */
const RUN = !!process.env.A11Y_AUDIT;
const OUT = join(process.cwd(), "..", "qa", "evidence", "a11y");
const TAGS = ["wcag2a", "wcag2aa", "wcag21a", "wcag21aa"];
const ROLES = rolesFromEnv("A11Y_ROLES");

test.describe.configure({ mode: "serial" });
test.skip(!RUN, "set A11Y_AUDIT=1");

type Rule = { impact: string; help: string; roles: Set<string>; pages: Set<string>; nodes: number; targets: Map<string, number> };
const rules = new Map<string, Rule>();
const rows = ["role,page,violations,nodes,critical,serious"];

async function record(page: import("@playwright/test").Page, role: string, name: string): Promise<number> {
  const r = await new AxeBuilder({ page }).withTags(TAGS).analyze();
  let nodes = 0, critical = 0, serious = 0;
  for (const v of r.violations) {
    const e = rules.get(v.id) ?? { impact: v.impact ?? "", help: v.help, roles: new Set<string>(), pages: new Set<string>(), nodes: 0, targets: new Map<string, number>() };
    e.roles.add(role); e.pages.add(name); e.nodes += v.nodes.length; rules.set(v.id, e);
    for (const n of v.nodes) {
      // Group by the element's class signature so the summary points at reusable components, not single instances.
      const t = String(n.target[0] ?? "").replace(/:nth-child\(\d+\)/g, "").replace(/\[data-[^\]]+\]/g, "").slice(-90);
      const extra = v.id === "color-contrast" ? ` ${/foreground color: (#\w+)/.exec(n.failureSummary ?? "")?.[1] ?? ""}/${/background color: (#\w+)/.exec(n.failureSummary ?? "")?.[1] ?? ""}`
        : ` ${n.html.slice(0, 110)} @${role}${name}`;
      e.targets.set(t + extra, (e.targets.get(t + extra) ?? 0) + 1);
    }
    nodes += v.nodes.length;
    if (v.impact === "critical") critical++;
    if (v.impact === "serious") serious++;
  }
  rows.push([role, name, r.violations.length, nodes, critical, serious].join(","));
  return nodes;
}

test.afterAll(() => {
  mkdirSync(OUT, { recursive: true });
  const summary = [...rules.entries()]
    .map(([id, e]) => ({ id, impact: e.impact, help: e.help, roles: [...e.roles], pages: e.pages.size, nodes: e.nodes, examplePages: [...e.pages].slice(0, 5),
      topTargets: [...e.targets.entries()].sort((a, b) => b[1] - a[1]).slice(0, 25).map(([t, c]) => `${c}x ${t}`) }))
    .sort((a, b) => b.nodes - a.nodes);
  writeFileSync(join(OUT, "axe-summary.json"), JSON.stringify({ tags: TAGS, roles: ROLES, screens: rows.length - 1, rules: summary }, null, 2) + "\n");
  writeFileSync(join(OUT, "axe-pages.csv"), rows.join("\n") + "\n");
  console.log("axe rules", summary.map((s) => `${s.id}:${s.impact}:${s.roles.join("/")}:${s.pages}p/${s.nodes}n`).join(" ") || "none");
});

test("axe audit: sign-in", async ({ page }) => {
  await page.goto("/");
  await expect(page.getByLabel("Phone")).toBeVisible();
  expect(await record(page, "-", "sign-in")).toBe(0);
});

for (const role of ROLES) {
  test(`axe audit: all screens (${role})`, async ({ page, request }) => {
    test.setTimeout(900_000);
    const token = await auditToken(request, "a11y", role);
    const routeId = await firstRouteId(request);
    await page.addInitScript((t) => sessionStorage.setItem("journeyos.adminKey", t), token);
    await page.goto("/");
    await page.waitForLoadState("networkidle").catch(() => {});
    await expect(page.getByLabel("Phone"), "signed in").toHaveCount(0);
    await page.route(/\/(api|redbus)\//, (r) => r.request().method() === "GET" ? r.continue() : r.fulfill({ status: 409, body: "{}" }));
    const failing: string[] = [];
    for (const target of PAGES) {
      await page.evaluate((h) => { location.hash = h; }, target.replace(":route", routeId));
      await page.waitForLoadState("networkidle").catch(() => {});
      await page.waitForTimeout(400);
      const n = await record(page, role, target);
      if (n) failing.push(`${target}:${n}`);
    }
    // Gate: zero WCAG 2.1 AA violations per role (Phase 3 baseline); details in axe-summary.json.
    expect(failing).toEqual([]);
  });
}
