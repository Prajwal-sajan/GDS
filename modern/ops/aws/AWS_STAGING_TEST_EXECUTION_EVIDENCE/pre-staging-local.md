# Pre-staging Local Evidence (not AWS evidence)

Commit base `6e69455` + uncommitted hardening changes. All results below were measured locally; none are from AWS.

| Check | Result |
|---|---|
| Terraform fmt + validate (bootstrap, staging, prod) | pass |
| actionlint (all workflows) | pass |
| Backend build | 0 errors |
| Backend test suite | 180/180 passed (2 m 35 s) |
| Runtime DB role (`app-role-check.sql`) | reads/advisory lock OK; not superuser; CREATE, DROP and migration-history DELETE denied |
| Image: user | uid 1654 (non-root) |
| Image: read-only rootfs + tmpfs /tmp | started OK |
| Image: `/health/ready` without Redis | 200, `{"postgres":true,"redis":false,"degraded":true}` |
| Image: SIGTERM | stopped in 1 s, exit 0, graceful-shutdown log |
| Image: logs | JSON |
| Image: revision label | matches commit |
| `verify-integrity` on certification DB | 0 violations, exit 0 |
| Restore drill | `RESTORE_VERIFIED` (59 tables, 6,149 bookings, fare sum 12,147,685.20 identical) |
| `staging-acceptance.ps1` | script parses; not executed (no staging) |

AWS staging evidence will be written by `modern/scripts/staging-acceptance.ps1` to `<sha>/summary.json`.
