# Bootstrap state lives in the bucket it creates (after the first local apply: terraform init -migrate-state ...)
key          = "journeyos/bootstrap/terraform.tfstate"
region       = "ap-south-1"
encrypt      = true
use_lockfile = true
