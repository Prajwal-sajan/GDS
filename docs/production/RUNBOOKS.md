# JourneyOS GDS — Operational Runbooks

The alerts in `modern/ops/alerts/gds-alerts.yml` link to the anchors in this file. Every procedure below uses mechanisms that exist in this branch. Anything not yet built is marked **NOT AVAILABLE**.

Common facts:
- **Health:** `/health/live` checks the process. `/health/ready` checks Postgres and Redis.
- **Metrics:** meter `JourneyOS.Gds`, exposed on `/metrics` only when `Observability:Prometheus=true`; requires the Reports policy. OTLP export is on when `OTEL_EXPORTER_OTLP_ENDPOINT` is set.
- **Correlation:** every response carries `X-Correlation-Id`. Search logs by it.
- **Audit:** every successful mutating `/api/admin` call writes an audit row. Handlers write their own; the middleware writes `HTTP_{METHOD}` as a fallback.

## api-down
1. Check target health on the ALB, then `GET /health/live`.
2. Health checks fail but the process is alive → see [db-down](#db-down) (readiness depends on Postgres and Redis).
3. Process crash-looping → read container logs for startup exceptions. Typical causes:
   - missing secret or connection string;
   - pending migration (the API does not auto-migrate in production);
   - bad `Network:TrustedProxies` CIDR.
4. Bad image → roll back to the previous ECS task-definition revision.
   - The image is stateless and runs read-only as non-root (uid 1654).
5. **Seat safety:** while the API is down, holds simply expire. No seat is sold twice, because allocation is guarded by DB constraints and row locks.

## 5xx
1. Group errors by `errorCode` and route in the logs; take the `X-Correlation-Id` from a failing sample.
2. If 5xx started with a deploy → roll back the task definition.
3. Unhandled exceptions are counted by `gds_errors_total` (tagged by code). A spike on one code points to one handler.
4. Postgres or Redis errors → [db-down](#db-down).

## db-down
**Impact.** Bookings are refused and nothing is committed (proved by the failure-injection tests). RedBus receives error responses and does not get phantom tickets.

1. Check RDS status and failover events. Multi-AZ fails over automatically.
2. Check the connection-pool limits against the RDS `max_connections` setting.
3. After recovery:
   - `/health/ready` returns 200;
   - run the ledger and manifest integrity queries (see `ManifestConsistencyTests` for the global check SQL).
4. **Data loss suspected** → point-in-time restore to a new instance. Follow the drill in `modern/scripts/backup-restore-drill.ps1`; evidence is in `evidence/backup-restore-drill.json`.
5. **Redis down.** Cache and holds degrade, but Postgres stays authoritative for allocations. Restart or fail over ElastiCache.

## outbox
OTA callbacks (`UPDATE_SERVICE`, cancellations) are delivered from the transactional outbox with retries.

1. Inspect the outbox rows that are failed or ambiguous: status, attempts, last error.
2. Partner endpoint down or unhappy:
   - **4xx:** contract problem. Fix the payload or credentials, then re-queue.
   - **5xx or timeout:** retries continue automatically.
3. **Ambiguous** (sent, response unknown):
   - confirm with the partner before re-sending;
   - deliveries are idempotent by event id, but do not re-queue blindly.
4. **NOT AVAILABLE:** operator-side boarding change pushed to RedBus (H-19, blocked on RedBus confirmation).

## audit
`GdsAuditFallbackFailed` means a committed change could not be audited.

1. Find the request by correlation id in the logs. It contains actor, method and path.
2. Insert a manual audit row describing the change, with reference to the incident.
3. Fix the root cause, usually a DB failure after commit.

## Tenant suspension
- Use the CLI verbs `tenant-suspend <code> <reason>` and `tenant-resume <code>` (`Security/TenantAdminService.cs`).
- A suspended tenant gets 403 `TENANT_SUSPENDED` on every request, and its logins are refused.
- Data is retained.

## Release and rollback
1. **CI must be green:**
   - build with nullable warnings treated as errors;
   - 99 integration tests against real Postgres and Redis;
   - vulnerability gates (NuGet and npm);
   - secret scan;
   - `terraform validate`;
   - Trivy image scan.
2. **Migrations:**
   - apply them before switching traffic;
   - each migration is down/up tested (`MigrationUpgradeTests`);
   - roll back the schema only with `dotnet ef database update <previous>` after a fresh snapshot.
3. **Rollback:** use the previous task-definition revision. The schema stays backward-compatible within one release.
