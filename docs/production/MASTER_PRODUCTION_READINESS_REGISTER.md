# JourneyOS GDS — Master Production Readiness Register

Persistent backlog. **Continue from here in every session; do not restart the investigation.**

- Branch: `hardening/production-readiness` (from `modernization/react-dotnet-postgres` @ `d2465aa`)
- Baseline (2026-11-30): backend unit/integration tests 74/74 against real Postgres + Redis (Testcontainers fixture); parity specs 20/20; full-sweep 39/39; `redbus-smoke` ALL PASSED; `redbus-conformance` ALL CONFORMANT.
- Pre-existing uncommitted changes: regenerated parity screenshots under `docs/modernization/qa/parity/**` and RedBus .docx copies — **user-owned, intentionally not committed by hardening work.**
- Current release decision: **NOT READY** (see §5). Not "READY FOR STAGING" yet because performance, backup/restore, CI gates and payment gateway are unverified.

Statuses: NOT INVESTIGATED · MISSING · PARTIAL · IMPLEMENTED-UNVERIFIED · VERIFIED · FAILED · EXTERNALLY BLOCKED · N/A.
Severity: P0–P4.

## 1. Verification commands

| What | Command (pwsh) |
|---|---|
| Backend tests | `cd modern/backend; $env:JOURNEYOS_LEGACY_DB='D:\GDS\data\db.json'; dotnet test tests/JourneyOS.Tests --artifacts-path $env:TEMP\jos-test-artifacts` |
| Parity + backend | `modern/e2e/run-verify.ps1` |
| RedBus lifecycle | `pwsh modern/scripts/redbus-smoke.ps1` (API on :5080) |
| RedBus field/type contract | `node modern/scripts/redbus-conformance.mjs` |
| RedBus timing propagation | `pwsh modern/scripts/redbus-timing-check.ps1 -Doj <date> -TripId <tripId> -InventoryId <invId>` |
| Health | `GET /health/live`, `GET /health/ready` (postgres/redis) |

## 2. Production invariants (§20 of mandate)

| # | Invariant | Status | Evidence / mechanism |
|---|---|---|---|
| 1 | No overlapping sale of one seat | **VERIFIED** | DB `EXCLUDE USING gist (trip_id =, coach_seat_id =, segment &&) WHERE is_active` (migration `InitialGdsSchema`); tests `Concurrent_blocks_on_same_seat_allow_exactly_one_winner`, `Same_seat_is_sold_on_non_overlapping_segments_only` |
| 2 | No confirm without valid payment/credit | PARTIAL | OTA/counter confirm verified; online gateway payment flow not present → see B-PAY |
| 3 | Payment/booking failure ≠ silent loss | PARTIAL | `Crash_during_confirm_commits_nothing…`, `Client_timeout_during_confirm…`; gateway webhooks N/A until gateway exists |
| 4 | Refund ≤ refundable | **VERIFIED** | DB `ck_booking_passengers_refund` (charge+refund ≤ fare, both ≥ 0); `FinancialPropertyTests`, `FinancialConstraintTests`, `Partial_then_full_cancellation…` |
| 5 | Duplicate requests ≠ duplicates | VERIFIED (booking) / PARTIAL (refund, ledger) | unique `HoldId` on bookings, `Confirm_is_idempotent…`; outbox dedup partial unique index |
| 6 | Tenant isolation | **VERIFIED** (admin API) | global query filters; `TenantIsolationTests` (3 tests), `Admin_requires_key_and_is_tenant_scoped`. RedBus inbound is single-tenant by config (`RedBus:TenantCode`). |
| 7 | Historical prices immutable | VERIFIED | `Fare_update_is_visible_to_redbus_immediately_and_existing_hold_keeps_its_quote`; `BookingFinance` snapshot row (unique per booking) |
| 8 | Financial totals reconcile | PARTIAL | `Accounts_sales_totals_match_bookings…`, `Reports_reflect_new_bookings…`; no double-entry ledger → H-08 (P1) |
| 9 | Manifest = confirmed inventory | VERIFIED | `ManifestConsistencyTests`: book→shift to another service→partial cancel→full cancel, trip sheet == active Booked allocations == seat map on source and target; global check over the whole dataset (imported + test) finds 0 mismatches |
| 10 | Vehicle replacement never drops pax | VERIFIED (scope-limited) | `Bus_change_requires_identical_coach_layout`, `Coach_change_is_a_no_op…refused when blocked seats are missing`. Different-layout relocation is **MISSING** (H-10) |
| 11 | Trip cancellation controlled | VERIFIED | `Bus_cancellation_refunds_all_and_enqueues_documented_callbacks`, `Operator_cancel_refunds_in_full…` |
| 12 | Integration failure ≠ internal corruption | VERIFIED | transactional outbox; `Disabled_provider_never_sends…`, `Ambiguous_bus_cancellation_is_blocked_and_5xx_is_retried`, `Ack_body_marks_acknowledged…` |
| 13 | Redis failure ≠ inventory corruption | VERIFIED | `Redis_outage_degrades_to_postgres_without_errors`; Postgres is sole seat authority |
| 14 | Unauthorized users can't change fares/payments/refunds | **VERIFIED** | `AuthorizationMatrixTests` (all mutating admin endpoints, viewer + agent), `Admin_cannot_escalate_to_owner…`, ledger visible only to own agent |
| 15 | Migrations don't discard data | IMPLEMENTED-UNVERIFIED | EF migrations; upgrade-from-previous-schema test missing → H-12 |
| 16 | Restart ≠ duplicate transactions | VERIFIED (confirm, outbox) | `FOR UPDATE SKIP LOCKED` dispatcher, unique hold id |
| 17 | Notification failure ≠ booking failure | VERIFIED | notifications recorded as `delivery_verified=false` records outside booking txn (`Calls_chats_and_rating_replies_are_records_not_deliveries`) |
| 18 | Critical actions audited | VERIFIED | Domain `AuditLogs` rows on ops/schedule/fare/cancel/IAM; `AuditTrailMiddleware` safety net records `HTTP_{METHOD}` (actor, route pattern, path, status, correlation id; no body) for any successful mutating `/api/admin` call that wrote no domain row. `AuditCoverageTests` (3) |
| 19 | Displayed values from authoritative data | VERIFIED (parity suites, no-fake-data rule) | parity specs + `Branding_about_and_whatsapp_report_real_state_only` |
| 20 | No unvalidated pricing auto-publishes | VERIFIED (by absence) | no dynamic pricing engine wired; fare changes are explicit operator actions |

