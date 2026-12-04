# AWS Monthly Cost Estimate — JourneyOS GDS (ap-south-1)

**Basis.** AWS public on-demand list prices for ap-south-1 as known at preparation (Dec 2026), 730 h/month, no Savings Plans/RIs.
AWS prices change: **re-price this sheet in the AWS Pricing Calculator on the day of approval** (owner action OA-03). FX: **USD 1 = ₹85** (assumption).
Tax: AWS India (AISPL) invoices add **18% GST**. Figures rounded to the nearest dollar.

## Unit prices used (USD, ap-south-1)

| Item | Price |
|---|---|
| Fargate Linux/x86 | $0.04256 / vCPU-h · $0.00467 / GB-h |
| RDS PostgreSQL db.t4g.small / large (single-AZ) | $0.036 / h · $0.145 / h (Multi-AZ = ×2) |
| RDS gp3 storage | $0.131 / GB-month (Multi-AZ ×2) |
| ElastiCache cache.t4g.micro / small | $0.018 / h · $0.035 / h per node |
| NAT Gateway | $0.056 / h + $0.056 / GB processed |
| ALB | $0.0239 / h + $0.008 / LCU-h |
| Public IPv4 | $0.005 / h per address |
| CloudFront (India edge) | ~$0.17 / GB out (first 10 TB) + $0.012 / 10k HTTPS requests |
| WAF | $5 / web ACL + $1 / rule + $0.60 / million requests |
| Secrets Manager | $0.40 / secret · KMS CMK $1 / key |
| CloudWatch Logs | ~$0.67 / GB ingested; alarms $0.10 each |
| Backup snapshot storage | ~$0.095 / GB-month |

## A. Staging (as committed in `envs/staging`)

| Component | Sizing | USD/month |
|---|---|---|
| Fargate api | 2 × 0.5 vCPU / 1 GB, 24×7 | 38 |
| Fargate worker | 1 × 0.5 vCPU / 1 GB | 19 |
| RDS PostgreSQL | db.t4g.small single-AZ + 20 GB gp3 | 29 |
| ElastiCache | cache.t4g.micro × 1 | 13 |
| NAT | 1 gateway + ~20 GB | 42 |
| ALB | 1 ALB, low LCU | 23 |
| Public IPv4 | 3 (ALB) + 1 (NAT EIP) | 15 |
| WAF | edge + regional ACLs, 2–3 rules each, low traffic | 15 |
| CloudFront | < 10 GB | 1 |
| Secrets (8) + KMS (1) | | 4 |
| CloudWatch | ~5 GB logs, Container Insights, ~15 alarms | 10 |
| AWS Backup | 7-day daily snapshots of 20 GB | 4 |
| Shared (bootstrap): ECR, state bucket, CloudTrail S3, shared KMS | | 3 |
| **Subtotal** | | **216** |
| GST 18% | | 39 |
| **Total** | | **≈ $255 ≈ ₹21,700 / month** |

Staging levers (not applied by default):
- Scale to zero out of hours (`desired_count=0` for api/worker 12 h/day) ⇒ −$28.
- Fargate Spot for staging ⇒ −~$40.
- Stop RDS out of hours ⇒ −$13.
- Destroy between test cycles (all non-prod resources are destroyable; `deletion_protection` on RDS must be lifted first) ⇒ ≈ $0 idle.

## B. Production pilot (as committed in `envs/prod`)

| Component | Sizing | USD/month |
|---|---|---|
| Fargate api | 2 × 1 vCPU / 2 GB baseline (scales to 6) | 76 |
| Fargate worker | 1 × 0.5 vCPU / 1 GB | 19 |
| RDS PostgreSQL | db.t4g.large **Multi-AZ** + 100 GB gp3 (×2) | 238 |
| ElastiCache | cache.t4g.small × 2 (failover) | 51 |
| NAT | 3 gateways + ~50 GB | 125 |
| ALB | ~2 LCU average | 29 |
| Public IPv4 | 3 (ALB) + 3 (NAT) | 22 |
| WAF | 2 ACLs + ~10 M requests | 21 |
| CloudFront | ~200 GB, ~10 M requests | 46 |
| Secrets + KMS | | 4 |
| CloudWatch | ~30 GB logs, Insights, alarms, dashboards | 32 |
| AWS Backup | 35 daily + 12 monthly incremental (~200 GB) | 19 |
| Shared (bootstrap) | | 3 |
| **Subtotal** | | **≈ 685** |
| GST 18% | | 123 |
| **Total** | | **≈ $808 ≈ ₹68,700 / month** |

