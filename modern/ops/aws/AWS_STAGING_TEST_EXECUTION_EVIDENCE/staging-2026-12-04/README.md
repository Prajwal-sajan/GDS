# AWS staging — first deployment, 2026-12-04 (account 134823946334, ap-south-1)

Release `355b5bbb585cd3e97bd96ffb34b7a2227d4dd2fd`, API image `sha256:03c7c757313d33242d37a3c147adaae7ad7433e6b40a11dfe8186fba262f297e`, web `sha256:7dff1e30ffaac27ecd2bbd99d7ac53a08e089dd5525d63d8cef054bdef8171ea`.

| Step | Result |
|---|---|
| Terraform staging apply | All resources created except **CloudFront** (and dependents: web bucket policy, deploy-role policy). Reason: `AccessDenied: Your account must be verified before you can add new CloudFront resources`. Waiting on an AWS Support case (owner). |
| Migrate task (`migrate`) | exit 0; schema at `20261130151038_TenantLifecycle`; role `journeyos_app` (DML only) ensured |
| `verify-integrity` task | exit 0; 0 violations; empty database (0 tenants, 0 bookings) |
| API service | 2/2 tasks running; both ALB targets **healthy** |
| Worker service | 1/1 running |
| Direct ALB access from the internet | blocked (connection timeout; the SG admits only the CloudFront prefix list) |
| Acceptance/browser/load tests | **not run**: there's no public entry point until CloudFront exists |

## Defects found on AWS and fixed
| # | Defect | Fix |
|---|---|---|
| 1 | Docker Desktop pushed an OCI index + attestation, so the ECR basic scan could not scan it | `--provenance=false --sbom=false` in `release.yml` |
| 2 | Free plan: RDS backup retention 7 days is rejected | staging `db_backup_retention_days = 1` (AWS Backup still takes daily snapshots) |
| 3 | Cost anomaly monitor limit (account already has `Default-Services-Monitor`) | `cost_anomaly_monitor_enabled` variable, false in staging |
| 4 | **App SG mixed an inline egress block with standalone rules, so the 2nd apply deleted app→DB/Redis egress** (DB connection timeouts) | all app SG rules are standalone resources |
| 5 | Npgsql `VerifyFull` rejected the RDS certificate (no RDS CA in the image) | RDS global CA bundle baked into the image + `Root Certificate=` in the connection string |
| 6 | CA bundle placed in a directory that the non-root user could not read | moved to `/etc/ssl/certs/rds-global-bundle.pem` (0444); verified as uid 1654 |
| 7 | Owner-populated secrets were empty, so tasks could not start | staging: random values (RedBus inbound secret, WA/OTA keys); admin key = hash of discarded random value (admin path closed) |

Cosmetic: Npgsql logs `libgssapi_krb5.so.2` missing (Kerberos probe; unused).