## 3. Module register

| ID | Module | Status | Gaps | Sev | Next action |
|---|---|---|---|---|---|
| M-01 | Tenant/operator | PARTIAL | single-tenant RedBus mapping (`RedBus:TenantCode`); no tenant onboarding/suspension API | P1 | H-03, H-13 |
| M-02 | Routes/geography | VERIFIED (core) | route versioning for history relies on per-trip snapshot/overrides | P2 | doc in state machines |
| M-03 | Fleet/coach | PARTIAL | permit/insurance expiry alerts unverified | P2 | — |
| M-04 | Schedules/trips | VERIFIED (core) | trip-generation idempotency: unique (route_id, travel_date) ✔ | — | — |
| M-05 | Seat inventory | **VERIFIED** | gist exclusion + concurrency test | — | add multi-instance load test (H-11) |
| M-06 | Reservation/ticketing | PARTIAL | website/mobile channel N/A in repo; invoice PDF unverified | P2 | — |
| M-07 | Fares | VERIFIED (core) | single `FareCalculator`; seat/day rules; snapshot | — | property tests H-07 |
| M-08 | Cancellation/refund | PARTIAL | refund *execution* to payment rail absent (records only) | P1 | B-PAY |
| M-09 | Payments | **EXTERNALLY BLOCKED** | no gateway (UPI/card) integration or webhook in repo | P0 for online sales | B-PAY |
| M-10 | Agents/counters | VERIFIED (credit limit) | prepaid wallet top-up model not present (legacy has credit only) | P3 | — |
| M-11 | Trip operations | VERIFIED | delay now shifts stages + publishes (this session) | — | — |
| M-12 | Vehicle replacement | VERIFIED (same layout; different layout refused safely) | per-departure different-layout override not built; shift workflow available | P2 | H-10 |
| M-13 | CRM | VERIFIED (core) | phone masking for read-only roles tested | — | — |
| M-14 | Staff/drivers | VERIFIED (core) | shift-conflict rule unverified | P3 | — |
| M-15 | Accounts/ledger | PARTIAL | no balanced double-entry ledger | P1 | H-08 |
| M-16 | OTA invoice verifier | VERIFIED (core) | PDF parse + reconciliation + duplicate import tests | — | — |
| M-17 | Reports | VERIFIED (parity) | large-dataset perf unmeasured | P2 | H-11 |
| M-18 | Settings | VERIFIED (parity + backend) | — | — | — |
| M-19 | RedBus integration | **CONTRACT-TESTED** (not sandbox/partner certified) | A-01..A-16 open | — | B-RB |
| M-20 | Security | PARTIAL | headers, correlation id, authz matrix, tenant isolation, dependency + secret + image scans, trusted-proxy client IP; MFA for owners/admins not implemented | P1 | H-04, H-14 |
| M-21 | Observability | IMPLEMENTED | correlation id, health/ready, OTel metrics+traces, alert rules; dashboards/paging need infra | P2 | H-15, H-17 |
| M-22 | Infra/CI/DR | IMPLEMENTED-UNDEPLOYED | CI gates, Terraform (validated, not applied), local restore drill; RDS PITR drill + staging deploy need B-AWS | P1 | H-16..H-18 |

