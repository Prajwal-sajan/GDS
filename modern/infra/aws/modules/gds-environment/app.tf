# ---------------------------------------------------------------- image: shared release repository (bootstrap stack), pinned by digest

# ---------------------------------------------------------------- IAM
data "aws_iam_policy_document" "ecs_assume" {
  statement {
    actions = ["sts:AssumeRole"]
    principals {
      type        = "Service"
      identifiers = ["ecs-tasks.amazonaws.com"]
    }
  }
}

resource "aws_iam_role" "execution" {
  name               = "${local.name}-exec"
  assume_role_policy = data.aws_iam_policy_document.ecs_assume.json
}

resource "aws_iam_role_policy_attachment" "execution" {
  role       = aws_iam_role.execution.name
  policy_arn = "arn:aws:iam::aws:policy/service-role/AmazonECSTaskExecutionRolePolicy"
}

resource "aws_iam_role_policy" "execution_secrets" {
  role = aws_iam_role.execution.id
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      { Effect = "Allow", Action = ["secretsmanager:GetSecretValue"], Resource = [for s in aws_secretsmanager_secret.app : s.arn] },
      { Effect = "Allow", Action = ["kms:Decrypt"], Resource = [aws_kms_key.data.arn] },
    ]
  })
}

resource "aws_iam_role" "task" { # runtime identity of the app: no AWS permissions needed today
  name               = "${local.name}-task"
  assume_role_policy = data.aws_iam_policy_document.ecs_assume.json
}

# ---------------------------------------------------------------- ECS
resource "aws_cloudwatch_log_group" "api" {
  name              = "/journeyos/${var.env}/api"
  retention_in_days = local.prod ? 365 : 30
  kms_key_id        = aws_kms_key.data.arn
}

resource "aws_ecs_cluster" "this" {
  name = local.name
  setting {
    name  = "containerInsights"
    value = "enabled"
  }
}

locals {
  image  = "${var.ecr_repository_url}@${var.image_digest}"
  secret = { for k, s in aws_secretsmanager_secret.app : k => s.arn }
  env = concat([
    { name = "ASPNETCORE_ENVIRONMENT", value = local.aspnet_env },
    { name = "GDS_ENVIRONMENT", value = var.env },
    { name = "GDS_BUILD_SHA", value = var.release_sha },
    { name = "Safety__ExternalDelivery", value = var.external_delivery_enabled ? "Enabled" : "Disabled" },
    { name = "Database__MigrateOnStartup", value = "false" },                  # migrations run as a one-off task before rollout
    { name = "Workers__Enabled", value = "false" },                            # API tasks serve HTTP only; the worker service runs background jobs
    { name = "Realtime__RedisBackplane", value = "true" },                     # >1 API task: SignalR refetch hints fan out via Redis (non-authoritative)
    { name = "Network__ClientIpHeader", value = "CloudFront-Viewer-Address" }, # real client IP for rate limits/allow-lists behind CloudFront
    { name = "shutdownTimeoutSeconds", value = "45" },                         # HostOptions: drain in-flight requests/worker batches on SIGTERM (< stopTimeout)
    { name = "Logging__Console__FormatterName", value = "json" },              # structured CloudWatch logs -> metric filters (operations.tf)
    { name = "RedBus__TenantCode", value = var.redbus_tenant_code },
    { name = "Observability__Prometheus", value = "false" },
    { name = "OTEL_EXPORTER_OTLP_ENDPOINT", value = var.otlp_endpoint },
    ], [for i, cidr in aws_subnet.public[*].cidr_block : { name = "Network__TrustedProxies__${i}", value = cidr }],
  [for i, ip in var.redbus_allowed_ips : { name = "RedBus__AllowedIps__${i}", value = ip }])
  secrets = [
    { name = "ConnectionStrings__Postgres", valueFrom = local.secret["postgres"] }, # least-privilege journeyos_app role (DML only)
    { name = "ConnectionStrings__Redis", valueFrom = local.secret["redis"] },
    { name = "RedBus__InboundSecret", valueFrom = local.secret["redbus-inbound"] },
    { name = "Admin__Keys__0__Name", valueFrom = "${local.secret["admin-keys"]}:name::" },
    { name = "Admin__Keys__0__KeySha256", valueFrom = "${local.secret["admin-keys"]}:key_sha256::" },
    { name = "Admin__Keys__0__TenantCode", valueFrom = "${local.secret["admin-keys"]}:tenant_code::" },
    { name = "Admin__Keys__0__Role", valueFrom = "${local.secret["admin-keys"]}:role::" },
    { name = "GDS_WA_ENCRYPTION_KEY", valueFrom = local.secret["wa-encryption-key"] },
    { name = "OTA_RATINGS_CREDENTIAL_KEY", valueFrom = local.secret["ota-ratings-key"] },
  ]
  container = {
    name                   = "api"
    image                  = local.image
    essential              = true
    stopTimeout            = 60 # SIGTERM -> 60 s -> SIGKILL; app drains within shutdownTimeoutSeconds=45
    readonlyRootFilesystem = true
    user                   = "1654" # $APP_UID of the aspnet image (non-root)
    portMappings           = [{ containerPort = 8080, protocol = "tcp" }]
    environment            = local.env
    secrets                = local.secrets
    mountPoints            = [{ sourceVolume = "tmp", containerPath = "/tmp" }]
    linuxParameters        = { initProcessEnabled = true }
    logConfiguration = { logDriver = "awslogs", options = {
      awslogs-group = aws_cloudwatch_log_group.api.name, awslogs-region = var.region, awslogs-stream-prefix = "api"
    } }
  }
}

