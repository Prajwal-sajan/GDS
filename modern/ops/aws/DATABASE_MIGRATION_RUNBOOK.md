# Database Migration Runbook

## Model
- EF Core migrations run **only** in the one-off ECS task `migrate` (command override `migrate`), using the `postgres-migrate` secret (owner role).
- `migrate` also creates/rotates the DML-only runtime role `journeyos_app` (`AppDatabaseRole.cs`). API/worker never hold DDL rights.
- `deploy.yml` order: migrate (must exit 0) → API roll → worker roll → `verify-integrity` (must exit 0) → web publish → smoke.

## Rules
1. Migrations must be **expand-only** within a release (add columns/tables, nullable or defaulted). Drops/renames go in a later release after code stops using them (expand → migrate → contract).
2. Every migration is tested by the backend suite against a fresh Postgres 17 (`modern-ci`).
3. Rollback (`rollback.yml`) never runs down-migrations; the previous image must be compatible with the current schema (guaranteed by rule 1).

## Pre-migration (prod)
1. Confirm the staging acceptance run for the same SHA is green.
2. Take a manual RDS snapshot: `aws rds create-db-snapshot --db-instance-identifier journeyos-prod --db-snapshot-identifier pre-<sha>`.
3. Note the latest restorable time (PITR).

## Execution / verification
- Watch the `migrate` task logs in `/ecs/journeyos-<env>`; exit code ≠ 0 stops the deploy before any service change.
- Post-deploy: `verify-integrity` checks overlapping seat allocations, orphan passengers, duplicate PNRs, negative totals, outbox backlog (exit 3 on violation).
- Runtime role check: `modern/qa/scripts/app-role-check.sql` (verified locally: CREATE/DROP/history DELETE denied).

## Failed migration
- Transactional migration failed → no schema change; fix forward.
- Partial/non-transactional failure → stop deploys, restore from `pre-<sha>` snapshot or PITR into a new instance per the backup runbook, repoint the secret.
