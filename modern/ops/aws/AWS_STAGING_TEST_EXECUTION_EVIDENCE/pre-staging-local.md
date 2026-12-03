# Pre-staging Local Evidence (not AWS evidence)

Commit base `6e69455` + uncommitted hardening changes. All results below were measured locally; none are from AWS.

| Check | Result |
|---|---|
| Terraform fmt + validate (bootstrap, staging, prod) | pass |
| actionlint (all workflows) | pass |
| Backend build | 0 errors |
| Backend test suite | 180/180 passed (2 m 35 s) |
| Runtime DB role (`app-role-check.sql`) | reads/advisory lock OK; not superuser; CREATE, DROP and migration-history DELETE denied |
| Image: user | uid 1654 (non-root) |
| Image: read-only rootfs + tmpfs /tmp | started OK |
| Image: `/health/ready` without Redis | 200, `{"postgres":true,"redis":false,"degraded":true}` |
| Image: SIGTERM | stopped in 1 s, exit 0, graceful-shutdown log |
| Image: logs | JSON |
| Image: revision label | matches commit |
| `verify-integrity` on certification DB | 0 violations, exit 0 |
| Restore drill | `RESTORE_VERIFIED` (59 tables, 6,149 bookings, fare sum 12,147,685.20 identical) |
| `staging-acceptance.ps1` | script parses; not executed (no staging) |

## Distributed / outage behaviour (part of the 180/180 suite, real Postgres + Redis)
| Mandate | Test |
|---|---|
| §11 Redis outage cannot oversell | `RedisOutageTests.Api_serves_and_books_with_redis_down_and_stale_cache_is_bounded_and_never_oversells` |
| §9 no duplicate work across instances | `WorkerResilienceTests.Two_dispatcher_instances_deliver_each_message_exactly_once` |
| §15 worker crash/restart recovery | `Dispatcher_crash_mid_delivery_is_reclaimed_only_after_lease_expiry_by_a_restarted_worker`, `Fresh_sweeper_after_downtime_releases_holds_that_expired_while_it_was_down` |
| §9 hold/confirm race | `Hold_expiry_sweeper_racing_confirm_never_yields_a_half_state` |

## Code inspections
- ASP.NET Core Data Protection is not used (sessions are DB-backed), so no shared key ring is needed.
- No runtime filesystem writes (searched for `File.Write*`, `Directory.CreateDirectory`). Documents are stored in PostgreSQL `bytea`, so the read-only root FS is safe. The only filesystem access is a read-only `git` lookup for the About build info. It is guarded by try/catch, and `GDS_BUILD_SHA` takes precedence.

AWS staging evidence will be written by `modern/scripts/staging-acceptance.ps1` to `<sha>/summary.json`.
