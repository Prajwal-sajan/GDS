# Dev/E2E API launcher (local only). The login limiter stays at its production default (20/min) unless overridden here;
# the full e2e suite provisions ~35 users in < 3 min, so the local e2e API raises it (DEF-007). Backend tests already use 100000.
Set-Location D:\GDS\modern\backend
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:Auth__LoginPerMinute = '500'
if (-not $env:OTA_RATINGS_CREDENTIAL_KEY) { throw 'Set OTA_RATINGS_CREDENTIAL_KEY (64 hex chars) for the local API; it is never committed.' }
dotnet run --project src/JourneyOS.Api --urls http://localhost:5080 *> "$env:TEMP\api.log"
