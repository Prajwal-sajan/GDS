# JourneyOS GDS — Final Production Readiness Report

**Branch:** `hardening/production-readiness`. It has not been pushed and nothing has been deployed. All evidence is reproducible from this branch.

## Decision
**NOT READY for production.**
**READY FOR CONTROLLED STAGING / UAT**, once the external prerequisites below are supplied.

> **Superseded in part by the [Independent Adversarial Audit](INDEPENDENT_AUDIT_REPORT.md) (2026-12-01).** That audit disproved the claim
> below that the internal backlog was closed. It found 6 defects, including 4 financial ones; 2 of those corrupted imported historical
> money (missing GST, unrecorded refunds), and there was 1 legacy regression (agents could not sell). All are fixed in `17caa10`; the
> suite is now **110/110**. Its release conditions apply in addition to this report.

The internal engineering backlog is closed except for items that need a business decision or a third party. The remaining blockers are external.

## Internal readiness (evidence)
| Area | Status | Evidence |
|---|---|---|
| Seat integrity / no double sale | Proven | concurrency tests; load test: seat race, exactly 1 winner (`evidence/load-test.json`) |
| Tenant isolation and lifecycle | Proven | isolation tests, `TenantLifecycleTests` (H-13) |
| Authorization | Proven | `AuthorizationMatrixTests` discovers every mutating admin endpoint at runtime (H-04, H-20) |
| Audit completeness | Proven | `AuditCoverageTests` (H-05) |
| Agent credit limits | Proven | concurrent-sale test (H-03); agent self-service (H-20) |
| Manifest / booking consistency | Proven | `ManifestConsistencyTests` (H-09) |
| Migrations | Proven | down/up migration on a populated DB; no pending model changes (H-12) |
| Backup / restore | Drilled | `evidence/backup-restore-drill.json` (H-18) |
| Performance | Measured locally | 1,366 rps; search P95 32 ms (H-11). Needs a repeat on staging-sized infrastructure. |
| Observability | Built | OpenTelemetry metrics, `/metrics`, 11 alert rules checked with promtool (OK), [RUNBOOKS](RUNBOOKS.md) (H-15) |
| Supply chain / CI | Built | vulnerability gates, warnings as errors, secret scan, Trivy, `terraform validate` (H-14, H-16, H-17) |
| Container | Verified | read-only, non-root image; health checks and RedBus auth checked (H-17) |
| Test suite | **99/99 pass** | real Postgres and Redis via Testcontainers |

## Open internal items (decision needed)
- **H-08 balanced double-entry ledger.** The accounting scope must be defined. Today the totals reconcile through reports, but there is no journal and the sum=0 check constraint is not in place.
- **H-10 per-departure coach-layout override.** Today a bus change is refused unless the layout is identical (safe by refusal).
- **Shift of partially cancelled tickets.** Today only fully confirmed tickets can be shifted.
- **Agent 9444444441 is over its credit limit.** This is a data issue for accounts to resolve.
- **MFA for staff logins** is not implemented.
- **H-20 agent self-service** is implemented in the API only. The agent portal UI is not built.

## External blockers
| ID | Blocker | Owner |
|---|---|---|
| B-RB | RedBus certification and production credentials; H-19 boarding-change callback contract | RedBus / business |
| B-PAY | Payment gateway account and settlement reconciliation | business |
| B-AWS | AWS account, `terraform apply` authorization, remote state, DNS/TLS | business / infra |
| B-LEGAL | Terms, privacy, GST invoicing sign-off | legal / finance |
| B-UAT | Operator UAT on staging with real routes | business |

## Path to production
1. Resolve B-AWS, then apply the Terraform to **staging**.
2. Run the restore drill and the load test there.
3. Complete UAT (B-UAT).
4. Complete RedBus certification (B-RB).
5. Decide H-08 and MFA.
6. Hold a go/no-go review against this report and the [master register](MASTER_PRODUCTION_READINESS_REGISTER.md).
