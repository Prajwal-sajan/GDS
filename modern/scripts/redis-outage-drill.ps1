#requires -Version 7
# Redis outage drill: proves bookings stay correct with Redis down and the cache recovers after restart.
# Usage: pwsh modern/scripts/redis-outage-drill.ps1 [-Base http://localhost:5080] [-Container journeyos-redis-1] [-Log path]
param([string]$Base = "http://localhost:5080", [string]$Container = "journeyos-redis-1", [string]$Log = "D:\GDS\modern\.redis-drill.log")
$ErrorActionPreference = "Continue"
$smoke = Join-Path $PSScriptRoot "redbus-smoke.ps1"
$fail = 0
function Say($m) { $m | Tee-Object -FilePath $Log -Append | Out-Host }
function Health { $r = Invoke-WebRequest "$Base/health/ready" -SkipHttpErrorCheck; "$($r.StatusCode) $($r.Content)" }
Remove-Item $Log -ErrorAction SilentlyContinue

Say "== baseline: $(Health)"
Say "== stopping $Container"; docker stop $Container | Out-Null
Start-Sleep 3
$h = Health; Say "== redis down: $h"
if ($h -notmatch '^200 .*"redis":false.*"degraded":true') { Say "FAIL readiness should stay 200 and report degraded"; $fail++ }

Say "== booking flow with redis down"
$t0 = Get-Date
pwsh -NoProfile -File $smoke -Base $Base *>&1 | ForEach-Object { Say "  $_" }
if ($LASTEXITCODE -ne 0) { Say "FAIL booking flow during outage"; $fail++ }
Say ("   took {0:n1}s" -f ((Get-Date) - $t0).TotalSeconds)

Say "== starting $Container"; docker start $Container | Out-Null
$ok = $false
foreach ($i in 1..30) { Start-Sleep 2; if ((Health) -match '"redis":true') { $ok = $true; break } }
Say "== after restart: $(Health)"
if (-not $ok) { Say "FAIL API did not reconnect to redis within 60s"; $fail++ }

Say "== booking flow after recovery"
pwsh -NoProfile -File $smoke -Base $Base *>&1 | ForEach-Object { Say "  $_" }
if ($LASTEXITCODE -ne 0) { Say "FAIL booking flow after recovery"; $fail++ }

Say ($fail ? "DRILL FAILED ($fail)" : "DRILL PASSED")
"EXIT $fail" | Add-Content $Log
