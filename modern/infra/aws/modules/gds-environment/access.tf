# Access control for non-production: staging/QA/dev are PRIVATE. Both edges (CloudFront WAF and the regional ALB WAF)
# block everything not in var.private_access_cidrs. Production has no allow-list (public), but still needs explicit
# release approval to exist at all (see docs: RELEASE_ASSESSMENT).
locals {
  private = !local.prod
}

resource "aws_wafv2_ip_set" "private_regional" {
  count              = local.private && var.regional_waf_enabled ? 1 : 0
  name               = "${local.name}-allow"
  scope              = "REGIONAL"
  ip_address_version = "IPV4"
  addresses          = var.private_access_cidrs
}

resource "aws_wafv2_ip_set" "private_edge" {
  count              = local.private ? 1 : 0
  provider           = aws.use1
  name               = "${local.name}-allow-edge"
  scope              = "CLOUDFRONT"
  ip_address_version = "IPV4"
  addresses          = var.private_access_cidrs
}

resource "aws_wafv2_web_acl" "edge" {
  provider = aws.use1
  name     = "${local.name}-edge"
  scope    = "CLOUDFRONT"
  default_action {
    allow {}
  }
  dynamic "rule" {
    for_each = local.private ? [1] : []
    content {
      name     = "private-environment"
      priority = 0
      action {
        block {}
      }
      statement {
        not_statement {
          statement {
            ip_set_reference_statement { arn = aws_wafv2_ip_set.private_edge[0].arn }
          }
        }
      }
      visibility_config {
        cloudwatch_metrics_enabled = true
        metric_name                = "private-environment"
        sampled_requests_enabled   = true
      }
    }
  }
  rule {
    name     = "aws-common"
    priority = 1
    override_action {
      none {}
    }
    statement {
      managed_rule_group_statement {
        name        = "AWSManagedRulesCommonRuleSet"
        vendor_name = "AWS"
      }
    }
    visibility_config {
      cloudwatch_metrics_enabled = true
      metric_name                = "edge-common"
      sampled_requests_enabled   = true
    }
  }
  visibility_config {
    cloudwatch_metrics_enabled = true
    metric_name                = "${local.name}-edge"
    sampled_requests_enabled   = true
  }
}
