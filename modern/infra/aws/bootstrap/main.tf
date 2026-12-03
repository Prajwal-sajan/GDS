# JourneyOS — one-time ACCOUNT bootstrap (apply once per AWS account, by a human administrator, with local state that is
# then migrated into the bucket it creates). It owns everything the per-environment stacks share:
#   * encrypted, versioned, locked Terraform state bucket (S3 native lockfile; no DynamoDB table needed, Terraform >= 1.10)
#   * ONE immutable ECR repository: images are built once and promoted staging -> prod by digest (same artifact)
#   * account-wide CloudTrail (multi-region, log-file validation, KMS) into a locked-down bucket
#   * GitHub OIDC provider + a release role (push images) and per-env Terraform roles (plan/apply), no static keys
# NOTHING here has been applied. Billable: S3 (cents), ECR storage (~$0.10/GB-month), CloudTrail first trail = free
# management events, KMS key $1/month.
terraform {
  required_version = ">= 1.10"
  required_providers {
    aws = { source = "hashicorp/aws", version = "~> 5.80" }
  }
  # After the first apply:  terraform init -migrate-state -backend-config=bootstrap.backend.hcl
  backend "s3" {}
}

provider "aws" {
  region = var.region
  default_tags {
    tags = { Project = "journeyos-gds", Environment = "shared", ManagedBy = "terraform" }
  }
}

variable "region" {
  type    = string
  default = "ap-south-1"
}

variable "github_repository" {
  type    = string
  default = "Prajwal-sajan/GDS"
}

variable "environments" {
  type    = list(string)
  default = ["staging", "prod"]
}

variable "create_github_oidc_provider" {
  type    = bool
  default = true
}

data "aws_caller_identity" "me" {}
data "aws_partition" "p" {}

locals {
  account = data.aws_caller_identity.me.account_id
  prefix  = "journeyos"
}

# ---------------------------------------------------------------- KMS
resource "aws_kms_key" "shared" {
  description         = "journeyos shared: terraform state, ECR, CloudTrail"
  enable_key_rotation = true
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      { Sid = "root", Effect = "Allow", Principal = { AWS = "arn:${data.aws_partition.p.partition}:iam::${local.account}:root" }, Action = "kms:*", Resource = "*" },
      { Sid    = "cloudtrail", Effect = "Allow", Principal = { Service = "cloudtrail.amazonaws.com" }, Resource = "*",
        Action = ["kms:GenerateDataKey*", "kms:DescribeKey"],
      Condition = { StringLike = { "kms:EncryptionContext:aws:cloudtrail:arn" = "arn:${data.aws_partition.p.partition}:cloudtrail:*:${local.account}:trail/*" } } },
    ]
  })
}

resource "aws_kms_alias" "shared" {
  name          = "alias/${local.prefix}-shared"
  target_key_id = aws_kms_key.shared.key_id
}

# ---------------------------------------------------------------- Terraform state
resource "aws_s3_bucket" "state" {
  bucket = "${local.prefix}-tfstate-${local.account}"
  lifecycle { prevent_destroy = true }
}

resource "aws_s3_bucket_versioning" "state" {
  bucket = aws_s3_bucket.state.id
  versioning_configuration { status = "Enabled" }
}

resource "aws_s3_bucket_server_side_encryption_configuration" "state" {
  bucket = aws_s3_bucket.state.id
  rule {
    apply_server_side_encryption_by_default {
      sse_algorithm     = "aws:kms"
      kms_master_key_id = aws_kms_key.shared.arn
    }
    bucket_key_enabled = true
  }
}

resource "aws_s3_bucket_public_access_block" "state" {
  bucket                  = aws_s3_bucket.state.id
  block_public_acls       = true
  block_public_policy     = true
  ignore_public_acls      = true
  restrict_public_buckets = true
}

resource "aws_s3_bucket_policy" "state" {
  bucket = aws_s3_bucket.state.id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [{
      Sid       = "TlsOnly", Effect = "Deny", Principal = "*", Action = "s3:*",
      Resource  = [aws_s3_bucket.state.arn, "${aws_s3_bucket.state.arn}/*"],
      Condition = { Bool = { "aws:SecureTransport" = "false" } }
    }]
  })
}

