# AWS Architecture — JourneyOS GDS

Region: **ap-south-1 (Mumbai)** for all workload and data (Indian passenger PII residency). Only CloudFront-scoped WAF lives in us-east-1 (AWS requirement). Diagram: `AWS_ARCHITECTURE_DIAGRAM.md`.

## Request path
Browser → **CloudFront** (HTTPS, WAF edge ACL, security headers, SPA from private S3 via OAC) → for `/api/*`, `/redbus/*`, `/hubs/*`, `/health/*`: **ALB** (only CloudFront origin-facing IPs + secret origin header; regional WAF) → **ECS Fargate `api`** tasks in private subnets → **RDS PostgreSQL** (authoritative) / **ElastiCache Redis** (cache + SignalR backplane). Same origin for UI and API: no CORS, cookies and headers behave exactly as locally certified.

## Services and why each is used

| Service | Used for | Justification (actual requirement) | Not used / alternative |
|---|---|---|---|
| ECS Fargate | `api`, `worker`, one-off `migrate` | Stateless .NET container; no servers to patch; per-task IAM | EKS rejected (mandate: no Kubernetes) |
| ECR (1 repo, immutable, scan on push) | API image + web bundle artifact | Build once, promote by digest | — |
| ALB | HTTP routing, health checks, WebSockets | ECS service integration, circuit-breaker health | API Gateway: SignalR/WebSocket + cost |
| RDS PostgreSQL 17 | All business data + documents | Existing schema/migrations/invariants; PITR | Aurora: higher floor cost, not needed at pilot scale |
| ElastiCache Redis 7.1 | Read cache, SignalR backplane | Already integrated; non-authoritative | Valkey engine is compatible and ~20% cheaper — switchable (`engine`) after one staging cycle |
| S3 | SPA releases (versioned), state, CloudTrail | — | Documents stay in PostgreSQL (readiness §4) |
| CloudFront | HTTPS, caching of static assets, single origin | Free AWS-generated HTTPS hostname ⇒ no domain needed for staging | — |
| WAF (edge + regional) | AWS common rules, IP rate limit, non-prod allow-list | Staging must be private; prod needs L7 protection | Shield Advanced: not justified yet |
| VPC (3 AZ; public/app/data tiers) | Isolation | Data tier has no internet route | — |
| NAT Gateway | Egress for ECR pulls, Secrets Manager, OTA callbacks | 1 in staging, 1 per AZ in prod | VPC endpoints (ECR/Logs/Secrets) cost ~$7/endpoint/AZ — cheaper than NAT only at high egress |
| IAM + GitHub OIDC | Task roles, deploy/release/infra roles | No static keys | — |
| Secrets Manager | DB (app + migrate), Redis, RedBus, admin keys, WA/OTA keys | Rotation, task injection | SSM Parameter Store: no rotation workflow |
| KMS | RDS, Redis, Secrets, logs, ECR, state | CMK with rotation | — |
| ACM | Only with a custom domain | — | Not needed for `*.cloudfront.net` |
| CloudWatch | Logs, metrics, alarms, Container Insights | — | Managed Prometheus: later, optional |
| CloudTrail | Account audit (multi-region, validated) | Mandatory security baseline | — |
| AWS Backup | Daily (35 d) + monthly (prod, 1 y) RDS snapshots | Beyond PITR window | — |
| AWS Budgets + Cost Anomaly | Spend guardrails | FinOps | — |
| EventBridge | Not provisioned | Scheduled jobs are in-process workers with DB leases; no event fan-out need | Add when a scheduled report export is required |
| Route 53 | Not provisioned | No final domain yet | `domain_name`/`app_domain_name` variables ready |

## Environments

| | Staging | Production |
|---|---|---|
| Access | Private: WAF allow-list `private_access_cidrs` at both edges | Public (after written go-live approval) |
| API tasks | 2 × 0.5 vCPU/1 GB (max 3) | 2 × 1 vCPU/2 GB (auto-scale to 6, CPU 55%) |
| Worker | 1 × 0.5 vCPU/1 GB | 1 (more is safe) |
| PostgreSQL | db.t4g.small single-AZ, 20 GB gp3, 7-day PITR | db.t4g.large **Multi-AZ**, 100 GB gp3, 35-day PITR, deletion protection |
| Redis | cache.t4g.micro, 1 node | cache.t4g.small, primary + replica, automatic failover |
| NAT | 1 | 3 (one per AZ) |
| External delivery | **Disabled (Terraform validation forbids enabling outside prod)** | Disabled until partner certification + approval |
| Data | Synthetic / anonymised seed only | Operator data |

## Identity map
`journeyos-github-release` (push images) · `journeyos-<env>-github-infra` (Terraform, env-gated) · `journeyos-<env>-github-deploy` (roll services, publish web) · `journeyos-<env>-exec` (pull image, read secrets) · `journeyos-<env>-task` (runtime: no AWS permissions) · `journeyos-<env>-backup`. Details: `IAM_AND_SECRETS_CONFIGURATION.md`.
