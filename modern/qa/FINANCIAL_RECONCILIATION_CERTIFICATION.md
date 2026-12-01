# Financial and Reconciliation Certification

| Area | Oracle | Evidence | Status |
|---|---|---|---|
| Fare, GST and refund arithmetic properties | Recomputed independently | `FinancialPropertyTests` | **Verified** |
| Ledger and receivables against bookings | Independent SQL aggregation | `IndependentReconciliationTests` | **Verified** |
| OTA invoice upload: dedupe by SHA-256; number collision → 409 | DB row count | `ReconciliationLifecycleTests` | **Verified** |
| PNR absent in GDS is never "matched" | Statement itself | same | **Verified** |
| Resolution (dispute needs reason; survives recheck; clear) | DB | same | **Verified** |
| Export escaping (formula injection) | CSV text | same | **Verified** |
| Payroll gross = salary × days / 30; preview; summary deltas | Independent formula | `PayrollCertificationTests` | **Verified** |
| Payout paid-is-terminal; delete restores the advance | DB | same | **Verified** |
| Advance recovery exact, no over-recovery, race-safe | DB | same (DEF-019) | **Verified (fixed)** |
| Ledger entry validation (missing channel key → 400, not 500) | Mutation sweep | DEF-020 | **Verified (fixed)** |
| RedBus PDF payment-advice parser on real statements | Needs real partner PDFs | `FailureAndParserTests` (fixtures) | Partially verified |
| Settlement against bank/partner payouts | No partner/bank feed | — | **Externally blocked** |