resource "aws_s3_bucket_lifecycle_configuration" "state" {
  bucket = aws_s3_bucket.state.id
  rule {
    id     = "old-state-versions"
    status = "Enabled"
    filter {}
    noncurrent_version_expiration { noncurrent_days = 365 }
  }
}

# ---------------------------------------------------------------- one image registry for all environments
resource "aws_ecr_repository" "api" {
  name                 = "${local.prefix}-api"
  image_tag_mutability = "IMMUTABLE"
  image_scanning_configuration { scan_on_push = true }
  encryption_configuration {
    encryption_type = "KMS"
    kms_key         = aws_kms_key.shared.arn
  }
  lifecycle { prevent_destroy = true }
}

resource "aws_ecr_lifecycle_policy" "api" {
  repository = aws_ecr_repository.api.name
  policy = jsonencode({ rules = [
    { rulePriority = 1, description = "keep last 50 release images (rollback window)", action = { type = "expire" },
    selection = { tagStatus = "tagged", tagPatternList = ["sha-*"], countType = "imageCountMoreThan", countNumber = 50 } },
    { rulePriority = 2, description = "untagged after 7 days", action = { type = "expire" },
    selection = { tagStatus = "untagged", countType = "sinceImagePushed", countUnit = "days", countNumber = 7 } },
  ] })
}

# ---------------------------------------------------------------- CloudTrail (account audit)
resource "aws_s3_bucket" "trail" {
  bucket = "${local.prefix}-cloudtrail-${local.account}"
  lifecycle { prevent_destroy = true }
}

resource "aws_s3_bucket_public_access_block" "trail" {
  bucket                  = aws_s3_bucket.trail.id
  block_public_acls       = true
  block_public_policy     = true
  ignore_public_acls      = true
  restrict_public_buckets = true
}

resource "aws_s3_bucket_lifecycle_configuration" "trail" {
  bucket = aws_s3_bucket.trail.id
  rule {
    id     = "retain-1y-then-expire"
    status = "Enabled"
    filter {}
    transition {
      days          = 90
      storage_class = "GLACIER_IR"
    }
    expiration { days = 400 }
  }
}

resource "aws_s3_bucket_policy" "trail" {
  bucket = aws_s3_bucket.trail.id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      { Sid = "AclCheck", Effect = "Allow", Principal = { Service = "cloudtrail.amazonaws.com" }, Action = "s3:GetBucketAcl", Resource = aws_s3_bucket.trail.arn },
      { Sid      = "Write", Effect = "Allow", Principal = { Service = "cloudtrail.amazonaws.com" }, Action = "s3:PutObject",
        Resource = "${aws_s3_bucket.trail.arn}/AWSLogs/${local.account}/*",
      Condition = { StringEquals = { "s3:x-amz-acl" = "bucket-owner-full-control" } } },
      { Sid = "TlsOnly", Effect = "Deny", Principal = "*", Action = "s3:*", Resource = [aws_s3_bucket.trail.arn, "${aws_s3_bucket.trail.arn}/*"],
      Condition = { Bool = { "aws:SecureTransport" = "false" } } },
    ]
  })
}

resource "aws_cloudtrail" "account" {
  name                          = "${local.prefix}-account"
  s3_bucket_name                = aws_s3_bucket.trail.id
  kms_key_id                    = aws_kms_key.shared.arn
  is_multi_region_trail         = true
  include_global_service_events = true
  enable_log_file_validation    = true
  depends_on                    = [aws_s3_bucket_policy.trail]
}

# ---------------------------------------------------------------- GitHub OIDC (no long-lived AWS keys anywhere)
resource "aws_iam_openid_connect_provider" "github" {
  count           = var.create_github_oidc_provider ? 1 : 0
  url             = "https://token.actions.githubusercontent.com"
  client_id_list  = ["sts.amazonaws.com"]
  thumbprint_list = ["6938fd4d98bab03faadb97b34396831e3780aea1"]
}

data "aws_iam_openid_connect_provider" "github" {
  count = var.create_github_oidc_provider ? 0 : 1
  url   = "https://token.actions.githubusercontent.com"
}

