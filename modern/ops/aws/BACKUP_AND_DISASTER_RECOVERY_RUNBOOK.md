# Backup and Disaster Recovery Runbook

## Targets (proposed, owner to confirm)
| | Staging | Prod |
|---|---|---|
| RPO | 24 h | ≤ 5 min (RDS PITR) |
| RTO | best effort | ≤ 2 h (single-region) |
| Backup retention | 7 days | 35 days + manual pre-release snapshots |

Cross-region copy is **not configured**; regional loss would mean a rebuild from Terraform plus the latest exportable data. Decision: OA-08.

## What is backed up
- RDS (all business data including documents in `bytea`): automated backups + PITR, deletion protection, final snapshot.
- Redis: cache/backplane only — not backed up; loss is tolerated (verified locally by `RedisOutageTests`).
- Web bundles: versioned under `releases/<sha>` in S3.
- Images: immutable in ECR (last 50 `sha-*` kept).
- Infrastructure: Terraform state (versioned, KMS) + code in git.

## Restore procedures
**Point in time (logical corruption):**
1. `aws rds restore-db-instance-to-point-in-time --source-db-instance-identifier journeyos-prod --target-db-instance-identifier journeyos-prod-r<date> --restore-time <UTC>` with the same subnet group, SG and parameter group.
2. Run `verify-integrity` and `scripts/restore-drill.sh`-style count comparison against the new instance.
3. Update the `postgres`/`postgres-migrate` secrets' host; force new deployments for the API and worker.
4. Keep the old instance until sign-off.

**Instance failure:** Multi-AZ failover is automatic in prod (about 1–2 min). Staging: restore from the latest snapshot.

**AZ loss:** prod tasks span 2 AZs; ALB reroutes.

## Drill evidence
Local drill (`modern/ops/aws/scripts/restore-drill.sh`, certification DB): 922 KB dump; tables 59, migrations 27, bookings 6,149, passengers 7,789, allocations 8,094, fare sum 12,147,685.20 identical after restore → `RESTORE_VERIFIED`. An AWS drill is pending a staging deployment.
