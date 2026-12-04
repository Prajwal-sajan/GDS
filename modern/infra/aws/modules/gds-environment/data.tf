# ---------------------------------------------------------------- encryption key for data + secrets
resource "aws_kms_key" "data" {
  description         = "${local.name} data (RDS, ElastiCache, Secrets, logs)"
  enable_key_rotation = true
  policy = jsonencode({
    Version = "2012-10-17"
    Statement = [
      { Sid = "root", Effect = "Allow", Principal = { AWS = "arn:aws:iam::${data.aws_caller_identity.me.account_id}:root" }, Action = "kms:*", Resource = "*" },
      { Sid = "logs", Effect = "Allow", Principal = { Service = "logs.${var.region}.amazonaws.com" }, Resource = "*",
      Action = ["kms:Encrypt*", "kms:Decrypt*", "kms:ReEncrypt*", "kms:GenerateDataKey*", "kms:Describe*"] },
    ]
  })
}

# ---------------------------------------------------------------- PostgreSQL 17, Multi-AZ, encrypted, PITR
resource "random_password" "db" {
  length  = 40
  special = false
}

resource "aws_db_subnet_group" "this" {
  name       = local.name
  subnet_ids = aws_subnet.data[*].id
}

resource "aws_db_parameter_group" "pg17" {
  name   = "${local.name}-pg17"
  family = "postgres17"
  parameter {
    name  = "rds.force_ssl"
    value = "1"
  }
  parameter {
    name  = "log_min_duration_statement"
    value = "500" # ms — slow query log
  }
  parameter {
    name  = "idle_in_transaction_session_timeout"
    value = "60000"
  }
}

resource "aws_db_instance" "pg" {
  identifier                            = local.name
  engine                                = "postgres"
  engine_version                        = "17"
  instance_class                        = var.db_instance_class
  allocated_storage                     = var.db_allocated_storage_gb
  max_allocated_storage                 = var.db_allocated_storage_gb * 4
  storage_type                          = "gp3"
  storage_encrypted                     = true
  kms_key_id                            = aws_kms_key.data.arn
  db_name                               = "journeyos"
  username                              = "journeyos"
  password                              = random_password.db.result
  multi_az                              = local.ha # prod Multi-AZ; staging single-AZ (cost) unless high_availability = true
  db_subnet_group_name                  = aws_db_subnet_group.this.name
  vpc_security_group_ids                = [aws_security_group.db.id]
  parameter_group_name                  = aws_db_parameter_group.pg17.name
  publicly_accessible                   = false
  backup_retention_period               = var.db_backup_retention_days # PITR window (RPO ≈ 5 min)
  backup_window                         = "20:30-21:30"                # 02:00–03:00 IST
  maintenance_window                    = "sun:21:30-sun:22:30"
  copy_tags_to_snapshot                 = true
  deletion_protection                   = true
  skip_final_snapshot                   = false
  final_snapshot_identifier             = "${local.name}-final"
  auto_minor_version_upgrade            = true
  performance_insights_enabled          = true
  performance_insights_kms_key_id       = aws_kms_key.data.arn
  performance_insights_retention_period = 7
  enabled_cloudwatch_logs_exports       = ["postgresql", "upgrade"]
  iam_database_authentication_enabled   = true
}

# ---------------------------------------------------------------- Redis 7 (cache + SignalR backplane), TLS + AUTH, Multi-AZ
resource "random_password" "redis" {
  length  = 48
  special = false
}

resource "aws_elasticache_subnet_group" "this" {
  name       = local.name
  subnet_ids = aws_subnet.data[*].id
}

resource "aws_elasticache_replication_group" "redis" {
  replication_group_id       = local.name
  description                = "JourneyOS cache / SignalR backplane (non-authoritative: app serves correct data when down)"
  engine                     = "redis"
  engine_version             = "7.1"
  node_type                  = var.redis_node_type
  num_cache_clusters         = local.ha ? 2 : 1
  automatic_failover_enabled = local.ha
  multi_az_enabled           = local.ha
  subnet_group_name          = aws_elasticache_subnet_group.this.name
  security_group_ids         = [aws_security_group.redis.id]
  at_rest_encryption_enabled = true
  kms_key_id                 = aws_kms_key.data.arn
  transit_encryption_enabled = true
  auth_token                 = random_password.redis.result
  snapshot_retention_limit   = 1
}

# ---------------------------------------------------------------- application secrets (injected into the task, never in env/plain text)
resource "random_password" "db_app" {
  length  = 40
  special = false
}

resource "aws_secretsmanager_secret" "app" {
  for_each   = toset(["postgres", "postgres-migrate", "postgres-app-password", "redis", "redbus-inbound", "admin-keys", "wa-encryption-key", "ota-ratings-key"])
  name       = "journeyos/${var.env}/${each.key}"
  kms_key_id = aws_kms_key.data.arn
  # prod secrets keep a 30-day recovery window; non-prod can be recreated immediately after a teardown
  recovery_window_in_days = local.prod ? 30 : 0
}

locals {
  pg_common = "Host=${aws_db_instance.pg.address};Port=5432;Database=journeyos;SSL Mode=VerifyFull;Root Certificate=/etc/ssl/certs/rds-global-bundle.pem;Timeout=5;Command Timeout=30"
}

# API + worker: DML-only role created/updated by the migrate task (Program.cs `migrate`, Database:AppRole).
resource "aws_secretsmanager_secret_version" "postgres" {
  secret_id     = aws_secretsmanager_secret.app["postgres"].id
  secret_string = "${local.pg_common};Username=journeyos_app;Password=${random_password.db_app.result};Maximum Pool Size=${var.db_pool_size}"
}

# Schema owner: used ONLY by the one-off migrate task.
resource "aws_secretsmanager_secret_version" "postgres_migrate" {
  secret_id     = aws_secretsmanager_secret.app["postgres-migrate"].id
  secret_string = "${local.pg_common};Username=journeyos;Password=${random_password.db.result};Maximum Pool Size=5;Command Timeout=600"
}

resource "aws_secretsmanager_secret_version" "postgres_app_password" {
  secret_id     = aws_secretsmanager_secret.app["postgres-app-password"].id
  secret_string = random_password.db_app.result
}

resource "aws_secretsmanager_secret_version" "redis" {
  secret_id     = aws_secretsmanager_secret.app["redis"].id
  secret_string = "${aws_elasticache_replication_group.redis.primary_endpoint_address}:6379,ssl=true,password=${random_password.redis.result},abortConnect=false"
}
# redbus-inbound, admin-keys, wa-encryption-key and ota-ratings-key values are set out-of-band (aws secretsmanager put-secret-value)
# by the release manager; Terraform never sees them.
