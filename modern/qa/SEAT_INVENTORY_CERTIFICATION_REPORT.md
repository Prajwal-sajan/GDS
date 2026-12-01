# Seat Inventory Certification Report

Test: `modern/backend/tests/JourneyOS.Tests/SeatInventoryCertificationTests.cs`
Environment: Testcontainers PostgreSQL 17 + Redis 7.4, full ASP.NET pipeline (WebApplicationFactory), RedBus inbound contract.
Run: `modern/scripts/run-tests.ps1 -Filter 'FullyQualifiedName~SeatInventoryCertificationTests'`

## Method
For each reproducible seed, one future active trip with ≥3 stops is chosen. Every segment the public `/redbus/search`
offers for that trip is collected. One seat that has no active allocation anywhere on the trip is selected. 12 clients are released
simultaneously (TaskCompletionSource gate) to `blockticket` + `confirmticket` that seat on random offered segments
(duplicates allowed). Expected outcomes are derived independently from the authoritative `seat_allocations` rows by
interval arithmetic. They are never read from the service's own response.

| Invariant | Definition |
|---|---|
| I-1 | No two active allocations of the seat overlap |
| I-2 | Each confirmed PNR has exactly one booked allocation equal to its segment; no orphan booked rows; no leftover holds |
| I-3 | No false rejection: every rejected request overlaps a winner |
| I-4 | Maximality: every requested segment overlaps a winner |

Defence in depth under test: trip row `FOR UPDATE` lock plus the DB exclusion constraint `ex_seat_allocations_no_overlap`
(`trip_id =, coach_seat_id =, int4range(from_seq,to_seq) &&, WHERE is_active`).

## Results
| Seed | Status |
|---|---|
| 11 | Verified (pass) |
| 2027 | Verified (pass) |
| 424242 | Verified (pass) |
| 90001 | Verified (pass) |

Total: 4/4 passed, 13 s (run 2026-12-01).

## Test defects found and fixed while certifying (test-side, not product)
- The test used trip id as the OTA id. RedBus `id` is the OTA *inventory* id (one per trip+segment). It now maps through `ota_inventories`.
- `doj` is the boarding date at the source stop (`TravelDate + Day - 1`), not the trip date.

## Not covered (honest scope)
- Multi-seat tickets racing on overlapping seat sets (single-seat only).
- Hold-expiry worker racing with confirm (workers are disabled in tests): Implemented-unverified.
- Cross-channel races (admin dispatch block vs OTA): covered functionally by `OperationsTests`, not under concurrency.
