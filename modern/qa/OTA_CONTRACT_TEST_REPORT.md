# OTA (RedBus) Contract Test Report

| Contract element | Evidence | Status |
|---|---|---|
| `/redbus/cities`, `destinationBySource`, `search`, `seatlayout` shapes | `GdsIntegrationTests`, every booking helper | **Verified (in-repo)** |
| `id` = OTA inventory id; `doj` = TravelDate + Day − 1 (boarding date at the source city) | Integration tests; reconciliation DOJ oracle | **Verified** |
| `blockticket` / `confirmticket` / `cancelticket` / `checkpnr` | Integration and certification suites | **Verified** |
| Delay and stop overrides reflected in RedBus times; `UPDATE_SERVICE` queued in outbox | `TripOpsTests` | **Verified** |
| Inbound guard (IP allow-list + key), partner rate limit (600/min) | Filter plus load test (first run 99% 429s at the limit, as designed) | **Verified** |
| Latency under load: search P95 9.4 ms at 2,672 rps; layout P95 9.1 ms | `PERFORMANCE_TEST_REPORT.md` (local) | Verified (local baseline only) |
| Certification against the RedBus partner sandbox | Sandbox access not available | **Externally blocked** |
