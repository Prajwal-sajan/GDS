# GitHub Actions -> AWS without long-lived keys. The deploy role is assumable ONLY by workflows of var.github_repository
# running in the GitHub Environment named exactly like this env ("staging", "prod"), where required reviewers are set.
# The OIDC provider is account-wide and lives in the bootstrap stack.
data "aws_iam_policy_document" "deploy_assume" {
  statement {
    actions = ["sts:AssumeRoleWithWebIdentity"]
    principals {
      type        = "Federated"
      identifiers = [var.github_oidc_provider_arn]
    }
    condition {
      test     = "StringEquals"
      variable = "token.actions.githubusercontent.com:aud"
      values   = ["sts.amazonaws.com"]
    }
    condition {
      test     = "StringEquals"
      variable = "token.actions.githubusercontent.com:sub"
      values   = ["repo:${var.github_repository}:environment:${var.env}"]
    }
  }
}

resource "aws_iam_role" "deploy" {
  name                 = "${local.name}-github-deploy"
  assume_role_policy   = data.aws_iam_policy_document.deploy_assume.json
  max_session_duration = 3600
}

locals {
  ecr_repo_name = element(split("/", var.ecr_repository_url), length(split("/", var.ecr_repository_url)) - 1)
  ecr_repo_arn  = "arn:aws:ecr:${var.region}:${data.aws_caller_identity.me.account_id}:repository/${local.ecr_repo_name}"
}

# Least privilege for: verify the promoted image digest, run the migrate task, roll the two ECS services, publish the web
# build, invalidate the CDN. It cannot build/push images (release role) nor change infrastructure (infra role).
resource "aws_iam_role_policy" "deploy" {
  role = aws_iam_role.deploy.id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      { Effect = "Allow", Resource = local.ecr_repo_arn, Action = ["ecr:DescribeImages", "ecr:DescribeImageScanFindings"] },
      { Effect = "Allow", Action = ["ecs:RegisterTaskDefinition", "ecs:DescribeTaskDefinition", "ecs:DescribeServices", "ecs:DescribeTasks", "ecs:ListTasks"], Resource = "*" },
      { Effect = "Allow", Action = ["ecs:UpdateService"], Resource = [aws_ecs_service.api.id, aws_ecs_service.worker.id] },
      { Effect = "Allow", Action = ["ecs:RunTask"], Resource = "arn:aws:ecs:${var.region}:${data.aws_caller_identity.me.account_id}:task-definition/${local.name}-migrate:*",
      Condition = { ArnEquals = { "ecs:cluster" = aws_ecs_cluster.this.arn } } },
      { Effect = "Allow", Action = ["iam:PassRole"], Resource = [aws_iam_role.execution.arn, aws_iam_role.task.arn],
      Condition = { StringEquals = { "iam:PassedToService" = "ecs-tasks.amazonaws.com" } } },
      { Effect = "Allow", Action = ["s3:ListBucket"], Resource = aws_s3_bucket.web.arn },
      { Effect = "Allow", Action = ["s3:PutObject", "s3:GetObject", "s3:DeleteObject"], Resource = "${aws_s3_bucket.web.arn}/*" },
      { Effect = "Allow", Action = ["cloudfront:CreateInvalidation", "cloudfront:GetInvalidation"], Resource = aws_cloudfront_distribution.web.arn },
      { Effect = "Allow", Action = ["logs:GetLogEvents", "logs:FilterLogEvents"], Resource = "${aws_cloudwatch_log_group.api.arn}:*" },
    ]
  })
}

output "github_deploy_role_arn" { value = aws_iam_role.deploy.arn }