resource "aws_ecs_task_definition" "api" {
  family                   = "${local.name}-api"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = var.api_cpu
  memory                   = var.api_memory
  execution_role_arn       = aws_iam_role.execution.arn
  task_role_arn            = aws_iam_role.task.arn
  runtime_platform {
    operating_system_family = "LINUX"
    cpu_architecture        = "X86_64"
  }
  volume { name = "tmp" }
  container_definitions = jsonencode([local.container])
}

# One-off migration task (same image, `migrate` CLI verb). Run with `aws ecs run-task` BEFORE updating the service.
resource "aws_ecs_task_definition" "migrate" {
  family                   = "${local.name}-migrate"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = 512
  memory                   = 1024
  execution_role_arn       = aws_iam_role.execution.arn
  task_role_arn            = aws_iam_role.task.arn
  volume { name = "tmp" }
  container_definitions = jsonencode([merge(local.container, {
    name         = "migrate"
    command      = ["migrate"]
    portMappings = []
    environment  = concat(local.env, [{ name = "Database__AppRole", value = "journeyos_app" }]) # Workers__Enabled is already false
    # Schema owner credentials exist ONLY in this one-off task; it (re)creates the DML-only application role.
    secrets = concat([for s in local.secrets : s if s.name != "ConnectionStrings__Postgres"], [
      { name = "ConnectionStrings__Postgres", valueFrom = local.secret["postgres-migrate"] },
      { name = "Database__AppRolePassword", valueFrom = local.secret["postgres-app-password"] },
    ])
  })])
}

# Background workers as their own service: scale/restart independently of HTTP; multiple instances are safe
# (outbox lease + FOR UPDATE SKIP LOCKED, verified by WorkerResilienceTests).
resource "aws_ecs_task_definition" "worker" {
  family                   = "${local.name}-worker"
  requires_compatibilities = ["FARGATE"]
  network_mode             = "awsvpc"
  cpu                      = 512
  memory                   = 1024
  execution_role_arn       = aws_iam_role.execution.arn
  task_role_arn            = aws_iam_role.task.arn
  runtime_platform {
    operating_system_family = "LINUX"
    cpu_architecture        = "X86_64"
  }
  volume { name = "tmp" }
  container_definitions = jsonencode([merge(local.container, {
    name         = "worker"
    portMappings = []
    environment  = [for e in local.env : e.name == "Workers__Enabled" ? { name = e.name, value = "true" } : e]
    # No container healthCheck: the aspnet runtime image ships no curl/wget. ECS replaces the task if the process exits;
    # stuck-worker detection is the worker alarms in operations.tf.
  })])
}

resource "aws_ecs_service" "worker" {
  name                               = "worker"
  cluster                            = aws_ecs_cluster.this.id
  task_definition                    = aws_ecs_task_definition.worker.arn
  desired_count                      = var.worker_tasks
  launch_type                        = "FARGATE"
  deployment_minimum_healthy_percent = 0 # a short gap is harmless: holds expire by SQL and the outbox is durable
  deployment_maximum_percent         = 200
  enable_execute_command             = false
  deployment_circuit_breaker {
    enable   = true
    rollback = true
  }
  network_configuration {
    subnets          = aws_subnet.app[*].id
    security_groups  = [aws_security_group.app.id]
    assign_public_ip = !var.nat_gateway_enabled
  }
  lifecycle { ignore_changes = [task_definition] } # releases are rolled by deploy.yml (digest); Terraform owns the shape
}

