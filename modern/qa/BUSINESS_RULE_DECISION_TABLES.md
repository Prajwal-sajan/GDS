# Business Rule Decision Tables

Derived from source, with no rule inferred from the UI. Each rule cites its implementation and the tests that exercise it.
Legend:
- **V**: verified by an automated test in this repo.
- **I**: implemented, no dedicated test.

## DT-1 Cancellation (`InventoryService.CancelAsync`)
Conditions are evaluated in this order. The first matching row decides.

| # | Seats all CONFIRMED on PNR | Reason=customer & route `allow_cancellation`=false & !fullRefund | Partial | Route partial allowed | Primary in targets | Route primary cancellable | Boarding time passed & !fullRefund | Outcome | Evidence |
|---|---|---|---|---|---|---|---|---|---|
| 1 | No | – | – | – | – | – | – | 409 `SEAT_NOT_CANCELLABLE` | V `Partial_then_full…` (double cancel), SIM double-cancel |
| 2 | Yes | Yes | – | – | – | – | – | 409 `CANCELLATION_NOT_ALLOWED` | I |
| 3 | Yes | No | Yes | No | – | – | – | 409 `PARTIAL_NOT_ALLOWED` | I |
| 4 | Yes | No | Yes | Yes | Yes | No | – | 409 `PRIMARY_NOT_CANCELLABLE` | V SIM (`cancel-primary-rejected`, both seeds) |
| 5 | Yes | No | – | – | – | – | Yes | 409 `DEPARTED` | I |
| 6 | Yes | No | otherwise | | | | No | 200. Charge = slab % by hours to boarding; refund = fare − charge; allocations released; Cancellation and Refund rows written | V `Partial_then_full…`, `T03_refund_quote…`, SIM F-1/F-2, PAY-CERT |
| 7 | Yes | – | – | – | – | – | – | fullRefund (operator/bus cancel): charge 0, refund = fare, no time check | V `Bus_cancellation_refunds_all…`, `Operator_cancel_refunds_in_full…` |

**Amount invariants:**
- refund + charge = fare. This holds per passenger and per cancellation.
- 0 ≤ charge ≤ fare. The DB also rejects refund > fare (V `Database_rejects_refund_above_fare…`).
- Repeating the cancel is rejected by row 1. Concurrent duplicates are V by PAY-CERT.

## DT-2 Confirm ticket (`confirmticket`)
| # | Hold state | Fare sent = hold total | Outcome | Evidence |
|---|---|---|---|---|
| 1 | Held, not expired | Yes | 200, PNR; Hold→Booked allocation | V many |
| 2 | Held | No | rejected, no booking created | V `Confirm_rejects_fare_mismatch…`, SIM fare-mismatch |
| 3 | Confirmed (replay) | Yes | idempotent: same PNR, no new booking | V `Confirm_is_idempotent…`, SIM duplicate-confirm |
| 4 | Expired | – | rejected; seat free | V `Expired_hold_frees_seat…` |
| 5 | Concurrent confirms of one key | – | exactly one booking and one payment | V `A07_concurrent_confirm…` |

## DT-3 Seat availability for segment [from,to) of a trip
| Active allocation on seat overlapping [from,to)? | Kind | Offered to OTA | Evidence |
|---|---|---|---|
| None | – | Yes (subject to ladies/males rules) | V SEAT-CERT I-3/I-4 |
| Yes | Hold / Booked / Blocked | No | V SEAT-CERT I-1, SIM operator-block-release |
| Non-overlapping only (e.g. [0,2) vs [2,4)) | any | Yes | V SEAT-CERT (segment reuse is accepted) |

The database enforces this independently: `ex_seat_allocations_no_overlap` (GiST exclusion) applies whenever `is_active`.

## DT-4 Admin API authorization
| Route | Caller | Outcome | Evidence |
|---|---|---|---|
| `/api/admin/**` | anonymous | 401 | V `Api_inventory…` (no unguarded admin endpoint), `DEF009_*` |
| mutating `/api/admin/**` | viewer / agent (non-self-service) | 401/403 | V `AuthorizationMatrixTests` |
| `/api/admin/**` with ids of another tenant | other tenant owner | no data disclosed | V cross-tenant sweep (51 GETs) |
| `/redbus/**` | wrong inbound key (when configured) | 401 | I (guard code); IP allow-list I |
