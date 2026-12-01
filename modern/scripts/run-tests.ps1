param([string]$Filter = '', [string]$Log = "$env:TEMP\ut-run.log")
$env:JOURNEYOS_LEGACY_DB = 'D:\GDS\modern\qa\fixtures\seed\journeyos-demo.anon.json'
$env:GDS_REPO = 'D:\GDS'
Set-Location D:\GDS\modern\backend
$a = @('test', 'tests/JourneyOS.Tests', '--artifacts-path', "$env:TEMP\jos-test-artifacts")
if ($Filter) { $a += @('--filter', $Filter) }
& dotnet @a *> $Log
'DONE' | Add-Content $Log
