# Environment Configuration Guide

Status: configuration defined in code. **No AWS environment exists yet.**

## Environments
| Env | Terraform root | GitHub environments | HA | Purpose |
|---|---|---|---|---|
| local | `modern/docker-compose.yml` | – | no | dev / certification |
| staging | `modern/infra/aws/envs/staging` | `infra-staging-plan`, `infra-staging`, `staging`, `staging-acceptance` | single-AZ NAT, single-AZ RDS | pre-prod acceptance |
| prod | `modern/infra/aws/envs/prod` | `infra-prod-plan`, `infra-prod`, `prod`, `release` | Multi-AZ RDS, NAT per AZ | live |

## Runtime variables (set by Terraform in the task definition)
| Variable | Source | Notes |
|---|---|---|
| `GDS_ENVIRONMENT` | TF | `staging`/`prod` |
| `GDS_BUILD_SHA` | deploy.yml | verified by `accept.yml` and smoke |
| `ConnectionStrings__Postgres` | Secrets Manager `…/postgres` | runtime role `journeyos_app` (DML only) |
| `ConnectionStrings__Redis` | TF (ElastiCache TLS endpoint) | |
| `Realtime__RedisBackplane` | TF | `true` |
| `Network__ClientIpHeader` | TF | `CloudFront-Viewer-Address` |
| `RedBus__InboundSecret` | Secrets Manager | partner-provided (owner) |
| `OTA_RATINGS_CREDENTIAL_KEY` | Secrets Manager | 32 bytes, hex (64 chars) or base64 |
| `GDS_WA_ENCRYPTION_KEY` | Secrets Manager | 32 bytes, hex or base64 |
| `ExternalDelivery__Mode` | TF | `Disabled` until partner credentials approved |
| `Database__AppRole`, `Database__AppRolePassword` | migrate task only | creates/rotates the runtime role |

Generate keys: `openssl rand -hex 32`.

## Terraform inputs
Copy `envs/<env>/terraform.tfvars.example`; in CI, the content is the `TFVARS` environment secret. Pipeline-supplied: `image_digest`, `release_sha`. Optional: `domain_name`, `hosted_zone_id`, `alarm_email`.

## GitHub configuration (owner)
- Variables: `AWS_REGION`, `AWS_ACCOUNT_ID`, `ECR_REPOSITORY`.
- Per-environment: `AWS_ROLE_ARN` (from bootstrap outputs), `TFVARS` secret, required reviewers on `infra-prod`, `prod`, `release`, `staging-acceptance`.

## Rules
- No secrets in tfvars, images, or the repo (gitleaks + image grep + bundle grep enforce this).
- Staging never uses production data or partner production credentials.
