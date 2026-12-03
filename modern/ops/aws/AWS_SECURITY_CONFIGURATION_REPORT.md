# AWS Security Configuration Report

Basis: Terraform in `modern/infra/aws` (validated, **not applied**), workflows in `.github/workflows`.

## Network
- Public entry only via CloudFront → ALB. ALB SG allows only the CloudFront managed prefix list; listeners default to 403 unless `X-Origin-Verify` matches a secret header.
- ECS tasks, RDS, ElastiCache in private subnets; egress via NAT. RDS/Redis SGs accept only the app SG.
- WAF: CloudFront WAF (managed rule sets + rate limit) and a regional WAF on the ALB.
- Client IP taken from `CloudFront-Viewer-Address` (`ClientIp.cs`) for rate limiting / audit.

## Data
- RDS encrypted (KMS), TLS required, deletion protection + final snapshot in prod, PITR.
- ElastiCache encryption in transit and at rest.
- S3 (web, state, logs): public access blocked, SSE, TLS-only policy; web bucket via OAC only.
- Documents remain in PostgreSQL `bytea` (covered by RDS encryption/backup).

## Workload
- Image: non-root (uid 1654), read-only root FS, files root-owned 0555, digest-pinned, immutable ECR tags, scan-on-push + Trivy gate (critical), CycloneDX SBOM.
- Runtime DB role is DML-only (verified locally).
- Secrets injected from Secrets Manager; none in images/bundles (CI greps enforce).

## Identity / CI
- GitHub OIDC; no long-lived AWS keys. Roles scoped to GitHub environments (`release`, `infra-<env>`), with explicit denies on IAM user/key creation and org/account changes.
- Prod deploy requires the staging acceptance run for the same SHA and reviewer approval.
- `infra.yml` refuses plans that delete persistent resources.
- CloudTrail (multi-region) enabled in bootstrap.

## Static analysis
- `terraform validate` / `fmt`: pass (3 stacks). Checkov runs in CI; skips are documented in `modern-ci.yml` and justified there: CloudFront default cert when no domain (staging), no cross-region replication (owner decision OA-08), no ALB access logging in staging (cost).
- gitleaks in CI. actionlint: pass.

## Open items
- DEF-024: historic secrets in git history need rotation/rewrite (owner).
- Pen test and AWS account baseline (GuardDuty/Security Hub org-level) are owner decisions.
