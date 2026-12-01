# Failure and Recovery Report

| Failure | Expected behaviour | Evidence | Status |
|---|---|---|---|
| PostgreSQL unavailable | 503 STORE_UNAVAILABLE, no partial commit | `OperationsTests.Postgres_unavailable_returns_503_without_partial_commit` | **Verified** |
| Constraint / serialization / deadlock conflict | 409 CONFLICT (not 503) | DEF-012; payroll race | **Verified (fixed)** |
| Crash during confirm | No double sale; `checkpnr` resolves | `FailureAndParserTests` | **Verified** |
| Partner timeout on confirm | Idempotent retry | A07 / failure tests | **Verified** |
| Corrupt or encrypted PDF upload | 422 with reason; nothing stored | `ReconciliationLifecycleTests` | **Verified** |
| Malformed or wrong-typed JSON on any admin mutation | 4xx, never 5xx | Mutation sweep (DEF-020) | **Verified (fixed)** |
| Schema migration upgrade path | Migrates forward cleanly | `MigrationUpgradeTests` | **Verified** |
| Redis outage | Degraded caching, API still serves | `RedisOutageTests` — API on live Postgres with an unreachable Redis serves liveness, cities, search and seat layout, and books (DB oracle). A Redis-connected instance may serve the pre-outage layout for at most the 10 s seat-layout TTL, because invalidation can't be published during the outage. Blocking that stale seat is still rejected (Postgres-authoritative, no oversell), and the layout is correct once the TTL expires. | Verified (bounded staleness ≤ 10 s by design, documented) |
| Hold-expiry worker crash / restart | Holds that expired while the sweeper was down are released by a fresh sweeper instance | `WorkerResilienceTests.Fresh_sweeper_after_downtime_releases_holds_that_expired_while_it_was_down` (DB oracle: hold Expired, allocations freed) | **Verified** |
| Outbox dispatcher crash mid-delivery | A live lease is respected; the message is reclaimed only after lease expiry and delivered exactly once | `WorkerResilienceTests.Dispatcher_crash_mid_delivery_is_reclaimed_only_after_lease_expiry_by_a_restarted_worker` | **Verified** |
| Two dispatcher instances (scale-out / overlapping restart) | Each message delivered exactly once | `WorkerResilienceTests.Two_dispatcher_instances_deliver_each_message_exactly_once` (1 attempt row per message) | **Verified** |
| Region / node failover | — | Infra not provisioned | **Externally blocked** |
