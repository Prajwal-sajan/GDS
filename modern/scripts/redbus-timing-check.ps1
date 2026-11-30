# Verifies that an operator timing change (delay) on a trip is reflected in RedBus search times and enqueues UPDATE_SERVICE.
param([string]$Base = "http://localhost:5080", [long]$InventoryId = 8, [long]$TripId, [string]$Doj = "", [int]$Minutes = 30, [string]$AdminKey = "dev-owner-key")
$ErrorActionPreference = "Stop"
$a = @{ 'X-Admin-Key' = $AdminKey }
function Find {
  foreach ($c in (Invoke-RestMethod "$Base/redbus/cities").cities) {
    $dests = Invoke-RestMethod "$Base/redbus/destinationBySource?source=$($c.id)"
    foreach ($d in @($dests.cities ?? $dests)) {
      $s = (Invoke-WebRequest "$Base/redbus/search?source=$($c.id)&destination=$($d.id)&doj=$Doj").Content | ConvertFrom-Json -AsHashtable
      $t = @($s.availableTrips) | Where-Object { "$($_.id)" -eq "$InventoryId" } | Select-Object -First 1
      if ($t) { return $t }
    }
  }
}
$before = Find; if (-not $before) { Write-Host "FAIL inventory $InventoryId not in search for $Doj" -ForegroundColor Red; exit 1 }
Invoke-RestMethod "$Base/api/admin/trips/$TripId/delay" -Method Post -Headers $a -ContentType application/json -Body (@{ minutes = $Minutes; reason = "RedBus timing check"; notify = $false } | ConvertTo-Json) | Out-Null
try {
  $after = Find
  $okDep = ([datetime]$after.departureTime - [datetime]$before.departureTime).TotalMinutes -eq $Minutes
  $okBp = ([datetime]$after.boardingTimes[0].time - [datetime]$before.boardingTimes[0].time).TotalMinutes -eq $Minutes
  Write-Host "departure $($before.departureTime) -> $($after.departureTime) $(if($okDep){'PASS'}else{'FAIL'})"
  Write-Host "boarding  $($before.boardingTimes[0].time) -> $($after.boardingTimes[0].time) $(if($okBp){'PASS'}else{'FAIL'})"
  $ob = Invoke-RestMethod "$Base/api/admin/integrations/redbus/outbox" -Headers $a
  # Pending rows are coalesced per inventory (dedup), so assert a pending UPDATE_SERVICE for this date exists.
  $u = @($ob) | Where-Object { $_.actionType -eq "UPDATE_SERVICE" -and $_.status -eq "Pending" -and $_.payloadJson -like "*$Doj*" }
  Write-Host "UPDATE_SERVICE queued: $(if($u){'PASS'}else{'FAIL'})"
} finally {
  Invoke-RestMethod "$Base/api/admin/trips/$TripId/delay" -Method Post -Headers $a -ContentType application/json -Body (@{ minutes = 0; reason = ""; notify = $false } | ConvertTo-Json) | Out-Null
  $back = Find
  Write-Host "reverted  $($back.departureTime) $(if($back.departureTime -eq $before.departureTime){'PASS'}else{'FAIL'})"
}