## 4. Hardening backlog (ordered)

| ID | Item | Status |
|---|---|---|
| H-01 | RedBus projections/cutoffs use effective per-trip timetable; UPDATE_SERVICE on delay/stop edits | **DONE** `d2465aa` + test `Delay_and_stop_override_reach_redbus_times_and_enqueue_update_service` |
| H-02 | Correlation id + OWASP secure headers | **DONE** `d1c4f75` + test `Responses_carry_correlation_id_and_security_headers` |
| H-03 | Two-tenant adversarial isolation suite | **DONE** — `TenantIsolationTests`: other-tenant OWNER key against 30 demo GET routes + 30 mutating routes by id/PNR/phone → no data returned, no write accepted, demo rows byte-identical after; cross-tenant login refused (with control). Static review: all 15 non-`ITenantOwned` child tables are only reached via tenant-filtered parents; raw SQL carries `tenant_id`; cache keys `t:{tenant}:…`. **Finding F-02 (P3, fixed):** CRM notes accepted for any phone (orphan/foreign) — now 404 unless the phone is a customer of the tenant. |
| H-04 | Role × mutating-endpoint authorization matrix | **DONE** — `AuthorizationMatrixTests` discovers every registered POST/PUT/PATCH/DELETE under `/api/admin` at runtime (new endpoints are covered automatically); viewer and agent sessions get 401/403 on all of them except a documented self-service allow-list; owner control proves the harness reaches handlers. **Finding F-03 (P2, functional):** agents cannot self-sell via `/bookings/counter` (staff book on their behalf); legacy agent self-booking portal not ported → H-20. |
| H-20 | Agent self-service booking (agent may sell only as itself, agent_credit only, own ledger) | **DONE (API)** — `POST/GET /api/admin/agent/bookings` under policy `agent.self` (role agent + session phone claim). Input contract has no channel/agent/payment fields; server forces `agent`/caller phone/`agent_credit`, so credit-limit row lock (H-03) applies. `Agent_self_service_sells_only_as_itself_on_own_credit` proves impersonation/cash fields are ignored, ledger lands only on the caller, list is own-only, staff/viewer refused, agent still refused on `/bookings/counter`. Matrix keeps it enforced for viewer. Suite 99/99. Gap: no agent seat-map/search UI yet (agents use public search); frontend portal not built. |
| H-05 | Audit-coverage check for all mutating endpoints | DONE — safety-net middleware + tests; fallback failure logs `AUDIT_FALLBACK_FAILED` (does not fail the committed request; not transactional with the business change) |
| H-06 | Concurrent agent wallet / credit-limit overdraw test + DB guard | **DONE** — agent row `FOR UPDATE` inside confirm txn, outstanding = ledger balance; refused holds released. Test `Concurrent_agent_credit_sales_cannot_exceed_credit_limit_and_refused_seats_are_released` (4 parallel sales → 1 OK, 3 × 409). **Decision D-01:** null/0 limit = unlimited (legacy never enforced; preserves existing agents). **Finding F-01:** imported agent 9444444441 is already over limit (outstanding ₹20,092.89 > ₹20,000) and will now be refused credit sales until settled — operator to confirm. |
| H-07 | Property tests: fare rounding, refund ≤ paid | **DONE** — `FinancialPropertyTests` (20k generated cases each: refund split paisa-exact & bounded incl. invalid pct; slab policy vs independent oracle; GST half-away-from-zero) + `FinancialConstraintTests` (Postgres rejects over-refund, negative payment/refund, slab >100%). Migration `FinancialInvariantChecks` adds 4 CHECK constraints (additive; dev DB verified clean before apply). `CancellationPolicy.Split` is now the single refund formula; charge % clamped. Segment overlap is already DB-enforced (gist EXCLUDE). |
| H-08 | Balanced ledger (journal + lines, sum=0 check constraint) for sale/refund/commission | TODO (design decision needed on accounting scope) |
| H-09 | Manifest consistency after shift/cancel/partial cancel | DONE — note: partially-cancelled tickets cannot be shifted (`409 Only confirmed tickets can be shifted`); confirm this is the intended product rule |
| H-10 | Different-layout vehicle replacement with explicit conflict resolution | SAFE-BY-REFUSAL (verified) + DECISION NEEDED — a bus with another layout is refused on both assignment paths (`COACH_MISMATCH` / Update tab 409) with zero change to assignments or allocations (`Bus_change_requires_identical_coach_layout`, now deterministic). Supported workflows: (a) route-wide coach change with seat remap, refused when any sold/held/blocked seat or fare rule is missing in the new layout (`RouteEditTests`); (b) single departure: move passengers seat-by-seat to a service with the other layout via `shift-to` (`ManifestConsistencyTests`). NOT built: per-departure layout override (would need per-trip seat map, OTA layout re-publish and seat-mapping UI) — product decision whether (b) is sufficient |
| H-11 | k6/NBomber load test: search/hold/confirm P50/P95/P99 + correctness check | DONE (local, single dev box, Development build) — `modern/scripts/load-test.mjs`, evidence `docs/production/evidence/load-test.json`. Read: 32 workers × 30 s, 1,366 req/s, 40,991 requests, 0 errors; search P50/P95/P99 = 21.8/32.1/44.3 ms, seatlayout 22.7/32.9/43.7 ms. Same-seat race 40 contenders → exactly 1 block, 39 `SEAT_UNAVAILABLE`, 0 5xx; P99 1.22 s (serialised trip lock — acceptable, revisit if hot-trip contention matters); 10 concurrent confirms → 1 PNR. 12 concurrent distinct-seat sales: block P95 451 ms, confirm P95 437 ms, all cancelled. Post-run DB: 0 overlapping allocations, 0 orphan passengers. NOT a production capacity figure: needs re-run on staging infra (H-17) with Release build and RedBus-agreed SLAs |
| H-12 | Migration upgrade test from previous schema snapshot | DONE — `MigrationUpgradeTests`: empty→head, legacy import, head→head-1→head with row counts unchanged on 9 core tables, idempotent re-migrate, `HasPendingModelChanges()==false` |
| H-13 | Tenant onboarding/suspension API | DONE — `TenantAdminService` via server CLI only (`tenant-create`, `tenant-suspend`, `tenant-resume`; no HTTP surface because no platform-operator role exists). Create = empty tenant + first owner + one-time invite (transactional). Suspend = 403 `TENANT_SUSPENDED` on admin API (keys and sessions) and RedBus inbound, login/activation refused with generic error, all sessions revoked, audited. Additive migration `TenantLifecycle`. `TenantLifecycleTests` (2). Open: outbox keeps delivering already-queued OTA callbacks for a suspended tenant (intentional — they describe real past changes); tenant data export/deletion (offboarding) not implemented |
| H-14 | `dotnet list package --vulnerable`, `npm audit` in CI | DONE — NuGet: 0 vulnerable (incl. transitive). npm: 4 dev-toolchain advisories (vite/esbuild dev server GHSA-67mh-4wv8-2f99, playwright GHSA-7mvr-c777-76hp) fixed by vite ~6.4.1, @playwright/test ~1.55.1 → 0; build verified. Run `npx playwright install` locally for the new browser build. Both gates enforced in CI |
| H-15 | Metrics (OpenTelemetry) + alert definitions | DONE — OTel metrics (ASP.NET Core, HttpClient, runtime, meter `JourneyOS.Gds`: holds, confirms, fare, cancellations, errors by code, outbox outcomes, audit-fallback failures; low-cardinality labels only) + traces (ASP.NET Core, HttpClient, Npgsql). OTLP export when `OTEL_EXPORTER_OTLP_ENDPOINT` set; `/metrics` only when `Observability:Prometheus=true` and authenticated (viewer+). `modern/ops/alerts/gds-alerts.yml`: 11 rules, `promtool check rules` SUCCESS. `MetricsTests`. Prometheus exporter package is pre-release (1.21.0-beta.1) — prefer OTLP in production. Dashboards + on-call routing pending infra (H-17) |
| H-16 | GitHub Actions: build, test (Testcontainers), tsc, parity gate | DONE (not yet run on GitHub — branch not pushed) — `.github/workflows/modern-ci.yml`: least-privilege `contents: read`, concurrency, NuGet vuln gate, nullable-deref warnings as errors (found+fixed a real CS8602 in `/schedules-deleted`), Testcontainers suite with TRX artifact, `npm audit --audit-level=high`, `tsc -b && vite build`, secret-pattern scan. Visual parity gate stays in the per-screen workflows |
| H-17 | AWS IaC (ECS Fargate, RDS Multi-AZ, ElastiCache, Secrets Manager) — **no resource creation without authorization** | WRITTEN + VALIDATED OFFLINE, NOT APPLIED — `modern/infra/aws` (Terraform, ap-south-1): 3-AZ VPC (public/app/isolated data), SG-to-SG rules, VPC flow logs; KMS (rotation); RDS PostgreSQL 17 Multi-AZ, encrypted, force_ssl, PITR 14 d, deletion protection, Performance Insights; ElastiCache Redis 7 TLS+AUTH Multi-AZ; Secrets Manager (connection strings, RedBus secret, admin key, WA/OTA keys — last four set out-of-band); ECR immutable + scan on push; ECS Fargate (non-root, read-only root FS, circuit-breaker rollback, CPU autoscaling) + one-off `migrate` task; ALB TLS 1.3 policy, HTTP→HTTPS, drop invalid headers; WAF (AWS common rules + IP rate); SNS + 7 CloudWatch alarms. `terraform fmt -check` + `validate`: Success. CI job `infra-validate` (offline). No plan/apply run; state backend commented out. **Defects found and fixed while preparing it:** (1) `.dockerignore` missing → container build failed (host `obj/` overwrote restore) — fixed, image builds; (2) no forwarded-header handling → behind ALB the RedBus IP allow-list would reject RedBus and all clients would share one login rate-limit bucket — fixed with trusted-proxy-only `X-Forwarded-For` (`Network:TrustedProxies`) + IPv4-mapped normalisation, `ForwardedHeadersTests`. Image smoke-tested read-only/non-root (uid 1654): ready 200, RedBus 401 without key / 200 with key. CI `container` job adds Trivy HIGH/CRITICAL gate (not yet run) |
| H-18 | Backup/restore drill on local Postgres (pg_dump → restore → invariants) | DONE (local) — `modern/scripts/backup-restore-drill.ps1`; 59 tables identical, 26 migrations, 105 constraints validated, 0 invariant violations; dump 0.6 s / 0.7 MB, restore 1.0 s (`docs/production/evidence/backup-restore-drill.json`). AWS RDS PITR drill still required after H-17 authorization |
| H-19 | RedBus: operator-side boarding change on redbus booking → callback (needs RedBus confirmation) | BLOCKED B-RB |