resource "aws_ecs_service" "api" {
  name                               = "api"
  cluster                            = aws_ecs_cluster.this.id
  task_definition                    = aws_ecs_task_definition.api.arn
  desired_count                      = var.api_min_tasks
  launch_type                        = "FARGATE"
  deployment_minimum_healthy_percent = 100
  deployment_maximum_percent         = 200
  health_check_grace_period_seconds  = 60
  enable_execute_command             = false
  deployment_circuit_breaker {
    enable   = true
    rollback = true
  }
  network_configuration {
    subnets          = aws_subnet.app[*].id
    security_groups  = [aws_security_group.app.id]
    assign_public_ip = !var.nat_gateway_enabled
  }
  load_balancer {
    target_group_arn = aws_lb_target_group.api.arn
    container_name   = "api"
    container_port   = 8080
  }
  lifecycle { ignore_changes = [desired_count, task_definition] } # autoscaling owns count; deploy.yml owns the release
}

resource "aws_appautoscaling_target" "api" {
  service_namespace  = "ecs"
  resource_id        = "service/${aws_ecs_cluster.this.name}/${aws_ecs_service.api.name}"
  scalable_dimension = "ecs:service:DesiredCount"
  min_capacity       = var.api_min_tasks
  max_capacity       = var.api_max_tasks
}

resource "aws_appautoscaling_policy" "cpu" {
  name               = "${local.name}-cpu"
  service_namespace  = aws_appautoscaling_target.api.service_namespace
  resource_id        = aws_appautoscaling_target.api.resource_id
  scalable_dimension = aws_appautoscaling_target.api.scalable_dimension
  policy_type        = "TargetTrackingScaling"
  target_tracking_scaling_policy_configuration {
    target_value = 55
    predefined_metric_specification { predefined_metric_type = "ECSServiceAverageCPUUtilization" }
  }
}

# ---------------------------------------------------------------- ALB (TLS 1.2+, HTTP→HTTPS, sticky not required)
resource "aws_lb" "api" {
  name                       = local.name
  load_balancer_type         = "application"
  subnets                    = aws_subnet.public[*].id
  security_groups            = [aws_security_group.alb.id]
  drop_invalid_header_fields = true
  enable_deletion_protection = local.prod
  idle_timeout               = 120 # SignalR long-polling / websockets
}

resource "aws_lb_target_group" "api" {
  name                 = "${local.name}-api"
  port                 = 8080
  protocol             = "HTTP"
  target_type          = "ip"
  vpc_id               = aws_vpc.this.id
  deregistration_delay = 30
  health_check {
    path                = "/health/ready" # 503 when PostgreSQL is unreachable; Redis outage = degraded but healthy
    matcher             = "200"
    interval            = 15
    healthy_threshold   = 2
    unhealthy_threshold = 3
  }
}

# Only CloudFront may reach the ALB: every request must carry the secret origin header CloudFront adds (frontend.tf).
# With a custom domain the hop is HTTPS (ACM cert on the ALB); without one it is HTTP to the ALB's AWS DNS name, and the
# ALB security group additionally only admits CloudFront's origin-facing address ranges (network.tf).
resource "random_password" "origin_verify" {
  length  = 48
  special = false
}

resource "aws_lb_listener" "https" {
  count             = local.custom_domain ? 1 : 0
  load_balancer_arn = aws_lb.api.arn
  port              = 443
  protocol          = "HTTPS"
  ssl_policy        = "ELBSecurityPolicy-TLS13-1-2-2021-06"
  certificate_arn   = var.acm_certificate_arn
  default_action {
    type = "fixed-response"
    fixed_response {
      content_type = "text/plain"
      message_body = "Forbidden"
      status_code  = "403"
    }
  }
}

resource "aws_lb_listener" "http" {
  load_balancer_arn = aws_lb.api.arn
  port              = 80
  protocol          = "HTTP"
  default_action {
    type = "fixed-response"
    fixed_response {
      content_type = "text/plain"
      message_body = "Forbidden"
      status_code  = "403"
    }
  }
}

resource "aws_lb_listener_rule" "from_cloudfront" {
  listener_arn = local.custom_domain ? aws_lb_listener.https[0].arn : aws_lb_listener.http.arn
  priority     = 1
  condition {
    http_header {
      http_header_name = "X-Origin-Verify"
      values           = [random_password.origin_verify.result]
    }
  }
  action {
    type             = "forward"
    target_group_arn = aws_lb_target_group.api.arn
  }
}

