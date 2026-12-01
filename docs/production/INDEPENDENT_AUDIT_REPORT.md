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

## Follow-up verification (2026-12-01)
Items from the list above that were closed locally, with evidence:

| Item | Result | Evidence |
|---|---|---|
| Concurrent browser sessions | **Verified.** Two agent browsers raced for one seat, and a staff counter raced an agent browser. Exactly one sale was made each time and the loser got an error. | `e2e/audit-concurrency.spec.ts` (3 tests, passing); commit `288731c` |
| Sell tickets screen | **Verified** by click-through: nav → service → seat → passenger → book, with the agent ledger checked. | same |
| Stale browser specs | Repointed to the panels' current routes. The "User activation" screen was only reachable by URL; it is now linked from Settings. | `e2e/business.spec.ts` |
| Redis outage | **Verified.** With Redis stopped, readiness stays at 200 with `degraded=true`, and the full RedBus flow passes (search, block, duplicate block refused, confirm, idempotent confirm, partial/full cancel). After restart the API reconnects within 60 s and the flow passes again. | `modern/scripts/redis-outage-drill.ps1` |
| Time-zone / overnight routes | **2 defects fixed (T-03).** The refund quote and the loyalty-upgrade window read the bare route template and ignored per-trip delays and stage overrides; the actual cancellation used the effective timetable. On a delayed trip, staff were quoted a refund that differed from the amount paid. | `TimeEdgeTests` T01–T04 |
| OTA invoice matching | **2 false-mismatch defects fixed (T-05).** (1) Every legitimate partial cancellation was flagged as a `status` mismatch. (2) RedBus `doj` is the boarding date, so day-2 pickups were always flagged as a `doj` mismatch; matching now uses the boarding date. | `TimeEdgeTests.T05` |
| Test hygiene | The metrics PII assertion failed whenever the chosen seat was named `1` (it matched `le="1"`). It now checks label names instead. | `MetricsTests` |

- **Backend suite:** 115/115.
- **Browser:**
  - `audit-concurrency` + `business` specs pass, but not yet in one run: the three Accounts tests were each confirmed in a separate run.
  - A full 17-test run in one pass trips the login rate limit (`Auth:LoginPerMinute=20`, HTTP 429), as designed. The test environment needs a higher limit.

**Residual design limits (accepted, not defects):**
- While Redis is down, cache invalidations are skipped. After reconnect, a stale entry is bounded by its TTL: seat layout 10 s, search 30 s, city catalogue 10 min.
- An OTA invoice with *several* `pax_cancelled` lines for one PNR compares each line against the booking's total cancellation charge, so it may need manual review.

**Still not verifiable locally:**
- staging infrastructure, load and restore drills, and staging browser runs;
- the RedBus sandbox and certification;
- a payment gateway;
- real notification delivery;
- finance GST sign-off;
- the H-08 and MFA decisions;
- operator UAT.

CRM, Sarathi (answers were confirmed only against live data in the browser), payroll and most report formulas still rely on the existing tests only.

## Independent re-check: reports, CRM, payroll, Sarathi (2026-12-01)
Each expected value is recomputed from raw rows with separately written queries (`IndependentReconciliationTests`). The four defect tests were confirmed to **fail on the pre-fix code** and pass after the fixes.

| ID | Area | Finding | Fix |
|---|---|---|---|
| R-01 | Trip P&L / analytics | **Held.** Seats, net sales, ex-GST cancellation charges, expense lines, profit, occupancy and ASP match raw rows. | — |
| R-02 | Daily Ops earnings | Amount used `Booking.TotalFare`, which still includes seats removed by a partial cancellation, while the seat count excluded them. Revenue per seat was inflated. | Sum confirmed passengers' fares |
| R-03 | Cancellations report | **Held.** Charges, refunds, seats and PNR counts match, and Σ cancellation refunds = Σ refund rows. | — |
| C-01 | CRM spend | Same `TotalFare` defect: customer spend overstated after a partial cancellation. | Confirmed passengers' fares only |
| C-02 | CRM "upcoming" | Used the UTC date, so between 00:00 and 05:30 IST today's trips were misclassified. | Tenant-local date |
| P-01 | Payroll delete | Deleting an unpaid payout left its advance marked recovered and its reimbursement `in_payout`. The advance was silently written off and the reimbursement never paid. *Legacy had the same defect.* | Restore both on delete |
| P-02 | Payroll generate | A second payout for an overlapping period paid the same days twice and recovered advances twice. | 409 `PAYOUT_OVERLAP` |
| P-03 | Payroll adjust | Deductions could drive net pay negative. | Rejected |
| S-01 | Sarathi | "What was yesterday's revenue and how many seats were sold?" (a built-in suggestion) answered passengers instead of revenue. | Revenue intent takes priority |
| S-02 | Sarathi | "Which services are running late today?" (a built-in suggestion) answered "best service", a different metric. | Explicit *unsupported* answer |
| S-03 | Sarathi | "Last 30 days" covered 31 days. Cancellation wording implied cancellation date, but the figures are by travel date. | 30 inclusive days; wording corrected |

The payroll ledger was reconciled to Σcredits − Σdebits. Sarathi figures match the analytics report exactly.

**Open decisions (not changed):**
- **Pay before approval:** payroll allows paying a draft payout without approval (legacy behaviour). Making approval mandatory is a business decision.
- **Monthly staff in attendance:** auto-generated attendance for monthly-salaried staff carries the full monthly salary per day. Payout gross is correct (it uses salary × days / 30), but the staff ledger's duty credits are overstated for monthly staff. This needs a decision on the legacy rule.
- **Reimbursements on payment:** paying a payout marks *all* of that staff member's `in_payout` reimbursements paid, because reimbursements are not linked to a specific payout.

Backend suite: **121/121**.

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
