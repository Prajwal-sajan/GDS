# Business State Transition Matrix

Source of truth: the status assignments in `modern/backend/src` (enumerated by grep on `.Status =`, `Kind = AllocationKind.*` and `IsActive = false`).
Any transition not listed is not performed by the code.

## Seat hold (`SeatHold.Status`)
| From → To | Trigger | Code | Evidence |
|---|---|---|---|
| – → Held | `blockticket` | InventoryService.HoldAsync | V |
| Held → Confirmed | `confirmticket` (fare matches, not expired) | InventoryService confirm | V |
| Held → Released | release of all seats | InventoryService.ReleaseAsync | I (endpoint gated: tentative release disabled until contract confirmed, V `Tentative_release_is_disabled…`) |
| Held → Expired | expiry sweep (`ExpireTripHoldsAsync`, worker) | SQL CTE | V `Expired_hold_frees_seat…`; worker-vs-confirm race **not verified** |
| Confirmed → Released | – | rejected 409 `ALREADY_CONFIRMED` | I |

## Seat allocation (`SeatAllocation.Kind`, `IsActive`)
| From → To | Trigger | Reason tag |
|---|---|---|
| – → Hold (active) | blockticket | – |
| Hold → Booked | confirm | – |
| Hold (active) → inactive | release / expiry | `released` / `hold_expired` |
| Booked (active) → inactive | cancel / shift | `cancelled` / `shifted` (a new Booked row is created on the target) |
| – → Blocked (active) | operator block, route block, legacy import | `operator_block` / `route_block:*` / `legacy_block` |
| Blocked → inactive | operator unblock / route auto-release | `unblocked` / `:auto_released` |
| any active → inactive | trip deleted | – |

Invariant across all transitions: active allocations of a (trip, seat) never overlap. This is enforced by the DB and V by SEAT-CERT and SIM I-1.

## Booking (`Booking.Status`) and passenger (`BookingPassenger.Status`)
| From → To | Trigger | Evidence |
|---|---|---|
| – → CONFIRMED | confirm | V |
| CONFIRMED → PARTIALLY_CANCELLED | cancel of a subset (DT-1 row 6) | V |
| CONFIRMED / PARTIALLY_CANCELLED → CANCELLED | cancel of all remaining passengers, or bus cancellation | V |
| CANCELLED → * | none (re-cancel → 409) | V |
| passenger CONFIRMED → CANCELLED | cancel; sets charge, refund, CancelledAt | V SIM I-2/F-1 |

## Trip (`Trip.Status`)
| From → To | Trigger | Effect | Evidence |
|---|---|---|---|
| active → cancelled | bus cancellation | Bookable=false; all bookings CANCELLED with full refund | V `Bus_cancellation…` |
| active → deleted | operator delete | all active allocations released; DeletedAt set | I |
| deleted → active | restore | Bookable=true | I |

## Refund (`Refund.Status`)
- Every created refund starts as PENDING_SETTLEMENT. Settlement happens through OTA invoice reconciliation, and `review_required` is set on mismatch (V `T05_invoice_partial…`).

## Payroll (`StaffPayroll.Status`) and advances
- Payroll: draft → approved → paid. Reopening returns it to draft. Reimbursements move approved → in_payout → paid, or back to approved on reopen. Advances move disbursed → recovered.
- **I**: no dedicated state test. This is a gap.

## Pickup chart import
- preview → committed. I.
