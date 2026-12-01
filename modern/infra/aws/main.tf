# JourneyOS GDS — AWS reference infrastructure (H-17).
# NOTHING here has been applied. `terraform plan/apply` requires explicit authorization, an AWS account, a state bucket
# and the variables in staging.tfvars.example. Validate offline with:  terraform init -backend=false && terraform validate
terraform {
  required_version = ">= 1.6"
  required_providers {
    aws    = { source = "hashicorp/aws", version = "~> 5.80" }
    random = { source = "hashicorp/random", version = "~> 3.6" }
  }
  # backend "s3" {
  #   bucket         = "<state-bucket>"          # versioned, SSE-KMS, public access blocked
  #   key            = "journeyos/<env>/terraform.tfstate"
  #   region         = "ap-south-1"
  #   dynamodb_table = "<lock-table>"
  #   encrypt        = true
  # }
}

provider "aws" {
  region = var.region
  default_tags {
    tags = { Project = "journeyos-gds", Environment = var.env, ManagedBy = "terraform" }
  }
}

data "aws_availability_zones" "az" { state = "available" }
data "aws_caller_identity" "me" {}

locals {
  name = "journeyos-${var.env}"
  azs  = slice(data.aws_availability_zones.az.names, 0, 3)
  prod = var.env == "prod"
  ha   = contains(["staging", "prod"], var.env)
  # Never "Development": that name enables local-only defaults (incl. external delivery). See ExternalDelivery.cs.
  aspnet_env = { dev = "Dev", qa = "QA", staging = "Staging", prod = "Production" }[var.env]
}
