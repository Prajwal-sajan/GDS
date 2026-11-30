<#
.SYNOPSIS
  H-18 backup/restore drill (LOCAL ONLY). Dumps the dev database from the docker Postgres container, restores it into a
  scratch database, and proves the restore is complete and consistent:
    * every public table has the same row count,
    * applied EF migrations are identical,
    * all CHECK / UNIQUE / FK constraints are present and validated,
    * business invariants hold on the restored copy (no live double-booked seat segment, refund+charge <= fare,
      every live passenger has exactly one active Booked allocation).
  Measures RPO inputs (dump size/time) and RTO (restore time). The source DB is only read; the scratch DB is dropped.
.EXAMPLE
  pwsh modern/scripts/backup-restore-drill.ps1
#>
param(
    [string]$Container = 'journeyos-postgres-1',
    [string]$User = 'journeyos',
    [string]$Database = 'journeyos',
    [string]$OutDir = (Join-Path $PSScriptRoot '..\..\docs\production\evidence'),
    [switch]$KeepDump
)
$ErrorActionPreference = 'Stop'
$scratch = "${Database}_restore_drill"
$dumpIn = "/tmp/drill.dump"
function Psql([string]$db, [string]$sql) {
    $r = docker exec $Container psql -U $User -d $db -v ON_ERROR_STOP=1 -At -F '|' -c $sql
    if ($LASTEXITCODE -ne 0) { throw "psql failed on $db : $sql" }
    return $r
}
$countsSql = @"
SELECT string_agg(format('%s=%s', t, (xpath('/row/c/text()', query_to_xml(format('select count(*) as c from public.%I', t), false, true, '')))[1]::text), ';' ORDER BY t)
FROM (SELECT tablename AS t FROM pg_tables WHERE schemaname='public') x;
"@
$invariantSql = @"
SELECT 'double_booked_segments', count(*) FROM seat_allocations a JOIN seat_allocations b
  ON a.trip_id=b.trip_id AND a.coach_seat_id=b.coach_seat_id AND a.id<b.id AND a.is_active AND b.is_active
 AND a.from_seq < b.to_seq AND b.from_seq < a.to_seq
UNION ALL SELECT 'refund_over_fare', count(*) FROM booking_passengers WHERE coalesce(refund_amount,0)+coalesce(cancellation_charge,0) > fare
UNION ALL SELECT 'live_pax_without_one_alloc', count(*) FROM booking_passengers p JOIN bookings b ON b.id=p.booking_id
  WHERE b.status<>'CANCELLED' AND p.status='CONFIRMED'
    AND (SELECT count(*) FROM seat_allocations s WHERE s.booking_passenger_id=p.id AND s.is_active AND s.kind=2 /* AllocationKind.Booked */ AND s.trip_id=b.trip_id) <> 1
UNION ALL SELECT 'unvalidated_constraints', count(*) FROM pg_constraint c JOIN pg_namespace n ON n.oid=c.connamespace WHERE n.nspname='public' AND NOT c.convalidated;
"@
$constraintsSql = "SELECT count(*) FROM pg_constraint c JOIN pg_namespace n ON n.oid=c.connamespace WHERE n.nspname='public'"
$migrationsSql = 'SELECT string_agg("MigrationId", '','' ORDER BY "MigrationId") FROM "__EFMigrationsHistory"'

$sw = [Diagnostics.Stopwatch]::StartNew()
docker exec $Container pg_dump -U $User -d $Database -Fc -f $dumpIn; if ($LASTEXITCODE) { throw 'pg_dump failed' }
$dumpMs = $sw.ElapsedMilliseconds
$dumpBytes = [long](docker exec $Container stat -c %s $dumpIn)

# snapshot the source AFTER the dump; the dev API may be writing, so compare against a consistent dump-time view by
# restoring and then re-dumping counts from the source only when the API is idle. Report drift instead of hiding it.
$srcCounts = Psql $Database $countsSql
$srcMig = Psql $Database $migrationsSql
$srcCons = Psql $Database $constraintsSql

Psql 'postgres' "DROP DATABASE IF EXISTS $scratch WITH (FORCE)" | Out-Null
Psql 'postgres' "CREATE DATABASE $scratch" | Out-Null
$sw.Restart()
docker exec $Container pg_restore -U $User -d $scratch --no-owner --exit-on-error $dumpIn; if ($LASTEXITCODE) { throw 'pg_restore failed' }
$restoreMs = $sw.ElapsedMilliseconds

$dstCounts = Psql $scratch $countsSql
$dstMig = Psql $scratch $migrationsSql
$dstCons = Psql $scratch $constraintsSql
$inv = Psql $scratch $invariantSql

$failures = @()
if ($srcCounts -ne $dstCounts) {
    $s = @{}; foreach ($kv in $srcCounts -split ';') { $k, $v = $kv -split '='; $s[$k] = $v }
    foreach ($kv in $dstCounts -split ';') { $k, $v = $kv -split '='; if ($s[$k] -ne $v) { $failures += "rowcount $k src=$($s[$k]) restored=$v" } }
}
if ($srcMig -ne $dstMig) { $failures += 'migration history differs' }
if ($srcCons -ne $dstCons) { $failures += "constraint count src=$srcCons restored=$dstCons" }
foreach ($line in $inv) { $n, $c = $line -split '\|'; if ([int]$c -ne 0) { $failures += "invariant $n = $c" } }

Psql 'postgres' "DROP DATABASE IF EXISTS $scratch WITH (FORCE)" | Out-Null
if (-not $KeepDump) { docker exec $Container rm -f $dumpIn | Out-Null }

$tables = ($dstCounts -split ';').Count
$result = [ordered]@{
    at = (Get-Date).ToUniversalTime().ToString('o'); source = "$Container/$Database"; tables = $tables
    dump_ms = $dumpMs; dump_bytes = $dumpBytes; restore_ms = $restoreMs; constraints = [int]$dstCons
    migrations = ($dstMig -split ',').Count; invariants = $inv; failures = $failures; passed = ($failures.Count -eq 0)
}
New-Item -ItemType Directory -Force $OutDir | Out-Null
$result | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $OutDir 'backup-restore-drill.json')
$result | ConvertTo-Json -Depth 4
if ($failures.Count) { Write-Host "DRILL FAILED" -ForegroundColor Red; exit 1 } else { Write-Host "DRILL PASSED" -ForegroundColor Green }
