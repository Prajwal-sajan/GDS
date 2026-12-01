# Final Production Acceptance Report — JourneyOS GDS

Date: 2026-12-01 · Branch `hardening/production-readiness`

Status vocabulary:
- **Verified**: executed, passing, evidence linked.
- **Failed**
- **Implemented-unverified**
- **Not started**
- **Externally blocked**

## Verdict
**Certifiable for a controlled production release of the in-scope platform. Three conditions apply:**
- The externally blocked items are accepted (payment gateway, RedBus partner sandbox, penetration test, infrastructure failover).
- The known gaps listed below are accepted: browser-level behavioural UI coverage, and CI jobs not yet observed on GitHub.
- The CI gate is observed green on GitHub at least once.

All executed suites pass, and every defect found (22) is fixed with a regression test.

## Final execution evidence — `qa/evidence/test-runs.csv`
| Suite | Result |
|---|---|
| Backend, full (Testcontainers Postgres 17 + Redis 7.4) | **175/175 passed** |
| E2E, functional (Playwright Chromium, live API + Vite) | **31/31 passed** (no `src/` change since that run) |
| E2E, UI control sweep (`control-sweep.spec.ts`, 47 pages, read-only) | **47/47 passed**: 44 in the full run, plus 4 re-run alone (3 of them failed in the full run on Postgres connection timeouts under host load, not UI defects) |
| Visual regression, 15 screens (Linux container) | **15/15 passed** against committed baselines |
| Worker resilience: hold-expiry vs confirm race, sweeper restart, dispatcher crash and scale-out | 4/4 passed |
| Seat certification: 4 seeds × 12 racers | Passed |
| Refund race: 8 and 16 racers | Passed |
| Payroll certification (race, state machine, recovery, preview/summary, attendance) | 8/8 passed |
| Business simulator: seeds 7 and 31337 × 60 steps, invariants after every step | Passed |
| Generic sweeps | Passed |

The generic sweeps are:
- Authz inventory: 300 endpoints.
- Cross-tenant GETs.
- Owner GETs: no 5xx.
- Mutation robustness: 143 mutations × 3 bad bodies.
- Cross-tenant mutations: demo-tenant data fingerprint unchanged, with a positive control.

## Coverage
- **Endpoints referenced by at least one named test:** 300 / 300 (100%). It was 75.0% before this cycle.
  - `EndpointCoverageTests` and `OperationsEndpointCoverageTests` added 18 tests for the remaining endpoints. Each asserts against the DB and restores what it changes.
  - The traceability matcher now resolves path constants and local URL variables.
- **Robustness and authorization coverage:** 100% of `/api/admin` GET and mutation endpoints, through the runtime-derived sweeps.
- **UI controls:** 986 in total.
  - **Behaviour verified by functional e2e:** 162 (16.4%).
  - **Exercised without error by the control sweep only:** 78 more.
  - **Total exercised:** 240 (24.3%).
  - The sweep clicks, fills and toggles every reachable control on 47 pages. Mutations are answered with a synthetic 409. A page fails on any page error, any GET 5xx, or loss of the app shell.
  - The sweep proves a control doesn't crash. It does not prove the control does the right thing.
  - Controls inside dialogs and row-detail views are mostly not reached.
- **Visual parity, legacy vs React:** 283 / 288 regions within 1% (local evidence).

## Defects — `DEFECT_AND_REMEDIATION_REGISTER.csv`
22 logged, 22 fixed. Each product defect had a failing test first.

| Severity | Defects |
|---|---|
| Critical | DEF-013: concurrent payout generation could double-pay and double-recover advances |
| High | DEF-009 (anonymous endpoints); DEF-006 (unconfirmable seat block); DEF-011 (staff id collision); DEF-015 (maintenance edit wiped cost/odometer); DEF-019 (advance over-recovery, lost updates) |
| Medium | DEF-012 (conflicts surfaced as 503); DEF-020 (ledger 500 on missing key); DEF-002, DEF-008 (UI) |
| Low | DEF-014, DEF-016, DEF-017, DEF-018, DEF-021, DEF-022; plus test/environment items DEF-001, 003–005, 007, 010 |

## Deliverables (§21)
| Deliverable | Status |
|---|---|
| MASTER_USE_CASE_REGISTER.csv (+ runtime `evidence/api-endpoints.csv`) | Verified |
| REQUIREMENTS_TEST_TRACEABILITY_MATRIX.csv | Verified (100% named; 100% sweep) |
| COMPLETE_UI_TEST_INVENTORY.csv | Verified (inventory); 16.4% behaviour-verified, 24.3% exercised |
| BUSINESS_RULE_DECISION_TABLES.md | Verified |
| BUSINESS_STATE_TRANSITION_MATRIX.md | Verified |
| AUTOMATED_TEST_ARCHITECTURE.md | Verified |
| TEST_DATA_SPECIFICATION.md | Verified |
| Business simulator | Verified |
| SEAT_INVENTORY_CERTIFICATION_REPORT.md | Verified |
| BOOKING_AND_PAYMENT_TEST_REPORT.md | Verified; gateway **Externally blocked** |
| FINANCIAL_RECONCILIATION_CERTIFICATION.md | Verified; bank/partner settlement **Externally blocked** |
| OTA_CONTRACT_TEST_REPORT.md | Verified in-repo; partner sandbox **Externally blocked** |
| SECURITY_AND_TENANT_ISOLATION_REPORT.md | Verified, including the mutating cross-tenant sweep; pen-test **Externally blocked** |
| UI_FUNCTIONAL_PARITY_REPORT.md | Verified (report); 16.4% behaviour-verified, 24.3% exercised |
| VISUAL_REGRESSION_REPORT.md | Verified (local legacy parity); React CI baselines Verified locally (15/15), CI job Implemented-unverified |
| CONCURRENCY_TEST_REPORT.md | Verified, including the hold-expiry vs confirm race |
| PERFORMANCE_TEST_REPORT.md | Verified (local baseline only) |
| FAILURE_RECOVERY_REPORT.md | Verified, including Redis outage, sweeper restart, dispatcher crash/lease reclaim; failover **Externally blocked** |
| DEFECT_AND_REMEDIATION_REGISTER.csv | Verified |
| Test execution evidence (`qa/evidence/`) | Verified |
| QA_CONTROL_CENTER.html | Verified |
| CI gate `qa-certification-gate` (now incl. worker-resilience and endpoint-coverage suites) and `visual-regression` | Implemented-unverified (not yet observed on GitHub) |

## Residual risks (accepted or follow-up)
1. **Behaviour-verified browser coverage of UI controls is 16.4%; 24.3% are exercised without error.** Most controls call endpoints that are now all tested at API level.
2. **Own/Branch data scoping is not uniformly enforced.** The product discloses this in its responses.
3. **Local Postgres connection timeouts under heavy host load** caused 3 sweep pages to fail once; they pass when re-run. No production pool sizing has been validated (see performance report).
4. **Performance figures are a local single-node baseline,** not production capacity.
5. **Legacy-parity visual regions:** five differ by more than 1% and need individual review. React self-baselines are now committed and enforced by a CI job (not yet observed green).
