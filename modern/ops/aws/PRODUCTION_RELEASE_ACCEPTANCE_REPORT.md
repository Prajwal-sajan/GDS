# Production Release Acceptance Report

**Decision: NOT READY FOR PRODUCTION — AWS staging has not been deployed.** The engineering work that can be done without AWS access is finished and verified locally (see `AWS_STAGING_TEST_EXECUTION_EVIDENCE/pre-staging-local.md`).

## Gate status
| Gate | Status |
|---|---|
| Infrastructure as code (bootstrap, staging, prod) | done; validated |
| CI/CD (build once, scan, SBOM, digest deploy, acceptance gate, rollback) | done; actionlint pass |
| Hardened container | done; runtime-verified locally |
| Least-privilege DB role, integrity verifier, restore drill | done; verified locally |
| Monitoring, alarms, budgets | defined in TF |
| AWS staging deployment + acceptance | **pending OA-01..OA-05** |
| Rollback drill on AWS | pending |
| Restore drill on RDS | pending |
| Production authorization | pending OA-10 |

## Owner actions
| ID | Action |
|---|---|
| OA-01 | Provide an AWS account (ideally a dedicated Organization account) and SSO admin access with MFA |
| OA-02 | Approve spending after re-pricing `AWS_MONTHLY_COST_ESTIMATE.md` (staging ≈ $255/month; pilot ≈ $808/month) |
| OA-03 | Choose the region (default `ap-south-1`) and confirm the FX/GST and workload assumptions |
| OA-04 | Create the GitHub environments, required reviewers, variables and `TFVARS` secrets |
| OA-05 | Domain and hosted zone (optional; CloudFront default domain works without one) |
| OA-06 | Provide partner credentials (RedBus, OTA, WhatsApp/SMS) for staging, then prod |
| OA-07 | DEF-024: rotate the exposed secrets and approve a git history rewrite |
| OA-08 | Cross-region backup copy: yes/no (cost vs regional-DR) |
| OA-09 | Confirm the RPO/RTO targets; arrange a pen test |
| OA-10 | Written production go-live approval |
| OA-11 | Alarm recipients (subscribe the SNS email) |
