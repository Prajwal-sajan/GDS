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
- The known gaps listed below are accepted: browser-level UI coverage, uncovered failure modes, CI-enforced visual baselines.
- The CI gate is observed green on GitHub at least once.

All executed suites pass, and every defect found (22) is fixed with a regression test.

## Final execution evidence — `qa/evidence/test-runs.csv`
| Suite | Result |
|---|---|
| Backend, full (Testcontainers Postgres 17 + Redis 7.4) | **153/153 passed** |
| E2E, full (Playwright Chromium, live API + Vite, final build) | **31/31 passed** |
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
- **Endpoints with a functional test naming them:** 225 / 300 (75.0%).
  - API only: 165
  - API + E2E: 57
  - E2E only: 3
- **Robustness and authorization coverage:** 100% of `/api/admin` GET and mutation endpoints, through the runtime-derived sweeps.
  - The 75 endpoints without a functional test are still exercised for authorization, tenant isolation, absence of 5xx, and rejection of missing ids.
- **UI controls clicked by e2e:** 162 / 986 (16.4%). This is the main residual gap; see `UI_FUNCTIONAL_PARITY_REPORT.md`.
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
| REQUIREMENTS_TEST_TRACEABILITY_MATRIX.csv | Verified (75.0% named; 100% sweep) |
| COMPLETE_UI_TEST_INVENTORY.csv | Verified (inventory); coverage 16.4% |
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
| UI_FUNCTIONAL_PARITY_REPORT.md | Verified (report); browser coverage 16.4% |
| VISUAL_REGRESSION_REPORT.md | Verified (local measurement); CI baselines Not started |
| CONCURRENCY_TEST_REPORT.md | Verified; hold-expiry race Not started |
| PERFORMANCE_TEST_REPORT.md | Verified (local baseline only) |
| FAILURE_RECOVERY_REPORT.md | Verified, including Redis outage (bounded 10 s staleness, no oversell); worker restart Not started; failover **Externally blocked** |
| DEFECT_AND_REMEDIATION_REGISTER.csv | Verified |
| Test execution evidence (`qa/evidence/`) | Verified |
| QA_CONTROL_CENTER.html | Verified |
| CI gate `qa-certification-gate` | Implemented-unverified (not yet observed on GitHub) |

## Residual risks (accepted or follow-up)
1. **Browser coverage of UI controls is 16.4%.** Most of these controls call API endpoints that are tested at API level.
2. **Own/Branch data scoping is not uniformly enforced.** The product discloses this in its responses.
3. **Not yet tested:** hold-expiry worker races, worker restart. (Redis-outage degradation is now Verified.)
4. **Performance figures are a local single-node baseline,** not production capacity.
5. **Visual baselines are not CI-enforced.** Five regions differ by more than 1% and need individual review.
