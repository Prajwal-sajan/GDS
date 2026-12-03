# Production Deployment Runbook

## Preconditions (all required)
- [ ] Staging acceptance (`accept.yml`, titled "accept staging <sha>") is green for this SHA; `deploy.yml` enforces this.
- [ ] Image scan has no critical findings (re-checked by deploy).
- [ ] Owner production authorization recorded (OA-10).
- [ ] Manual RDS snapshot `pre-<sha>` taken.
- [ ] Change window agreed; operator contacts informed.

## Steps
1. Actions → `deploy` → environment `prod`, sha `<sha>` → reviewer approves.
2. The pipeline runs: resolve digest → record previous task definition → migrate (exit 0) → API roll → worker roll → `verify-integrity` (exit 0) → web publish → smoke.
3. Watch the CloudWatch dashboard for 30 minutes: 5xx, `gds_error`, RDS CPU and connections.
4. Manual checks: log in, search, hold → book → ticket, and cancel in a test tenant.

## Abort / rollback
- Fails before the API roll: nothing changed for users; fix and redeploy.
- Fails after the roll, or alarms fire: run `rollback.yml` to the previous SHA (see `DEPLOYMENT_ROLLBACK_CERTIFICATION.md`).
- Data issue: follow `BACKUP_AND_DISASTER_RECOVERY_RUNBOOK.md`.

## Post-deploy
Record the SHA, digest, time, approver and result in `PRODUCTION_RELEASE_ACCEPTANCE_REPORT.md`.
