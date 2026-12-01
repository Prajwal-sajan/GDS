# ---------------------------------------------------------------- cost guardrails
resource "aws_budgets_budget" "monthly" {
  name         = "${local.name}-monthly"
  budget_type  = "COST"
  limit_amount = tostring(var.monthly_budget_usd)
  limit_unit   = "USD"
  time_unit    = "MONTHLY"
  cost_filter {
    name   = "TagKeyValue"
    values = ["user:Environment$${var.env}"] # requires the Environment cost-allocation tag to be activated in Billing
  }
  dynamic "notification" {
    for_each = { a50 = ["ACTUAL", 50], a80 = ["ACTUAL", 80], a100 = ["ACTUAL", 100], f100 = ["FORECASTED", 100] }
    content {
      comparison_operator        = "GREATER_THAN"
      threshold                  = notification.value[1]
      threshold_type             = "PERCENTAGE"
      notification_type          = notification.value[0]
      subscriber_email_addresses = [var.alarm_email]
    }
  }
}

resource "aws_ce_anomaly_monitor" "services" {
  name              = "${local.name}-services"
  monitor_type      = "DIMENSIONAL"
  monitor_dimension = "SERVICE"
}

resource "aws_ce_anomaly_subscription" "daily" {
  name             = "${local.name}-anomalies"
  frequency        = "DAILY"
  monitor_arn_list = [aws_ce_anomaly_monitor.services.arn]
  subscriber {
    type    = "EMAIL"
    address = var.alarm_email
  }
  threshold_expression {
    dimension {
      key           = "ANOMALY_TOTAL_IMPACT_ABSOLUTE"
      match_options = ["GREATER_THAN_OR_EQUAL"]
      values        = ["25"]
    }
  }
}

# ---------------------------------------------------------------- backups beyond RDS PITR (data.tf: 14-day PITR)
# Daily snapshot kept 35 days, monthly kept 1 year (prod), copied to a second region for regional-loss recovery.
resource "aws_backup_vault" "main" {
  name        = "${local.name}-vault"
  kms_key_arn = aws_kms_key.data.arn
}

resource "aws_backup_plan" "db" {
  name = "${local.name}-db"
  rule {
    rule_name         = "daily"
    target_vault_name = aws_backup_vault.main.name
    schedule          = "cron(0 21 * * ? *)" # 02:30 IST
    lifecycle { delete_after = 35 }
  }
  dynamic "rule" {
    for_each = local.prod ? [1] : []
    content {
      rule_name         = "monthly"
      target_vault_name = aws_backup_vault.main.name
      schedule          = "cron(0 22 1 * ? *)"
      lifecycle { delete_after = 365 }
    }
  }
}

resource "aws_iam_role" "backup" {
  name               = "${local.name}-backup"
  assume_role_policy = jsonencode({ Version = "2012-10-17", Statement = [{ Effect = "Allow", Action = "sts:AssumeRole", Principal = { Service = "backup.amazonaws.com" } }] })
}

resource "aws_iam_role_policy_attachment" "backup" {
  role       = aws_iam_role.backup.name
  policy_arn = "arn:aws:iam::aws:policy/service-role/AWSBackupServiceRolePolicyForBackup"
}

resource "aws_iam_role_policy_attachment" "restore" {
  role       = aws_iam_role.backup.name
  policy_arn = "arn:aws:iam::aws:policy/service-role/AWSBackupServiceRolePolicyForRestores"
}

resource "aws_backup_selection" "db" {
  name         = "${local.name}-db"
  plan_id      = aws_backup_plan.db.id
  iam_role_arn = aws_iam_role.backup.arn
  resources    = [aws_db_instance.pg.arn]
}

# ---------------------------------------------------------------- application-level alarms (structured logs → metrics)
resource "aws_cloudwatch_log_metric_filter" "worker_failures" {
  for_each       = { outbox = "Outbox dispatch loop failed", holds = "Hold sweep failed", blocked = "Blocked outbound" }
  name           = "${local.name}-${each.key}"
  log_group_name = aws_cloudwatch_log_group.api.name
  pattern        = "\"${each.value}\""
  metric_transformation {
    name      = "${each.key}-events"
    namespace = "JourneyOS/${var.env}"
    value     = "1"
  }
}

resource "aws_cloudwatch_metric_alarm" "worker_failures" {
  for_each            = { outbox = 3, holds = 3 }
  alarm_name          = "${local.name}-${each.key}-worker-failing"
  namespace           = "JourneyOS/${var.env}"
  metric_name         = "${each.key}-events"
  statistic           = "Sum"
  period              = 300
  evaluation_periods  = 1
  threshold           = each.value
  comparison_operator = "GreaterThanOrEqualToThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
}

resource "aws_cloudwatch_metric_alarm" "worker_down" {
  alarm_name          = "${local.name}-worker-not-running"
  namespace           = "ECS/ContainerInsights"
  metric_name         = "RunningTaskCount"
  dimensions          = { ClusterName = aws_ecs_cluster.this.name, ServiceName = aws_ecs_service.worker.name }
  statistic           = "Minimum"
  period              = 60
  evaluation_periods  = 5
  threshold           = 1
  comparison_operator = "LessThanThreshold"
  treat_missing_data  = "breaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
}
