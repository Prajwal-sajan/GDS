variable "region" {
  type    = string
  default = "ap-south-1" # Mumbai — Indian data residency for passenger PII (confirm with legal, B-LEGAL)
}

variable "env" {
  type = string
  validation {
    condition     = contains(["staging", "prod"], var.env)
    error_message = "env must be staging or prod."
  }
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
