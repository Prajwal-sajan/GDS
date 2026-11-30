# End-to-end verification runner: backend unit tests, then parity specs one by one.
# Writes one summary line per step to e2e\verify-sum.txt and full logs to e2e\verify-*.log. Every step is time-boxed.
$dir = 'D:\GDS\modern\frontend\e2e'
$sum = Join-Path $dir 'verify-sum.txt'
Set-Content $sum "started $(Get-Date -Format s)"

function Step([string]$name, [string]$exe, [string[]]$argv, [string]$cwd, [int]$seconds) {
  $log = Join-Path $dir "verify-$name.log"
  $t = Get-Date
  $p = Start-Process $exe -ArgumentList $argv -WorkingDirectory $cwd -RedirectStandardOutput $log -RedirectStandardError "$log.err" -NoNewWindow -PassThru
  if (-not $p.WaitForExit($seconds * 1000)) { taskkill /T /F /PID $p.Id | Out-Null; $res = 'TIMEOUT' }  # whole tree: npx leaves playwright workers behind
  else {
    $res = (Select-String -Path $log -Pattern '^\s+\d+ (passed|failed|flaky|did not run)|Passed!|Failed!|Total tests|^\s+Failed\s' | ForEach-Object { $_.Line.Trim() }) -join ' ; '
    if (-not $res) { $res = "exit $($p.ExitCode)" }
  }
  Add-Content $sum ("{0} :: {1} ({2}s)" -f $name, $res, [int]((Get-Date) - $t).TotalSeconds)
}

# separate artifacts folder: the running API (needed by the parity specs) locks bin\Debug\JourneyOS.Api.exe
$env:JOURNEYOS_LEGACY_DB = 'D:\GDS\data\db.json'
Step 'unit' 'dotnet' @('test', 'tests/JourneyOS.Tests', '-nologo', '--artifacts-path', "$env:TEMP\jos-test-artifacts") 'D:\GDS\modern\backend' 900
$specs = 'full-sweep','settings','accounts','accounts-receivables','accounts-transactions','invoices','reports','agent-loyalty','staff-payroll','routes','route-editor','schedules','schedule-overlay','trips','shell','fleet','comms','crm','staff','ota-verifier'
foreach ($s in $specs) { Step $s 'npx.cmd' @('playwright', 'test', '-c', 'playwright.parity.config.ts', "$s.parity", '--reporter=line') 'D:\GDS\modern\frontend' ($(if ($s -eq 'full-sweep') { 1200 } else { 480 })) }
Add-Content $sum "ALL_DONE $(Get-Date -Format s)"
