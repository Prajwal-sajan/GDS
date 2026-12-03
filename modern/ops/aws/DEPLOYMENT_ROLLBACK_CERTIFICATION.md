# Deployment Rollback Certification

**Status: designed and statically verified; not executed on AWS.**

## Mechanism (`.github/workflows/rollback.yml`)
- Input: environment + target SHA (or "previous", recorded by `deploy.yml` before each roll).
- Resolves the image **digest** for `sha-<sha>`, registers task definitions, rolls API then worker, waits for stable services, smoke-checks `GDS_BUILD_SHA`.
- Web: repoints S3 `current` to `releases/<sha>` and invalidates CloudFront.
- Does **not** run migrations or down-migrations; correctness relies on the expand-only rule (see `DATABASE_MIGRATION_RUNBOOK.md`).
- ECS deployment circuit breaker with automatic rollback is also enabled on services.

## Certification criteria (to complete on staging)
| # | Test | Result |
|---|---|---|
| R1 | Deploy A, deploy B, rollback to A; health reports SHA A | pending AWS |
| R2 | Bad image (failing health) → circuit breaker restores the previous version | pending AWS |
| R3 | Bookings created on B are readable on A; `verify-integrity` exit 0 | pending AWS |
| R4 | Web bundle reverted; deep link works | pending AWS |
| R5 | Time to roll back < 10 min | pending AWS |

Local: graceful shutdown (1 s, exit 0) and readiness behaviour are verified on the hardened image.
