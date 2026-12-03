#!/bin/sh
# Offline validation only: downloads providers, never calls AWS APIs, never creates resources.
set -e
cd /w
# Provider is downloaded once into a shared cache (mount a volume at /cache to reuse it across runs).
mkdir -p /cache
export TF_PLUGIN_CACHE_DIR=/cache TF_PLUGIN_CACHE_MAY_BREAK_DEPENDENCY_LOCK_FILE=1
terraform fmt -check -recursive -no-color && echo FMT_OK
for d in bootstrap envs/staging envs/prod; do
  echo "== $d $(date +%T)"
  (cd "$d" && { terraform init -backend=false -input=false -no-color > /tmp/init.log 2>&1 || { cat /tmp/init.log; exit 1; }; } \
   && terraform validate -no-color && rm -rf .terraform)
done
echo VALIDATE_OK
