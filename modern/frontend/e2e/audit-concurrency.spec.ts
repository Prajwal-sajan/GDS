import { expect, test, type APIRequestContext, type Browser, type Page } from "@playwright/test";

// Independent audit (A-11 / concurrency): real browsers, real API, real Postgres/Redis. No mocks.
const API = process.env.JOURNEYOS_API ?? "http://localhost:5080";
const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const PASSWORD = "e2e-password-123";
const H = { "X-Admin-Key": KEY };

async function provisionAgent(request: APIRequestContext) {
  const phone = "7" + String(Math.floor(Math.random() * 1e9)).padStart(9, "0");
  const u = await request.post(`${API}/api/admin/iam/users`, { headers: H, data: { phone, name: `E2E agent ${phone.slice(-4)}`, role: "agent", status: "ACTIVE", commissionPct: 5 } });
  expect(u.ok(), await u.text()).toBeTruthy();
  const id = (await u.json()).id;
  expect((await request.post(`${API}/api/admin/iam/users/${id}/password`, { headers: H, data: { password: PASSWORD } })).status()).toBe(204);
  return phone;
}

async function agentToken(request: APIRequestContext, phone: string) {
  const r = await request.post(`${API}/api/auth/login`, { data: { tenant: "demo", phone, password: PASSWORD } });
  expect(r.ok(), await r.text()).toBeTruthy();
  return (await r.json()).token as string;
}

/** Finds a date + service with at least `need` free unrestricted seats on the full route, using the agent's own API view. */
async function findService(request: APIRequestContext, token: string, need: number) {
  const auth = { Authorization: `Bearer ${token}` };
  for (let off = 2; off <= 14; off++) {
    const date = new Date(Date.now() + 5.5 * 3600_000 + off * 86_400_000).toISOString().slice(0, 10);
    const svcs = await (await request.get(`${API}/api/admin/agent/services?date=${date}`, { headers: auth })).json();
    for (const s of svcs) {
      if (!s.pickups.length || !s.drops.length) continue;
      const bp = s.pickups[0].id, dp = s.drops[s.drops.length - 1].id;
      const r = await request.get(`${API}/api/admin/agent/services/${s.tripId}/seats?bp=${bp}&dp=${dp}`, { headers: auth });
      if (!r.ok()) continue;
      const free = (await r.json()).filter((x: any) => x.available && !x.ladiesOnly && !x.malesOnly && x.fare != null);
      if (free.length >= need) return { date, tripId: s.tripId as number, seats: free.map((x: any) => x.seat as string) };
    }
  }
  throw new Error("no service with free seats in the next 14 days");
}

async function signIn(page: Page, phone: string) {
  await page.goto("/");
  await page.getByLabel("Phone").fill(phone);
  await page.getByLabel("Password", { exact: true }).fill(PASSWORD);
  await page.getByRole("button", { name: "Sign in" }).click();
  await expect(page.getByLabel("Phone")).toHaveCount(0);
}

async function openSell(page: Page, date: string, tripId: number) {
  await page.goto("/#/agent/sell");
  await expect(page.getByRole("heading", { name: "Sell tickets" })).toBeVisible();
  await page.locator('input[type="date"]').fill(date);
  const svc = page.getByLabel("Service");
  await expect(svc.locator(`option[value="${tripId}"]`)).toHaveCount(1);
  await svc.selectOption(String(tripId));
  await expect(page.getByRole("group", { name: "Seats" })).toBeVisible();
}

const seatButton = (page: Page, seat: string) => page.getByRole("group", { name: "Seats" }).getByRole("button", { name: new RegExp(`^${seat.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")}( |$)`) });

async function fillPassenger(page: Page, seat: string, name: string) {
  await seatButton(page, seat).click();
  await page.getByLabel(`Name for ${seat}`).fill(name);
  await page.getByLabel("Contact mobile").fill("9000000011");
}

async function cancel(request: APIRequestContext, pnr: string, seats: string[]) {
  await request.post(`${API}/api/admin/bookings/${pnr}/cancel`, { headers: H, data: { seats, by: "operator", reason: "e2e cleanup" } });
}

test("agent clicks through Sell tickets: nav → service → seat → passenger → book; ledger and API agree", async ({ page, request }) => {
  const phone = await provisionAgent(request);
  const token = await agentToken(request, phone);
  const svc = await findService(request, token, 1);
  await signIn(page, phone);
  // Nav: agents' GDS entry leads to their sales screen, not a denied staff page (A-11).
  await expect(page.locator('nav.subnav a[href="#/agent/sell"]').or(page.locator('a[href="#/agent/sell"]')).first()).toBeVisible();
  await openSell(page, svc.date, svc.tripId);
  const seat = svc.seats[0];
  await fillPassenger(page, seat, "Browser Pax");
  await page.getByRole("button", { name: "Book on agent credit" }).click();
  const status = page.getByRole("status").filter({ hasText: "Booked" });
  await expect(status).toBeVisible();
  const pnr = /Booked (\S+)/.exec((await status.textContent()) ?? "")![1];
  // Seat now shows as taken in the same screen, and the booking appears under "My bookings".
  await expect(seatButton(page, seat)).toBeDisabled();
  await expect(page.getByRole("table", { name: "My bookings" })).toContainText(pnr);
  // Server truth: channel agent, sold by this agent, agent_credit payment, ledger debited.
  const b = await (await request.get(`${API}/api/admin/bookings/${pnr}`, { headers: H })).json();
  expect(b.channel).toBe("agent");
  expect(b.payments.map((p: any) => p.method)).toEqual(["agent_credit"]);
  const ledger = await (await request.get(`${API}/api/admin/accounts/ledger?channelKey=agent:${phone}`, { headers: H })).json();
  expect(ledger.entries.map((e: any) => e.ref)).toContain(pnr);
  expect(ledger.balance).toBeGreaterThan(0);
  await cancel(request, pnr, [seat]);
  const after = await (await request.get(`${API}/api/admin/accounts/ledger?channelKey=agent:${phone}`, { headers: H })).json();
  expect(after.balance).toBe(0); // A-01 in the browser path: full refund nets to zero
});

