# PRODUCTION root (apply ONLY with explicit release authorization). State: s3://journeyos-tfstate-<account>/journeyos/prod/terraform.tfstate (backend.hcl).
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
variable "private_access_cidrs" {
  type    = list(string)
  default = [] # production is public
}
variable "external_delivery_enabled" {
  type    = bool
  default = false
}
variable "redbus_allowed_ips" {
  type    = list(string)
  default = []
}
variable "monthly_budget_usd" {
  type    = number
  default = 900
}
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
  default_tags { tags = { Project = "journeyos-gds", Environment = "prod", ManagedBy = "terraform" } }
}

provider "aws" {
  alias  = "use1"
  region = "us-east-1"
  default_tags { tags = { Project = "journeyos-gds", Environment = "prod", ManagedBy = "terraform" } }
}

module "gds" {
  source    = "../../modules/gds-environment"
  providers = { aws = aws, aws.use1 = aws.use1 }

  env                       = "prod"
  region                    = var.region
  external_delivery_enabled = var.external_delivery_enabled # false until partner certification + written go-live approval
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

  # Pilot sizing (<= 60 buses, see AWS_CAPACITY_AND_SCALING_PLAN.md). Scale by changing these values in a reviewed PR.
  high_availability        = true # Multi-AZ RDS, Redis replica + failover, NAT per AZ
  api_cpu                  = 1024
  api_memory               = 2048
  api_min_tasks            = 2
  api_max_tasks            = 6
  worker_tasks             = 1
  db_instance_class        = "db.t4g.large"
  db_allocated_storage_gb  = 100
  db_backup_retention_days = 35
  db_pool_size             = 40
  redis_node_type          = "cache.t4g.small"
  redbus_allowed_ips       = var.redbus_allowed_ips
  monthly_budget_usd       = var.monthly_budget_usd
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
