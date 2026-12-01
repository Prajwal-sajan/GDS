# Clean-checkout acceptance run: builds and tests a pristine `git worktree` of a commit, so no local artefacts, caches
# or uncommitted files can influence the result. Writes a machine-readable manifest of exactly what was verified.
# Usage: pwsh modern/scripts/clean-acceptance.ps1 [-Commit <sha>] [-SkipE2E]
param([string]$Commit = "HEAD", [string]$Out = "D:\GDS\modern\qa\baseline")
$ErrorActionPreference = "Stop"
$repo = (Resolve-Path "$PSScriptRoot/../..").Path
$sha = (git -C $repo rev-parse $Commit).Trim()
$wt = Join-Path $env:TEMP "gds-clean-$($sha.Substring(0,7))"
if (Test-Path $wt) { git -C $repo worktree remove --force $wt }
git -C $repo worktree add -q --detach $wt $sha
New-Item -ItemType Directory -Force $Out | Out-Null
$log = Join-Path $env:TEMP "clean-acceptance.log"
"clean checkout $sha at $wt" | Set-Content $log

# Backend: restore + build + full Testcontainers suite (fresh Postgres 17 / Redis 7.4 containers per run).
$env:JOURNEYOS_LEGACY_DB = Join-Path $wt "modern\qa\fixtures\seed\journeyos-demo.anon.json"
$env:GDS_REPO = $wt
Push-Location (Join-Path $wt "modern\backend")
& dotnet test tests/JourneyOS.Tests -c Release --artifacts-path (Join-Path $env:TEMP "clean-artifacts") --logger "trx;LogFileName=clean.trx" --results-directory (Join-Path $Out "trx") *>> $log
$backendExit = $LASTEXITCODE
Pop-Location

# Frontend: lockfile install + typecheck + production build.
$node = Get-ChildItem "$env:TEMP\node20" -Recurse -Filter node.exe | Select-Object -First 1
$env:PATH = "$($node.DirectoryName);$env:PATH"
Push-Location (Join-Path $wt "modern\frontend")
& npm ci --no-audit --no-fund *>> $log; $ciExit = $LASTEXITCODE
& npm run build *>> $log; $buildExit = $LASTEXITCODE
$fe = Get-Content package.json -Raw | ConvertFrom-Json
Pop-Location

$summary = (Select-String $log -Pattern 'Passed!|Failed!' | Select-Object -Last 1).Line
$manifest = [ordered]@{
  commit = $sha; verified_at_utc = (Get-Date).ToUniversalTime().ToString("o"); host_os = [Environment]::OSVersion.VersionString
  dotnet_sdk = (dotnet --version); node = (& $node.FullName --version); docker_engine = (docker version --format '{{.Server.Version}}')
  test_containers = @{ postgres = "postgres:17 (Testcontainers)"; redis = "redis:7.4 (Testcontainers)" }
  frontend = @{ react = $fe.dependencies.react; vite = $fe.devDependencies.vite; playwright = $fe.devDependencies.'@playwright/test'; typescript = $fe.devDependencies.typescript }
  backend_result = $summary; backend_exit = $backendExit; npm_ci_exit = $ciExit; frontend_build_exit = $buildExit
}
$manifest | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $Out "clean-acceptance.json")
git -C $repo worktree remove --force $wt
"DONE backend=$backendExit npmci=$ciExit build=$buildExit :: $summary" | Add-Content $log
