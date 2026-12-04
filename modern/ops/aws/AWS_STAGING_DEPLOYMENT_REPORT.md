# AWS Staging Deployment Report

**Status: PARTIALLY DEPLOYED (2026-12-04).** Account 134823946334, ap-south-1, Free-plan credit profile. Backend tier is live and healthy; CloudFront is blocked pending AWS account verification. Evidence: `AWS_STAGING_TEST_EXECUTION_EVIDENCE/staging-2026-12-04/`.

## Ready to execute (once OA-01..OA-04 are done)
1. `bootstrap`: `terraform init -backend-config=backend.hcl && terraform apply` (owner, with admin SSO); record outputs (role ARNs, ECR URL).
2. Set the GitHub variables, environments and `TFVARS` (see `ENVIRONMENT_CONFIGURATION_GUIDE.md`).
3. Run `release.yml` for the SHA → image `sha-<sha>` + `web-<sha>`.
4. Run `infra.yml` (staging, plan → approve → apply).
5. Run `deploy.yml` (staging): migrate → API → worker → verify-integrity → web → smoke.
6. Run `modern/scripts/staging-acceptance.ps1 -BaseUrl <cloudfront url> -Sha <sha>`; evidence goes to `AWS_STAGING_TEST_EXECUTION_EVIDENCE/<sha>/`.
7. Run `accept.yml` → unlocks prod deploy for that SHA.

## Fill in after deployment
| Item | Value |
|---|---|
| SHA / image digest | |
| CloudFront URL | |
| Apply date / operator | |
| Acceptance summary | |
| Restore drill on RDS | |
| Rollback drill | |
