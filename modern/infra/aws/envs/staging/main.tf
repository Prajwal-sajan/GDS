# STAGING root. State: s3://journeyos-tfstate-<account>/journeyos/staging/terraform.tfstate (backend.hcl).
#   terraform init -backend-config=backend.hcl
#   terraform plan -var-file=terraform.tfvars -var image_digest=sha256:... -var release_sha=<40-hex> -out plan.bin
# Sizing below is committed (reviewed in PRs); only owner-specific values live in the git-ignored terraform.tfvars.
terraform {
  required_version = ">= 1.10"
  required_providers {
    aws    = { source = "hashicorp/aws", version = "~> 5.80" }
    random = { source = "hashicorp/random", version = "~> 3.6" }
  }
  backend "s3" {}
}

variable "region" {
  type    = string
  default = "ap-south-1"
}
variable "ecr_repository_url" { type = string }
variable "github_oidc_provider_arn" { type = string }
variable "image_digest" { type = string }
variable "release_sha" { type = string }
variable "alarm_email" { type = string }
variable "private_access_cidrs" { type = list(string) }
variable "app_domain_name" {
  type    = string
  default = ""
}
variable "domain_name" {
  type    = string
  default = ""
}
variable "acm_certificate_arn" {
  type    = string
  default = ""
}
variable "cloudfront_certificate_arn" {
  type    = string
  default = ""
}

provider "aws" {
  region = var.region
  default_tags { tags = { Project = "journeyos-gds", Environment = "staging", ManagedBy = "terraform" } }
}

provider "aws" {
  alias  = "use1"
  region = "us-east-1"
  default_tags { tags = { Project = "journeyos-gds", Environment = "staging", ManagedBy = "terraform" } }
}

module "gds" {
  source    = "../../modules/gds-environment"
  providers = { aws = aws, aws.use1 = aws.use1 }

  env                       = "staging"
  region                    = var.region
  external_delivery_enabled = false # staging never reaches real OTAs, WhatsApp/Meta or passengers (fail-closed guard)
  private_access_cidrs      = var.private_access_cidrs
  alarm_email               = var.alarm_email
  ecr_repository_url        = var.ecr_repository_url
  github_oidc_provider_arn  = var.github_oidc_provider_arn
  image_digest              = var.image_digest
  release_sha               = var.release_sha

  # Domain optional: empty = https://<id>.cloudfront.net
  app_domain_name            = var.app_domain_name
  domain_name                = var.domain_name
  acm_certificate_arn        = var.acm_certificate_arn
  cloudfront_certificate_arn = var.cloudfront_certificate_arn

  # Cost-conscious: single-AZ RDS, single Redis node, one NAT; still 2 API tasks to exercise multi-instance behaviour.
  high_availability        = false
  api_cpu                  = 512
  api_memory               = 1024
  api_min_tasks            = 2
  api_max_tasks            = 3
  worker_tasks             = 1
  db_instance_class        = "db.t4g.micro" # free-tier eligible (750 h/month)
  db_allocated_storage_gb  = 20
  db_backup_retention_days = 1 # Free plan maximum; AWS Backup plan keeps daily snapshots
  db_pool_size             = 15 # micro max_connections ~87: 4 app tasks x 15 + migrate 5
  redis_node_type          = "cache.t4g.micro"
  monthly_budget_usd       = 100

  # Free-plan credit profile ($120 credits): no NAT (tasks get public IPv4, inbound only from the ALB SG; RDS/Redis stay
  # in the isolated data subnets), CloudFront WAF only (it enforces private access; the ALB only accepts CloudFront +
  # origin header). Restore both to true for prod-like staging.
  nat_gateway_enabled          = false
  regional_waf_enabled         = false
  cost_anomaly_monitor_enabled = false # account default "Default-Services-Monitor" already covers anomalies
}

output "app_url" { value = module.gds.app_url }
output "github_deploy_role_arn" { value = module.gds.github_deploy_role_arn }
output "web_bucket" { value = module.gds.web_bucket }
output "cloudfront_distribution_id" { value = module.gds.cloudfront_distribution_id }
output "ecs_cluster" { value = module.gds.ecs_cluster }
output "app_subnets" { value = join(",", module.gds.app_subnets) }
output "app_security_group" { value = module.gds.app_security_group }
output "dashboard_url" { value = module.gds.dashboard_url }
output "db_endpoint" { value = module.gds.db_endpoint }
