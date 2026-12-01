# JourneyOS GDS — Independent Adversarial Audit and Certification Report

**Audit date:** 2026-12-01.
**Branch:** `hardening/production-readiness`. Audit commit `17caa10`. Nothing has been pushed or deployed.

**Method:**
- The previous agent's claims, percentages and tests were treated as unverified.
- New tests were written in `AdversarialAuditTests.cs` against real PostgreSQL and Redis (Testcontainers).
- Database state was reconciled directly in SQL rather than through API responses.
- The real local dev database (imported legacy data) was inspected and repaired, with before/after evidence.

## Verdict
**NOT CERTIFIED FOR PRODUCTION.**
**Conditionally suitable for controlled staging / UAT**, subject to the conditions in "Release conditions" below.

The audit **disproved** the previous "internal backlog closed" claim. It found 6 defects, 4 of them financial, plus 1 regression against the legacy product. Two of the financial defects corrupt historical money data. All of them are now fixed and regression-tested. Several areas were not independently verified (see "What was NOT verified").

## Defects found (all fixed in `17caa10`)
| ID | Severity | Defect (as found) | Root cause | Fix | Regression test |
|---|---|---|---|---|---|
| A-01 | **Critical — financial / credit** | A fully refunded agent sale left the agent ledger at **−commission** (observed −68.80 on one ticket). The credit-limit guard reads the ledger balance, so book→cancel loops **minted unlimited credit**. | The ticket was debited net of commission, but the refund was credited gross. | Agent refunds are credited at the same net share as the debit. OTA crediting is unchanged: it is contractual (`CommissionKeptOnPassengerCancel`) and settled by invoice. | `A01_…`, `A02_…` |
| A-06 | **Critical — historical data** | All **5,715 imported legacy bookings**: Σ passenger fare × 1.05 = booking total, and passenger GST = 0. **₹5,64,076 of GST was missing** at passenger level. A native cancellation of an imported future ticket would **under-refund the GST**, and the GST reports were wrong. | The importer mapped `Fare = BaseFare = pre-GST fare` and `Gst = 0`. Native semantics are `Fare = Base + Gst`. | An idempotent, tenant-scoped SQL repair in the import pipeline, plus the CLI verb `repair-legacy-money <tenant>` (one transaction, audited). | `A06_…` (all bookings, both imported and native) |
| A-05 | **High — financial** | 304 legacy cancellations had **no refund obligation row**, so the refunds were invisible to settlement. 86 refund amounts mismatched. Passenger-level charge and refund were blank. | The importer wrote cancellation rows only. | The same repair adds missing refund rows and spreads the legacy charge and refund across the named seats. | `A05_…` (global money-conservation check) |
| A-04 | High — business rule bypass | "Only fully confirmed tickets can be shifted" was enforced only on `/shift-to`. The legacy `/bookings/{pnr}/shift` endpoint shifted **partially cancelled** tickets. | The rule lived in one endpoint, not in the service. | Enforced in `InventoryService.ShiftAsync`. Only the same-trip loyalty seat upgrade opts out, and it is constrained to the same service. | `A04_…` |
| A-10 | High — authorization | The agent "limit to routes" setting (Team & access) was stored and displayed but **never enforced**. A restricted agent could sell any route. | No check on the booking path. | Enforced in `CounterBookAsync`, which covers both staff-entered and self-service agent sales. Agent discovery endpoints filter by the same rule. | `A10_…`, `A11_…` |
| A-11 | High — functional regression vs legacy | Agents could not actually sell: H-20 delivered only a booking API. Service list and seat map were staff-only, there was no React screen, and the agent's **GDS** nav item opened an "access denied" page. | Integration was incomplete. | Added agent-scoped `GET /agent/services` and `/agent/services/{id}/seats`, the React **Sell tickets** screen (`features/agent/AgentSellPage.tsx`), and corrected the nav. | `A11_…` (end-to-end with agent credentials only); frontend typecheck and build pass |

### Probes that held (no defect found)
| ID | Probe | Result |
|---|---|---|
| A-03 | 6 concurrent cancellations of one seat | Exactly 1 cancellation and 1 refund |
| A-07 | 8 concurrent confirmations of one block key | 1 booking, 1 payment, same PNR returned to all callers |
| A-08 | Same seat raced across overlapping segments (full route vs first leg) | Exactly 1 sale; 0 overlapping active allocations in the DB |
| A-09 | Same seat sold on adjacent legs | Both succeed (segment inventory is not over-restrictive) |

## Objective evidence
- **Full suite: 110/110 pass.** This is 99 pre-existing tests plus 11 independent ones, on real Postgres and Redis.
- **Dev DB reconciliation** (`evidence/legacy-money-repair.json`), before → after:

  | Check | Before | After |
  |---|---|---|
  | Bookings where total ≠ Σ fare | 5,715 | 0 |
  | Cancellations without a refund | 304 | 0 |
  | Refund-amount mismatches | 86 | 0 |
  | Bookings with unreconciled cancellation money | 304 | 0 |
  | Passenger GST | ₹992.70 | ₹5,65,068.75 |
  | Refund obligations | ₹1,444.80 | ₹1,57,193.63 |

  A second run changed 0 rows (idempotent).

## What was NOT verified (disclosed)
- **Concurrent browser sessions:** these were **not executed** in this audit. Concurrency was tested at the API and database level only. The new agent screen was typechecked and built, but not exercised in a browser.
- **External systems:** none are available.
  - RedBus is tested only against the documented contract, with no live sandbox. The H-19 boarding-change callback has no confirmed contract.
  - No payment gateway exists. The `cash`, `card` and `upi` methods are recorded, not captured, so payment reconciliation against a PSP is **untested by design**.
  - Notification delivery is recorded but not verified (`delivery_verified=false`).
- **Not re-audited independently** (existing tests only): OTA invoice reconciliation matching, CRM, the Sarathi assistant, payroll, most report formulas other than the ledger and money conservation, hold-expiry sweeper behaviour during a Redis outage, and time-zone and overnight-route edge cases.
- **Infrastructure:**
  - Terraform has only been validated, never applied.
  - The backup/restore drill and the load test ran locally, not on staging-sized infrastructure.
  - There is no disaster-recovery rehearsal across availability zones.
- **The GST rate inference (A-06):** GST is derived as `total − Σbase` per booking. That is correct for this dataset (a uniform 5%), but finance should confirm it before the repair is run on production data.

## Remaining risks and open decisions
- **H-08: no double-entry journal.** Money correctness is enforced by check constraints and reconciliation tests, not by a balanced ledger. A-01 is exactly the class of bug a journal would have prevented structurally.
- **MFA** is not implemented for staff or owners.
- **OTA commission on passenger cancellation** is contractual per OTA. The ledger still credits OTAs gross; settlement relies on invoice reconciliation.
- **Agent 9444444441** is over its credit limit (data issue).
- **Partially cancelled tickets** remain non-shiftable by product rule, now enforced everywhere.

## Release conditions (all required before production)
1. Run `repair-legacy-money <tenant>` on the production copy, with finance sign-off on the GST derivation. Attach the evidence JSON.
2. Run browser E2E for the agent sales screen and staff booking with concurrent sessions, on staging.
3. Repeat the load test and the restore drill on staging infrastructure.
4. Pass RedBus certification. Provide payment gateway integration and reconciliation if online payments are in scope.
5. Decide H-08 (journal) and MFA.
6. Complete operator UAT.