async function session(browser: Browser, phone: string) {
  // Same origin as the configured project (E2E_PORT), so cert-env runs never hit a stray dev server on 5173.
  const ctx = await browser.newContext({ baseURL: `http://localhost:${process.env.E2E_PORT ?? 5173}` });
  const page = await ctx.newPage();
  await signIn(page, phone);
  return { ctx, page };
}

test("two agents in separate browser sessions race for the same seat: exactly one wins, the loser sees an error and a refreshed seat map", async ({ browser, request }) => {
  const [p1, p2] = [await provisionAgent(request), await provisionAgent(request)];
  const svc = await findService(request, await agentToken(request, p1), 1);
  const seat = svc.seats[0];
  const a = await session(browser, p1), b = await session(browser, p2);
  try {
    for (const [s, n] of [[a, "Racer A"], [b, "Racer B"]] as const) { await openSell(s.page, svc.date, svc.tripId); await fillPassenger(s.page, seat, n); }
    // Fire both clicks together.
    await Promise.all([a.page, b.page].map((p) => p.getByRole("button", { name: "Book on agent credit" }).click()));
    const outcome = async (p: Page) => {
      const ok = p.getByRole("status").filter({ hasText: "Booked" }), bad = p.getByRole("alert");
      await expect(ok.or(bad).first()).toBeVisible();
      return (await ok.count()) > 0 ? { won: true, text: (await ok.textContent()) ?? "" } : { won: false, text: (await bad.first().textContent()) ?? "" };
    };
    const [ra, rb] = await Promise.all([outcome(a.page), outcome(b.page)]);
    expect([ra.won, rb.won].filter(Boolean)).toHaveLength(1);
    const loser = ra.won ? b : a, winnerText = ra.won ? ra.text : rb.text, loserText = ra.won ? rb.text : ra.text;
    expect(loserText).toMatch(/Error (409|400)/);
    await expect(seatButton(loser.page, seat)).toBeDisabled(); // loser's seat map refreshed after failure
    const pnr = /Booked (\S+)/.exec(winnerText)![1];
    // Server truth: one booking for that seat on this trip across both agents.
    const mine = async (phone: string) => {
      const t = await agentToken(request, phone);
      return (await (await request.get(`${API}/api/admin/agent/bookings`, { headers: { Authorization: `Bearer ${t}` } })).json()).filter((x: any) => x.tripId === svc.tripId && x.status === "CONFIRMED");
    };
    expect((await mine(p1)).length + (await mine(p2)).length).toBe(1);
    await cancel(request, pnr, [seat]);
  } finally { await a.ctx.close(); await b.ctx.close(); }
});

test("staff counter and agent browser race for one seat: one sale only", async ({ browser, request }) => {
  const phone = await provisionAgent(request);
  const svc = await findService(request, await agentToken(request, phone), 1);
  const seat = svc.seats[0];
  const a = await session(browser, phone);
  try {
    await openSell(a.page, svc.date, svc.tripId);
    await fillPassenger(a.page, seat, "Agent side");
    const svcs = await (await request.get(`${API}/api/admin/agent/services?date=${svc.date}`, { headers: { Authorization: `Bearer ${await agentToken(request, phone)}` } })).json();
    const s = svcs.find((x: any) => x.tripId === svc.tripId);
    const staff = request.post(`${API}/api/admin/bookings/counter`, { headers: H, data: {
      tripId: svc.tripId, boardingPointId: s.pickups[0].id, droppingPointId: s.drops[s.drops.length - 1].id, paymentMethod: "cash", channel: "counter",
      passengers: [{ seat, name: "Counter side", age: 40, gender: "M", mobile: "9000000012", email: null, primary: true }] } });
    const [staffRes] = await Promise.all([staff, a.page.getByRole("button", { name: "Book on agent credit" }).click()]);
    const ok = a.page.getByRole("status").filter({ hasText: "Booked" }), bad = a.page.getByRole("alert");
    await expect(ok.or(bad).first()).toBeVisible();
    const agentWon = (await ok.count()) > 0;
    expect(Number(agentWon) + Number(staffRes.ok())).toBe(1);
    const pnr = agentWon ? /Booked (\S+)/.exec((await ok.textContent())!)![1] : (await staffRes.json()).pnr;
    await cancel(request, pnr, [seat]);
  } finally { await a.ctx.close(); }
});
