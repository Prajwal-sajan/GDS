import { expect, type APIRequestContext } from "@playwright/test";

/**
 * Fixed, reused accounts for the evidence/audit specs (a11y, keyboard). Creating a fresh user per run grows the cert
 * dataset and skews inventory counts (DEF-029), so each role has one stable phone and is reused on conflict.
 */
export const API = process.env.JOURNEYOS_API ?? "http://localhost:5080";
export const KEY = process.env.JOURNEYOS_ADMIN_KEY ?? "dev-owner-key";
const PASSWORD = "e2e-password-123";
export const ROLES = ["owner", "admin", "ops", "accounts", "viewer", "agent"] as const;
export type Role = (typeof ROLES)[number];

const PHONES: Record<string, string> = {
  "a11y:owner": "7000000101", "kbd:owner": "7000000102",
  "a11y:admin": "7000000111", "a11y:ops": "7000000112", "a11y:accounts": "7000000113", "a11y:viewer": "7000000114", "a11y:agent": "7000000115",
  "kbd:admin": "7000000121", "kbd:ops": "7000000122", "kbd:accounts": "7000000123", "kbd:viewer": "7000000124", "kbd:agent": "7000000125",
};

/** Ensure the fixed audit user for (purpose, role) exists, reset its password, and return a session token. */
export async function auditToken(request: APIRequestContext, purpose: "a11y" | "kbd", role: Role): Promise<string> {
  const phone = PHONES[`${purpose}:${role}`];
  const headers = { "X-Admin-Key": KEY };
  const name = `${purpose === "a11y" ? "A11y" : "Keyboard"} audit${role === "owner" ? "" : ` ${role}`}`;
  const u = await request.post(`${API}/api/admin/iam/users`, { headers, data: { phone, name, role, status: "ACTIVE", commissionPct: role === "agent" ? 5 : null } });
  let id: string | undefined = u.ok() ? (await u.json()).id : undefined;
  if (!id) {
    const all = await (await request.get(`${API}/api/admin/iam/users`, { headers })).json();
    id = ((Array.isArray(all) ? all : all.users) as { id: string; phone: string }[]).find((x) => x.phone?.endsWith(phone))?.id;
  }
  expect(id, `audit user ${purpose}:${role}`).toBeTruthy();
  await request.post(`${API}/api/admin/iam/users/${id}/password`, { headers, data: { password: PASSWORD } });
  const li = await request.post(`${API}/api/auth/login`, { data: { tenant: "demo", phone, password: PASSWORD } });
  expect(li.ok(), await li.text()).toBeTruthy();
  return (await li.json()).token as string;
}

export async function firstRouteId(request: APIRequestContext): Promise<string> {
  const routes = await (await request.get(`${API}/api/admin/route-list`, { headers: { "X-Admin-Key": KEY } })).json();
  return String((Array.isArray(routes) ? routes : routes.routes ?? [])[0]?.id ?? "");
}

/** Comma list from env (e.g. A11Y_ROLES=owner,agent); default all roles. */
export function rolesFromEnv(name: string): Role[] {
  const v = (process.env[name] ?? "").split(",").map((s) => s.trim()).filter(Boolean);
  return (v.length ? v : [...ROLES]).filter((r): r is Role => (ROLES as readonly string[]).includes(r));
}
