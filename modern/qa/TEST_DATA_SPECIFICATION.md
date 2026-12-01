# Test Data Specification

## Baseline dataset
- **Source.** The legacy production-shaped dataset `data/db.json` is imported by the API's legacy importer at fixture start.
  - The import is asserted by `BusinessTests.Legacy_business_collections_are_imported_with_mapped_roles`.
  - Baseline counts:

    | Item | Count |
    |---|---|
    | Customers | 895 |
    | OTA ratings | 80 |
    | Compliance documents (legacy) | 35 |
    | Legacy-mapped users | 8 |
    | Auto attendance rows | 516 |

- **Tenants.** The demo tenant (owner key `dev-owner-key`) plus a second tenant, created by `TenantIsolationTests` and `TenantLifecycleTests` for cross-tenant oracles.
- **Clock.** `GdsFixture.Today` is IST (UTC+5:30). Trips are generated for today plus 14 days.

## Data created by tests
| Kind | How | Naming and uniqueness | Cleanup |
|---|---|---|---|
| Bookings | RedBus `blockticket` → `confirmticket` via `RedBusClient.Book` | Seats picked from live seat layout | Many tests cancel; seat state is self-healing because queries filter by status |
| Staff | Direct insert with id from `nextval('master_ids')` | `Payroll Cert <guid>` | Retained (no global counts depend on them) |
| Users, roles, branches, groups, rules | v26/v28 API | `Cert … <6-hex tag>` | Deleted by the test; the archived user is hard-deleted (DEF-017) |
| Vehicle documents / maintenance | API on the first vehicle | Minimal valid PDF bytes (`%PDF-1.4`) | Archived or deleted in the test |
| OTA invoices | CSV upload, period 2001-01 | `CERT-<tag>` | Deleted via v43 delete with confirmation |
| Attendance (generate) | API | — | New rows deleted in `finally` |
| Stop events | API | — | `StopEventsJson` reset (shared trips) |

## Rules
1. Use a per-test random tag; never rely on fixed names.
2. Never assert exact global counts unless the data is import-only. If other tests can add rows, assert a lower bound.
3. Tests that change shared trips (delay, stop events, overrides) must restore them in `finally`.
4. Choose future-dated trips when the outcome depends on the time of day (DEF-017).

## Simulator data
- `BusinessSimulationTests` runs deterministic seeds 7 and 31337 for 60 steps each.
- The step log is written to `qa/evidence/simulation-<seed>.jsonl`.
