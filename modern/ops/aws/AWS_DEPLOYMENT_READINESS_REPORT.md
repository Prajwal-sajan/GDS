# AWS Deployment Readiness Report — JourneyOS GDS

Status date: 2026-12-03 · Branch `hardening/production-readiness` · Release candidate base `b25c970` (UI/QA certified) + cloud commits from `6e69455`.

**Overall: READY FOR AUTHORIZED STAGING PROVISIONING. Nothing has been provisioned in AWS.** Every item below marked *Verified* has local execution evidence; anything that needs a real AWS account is marked *Pending AWS* and is listed in `OWNER_ACTIONS` at the end.

## 1. Baseline verification (inspected, not assumed)

| Claim | Evidence | Result |
|---|---|---|
| Backend builds | `dotnet build -c Release` after the cloud changes | 0 errors |
| Backend test suite | `modern/scripts/run-tests.ps1` (full) — see `AWS_STAGING_TEST_EXECUTION_EVIDENCE/pre-staging-local.md` | recorded there |
| Browser regression | 98-test e2e suite after DEF-030 (`modern/qa/evidence/test-runs.csv`) | 73 + 5 re-run; flaky page-open timeouts only |
| Accessibility | axe + keyboard, 6 roles × 283 views, 0 problems (`80cc270`) | Verified |
| Visual baselines | 14/15 match; 1 data-only delta (reviewer users) | Verified, documented |
| Financial/seat/tenant certification suites | `qa-certification-gate` job in `modern-ci.yml` | Gate exists, runs on every push |

## 2. Repository inventory (deployment-relevant)

| Component | Location | Cloud treatment |
|---|---|---|
| React SPA (Vite 6, React 18) | `modern/frontend` | Built once into an OCI artifact (`Dockerfile.web`), served from private S3 via CloudFront (OAC) |
| .NET 10 API | `modern/backend/src/JourneyOS.Api` | ECS Fargate service `api` behind ALB (origin-locked to CloudFront) |
| Background workers (outbox dispatcher, hold-expiry sweeper, route-block releaser) | same image, `Workers__Enabled=true` | ECS service `worker`; multi-instance safe (lease + `FOR UPDATE SKIP LOCKED`, `WorkerResilienceTests`) |
| Schema migrations (EF Core, 27 migrations) | `Persistence/Migrations` | One-off ECS task `migrate` before every rollout; never on API start-up |
| CLI ops verbs | `Program.cs` (`tenant-create`, `invite-user`, `import-legacy`, …) | Same `migrate` task definition with a command override (`OPERATOR_ONBOARDING_RUNBOOK.md`) |
| PostgreSQL 17 | authoritative store | RDS PostgreSQL 17, private, encrypted, TLS-only |
| Redis 7.4 | cache + SignalR backplane only | ElastiCache Redis 7.1, TLS + AUTH; **non-authoritative** (`RedisOutageTests`) |
| Realtime | SignalR hub `/hubs/ops` | CloudFront → ALB (WebSockets supported), Redis backplane for >1 task |
| Health | `/health/live`, `/health/ready` (503 if PostgreSQL down; Redis down = degraded 200) | ALB target health = `/health/ready` |
| Files | OTA invoices, vehicle/staff documents stored as `bytea` in PostgreSQL | No local filesystem dependency (see §4) |
| Docker | `modern/backend/Dockerfile`, `modern/docker-compose.yml` (local only) | Hardened (non-root, read-only rootfs, JSON logs, graceful stop) |
| CI | `.github/workflows/modern-ci.yml` + 40 legacy per-feature workflows | Cloud pipelines: `release.yml`, `infra.yml`, `deploy.yml`, `accept.yml`, `rollback.yml` |
| IaC | `modern/infra/aws` | `bootstrap/` + `modules/gds-environment/` + `envs/{staging,prod}` |

## 3. Blockers found and fixed (internally actionable)

| # | Blocker | Fix | Evidence |
|---|---|---|---|
| CD-01 | Single flat Terraform root; no remote state | `bootstrap` stack: KMS-encrypted, versioned, TLS-only state bucket with S3-native locking; per-env `backend.hcl` | `terraform validate` ×3 OK |
| CD-02 | Per-environment ECR + rebuild per environment ⇒ prod ran an artifact staging never tested | One immutable ECR repo; `release.yml` builds once; `deploy.yml` deploys **digests**; prod gate requires `accept.yml` for the same SHA | actionlint OK |
| CD-03 | A custom domain + ACM certs were mandatory | Domain optional: `*.cloudfront.net` HTTPS; ALB reachable only from CloudFront prefix list + secret `X-Origin-Verify` header | validate OK |
| CD-04 | ALB was internet-facing on 80/443 (WAF bypass by hitting the ALB directly) | Same as CD-03 — ALB default action 403 | validate OK |
| CD-05 | API connected as schema owner | `AppDatabaseRole` (DML-only, no CREATE, read-only migration history); owner creds only in the migrate task | Verified on scratch DB (`qa/scripts/app-role-check.sql`): CREATE/DROP/history writes denied, advisory locks OK |
| CD-06 | Behind CloudFront, rate limits/IP allow-lists would see the edge IP | `CloudFront-Viewer-Address` honoured only from trusted proxies (`Security/ClientIp.cs`); regional WAF evaluates the last XFF hop | build OK |
| CD-07 | SignalR across >1 API task | `Realtime__RedisBackplane=true` in ECS env (refetch hints only; outage ⇒ no live push, never wrong data) | existing backplane code path |
| CD-08 | Abrupt task stop | `stopTimeout=60`, `shutdownTimeoutSeconds=45`, ECS init process (signal forwarding) | Dockerfile/app.tf |
| CD-09 | No release identity in the running app | `GDS_BUILD_SHA` injected at build and in task env (Settings › About) | Dockerfile/deploy.yml |
| CD-10 | Terraform would revert pipeline releases on next apply | `ignore_changes = [task_definition]` on services | app.tf |
| CD-11 | Plain-text console logs | JSON console formatter + one `gds_error {Code} {Status} {Route}` line per rejected request (route template only, no PII) | Program.cs |
| CD-12 | No secret scan beyond a grep | gitleaks job; image content scan; Trivy + SBOM in `release.yml` | modern-ci.yml |

## 4. Durable storage decision (§12)

All persistent documents the application accepts today (uploaded OTA invoices, vehicle documents, staff documents) are stored **in PostgreSQL `bytea`** under the tenant query filter, so they inherit RDS encryption, PITR, AWS Backup and tenant isolation. Tickets, invoices, reports and exports are **generated on request** and streamed; nothing is written to local disk (the container root filesystem is read-only; only `/tmp` is writable and ephemeral).
Moving blobs to S3 is therefore *not required for correctness* and was not done (it would change the data model and the backup/restore story). It is recorded as a capacity item: revisit when document volume exceeds ~20 GB (`AWS_CAPACITY_AND_SCALING_PLAN.md`).

## 5. Not done / not verifiable without AWS

See `CLOUD_DEPLOYMENT_MASTER_REGISTER.csv` (status `Pending AWS` / `Owner decision`) and `PRODUCTION_RELEASE_ACCEPTANCE_REPORT.md` → *Actions requiring the owner*.
