# Security and Tenant Isolation Report

| Control | Evidence | Status |
|---|---|---|
| Every `/api/admin/*` endpoint requires authorization | `Api_inventory_is_generated_from_runtime_endpoints` (runtime metadata, 300 endpoints) | **Verified** |
| Anonymous access to schedule insights | DEF-009, `DEF009_schedule_insights_reject_anonymous_callers` | **Verified (fixed)** |
| Function-level role matrix | `AuthorizationMatrixTests` | **Verified** |
| Cross-tenant read isolation, all parameterised GETs | `Other_tenant_cannot_read_demo_resources_through_any_parameterised_get` | **Verified** |
| Tenant lifecycle and isolation | `TenantIsolationTests`, `TenantLifecycleTests` | **Verified** |
| Mutation robustness (no 5xx, no success on missing ids) | `Every_admin_mutation_rejects_bad_input…` (143 mutations × 3 bodies). Found DEF-020/021/022 | **Verified (fixed)** |
| Restrictive-only access rules (rules cannot grant) | `TeamAccessLifecycleTests` | **Verified** |
| Session revocation on role/group/rule change | Asserted via `revoked_sessions` in team-access flows; `SettingsSuiteTests` | **Verified** |
| File uploads: MIME + magic bytes, size, filename sanitising, `nosniff` | `VehicleDetailLifecycleTests` (spoofed PDF rejected; DEF-016 header) | **Verified** |
| CSV formula-injection escaping | `ReconciliationLifecycleTests` (`=HYPERLINK` → `'=HYPERLINK`) | **Verified** |
| Login rate limit (20/min production) | Configuration; raised only for local e2e | Implemented-unverified |
| RedBus inbound guard (IP allow-list + key) | `RedBusGuardFilter`; existing integration tests | Verified (in-repo) |
| Forwarded-headers trust | `ForwardedHeadersTests` | **Verified** |
| Mutating cross-tenant sweep (writes to another tenant's ids) | `Other_tenant_cannot_mutate_demo_resources_through_any_endpoint`: every parameterised admin POST/PUT/PATCH/DELETE × 2 bodies by the other tenant's owner. Oracle: per-table MD5 fingerprint of all demo-tenant rows unchanged. A positive control proves the oracle detects a real change | **Verified** |
| External penetration test | — | **Externally blocked** |

## Notes
- Endpoints with no authorization metadata are the intended public ones: auth login/activate/logout, health probes, the SignalR negotiate endpoint, and the RedBus inbound API (guarded by its own filter).
- The settings and evaluate endpoints state that Own/Branch scope is **not uniformly enforced** across all domain endpoints. The product discloses this, and it is recorded here as a known limitation.
