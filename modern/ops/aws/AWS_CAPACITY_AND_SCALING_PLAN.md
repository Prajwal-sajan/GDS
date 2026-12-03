# AWS Capacity and Scaling Plan — JourneyOS GDS

## Evidence available today (local, Release build — `modern/qa/PERFORMANCE_TEST_REPORT.md`)

| Scenario | RPS | P95 ms | P99 ms | 5xx |
|---|---|---|---|---|
| OTA search | 2,672 | 9.4 | 25.5 | 0 |
| OTA seat layout | 2,457 | 9.1 | 11.8 | 0 |
| Admin trips list | 1,454 | 16.0 | 19.1 | 0 |
| Admin trip sheets list | 1,492 | 15.3 | 22.6 | 0 |
| Block → confirm → cancel, **8 workers on one trip** | 15.6 | 621 | 1,251 | 0 |

Limits of this evidence:
- It is one host with no network hop, a co-located database and a single API instance.
- It is **not** AWS-shaped capacity evidence. The staging load test (below) is required before production sizing is final (register CD-41).

## Scaling model

| Tier | Scales by | Trigger | Ceiling before redesign |
|---|---|---|---|
| API (stateless) | ECS target tracking, CPU 55%, min 2 / max 6 (prod) | CPU | Raise `api_max_tasks`; DB connections are the bound: `(api_max + workers) × db_pool_size` must stay below `max_connections` minus 20 |
| Worker | Fixed count; >1 safe (leases, `SKIP LOCKED`) | Outbox backlog alarm | 3 |
| PostgreSQL | Vertical (instance class), storage autoscaling to 4× | CPU > 80%, free storage < 10 GB, connections > 400 | r7g.2xlarge; then read replica for reports |
| Redis | Vertical | memory > 80% | Non-authoritative: undersizing reduces hit rate only |
| Seat writes | Serialized **per trip** (row lock `FOR UPDATE`) | — | ~15 sales/s on a single trip. Different trips do not contend. Sufficient: no single bus departure sells 15 seats/s |

Connection budget (prod): (6 + 1) × 40 = 280. t4g.large `max_connections` ≈ 900. Headroom is fine.

## Document storage growth
- Documents are stored in PostgreSQL (`bytea`).
- Alarm on database size: 20 GB is the review threshold.
- Beyond that, move blobs to an S3 bucket (KMS, presigned GET, tenant-prefixed keys). This is a planned change, not a launch blocker.

## Staging load test (to run after authorization, CD-41)
1. Run `modern/qa/perf` scenarios from an allow-listed host against the staging CloudFront URL.
2. Use 2 API tasks, 30 minutes, 4× the 500-bus derived peak (≈ 400 req/s).
3. Use the write scenario on **multiple trips**.
4. Pass criteria:
   - P95 < 300 ms for reads;
   - 0 × 5xx;
   - no autoscaling oscillation;
   - RDS CPU < 60%.
5. Record the results in `AWS_STAGING_TEST_EXECUTION_EVIDENCE/`.
