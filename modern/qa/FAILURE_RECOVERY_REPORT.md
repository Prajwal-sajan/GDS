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
| Hold-expiry worker crash / restart | Holds released after restart | — | Not started |
| Region / node failover | — | Infra not provisioned | **Externally blocked** |
