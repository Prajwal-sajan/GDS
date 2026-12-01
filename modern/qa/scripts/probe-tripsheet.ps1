$h = @{ 'X-Admin-Key' = 'dev-owner-key' }
$base = (Get-Date).ToUniversalTime().AddHours(5.5)
for ($i = 0; $i -lt 14; $i++) {
  $d = $base.AddDays($i).ToString('yyyy-MM-dd')
  $l = Invoke-RestMethod "http://127.0.0.1:5080/api/admin/legacy/trips?date=$d" -Headers $h
  foreach ($t in @($l.trips | Where-Object { $_.pnr_count -gt 0 })) {
    $s = Invoke-RestMethod "http://127.0.0.1:5080/api/admin/trip-sheets/$($t.id)" -Headers $h
    $st = ($s.passengers | Group-Object status | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ','
    "$d trip=$($t.id) pnr_count=$($t.pnr_count) sheetPax=$(@($s.passengers).Count) statuses=[$st]"
  }
}
