<#
.SYNOPSIS
  AWS staging acceptance for one release. Run from an allow-listed network (staging WAF) with AWS SSO credentials for the
  staging account (read + ecs:RunTask on the migrate task). Writes evidence to modern/ops/aws/AWS_STAGING_TEST_EXECUTION_EVIDENCE/<sha>/.
  Never point this at production: the write phase creates and cancels synthetic bookings.
.EXAMPLE
  pwsh modern/scripts/staging-acceptance.ps1 -Url https://dxxxx.cloudfront.net -Sha <40-hex> -AlbDns journeyos-staging-123.ap-south-1.elb.amazonaws.com `
       -RedBusSecret (Read-Host -AsSecureString) -Subnets subnet-a,subnet-b -SecurityGroup sg-x
#>
param(
  [Parameter(Mandatory)][string]$Url,
  [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$Sha,
  [Parameter(Mandatory)][string]$AlbDns,
  [Parameter(Mandatory)][securestring]$RedBusSecret,
  [Parameter(Mandatory)][string[]]$Subnets,
  [Parameter(Mandatory)][string]$SecurityGroup,
  [ValidateSet('ENABLED','DISABLED')][string]$AssignPublicIp = 'ENABLED', # staging credit profile has no NAT
  [string]$Cluster = 'journeyos-staging',
  [string]$Region = 'ap-south-1',
  [switch]$SkipBrowser
)
$ErrorActionPreference = 'Stop'
if ($Url -notmatch 'staging|cloudfront\.net') { throw 'Refusing: URL does not look like staging.' }
$root = Split-Path $PSScriptRoot -Parent
$out = Join-Path $root "ops/aws/AWS_STAGING_TEST_EXECUTION_EVIDENCE/$Sha"; New-Item -ItemType Directory -Force $out | Out-Null
$results = [ordered]@{}
function Check($name, [scriptblock]$body) {
  $t = Get-Date
  try { $detail = & $body; $results[$name] = @{ status = 'PASS'; detail = "$detail"; seconds = [int]((Get-Date) - $t).TotalSeconds } }
  catch { $results[$name] = @{ status = 'FAIL'; detail = $_.Exception.Message; seconds = [int]((Get-Date) - $t).TotalSeconds } }
  '{0,-34} {1}' -f $name, $results[$name].status | Write-Host
}

Check 'health_ready' { $r = Invoke-RestMethod "$Url/health/ready" -TimeoutSec 15; if (-not $r.postgres) { throw "postgres=$($r.postgres)" }; "redis=$($r.redis)" }
Check 'release_marker' { $m = (Invoke-WebRequest "$Url/RELEASE" -UseBasicParsing).Content.Trim(); if ($m -ne $Sha) { throw "web is on $m" }; $m }
Check 'security_headers' {
  $h = (Invoke-WebRequest "$Url/" -UseBasicParsing).Headers
  foreach ($k in 'Strict-Transport-Security', 'Content-Security-Policy', 'X-Content-Type-Options', 'X-Frame-Options') { if (-not $h[$k]) { throw "missing $k" } }
  'HSTS, CSP, nosniff, DENY present'
}
Check 'spa_deep_link' { $r = Invoke-WebRequest "$Url/no/such/route" -UseBasicParsing; if ($r.StatusCode -ne 200 -or $r.Content -notmatch '<div id="root"') { throw "status $($r.StatusCode)" }; 'index.html served' }
Check 'alb_direct_access_denied' {
  try { $r = Invoke-WebRequest "http://$AlbDns/health/ready" -UseBasicParsing -TimeoutSec 10; throw "ALB answered $($r.StatusCode)" }
  catch { if ($_.Exception.Message -like 'ALB answered*') { throw }; 'blocked (SG prefix list / 403)' }
}
Check 'admin_requires_auth' {
  try { Invoke-WebRequest "$Url/api/admin/iam/users" -UseBasicParsing | Out-Null; throw 'unauthenticated request succeeded' }
  catch { if ($_.Exception.Response.StatusCode.value__ -in 401, 403) { "status $($_.Exception.Response.StatusCode.value__)" } else { throw } }
}
Check 'external_delivery_disabled' {
  $td = aws ecs describe-services --region $Region --cluster $Cluster --services worker --query 'services[0].taskDefinition' --output text
  $v = aws ecs describe-task-definition --region $Region --task-definition $td --query "taskDefinition.containerDefinitions[0].environment[?name=='Safety__ExternalDelivery'].value" --output text
  if ($v -ne 'Disabled') { throw "Safety__ExternalDelivery=$v" }; 'Disabled'
}
Check 'api_tasks_running' {
  $n = aws ecs describe-services --region $Region --cluster $Cluster --services api --query 'services[0].runningCount' --output text
  if ([int]$n -lt 2) { throw "only $n api task(s): multi-instance behaviour not exercised" }; "$n tasks"
}

$secret = [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($RedBusSecret))
Check 'load_race_write' {
  node (Join-Path $root 'scripts/load-test.mjs') --base $Url --secret $secret --read-workers 32 --read-seconds 120 --race 40 --write-workers 12 `
    --pg-container none --out (Join-Path $out 'load-test.json') | Tee-Object (Join-Path $out 'load-test.log') | Out-Null
  if ($LASTEXITCODE -ne 0) { throw "load-test exit $LASTEXITCODE (see load-test.log)" }; 'see load-test.json'
}
Check 'data_integrity_after_load' {
  $net = "awsvpcConfiguration={subnets=[$($Subnets -join ',')],securityGroups=[$SecurityGroup],assignPublicIp=$AssignPublicIp}"
  $task = aws ecs run-task --region $Region --cluster $Cluster --task-definition "$Cluster-migrate" --launch-type FARGATE `
    --overrides '{\"containerOverrides\":[{\"name\":\"migrate\",\"command\":[\"verify-integrity\"]}]}' --network-configuration $net --query 'tasks[0].taskArn' --output text
  aws ecs wait tasks-stopped --region $Region --cluster $Cluster --tasks $task
  $code = aws ecs describe-tasks --region $Region --cluster $Cluster --tasks $task --query 'tasks[0].containers[0].exitCode' --output text
  if ($code -ne '0') { throw "verify-integrity exit $code" }; "task $task exit 0"
}

if (-not $SkipBrowser) {
  Check 'browser_smoke' {
    Push-Location (Join-Path $root 'frontend')
    try {
      $env:JOURNEYOS_API = $Url; $env:E2E_PORT = '5176'
      npx playwright test -g 'login|sign-in|schedules|crm|agent clicks through Sell' --reporter=line 2>&1 | Tee-Object (Join-Path $out 'browser.log') | Out-Null
      if ($LASTEXITCODE -ne 0) { throw "playwright exit $LASTEXITCODE (see browser.log)" }; 'passed'
    } finally { Pop-Location }
  }
}

$summary = [ordered]@{ sha = $Sha; url = $Url; at = (Get-Date).ToUniversalTime().ToString('o'); results = $results
  passed = @($results.Values | ? status -eq 'PASS').Count; failed = @($results.Values | ? status -eq 'FAIL').Count }
$summary | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $out 'summary.json')
"`n$($summary.passed) passed, $($summary.failed) failed -> $out"
if ($summary.failed) { exit 1 }
