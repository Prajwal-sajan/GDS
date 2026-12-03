# Monitoring and Alerting Guide

Defined in `modules/gds-environment/operations.tf`; the dashboard URL is a Terraform output (`dashboard_url`). Alarms go to SNS → `alarm_email` (owner subscribes and confirms).

## Signals
- Logs: JSON console → CloudWatch `/ecs/journeyos-<env>`. Business errors are logged as `gds_error {Code} {Status} {Route}`.
- Health: `/health/live`, `/health/ready` (reports `postgres`, `redis`, `degraded`).
- Build identity: `GDS_BUILD_SHA` in the health payload.

## Alarms
| Alarm | Meaning | First action |
|---|---|---|
| ALB 5xx / target 5xx | API failing | check logs for `gds_error INTERNAL`; consider rollback |
| Unhealthy targets | tasks failing health | ECS events; DB/Redis reachability |
| ECS CPU / memory high | saturation | autoscaling should act; check max count |
| RDS CPU / free storage / memory / connections | DB pressure | slow queries; scale instance class |
| Redis CPU / memory | cache pressure | evictions; scale node |
| `gds-errors` STORE_UNAVAILABLE | DB/Redis outage seen by users | RDS/ElastiCache status |
| HOLD_INCONSISTENT | seat hold inconsistency | run `verify-integrity`; escalate |
| CONFLICT / SEAT_UNAVAILABLE / HOLD_EXPIRED spikes | contention or abuse | WAF metrics, traffic origin |
| Financial / RedBus route 5xx | money or partner path failing | stop the partner channel if needed |
| `outbound_blocked` | outbound send was blocked (prod threshold 1) | check ExternalDelivery config |
| AWS Budget | spend over threshold | review cost explorer |

## Routine checks
- Daily: dashboard review; failed outbox count (`verify-integrity` facts).
- Weekly: WAF blocked requests; ECR findings.
- Monthly: restore drill (`scripts/restore-drill.sh`).
