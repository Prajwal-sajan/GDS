# JourneyOS — AWS operations runbook

Scope: `modern/infra/aws` (Terraform) + `.github/workflows/deploy.yml` / `rollback.yml`.
Status: **IaC validated offline only. Nothing has been applied to any AWS account.**

## 0. Staging authorization checklist (must be complete BEFORE first `terraform apply`)
| # | Item | Owner | Done |
|---|------|-------|------|
| 1 | AWS account id + region confirmed; account is NOT the production account | Owner | ☐ |
| 2 | Written billing approval incl. `monthly_budget_usd` and budget alert e-mail | Owner | ☐ |
| 3 | Remote state bucket + lock table created; `backend "s3"` block in `main.tf` uncommented | Ops | ☐ |
| 4 | `private_access_cidrs` = office/VPN egress only (no `0.0.0.0/0`) | Owner | ☐ |
| 5 | `external_delivery_enabled = false` (WhatsApp/SMS/e-mail/OTA/payments blocked) | Ops | ☐ |
| 6 | ACM certs issued (regional for ALB, us-east-1 for CloudFront) | Ops | ☐ |
| 7 | Secrets bootstrapped (§2) — no real gateway / Meta / RedBus credentials | Ops | ☐ |
| 8 | GitHub Environment `staging` with required reviewers + vars (§3) | Owner | ☐ |
| 9 | Seed = anonymised fixture only (`seed-leak-check.mjs` exit 0) | QA | ☐ |

## 1. Provision
```
cd modern/infra/aws
cp staging.tfvars.example staging.tfvars   # edit
terraform init && terraform plan -var-file=staging.tfvars -out=plan
# review the plan: resource count, no public CIDR, budget present, Multi-AZ as expected
terraform apply plan
```

## 2. Secrets bootstrap
Terraform creates `journeyos/<env>/{postgres,redis}` with generated values (KMS-encrypted). The others —
`redbus-inbound, admin-keys, wa-encryption-key, ota-ratings-key` — are created empty and set out-of-band:
`aws secretsmanager put-secret-value --secret-id journeyos/<env>/<name> --secret-string '<value>'`.
Never commit values, never pass them as tfvars. DB password rotation: taint `random_password.db`, apply, redeploy.

## 3. GitHub Environment variables
`ENV_NAME, AWS_REGION, AWS_DEPLOY_ROLE_ARN (output github_deploy_role_arn), WEB_BUCKET, CLOUDFRONT_DISTRIBUTION_ID,
APP_URL, PRIVATE=true` (non-prod).

## 4. Deploy
Actions → **deploy** → environment + ref. Gates: green `modern-ci` for the SHA, critical image-scan findings,
migration task exit 0, ECS circuit breaker, services-stable. Private envs: verify from VPN:
`curl https://<app>/health/ready` and `curl https://<app>/RELEASE` equals the SHA.

## 5. Rollback
Actions → **rollback** → environment + previous SHA. Restores image + web release; does **not** reverse
migrations (expand/contract policy). If a release had an incompatible migration → §6.

## 6. Database restore
- Point-in-time: `aws rds restore-db-instance-to-point-in-time --source-db-instance-identifier journeyos-<env> --target-db-instance-identifier journeyos-<env>-pitr --restore-time <UTC>`; then update secret `journeyos/<env>/postgres` Host and force a new deployment.
- AWS Backup: restore the recovery point from vault `journeyos-<env>` to a new instance; same repoint.
- **Drill:** quarterly in staging; record RTO/RPO in `modern/qa/evidence/test-runs.csv`. Not yet executed.

## 7. Alarms → response
| Alarm | First action |
|-------|--------------|
| worker-not-running | `aws ecs describe-services --services worker`; check stopped reason; rollback if image-related |
| worker-failures | CloudWatch Logs Insights on `/ecs/journeyos-<env>`; outbox rows stay Pending and retry |
| budget 80/100 % | Owner review; scale `worker_tasks`/`api` desired count down in non-prod |
| cost anomaly | Identify service in Cost Explorer; stop non-prod if unexplained |

## 8. Teardown (non-prod)
`terraform destroy -var-file=<env>.tfvars` — RDS takes final snapshot `journeyos-<env>-final` (all envs).
