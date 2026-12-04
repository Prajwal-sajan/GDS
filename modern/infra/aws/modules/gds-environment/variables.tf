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
  default     = ""
  description = "Browser hostname for the React app, e.g. gds.staging.example.com. Empty = use the AWS-generated *.cloudfront.net HTTPS hostname (no domain purchase needed)."
}

variable "cloudfront_certificate_arn" {
  type        = string
  default     = ""
  description = "ACM certificate in us-east-1 for app_domain_name (CloudFront requirement). Required only with app_domain_name."
  validation {
    condition     = var.cloudfront_certificate_arn == "" || startswith(var.cloudfront_certificate_arn, "arn:aws:acm:us-east-1:")
    error_message = "CloudFront certificates must be issued in us-east-1."
  }
}

variable "high_availability" {
  type        = bool
  default     = null
  description = "Multi-AZ RDS, Redis replica with automatic failover, one NAT per AZ. null = prod only."
}

variable "ecr_repository_url" {
  type        = string
  description = "Shared release repository from the bootstrap stack (images are promoted between environments by digest)."
}

variable "image_digest" {
  type        = string
  description = "Image digest (sha256:...) of the verified release. Deployments never use mutable tags."
  validation {
    condition     = can(regex("^sha256:[a-f0-9]{64}$", var.image_digest))
    error_message = "image_digest must be sha256:<64 hex>."
  }
}

variable "release_sha" {
  type        = string
  description = "Git commit of the release (shown in Settings > About)."
  validation {
    condition     = can(regex("^[a-f0-9]{40}$", var.release_sha))
    error_message = "release_sha must be a full 40-character git SHA."
  }
}

# ---------------------------------------------------------------- CI/CD + cost
variable "github_repository" {
  type        = string
  default     = "Prajwal-sajan/GDS"
  description = "owner/repo allowed to assume the deploy role via GitHub OIDC"
}

variable "github_oidc_provider_arn" {
  type        = string
  description = "From the bootstrap stack (one provider per account)."
}

variable "cost_anomaly_monitor_enabled" {
  description = "AWS allows one SERVICE-dimension anomaly monitor per account; disable when the account default monitor already exists."
  type        = bool
  default     = true
}

variable "nat_gateway_enabled" {
  description = "true: tasks in private subnets behind NAT (prod). false: tasks get a public IPv4 in public subnets, inbound still only from the ALB SG (credit-saving staging; saves ~$33/month + data)."
  type        = bool
  default     = true
}

variable "regional_waf_enabled" {
  description = "Regional WAF on the ALB in addition to the CloudFront WAF. The ALB already accepts only CloudFront + the secret origin header."
  type        = bool
  default     = true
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
  default     = ""
  description = "ALB origin hostname (e.g. origin.gds.example.com) used with a custom domain. Empty = ALB AWS DNS name over HTTP, reachable only from CloudFront with the origin secret."
}

variable "acm_certificate_arn" {
  type        = string
  default     = ""
  description = "ACM certificate (same region) for domain_name. Required only with a custom domain."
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

variable "db_pool_size" {
  type        = number
  default     = 40
  description = "Npgsql max pool per task. Keep (api_max_tasks + worker_tasks) * db_pool_size below RDS max_connections minus headroom."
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
