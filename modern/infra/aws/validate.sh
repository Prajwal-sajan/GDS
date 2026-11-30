#!/bin/sh
# Offline validation only: downloads providers, never calls AWS APIs, never creates resources.
set -e
cd /w
terraform fmt -check -recursive
terraform init -backend=false -input=false -no-color > /tmp/init.log 2>&1 || { cat /tmp/init.log; exit 1; }
terraform validate -no-color
rm -rf .terraform
