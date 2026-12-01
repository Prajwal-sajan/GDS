# Automated Test Architecture — JourneyOS GDS

## Layers
| Layer | Tooling | Location | Runs against |
|---|---|---|---|
| Backend integration and certification | xUnit, `WebApplicationFactory`, Testcontainers (PostgreSQL 17, Redis 7.4) | `modern/backend/tests/JourneyOS.Tests` | Real API pipeline in-process, real Postgres and Redis containers |
| Browser end-to-end | Playwright (Chromium) | `modern/frontend/e2e` | Live API (`:5080`) plus Vite (`:5173`) |
| Discovery and inventory | Node scripts | `modern/qa/scripts` (`discover.mjs`, `ui-inventory.mjs`, `traceability.mjs`, `control-center.mjs`) | Source tree plus `qa/evidence/api-endpoints.csv` |
| Load | Node `load.mjs` | `modern/qa/scripts/load.mjs` | Live API |
| Visual parity | Playwright screenshot diff (legacy vs React) | `docs/modernization/qa/parity` (local evidence, not committed) | Legacy app and React app side by side |

## Principles
- **Independent oracles.**
  - Assertions read Postgres directly through `fx.Sql(...)` or recompute values from first principles: salary × days / 30, seat-segment overlap, refund = fare − charge.
  - They never echo the service's own response back to itself.
- **Test-first defect handling.** Every product defect (DEF-xxx) has a failing test recorded before the fix (`qa/evidence/test-runs.csv`, "pre-fix" rows).
- **Concurrency by gate.** Racers are released on a shared `TaskCompletionSource` so requests truly overlap.
- **Runtime-derived inventory.**
  - The endpoint list comes from `EndpointDataSource`, not from regex over source.
  - Sweeps (authz, cross-tenant GET, owner GET, mutation robustness) iterate it automatically, so new endpoints are covered without new test code.
- **Isolation.** All backend tests share one fixture (collection `gds`). Tests that create data that other tests count must clean it up (see DEF-017).

## Sweeps (generic, zero-maintenance)
| Test | Oracle |
|---|---|
| `Api_inventory_is_generated_from_runtime_endpoints` | Every `/api/admin/*` endpoint carries authorization metadata |
| `Other_tenant_cannot_read_demo_resources_through_any_parameterised_get` | The other tenant's owner never receives the demo tenant's PNR, trip id or phone |
| `Every_admin_get_answers_owner_without_server_error` | No 5xx; any JSON returned parses |
| `Every_admin_mutation_rejects_bad_input_and_missing_ids_without_server_error` | 143 mutations × {empty, malformed, wrong-type} body: no 5xx, and no 2xx for a non-existent id |
| `Other_tenant_cannot_mutate_demo_resources_through_any_endpoint` | Per-table MD5 fingerprint of demo-tenant rows unchanged after the other tenant's writes; positive control |

## Certification suites (CI gate `qa-certification-gate`)
- Seat inventory, booking/payment and endpoint inventory/isolation:
  - `SeatInventoryCertificationTests`
  - `BookingPaymentCertificationTests`
  - `EndpointInventoryAndIsolationTests`
- Authorization and tenancy: `AuthorizationMatrixTests`, `TenantIsolationTests`
- Financial: `FinancialPropertyTests`, `IndependentReconciliationTests`
- Payroll and simulation: `PayrollCertificationTests`, `BusinessSimulationTests`
- Lifecycles:
  - `TeamAccessLifecycleTests`
  - `VehicleDetailLifecycleTests`
  - `ReconciliationLifecycleTests`
  - `TripSheetLifecycleTests`

## Running locally
- Backend:
  - Full suite: `modern/scripts/run-tests.ps1`
  - Filtered: `-Filter 'FullyQualifiedName~X'`
  - Log: `%TEMP%\ut-run.log`
- E2E: `modern/scripts/run-e2e.ps1 -Specs e2e`. The local API runs with `Auth__LoginPerMinute=500`; production keeps 20/min.
- Regenerate artefacts: `node modern/qa/scripts/traceability.mjs`, then `node modern/qa/scripts/control-center.mjs`.
