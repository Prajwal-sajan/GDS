# Isolated certification stack: a dedicated database seeded ONLY from the committed anonymised fixture, served by an API
# built into its own output folder (never touches the developer's dev DB, dev API process or bin/ folders).
# Browser e2e, the control sweep and visual baselines run against this so their evidence never contains personal data.
#
#   pwsh modern/scripts/cert-env.ps1                -> rebuild DB + start API on :5081 (waits until /health/ready)
#   pwsh modern/scripts/cert-env.ps1 -Stop          -> stop the cert API
# Then:  $env:JOURNEYOS_API='http://127.0.0.1:5081'; $env:E2E_PORT='5174'; run-e2e.ps1 ...
param([switch]$Stop, [int]$Port = 5081, [string]$Db = "journeyos_cert", [string]$AsOf = "2026-11-18")
$ErrorActionPreference = "Stop"
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
$bin = Join-Path $env:TEMP "jos-cert-bin"
$pidFile = Join-Path $env:TEMP "jos-cert-api.pid"

if (Test-Path $pidFile) { Stop-Process -Id (Get-Content $pidFile) -Force -ErrorAction SilentlyContinue; Remove-Item $pidFile }
if ($Stop) { "cert API stopped"; return }

$seed = Join-Path $repo "modern\qa\fixtures\seed\journeyos-demo.anon.json"
if (-not (Test-Path $seed)) { throw "anonymised seed missing: $seed" }

docker exec journeyos-postgres-1 psql -U journeyos -d postgres -qc "DROP DATABASE IF EXISTS $Db WITH (FORCE)" -c "CREATE DATABASE $Db" | Out-Null
dotnet build (Join-Path $repo "modern\backend\src\JourneyOS.Api") -c Release -o $bin --nologo -v q | Out-Null
if ($LASTEXITCODE) { throw "build failed" }

$env:ASPNETCORE_ENVIRONMENT = "Development"          # local mocks only; Safety:ExternalDelivery forced off below anyway
$env:ConnectionStrings__Postgres = "Host=localhost;Port=5433;Database=$Db;Username=journeyos;Password=journeyos_dev"
$env:ConnectionStrings__Redis = "localhost:6380,defaultDatabase=5"
$env:Safety__ExternalDelivery = "Disabled"
$env:Auth__LoginPerMinute = "1000"
$env:OTA_RATINGS_CREDENTIAL_KEY = "00112233445566778899aabbccddeeff00112233445566778899aabbccddeeff"
Push-Location $bin
dotnet JourneyOS.Api.dll migrate | Out-Null
$r = dotnet JourneyOS.Api.dll import-legacy $seed demo $AsOf | Select-Object -Last 1
"import: $r"
$p = Start-Process dotnet -ArgumentList "JourneyOS.Api.dll", "--urls", "http://127.0.0.1:$Port" -WindowStyle Hidden -PassThru `
  -RedirectStandardOutput (Join-Path $env:TEMP "jos-cert-api.log") -RedirectStandardError (Join-Path $env:TEMP "jos-cert-api.err")
Pop-Location
$p.Id | Set-Content $pidFile
for ($i = 0; $i -lt 60; $i++) {
  try { if ((Invoke-WebRequest "http://127.0.0.1:$Port/health/ready" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { "cert API ready on :$Port (db $Db, as-of $AsOf)"; return } } catch { }
  Start-Sleep 1
}
throw "cert API did not become ready; see $env:TEMP\jos-cert-api.log"
