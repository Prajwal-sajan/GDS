# Booking and Payment Test Report

| Area | Evidence | Status |
|---|---|---|
| Search → seat layout → block → confirm (RedBus contract) | `GdsIntegrationTests` (19), `RedBusClient.Book` used across suites | **Verified** |
| Agent portal sale using agent endpoints only | `AdversarialAuditTests.A11` (now deterministic, DEF-017) | **Verified** |
| Counter/staff sale, agent sale in browser | e2e `audit-concurrency.spec.ts` | **Verified** |
| Duplicate confirm idempotency | A07 | **Verified** |
| Confirm crash / timeout → `checkpnr` recovery | `FailureAndParserTests` | **Verified** |
| Cancellation rules: SEAT_NOT_CANCELLABLE → CANCELLATION_NOT_ALLOWED → PARTIAL_NOT_ALLOWED → PRIMARY_NOT_CANCELLABLE → DEPARTED | `BUSINESS_RULE_DECISION_TABLES.md` DT-1; Gds/Operations tests | **Verified** |
| Operator cancel: full refund plus notification record | `TripOpsTests.Operator_cancel_refunds_in_full_and_records_notification` | **Verified** |
| Duplicate cancel race | PAY-CERT | **Verified** |
| Boarding: OTP, status transitions, cancelled passengers locked | `TripSheetLifecycleTests` | **Verified** |
| Simulated mixed traffic, invariants after each step | `BusinessSimulationTests` (I-1, I-2, M-1, F-1, F-2, R-1) | **Verified** |
| Payment gateway (capture/refund settlement) | No gateway sandbox | **Externally blocked** |
