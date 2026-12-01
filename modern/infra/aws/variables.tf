variable "region" {
  type    = string
  default = "ap-south-1" # Mumbai — Indian data residency for passenger PII (confirm with legal, B-LEGAL)
}

variable "env" {
  type = string
  validation {
    condition     = contains(["dev", "qa", "staging", "prod"], var.env)
    error_message = "env must be dev, qa, staging or prod."
  }
}

# ---------------------------------------------------------------- safety (staging must never touch real partners/passengers)
variable "external_delivery_enabled" {
  type        = bool
  default     = false
  description = "Sets Safety:ExternalDelivery. false = no OTA inventory publication, no WhatsApp/Meta calls (fail-closed). Only prod, after partner certification and explicit release approval, may set true."
  validation {
    condition     = !var.external_delivery_enabled || var.env == "prod"
    error_message = "external_delivery_enabled may only be true in prod."
  }
}

variable "private_access_cidrs" {
  type        = list(string)
  default     = []
  description = "Non-prod: only these CIDRs (office/VPN) reach the ALB and CloudFront (WAF allow-list). Empty in non-prod = nobody (deny all)."
}

# ---------------------------------------------------------------- frontend (S3 + CloudFront, same-origin /api via ALB)
variable "app_domain_name" {
  type        = string
  description = "Browser hostname for the React app, e.g. gds.staging.example.com"
}

variable "cloudfront_certificate_arn" {
  type        = string
  description = "ACM certificate in us-east-1 for app_domain_name (CloudFront requirement)"
}

# ---------------------------------------------------------------- CI/CD + cost
variable "github_repository" {
  type        = string
  default     = "Prajwal-sajan/GDS"
  description = "owner/repo allowed to assume the deploy role via GitHub OIDC"
}

variable "create_github_oidc_provider" {
  type        = bool
  default     = true
  description = "false when the account already has token.actions.githubusercontent.com (one per account)"
}

variable "monthly_budget_usd" {
  type        = number
  description = "AWS Budgets limit for this environment; alerts at 50/80/100% actual and 100% forecast"
}

variable "worker_tasks" {
  type        = number
  default     = 1
  description = "Background workers (outbox dispatcher, hold-expiry sweeper, route-block releaser). >1 is safe (leases/SKIP LOCKED, tested)."
}

variable "vpc_cidr" {
  type    = string
  default = "10.40.0.0/16"
}

variable "domain_name" {
  type        = string
  description = "Public API hostname, e.g. gds-api.example.com"
}

variable "acm_certificate_arn" {
  type        = string
  description = "ACM certificate (same region) for domain_name"
}

variable "image_tag" {
  type        = string
  description = "Immutable image tag (git SHA) to deploy from the ECR repository"
}

variable "api_cpu" {
  type    = number
  default = 1024
}

variable "api_memory" {
  type    = number
  default = 2048
}

variable "api_min_tasks" {
  type    = number
  default = 2
}

variable "api_max_tasks" {
  type    = number
  default = 6
}

variable "db_instance_class" {
  type    = string
  default = "db.t4g.large"
}

variable "db_allocated_storage_gb" {
  type    = number
  default = 100
}

variable "db_backup_retention_days" {
  type    = number
  default = 14
}

variable "redis_node_type" {
  type    = string
  default = "cache.t4g.small"
}

variable "redbus_allowed_ips" {
  type        = list(string)
  default     = []
  description = "RedBus source IPs (from RedBus onboarding, A-xx). Empty = no IP restriction (shared secret still required)."
}

variable "redbus_tenant_code" {
  type    = string
  default = "demo"
}

variable "alarm_email" {
  type        = string
  description = "On-call address subscribed to the alarm SNS topic"
}

variable "otlp_endpoint" {
  type        = string
  default     = ""
  description = "OTLP collector endpoint (e.g. ADOT sidecar http://localhost:4317). Empty disables OTLP export."
}