Production levers:
- 1-year Compute Savings Plan on Fargate (≈ −20% of 95).
- RDS Reserved Instance, 1-year no-upfront (≈ −30% of 238).
- Together ≈ −$90/month once the load profile is known.
- 3 NAT → VPC endpoints + 1 NAT trades a little HA for ≈ −$60.
  - **Not** recommended for production.

## C. Scale scenarios (buses) — assumptions, then cost

The workload per bus is **not known from evidence**. These scenarios use explicit, owner-confirmable assumptions (OA-04), with capacity checked against measured load tests (`AWS_CAPACITY_AND_SCALING_PLAN.md`).

| Assumption (per bus per day) | Value |
|---|---|
| Trips | 2 |
| Seats per trip | 40 |
| Occupancy | 70% |
| OTA search+layout calls per seat sold | 50 |
| Staff/agent UI requests per bus | 2,000 |
| Peak-hour share of daily traffic | 15% |

| Scenario | Peak API req/s (derived) | API tasks | RDS | Redis | CloudFront | USD/mo pre-tax | **USD incl. GST** | **₹ incl. GST** |
|---|---|---|---|---|---|---|---|---|
| Staging | test only | 2 × 0.5 vCPU | t4g.small 1-AZ | t4g.micro | — | 216 | **255** | **21,700** |
| Pilot (≤ 20 buses) | ~4 | 2 × 1 vCPU | t4g.large M-AZ | t4g.small ×2 | 200 GB | 685 | **808** | **68,700** |
| 60 buses | ~12 | 2 × 1 vCPU | t4g.large M-AZ | t4g.small ×2 | 400 GB | 725 | **856** | **72,700** |
| 500 buses | ~100 | 3–4 × 1 vCPU | r7g.large M-AZ (~$0.27/h ×2) + 300 GB | t4g.medium ×2 | 2 TB | ≈ 1,350 | **≈ 1,590** | **≈ 1.35 lakh** |
| 2,000 buses | ~400 | 6–8 × 1 vCPU | r7g.xlarge M-AZ + 1 TB, 1 read replica | r7g.large ×2 | 6 TB | ≈ 3,600 | **≈ 4,250** | **≈ 3.6 lakh** |

Derivation (60 buses):
- Seats sold per day: 60 × 2 × 40 × 0.7 = 3,360.
- OTA requests: 3,360 × 50 = 168,000.
- UI requests: 120,000.
- Total: ≈ 288,000 requests/day.
- At peak: × 15% ÷ 3,600 s ≈ 12 req/s.

Measured single-instance capacity is **≥ 1,450 req/s** for admin lists and **≥ 2,400 req/s** for OTA search/layout (local Release build, see the capacity plan). Compute therefore stays at minimum size well past 500 buses.

The real drivers at scale are:
- database class, storage and IOPS growth;
- CloudFront egress;
- the per-trip serialized write path (about 15 block→confirm→cancel cycles per second **per trip**, independent across trips).

Not included:
- Data transfer to OTA partners (small).
- SMS/WhatsApp/payment-gateway fees (third-party).
- Support plans (Business support = 10% of usage, minimum $100).
- Cross-region backup copy (OA-08).
- Shield Advanced.

## Free-plan credit profile (staging, account 134823946334  $120 credits, valid to 2027-06-01)
Configured in `envs/staging/main.tf`: `nat_gateway_enabled=false`, `regional_waf_enabled=false`, `db.t4g.micro`, `cache.t4g.micro`, 2 API + 1 worker task (0.5 vCPU/1 GB), budget alarm $100.
Approximate on-demand ap-south-1 rates (owner to re-check in the AWS Pricing Calculator):

| Item | USD/month (24x7) |
|---|---|
| Fargate 3 x (0.5 vCPU, 1 GB) | ~45 |
| Public IPv4: 3 tasks + ALB (~2) | ~18 |
| ALB (hours + low LCU) | ~19 |
| RDS db.t4g.micro single-AZ + 20 GB gp3 | ~16 |
| ElastiCache cache.t4g.micro | ~12 |
| CloudFront WAF (1 ACL + rules) | ~9 |
| KMS, Secrets Manager (8), CloudWatch, S3, ECR | ~12 |
| **Total** | **~130/month (~11,000)  $4.3/day** |

Free-tier allowances (RDS micro 750 h, ALB 750 h, CloudFront 1 TB) may lower this; actual drawdown is visible in Billing  Credits.
**Usage pattern to stay within $120:** bring staging up for a certification cycle (~710 days  $3045), run the full acceptance, then `terraform destroy` the staging stack (data is synthetic). Bootstrap (state bucket, ECR, CloudTrail, OIDC) costs < $2/month and stays.
NAT-less staging is a cost trade-off: tasks have public IPv4 egress but no inbound path except from the ALB security group; RDS/Redis remain in isolated subnets. Production keeps NAT + regional WAF.