## 5. External blockers

| ID | Blocker | Owner |
|---|---|---|
| B-RB | RedBus answers on ambiguity register A-01..A-16 (auth, callback URL, RedBus PNR, tentativerelease transport), sandbox credentials, certification | RedBus / operator |
| B-PAY | Choice of payment gateway (Razorpay/PayU/Cashfree…), merchant credentials, webhook secret; PCI scope follows choice (hosted checkout ⇒ SAQ-A) | Operator |
| B-AWS | AWS account, budget approval, domain/TLS | Operator |
| B-LEGAL | GST e-invoicing applicability (turnover threshold), DPDP Act 2023 notices/consent text | Operator's CA/counsel |
| B-UAT | Operator UAT sign-off | Operator |

## 6. Session log

- 2026-11-30 — Baseline established; H-01, H-02 implemented and tested. Register created.
- 2026-11-30 — H-06: agent credit limit enforced atomically (was stored but never checked — P1). Backend 77/77.
- 2026-11-30 — H-03: tenant isolation suite + CRM note guard. Backend 80/80.
- 2026-11-30 — H-04: runtime-discovered authorization matrix. Backend 83/83.
- 2026-11-30 — H-07: financial property tests + DB CHECK constraints (migration applied to dev). Backend 87/87; redbus-smoke ALL PASSED.
- 2026-11-30 — H-05: audit safety net (`AuditTrailMiddleware`, `GdsDbContext.AuditRowsWritten`). Backend 90/90.
- 2026-11-30 — H-09: manifest consistency tests (flow + global). Backend 92/92.
- 2026-11-30 — H-12: migration roll-back/forward on populated DB + snapshot drift check. Backend 94/94.
- 2026-11-30 — H-18: local backup/restore drill PASSED.
- 2026-11-30 — H-14 + H-16: dependency scans clean, CI hardened.
- 2026-11-30 — H-11: local load + race test PASSED; EF1002 raw-SQL warning reviewed (constant allow-list, false positive) and annotated.
- 2026-11-30 — H-15: OpenTelemetry + 11 alert rules (promtool OK). Backend 95/95.
- 2026-11-30 — H-13: tenant create/suspend/resume (CLI) + enforcement. Backend 97/97; migration applied to dev.
- 2026-11-30 — H-10: different-layout refusal verified on both paths; per-departure override deferred to product decision.
- 2026-11-30 — H-17: Terraform written + validated offline (not applied); fixed broken container build and missing forwarded-header handling.
