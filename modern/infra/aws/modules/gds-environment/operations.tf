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
  count             = var.cost_anomaly_monitor_enabled ? 1 : 0
  name              = "${local.name}-services"
  monitor_type      = "DIMENSIONAL"
  monitor_dimension = "SERVICE"
}

resource "aws_ce_anomaly_subscription" "daily" {
  count            = var.cost_anomaly_monitor_enabled ? 1 : 0
  name             = "${local.name}-anomalies"
  frequency        = "DAILY"
  monitor_arn_list = [aws_ce_anomaly_monitor.services[0].arn]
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
# Daily snapshot kept 35 days, monthly kept 1 year (prod). Same-region vault; a cross-region copy (regional-loss DR) is an
# owner decision (cost + data-residency) — see BACKUP_AND_DISASTER_RECOVERY_RUNBOOK.md §6.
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

# ---------------------------------------------------------------- business signals from structured logs (JSON console)
# Program.cs logs one line per rejected request: gds_error {Code} {Status} {Route} (route TEMPLATE, no PII).
resource "aws_cloudwatch_log_metric_filter" "gds_errors" {
  name           = "${local.name}-gds-errors"
  log_group_name = aws_cloudwatch_log_group.api.name
  pattern        = "{ $.Message = \"gds_error *\" }"
  metric_transformation {
    name       = "gds-errors"
    namespace  = "JourneyOS/${var.env}"
    value      = "1"
    dimensions = { Code = "$.State.Code" }
    unit       = "Count"
  }
}

locals {
  # code => [threshold per 5 min, description]. Thresholds are starting points; tune from staging/pilot baselines.
  business_alarms = {
    STORE_UNAVAILABLE = [1, "PostgreSQL unreachable: bookings are being refused (no data loss: nothing committed)"]
    INTERNAL          = [5, "Unhandled server errors"]
    HOLD_INCONSISTENT = [1, "Seat-hold invariant violation (held seats no longer allocated) - investigate immediately"]
    CONFLICT          = [25, "Spike in concurrent-update conflicts (seat inventory / financial row contention)"]
    SEAT_UNAVAILABLE  = [100, "Spike in seat-unavailable rejections (stale OTA inventory or contention)"]
    HOLD_EXPIRED      = [50, "Spike in expired-hold confirmations (OTA confirm latency or hold window too short)"]
  }
}

resource "aws_cloudwatch_metric_alarm" "business" {
  for_each            = local.business_alarms
  alarm_name          = "${local.name}-gds-${lower(replace(each.key, "_", "-"))}"
  alarm_description   = each.value[1]
  namespace           = "JourneyOS/${var.env}"
  metric_name         = "gds-errors"
  dimensions          = { Code = each.key }
  statistic           = "Sum"
  period              = 300
  evaluation_periods  = 1
  threshold           = each.value[0]
  comparison_operator = "GreaterThanOrEqualToThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
  ok_actions          = [aws_sns_topic.alarms.arn]
}

# Financial and partner-facing routes: any rejection on refund/payout/payment or RedBus inbound routes is counted.
resource "aws_cloudwatch_log_metric_filter" "route_errors" {
  for_each       = { financial = "{ $.Message = \"gds_error *\" && ($.State.Route = \"*refund*\" || $.State.Route = \"*payout*\" || $.State.Route = \"*payment*\" || $.State.Route = \"*reconcil*\") && $.State.Status >= 500 }", redbus-inbound = "{ $.Message = \"gds_error *\" && $.State.Route = \"/redbus*\" && $.State.Status >= 500 }" }
  name           = "${local.name}-${each.key}-5xx"
  log_group_name = aws_cloudwatch_log_group.api.name
  pattern        = each.value
  metric_transformation {
    name      = "${each.key}-5xx"
    namespace = "JourneyOS/${var.env}"
    value     = "1"
  }
}

resource "aws_cloudwatch_metric_alarm" "route_errors" {
  for_each            = aws_cloudwatch_log_metric_filter.route_errors
  alarm_name          = "${local.name}-${each.key}-5xx"
  namespace           = "JourneyOS/${var.env}"
  metric_name         = "${each.key}-5xx"
  statistic           = "Sum"
  period              = 300
  evaluation_periods  = 1
  threshold           = 1
  comparison_operator = "GreaterThanOrEqualToThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
}

resource "aws_cloudwatch_metric_alarm" "ecs_memory" {
  for_each            = { api = aws_ecs_service.api.name, worker = aws_ecs_service.worker.name }
  alarm_name          = "${local.name}-${each.key}-memory"
  namespace           = "AWS/ECS"
  metric_name         = "MemoryUtilization"
  dimensions          = { ClusterName = aws_ecs_cluster.this.name, ServiceName = each.value }
  statistic           = "Maximum"
  period              = 60
  evaluation_periods  = 5
  datapoints_to_alarm = 3
  threshold           = 85
  comparison_operator = "GreaterThanThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
}

resource "aws_cloudwatch_metric_alarm" "rds_memory" {
  alarm_name          = "${local.name}-rds-freeable-memory"
  namespace           = "AWS/RDS"
  metric_name         = "FreeableMemory"
  dimensions          = { DBInstanceIdentifier = aws_db_instance.pg.identifier }
  statistic           = "Minimum"
  period              = 300
  evaluation_periods  = 3
  threshold           = 268435456 # 256 MiB
  comparison_operator = "LessThanThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
}

resource "aws_cloudwatch_dashboard" "ops" {
  dashboard_name = local.name
  dashboard_body = jsonencode({ widgets = [
    { type = "metric", x = 0, y = 0, width = 12, height = 6, properties = { title = "API requests / 5xx", region = var.region, stat = "Sum", period = 60, metrics = [
      ["AWS/ApplicationELB", "RequestCount", "LoadBalancer", aws_lb.api.arn_suffix],
    [".", "HTTPCode_Target_5XX_Count", ".", "."]] } },
    { type = "metric", x = 12, y = 0, width = 12, height = 6, properties = { title = "API latency p50/p95/p99 (s)", region = var.region, period = 60, metrics = [
      ["AWS/ApplicationELB", "TargetResponseTime", "LoadBalancer", aws_lb.api.arn_suffix, { stat = "p50" }],
      ["...", { stat = "p95" }],
    ["...", { stat = "p99" }]] } },
    { type = "metric", x = 0, y = 6, width = 12, height = 6, properties = { title = "Business rejections by code (5 min)", region = var.region, stat = "Sum", period = 300, metrics = [
    for c in keys(local.business_alarms) : ["JourneyOS/${var.env}", "gds-errors", "Code", c]] } },
    { type = "metric", x = 12, y = 6, width = 12, height = 6, properties = { title = "Workers: outbox / hold sweep failures", region = var.region, stat = "Sum", period = 300, metrics = [
      ["JourneyOS/${var.env}", "outbox-events"], [".", "holds-events"], [".", "blocked-events"],
    [".", "financial-5xx"], [".", "redbus-inbound-5xx"]] } },
    { type = "metric", x = 0, y = 12, width = 8, height = 6, properties = { title = "ECS CPU / memory %", region = var.region, stat = "Average", period = 60, metrics = [
      ["AWS/ECS", "CPUUtilization", "ClusterName", aws_ecs_cluster.this.name, "ServiceName", "api"],
      [".", "MemoryUtilization", ".", ".", ".", "."],
      [".", "CPUUtilization", ".", ".", ".", "worker"],
    [".", "MemoryUtilization", ".", ".", ".", "."]] } },
    { type = "metric", x = 8, y = 12, width = 8, height = 6, properties = { title = "PostgreSQL", region = var.region, stat = "Average", period = 60, metrics = [
      ["AWS/RDS", "CPUUtilization", "DBInstanceIdentifier", aws_db_instance.pg.identifier],
      [".", "DatabaseConnections", ".", "."],
    [".", "FreeStorageSpace", ".", ".", { yAxis = "right" }]] } },
    { type = "metric", x = 16, y = 12, width = 8, height = 6, properties = { title = "Redis", region = var.region, stat = "Average", period = 60, metrics = [
      ["AWS/ElastiCache", "DatabaseMemoryUsagePercentage", "ReplicationGroupId", aws_elasticache_replication_group.redis.id],
      [".", "CurrConnections", ".", "."],
    [".", "Evictions", ".", "."]] } },
  ] })
}

output "dashboard_url" { value = "https://${var.region}.console.aws.amazon.com/cloudwatch/home?region=${var.region}#dashboards:name=${local.name}" }

resource "aws_cloudwatch_metric_alarm" "outbound_blocked" {
  alarm_name          = "${local.name}-outbound-blocked"
  alarm_description   = "Outbound OTA/WhatsApp call blocked by the ExternalDelivery guard (expected in staging; investigate in prod)"
  namespace           = "JourneyOS/${var.env}"
  metric_name         = "blocked-events"
  statistic           = "Sum"
  period              = 300
  evaluation_periods  = 1
  threshold           = local.prod ? 1 : 100000
  comparison_operator = "GreaterThanOrEqualToThreshold"
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
}