resource "aws_wafv2_web_acl" "api" {
  count = var.regional_waf_enabled ? 1 : 0
  name  = local.name
  scope = "REGIONAL"
  default_action {
    allow {}
  }
  dynamic "rule" { # non-prod is private: only var.private_access_cidrs (access.tf)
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
            ip_set_reference_statement {
              arn = aws_wafv2_ip_set.private_regional[0].arn
              # Traffic arrives from CloudFront, so the TCP source is an edge node. CloudFront appends the viewer IP as the
              # LAST X-Forwarded-For entry (client-supplied entries come first and are ignored).
              ip_set_forwarded_ip_config {
                header_name       = "X-Forwarded-For"
                fallback_behavior = "NO_MATCH"
                position          = "LAST"
              }
            }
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
      metric_name                = "common"
      sampled_requests_enabled   = true
    }
  }
  rule {
    name     = "ip-rate"
    priority = 2
    action {
      block {}
    }
    statement {
      rate_based_statement {
        limit              = 3000 # per 5 min per IP; app limits are finer-grained
        aggregate_key_type = "IP"
      }
    }
    visibility_config {
      cloudwatch_metrics_enabled = true
      metric_name                = "ip-rate"
      sampled_requests_enabled   = true
    }
  }
  visibility_config {
    cloudwatch_metrics_enabled = true
    metric_name                = local.name
    sampled_requests_enabled   = true
  }
}

resource "aws_wafv2_web_acl_association" "api" {
  count        = var.regional_waf_enabled ? 1 : 0
  resource_arn = aws_lb.api.arn
  web_acl_arn  = aws_wafv2_web_acl.api[0].arn
}

# ---------------------------------------------------------------- infrastructure alarms (app-level alerts: modern/ops/alerts)
resource "aws_sns_topic" "alarms" {
  name              = "${local.name}-alarms"
  kms_master_key_id = aws_kms_key.data.id
}

resource "aws_sns_topic_subscription" "email" {
  topic_arn = aws_sns_topic.alarms.arn
  protocol  = "email"
  endpoint  = var.alarm_email
}

locals {
  alarms = {
    alb-5xx         = { ns = "AWS/ApplicationELB", metric = "HTTPCode_Target_5XX_Count", stat = "Sum", threshold = 20, cmp = "GreaterThanThreshold", dims = { LoadBalancer = aws_lb.api.arn_suffix } }
    alb-unhealthy   = { ns = "AWS/ApplicationELB", metric = "UnHealthyHostCount", stat = "Maximum", threshold = 0, cmp = "GreaterThanThreshold", dims = { LoadBalancer = aws_lb.api.arn_suffix, TargetGroup = aws_lb_target_group.api.arn_suffix } }
    alb-p95-latency = { ns = "AWS/ApplicationELB", metric = "TargetResponseTime", stat = "p95", threshold = 2, cmp = "GreaterThanThreshold", dims = { LoadBalancer = aws_lb.api.arn_suffix } }
    rds-cpu         = { ns = "AWS/RDS", metric = "CPUUtilization", stat = "Average", threshold = 80, cmp = "GreaterThanThreshold", dims = { DBInstanceIdentifier = aws_db_instance.pg.identifier } }
    rds-storage     = { ns = "AWS/RDS", metric = "FreeStorageSpace", stat = "Minimum", threshold = 10737418240, cmp = "LessThanThreshold", dims = { DBInstanceIdentifier = aws_db_instance.pg.identifier } }
    rds-connections = { ns = "AWS/RDS", metric = "DatabaseConnections", stat = "Maximum", threshold = 400, cmp = "GreaterThanThreshold", dims = { DBInstanceIdentifier = aws_db_instance.pg.identifier } }
    redis-memory    = { ns = "AWS/ElastiCache", metric = "DatabaseMemoryUsagePercentage", stat = "Maximum", threshold = 80, cmp = "GreaterThanThreshold", dims = { ReplicationGroupId = aws_elasticache_replication_group.redis.id } }
  }
}

resource "aws_cloudwatch_metric_alarm" "infra" {
  for_each            = local.alarms
  alarm_name          = "${local.name}-${each.key}"
  namespace           = each.value.ns
  metric_name         = each.value.metric
  extended_statistic  = startswith(each.value.stat, "p") ? each.value.stat : null
  statistic           = startswith(each.value.stat, "p") ? null : each.value.stat
  period              = 60
  evaluation_periods  = 5
  datapoints_to_alarm = 3
  threshold           = each.value.threshold
  comparison_operator = each.value.cmp
  dimensions          = each.value.dims
  treat_missing_data  = "notBreaching"
  alarm_actions       = [aws_sns_topic.alarms.arn]
  ok_actions          = [aws_sns_topic.alarms.arn]
}

output "alb_dns_name" { value = aws_lb.api.dns_name }
output "api_task_definition_family" { value = aws_ecs_task_definition.api.family }
output "migrate_task_definition" { value = aws_ecs_task_definition.migrate.arn }
output "ecs_cluster" { value = aws_ecs_cluster.this.name }
output "app_subnets" { value = aws_subnet.app[*].id }
output "app_security_group" { value = aws_security_group.app.id }
output "db_endpoint" { value = aws_db_instance.pg.address }
