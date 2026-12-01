# Runs Playwright e2e specs with a portable Node 20 (system Node 18.17 is too old for Playwright 1.55 ESM config).
# Specs are one comma-separated string so `pwsh -File` cannot bind extra paths to other parameters.
param([string]$Specs = "e2e/audit-concurrency.spec.ts", [string]$Grep = "", [switch]$UpdateSnapshots)
$Log = "D:\GDS\modern\.pw.log"
$node = Get-ChildItem "$env:TEMP\node20" -Recurse -Filter node.exe -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $node) { throw "portable Node 20 not found under $env:TEMP\node20" }
$env:PATH = "$($node.DirectoryName);$env:PATH"
Set-Location D:\GDS\modern\frontend
$list = $Specs -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ }
$extra = @()
if ($Grep) { $extra += @('--grep', $Grep) }
if ($UpdateSnapshots) { $extra += '--update-snapshots' }
& node node_modules/@playwright/test/cli.js test @list @extra --workers=1 --reporter=line *> $Log
"EXIT $LASTEXITCODE" | Add-Content $Log
"DONE" | Add-Content $Log
