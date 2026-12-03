# Non-secret backend settings (bucket + KMS key are passed at init: -backend-config=bucket=... -backend-config=kms_key_id=...)
key          = "journeyos/staging/terraform.tfstate"
region       = "ap-south-1"
encrypt      = true
use_lockfile = true # S3 native state locking (Terraform >= 1.10); no DynamoDB table