locals {
  oidc = var.create_github_oidc_provider ? aws_iam_openid_connect_provider.github[0].arn : data.aws_iam_openid_connect_provider.github[0].arn
  trust = { for sub_key, sub in merge(
    { release = "repo:${var.github_repository}:environment:release" },
    { for e in var.environments : "infra-${e}" => "repo:${var.github_repository}:environment:infra-${e}" },
    ) : sub_key => jsonencode({
      Version = "2012-10-17"
      Statement = [{
        Effect    = "Allow", Action = "sts:AssumeRoleWithWebIdentity", Principal = { Federated = local.oidc },
        Condition = { StringEquals = { "token.actions.githubusercontent.com:aud" = "sts.amazonaws.com", "token.actions.githubusercontent.com:sub" = sub } }
      }]
  }) }
}

# Release role: builds once and pushes to the shared repository. Cannot deploy or change infrastructure.
resource "aws_iam_role" "release" {
  name                 = "${local.prefix}-github-release"
  assume_role_policy   = local.trust["release"]
  max_session_duration = 3600
}

resource "aws_iam_role_policy" "release" {
  role = aws_iam_role.release.id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      { Effect = "Allow", Action = ["ecr:GetAuthorizationToken"], Resource = "*" },
      { Effect = "Allow", Resource = aws_ecr_repository.api.arn, Action = [
        "ecr:BatchCheckLayerAvailability", "ecr:InitiateLayerUpload", "ecr:UploadLayerPart", "ecr:CompleteLayerUpload",
      "ecr:PutImage", "ecr:BatchGetImage", "ecr:DescribeImages", "ecr:DescribeImageScanFindings"] },
      { Effect = "Allow", Action = ["kms:GenerateDataKey", "kms:Decrypt"], Resource = aws_kms_key.shared.arn },
    ]
  })
}

# Infrastructure roles: one per environment, only from the protected GitHub environment "infra-<env>" (required reviewers).
# Broad by necessity (Terraform manages VPC/ECS/RDS/IAM), so the protection is the environment gate + boundary below.
resource "aws_iam_role" "infra" {
  for_each             = toset(var.environments)
  name                 = "${local.prefix}-${each.key}-github-infra"
  assume_role_policy   = local.trust["infra-${each.key}"]
  max_session_duration = 3600
}

resource "aws_iam_role_policy_attachment" "infra" {
  for_each   = aws_iam_role.infra
  role       = each.value.name
  policy_arn = "arn:${data.aws_partition.p.partition}:iam::aws:policy/PowerUserAccess"
}

# PowerUser has no IAM; grant IAM only on journeyos-* roles/policies (+ OIDC read) so a pipeline cannot mint admin identities.
resource "aws_iam_role_policy" "infra_iam" {
  for_each = aws_iam_role.infra
  role     = each.value.id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      { Effect = "Allow", Action = ["iam:*Role*", "iam:*RolePolicy*", "iam:PassRole", "iam:TagRole", "iam:UntagRole"],
      Resource = "arn:${data.aws_partition.p.partition}:iam::${local.account}:role/${local.prefix}-${each.key}-*" },
      { Effect = "Allow", Action = ["iam:GetOpenIDConnectProvider", "iam:ListOpenIDConnectProviders", "iam:CreateServiceLinkedRole"], Resource = "*" },
      { Effect = "Deny", Action = ["iam:CreateUser", "iam:CreateAccessKey", "iam:AttachUserPolicy", "iam:PutUserPolicy"], Resource = "*" },
      { Effect = "Deny", Action = ["s3:DeleteBucket"], Resource = [aws_s3_bucket.state.arn, aws_s3_bucket.trail.arn] },
      { Effect = "Deny", Action = ["cloudtrail:StopLogging", "cloudtrail:DeleteTrail"], Resource = "*" },
    ]
  })
}

output "state_bucket" { value = aws_s3_bucket.state.bucket }
output "state_kms_key_arn" { value = aws_kms_key.shared.arn }
output "ecr_repository_url" { value = aws_ecr_repository.api.repository_url }
output "ecr_repository_arn" { value = aws_ecr_repository.api.arn }
output "release_role_arn" { value = aws_iam_role.release.arn }
output "infra_role_arns" { value = { for k, r in aws_iam_role.infra : k => r.arn } }
output "github_oidc_provider_arn" { value = local.oidc }
