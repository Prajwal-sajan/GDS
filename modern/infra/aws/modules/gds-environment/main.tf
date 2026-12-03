# JourneyOS GDS — one complete environment (network, compute, data, edge, security, operations).
# Instantiated by envs/staging and envs/prod (each with its own encrypted, locked state). NOTHING has been applied.
terraform {
  required_version = ">= 1.10"
  required_providers {
    aws    = { source = "hashicorp/aws", version = "~> 5.80", configuration_aliases = [aws.use1] }
    random = { source = "hashicorp/random", version = "~> 3.6" }
  }
}

data "aws_availability_zones" "az" { state = "available" }
data "aws_caller_identity" "me" {}

locals {
  name = "journeyos-${var.env}"
  azs  = slice(data.aws_availability_zones.az.names, 0, 3)
  prod = var.env == "prod"
  # High availability (Multi-AZ RDS, Redis replica + failover, NAT per AZ) defaults to prod only; staging is cost-conscious
  # but still runs >= 2 API tasks so multi-instance behaviour (SignalR backplane, locks, outbox leases) is exercised.
  ha = coalesce(var.high_availability, local.prod)
  # Never "Development": that name enables local-only defaults (incl. external delivery). See ExternalDelivery.cs.
  aspnet_env = { dev = "Dev", qa = "QA", staging = "Staging", prod = "Production" }[var.env]
  # Custom domain is optional: without one, the app is served on the AWS-generated *.cloudfront.net HTTPS hostname and
  # CloudFront reaches the ALB over its AWS DNS name, authenticated by a secret origin header (ALB rejects everything else).
  custom_domain = var.app_domain_name != ""
}
