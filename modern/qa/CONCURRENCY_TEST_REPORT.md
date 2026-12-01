# Concurrency Test Report

All races release their requests on a shared gate. Each oracle reads Postgres after the race.

| Scenario | Racers | Oracle | Result |
|---|---|---|---|
| Same seat, overlapping segments (4 seeds) | 12 | Exactly one holder per seat-segment | **Verified** (`SeatInventoryCertificationTests`) |
| Duplicate cancel / refund | 8, 16 | Refund recorded once; seat released once | **Verified** (`BookingPaymentCertificationTests`) |
| Duplicate confirm of one block | parallel | One PNR | **Verified** (Adversarial A07) |
| Two browser agents, one seat | 2 browsers | One sale; loser sees an error | **Verified** (e2e `audit-concurrency.spec.ts`) |
| Counter staff vs agent browser | 2 | One sale | **Verified** (e2e) |
| Payout generation, same staff and period | 6, 12 | One payout; advance recovered once; others 409 | **Verified after DEF-012/013** |
| Manual advance recovery | 10 × ₹100 | Exactly ₹1000 recovered (no lost update) | **Verified after DEF-019** |
| Branch create | 8 | 8 distinct ids, all 200 | **Verified after DEF-014** |
| Staff create vs `master_ids` | — | No PK collision | **Verified after DEF-011** |
| Hold expiry vs confirm | `HoldExpirySweeper.SweepAsync` racing confirm, 8 rounds | Each hold ends either Confirmed (1 booking, 1 booked allocation) or Expired (410, 0 bookings, 0 allocations); never a half state | **Verified** (`WorkerResilienceTests.Hold_expiry_sweeper_racing_confirm_never_yields_a_half_state`) |
| Outbox dispatchers | 2 instances × 4 concurrent passes | Exactly one delivery attempt per message (`FOR UPDATE SKIP LOCKED` lease) | **Verified** (`WorkerResilienceTests`) |

## Mechanisms in the product
- **Seats:** DB-level exclusion and transactional seat locking.
- **Payroll:** every money mutation takes a per-tenant `pg_advisory_xact_lock` inside a transaction.
- **Errors:** constraint, serialization and deadlock errors map to 409 CONFLICT (DEF-012), never to 503.
