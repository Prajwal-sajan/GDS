# Audit A-05/A-06: apply the legacy money repair to the local dev database and reconcile independently in SQL.
# Run the verb twice (idempotency) and compare before/after. Writes JSON evidence. Stop the API first (bin lock).
param([string]$Tenant = "demo", [string]$Out = "D:\GDS\docs\production\evidence\legacy-money-repair.json")
$ErrorActionPreference = "Stop"
if (-not $env:ASPNETCORE_ENVIRONMENT) { $env:ASPNETCORE_ENVIRONMENT = "Development" } # local dev connection string; staging/prod supply their own
$u = docker exec journeyos-postgres-1 printenv POSTGRES_USER
$d = docker exec journeyos-postgres-1 printenv POSTGRES_DB
function Q([string]$sql) { (docker exec journeyos-postgres-1 psql -U $u -d $d -At -F '|' -c $sql) -join "`n" }
$recon = @"
select
 (select count(*) from bookings b join (select booking_id, sum(fare) f from booking_passengers group by booking_id) s on s.booking_id=b.id where abs(b.total_fare - s.f) > 0.01) as bookings_total_ne_sum_fare,
 (select count(*) from booking_passengers where abs(fare - base_fare - gst) > 0.01) as pax_fare_ne_base_plus_gst,
 (select count(*) from cancellations c where not exists (select 1 from refunds r where r.cancellation_id = c.id)) as cancellations_without_refund,
 (select count(*) from cancellations c where abs(c.refund - coalesce((select sum(amount) from refunds r where r.cancellation_id=c.id),0)) > 0.01) as refund_amount_mismatch,
 (select count(*) from bookings b where b.status <> 'CONFIRMED' and exists (select 1 from cancellations c where c.booking_id=b.id)
   and abs((select sum(charge+refund) from cancellations c where c.booking_id=b.id) - (select coalesce(sum(cancellation_charge+refund_amount),0) from booking_passengers p where p.booking_id=b.id and p.status='CANCELLED')) > 0.01) as bookings_cancel_money_unreconciled,
 (select coalesce(sum(gst),0) from booking_passengers) as total_pax_gst,
 (select coalesce(sum(amount),0) from refunds) as total_refunds
"@
$before = Q $recon
$exe = "D:\GDS\modern\backend\src\JourneyOS.Api"
$run1 = (dotnet run --project $exe --no-launch-profile -- repair-legacy-money $Tenant 2>&1 | Select-String 'Tenant ' | ForEach-Object Line) -join ' '
$mid = Q $recon
$run2 = (dotnet run --project $exe --no-build --no-launch-profile -- repair-legacy-money $Tenant 2>&1 | Select-String 'Tenant ' | ForEach-Object Line) -join ' '
$after = Q $recon
$cols = "bookings_total_ne_sum_fare","pax_fare_ne_base_plus_gst","cancellations_without_refund","refund_amount_mismatch","bookings_cancel_money_unreconciled","total_pax_gst","total_refunds"
function Obj($row) { $v = $row -split '\|'; $o = [ordered]@{}; for ($i=0;$i -lt $cols.Count;$i++) { $o[$cols[$i]] = $v[$i] }; $o }
$res = [ordered]@{ at = (Get-Date).ToUniversalTime().ToString("o"); tenant = $Tenant; before = Obj $before; run1 = $run1; afterRun1 = Obj $mid; run2_idempotency = $run2; afterRun2 = Obj $after;
  idempotent = ($mid -eq $after) }
$res | ConvertTo-Json -Depth 4 | Set-Content $Out
$res | ConvertTo-Json -Depth 4
"DONE"
