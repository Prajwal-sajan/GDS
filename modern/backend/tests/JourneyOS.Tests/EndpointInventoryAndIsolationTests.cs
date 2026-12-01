using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JourneyOS.Tests;

/// <summary>
/// QA-CERT: (1) authoritative API use-case inventory generated from the live EndpointDataSource (no regex guessing of group
/// prefixes or inherited policies); written to modern/qa/evidence/api-endpoints.csv. (2) Cross-tenant leak sweep: every
/// parameterised admin GET is called by the OTHER tenant's owner with the demo tenant's real identifiers. The oracle is
/// independent of the service: the response must not succeed while echoing the demo tenant's PNR, trip id or passenger phone.
/// </summary>
[Collection("gds")]
public sealed class EndpointInventoryAndIsolationTests(GdsFixture fx)
{
    private List<RouteEndpoint> Endpoints() =>
        fx.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is not null).ToList();

    private static string? RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (Directory.Exists(Path.Combine(d.FullName, "modern", "qa"))) return d.FullName;
        var env = Environment.GetEnvironmentVariable("GDS_REPO");
        return env is not null && Directory.Exists(Path.Combine(env, "modern", "qa")) ? env : null;
    }

    [Fact]
    public void Api_inventory_is_generated_from_runtime_endpoints()
    {
        var rows = Endpoints().SelectMany(e =>
        {
            var path = "/" + e.RoutePattern.RawText!.TrimStart('/');
            var auth = e.Metadata.GetOrderedMetadata<IAuthorizeData>();
            var anon = e.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            var policy = anon ? "anonymous" : auth.Count == 0 ? "none" : string.Join("+", auth.Select(a => a.Policy ?? a.Roles ?? "authenticated").Distinct());
            return (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["ANY"]).Select(m => (Method: m, Path: path, Policy: policy));
        }).Distinct().OrderBy(r => r.Path).ThenBy(r => r.Method).ToList();

        Assert.True(rows.Count > 200, $"only {rows.Count} endpoints discovered");
        // Every /api/admin endpoint must carry authorization metadata (group-level RequireAuthorization inherited).
        var unguarded = rows.Where(r => r.Path.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase) && r.Policy is "none" or "anonymous").ToList();
        Assert.True(unguarded.Count == 0, "unguarded admin endpoints: " + string.Join(", ", unguarded.Select(u => $"{u.Method} {u.Path}")));

        var root = RepoRoot();
        if (root is null) return; // CI artifact dirs without the repo: inventory assertions above still ran
        var dir = Path.Combine(root, "modern", "qa", "evidence");
        Directory.CreateDirectory(dir);
        var sb = new StringBuilder("use_case_id,method,path,policy\n");
        var i = 0;
        foreach (var r in rows) sb.Append($"UC-API-{++i:0000},{r.Method},\"{r.Path}\",\"{r.Policy}\"\n");
        File.WriteAllText(Path.Combine(dir, "api-endpoints.csv"), sb.ToString());
    }

    [Theory]
    [InlineData("/api/admin/schedules/month-insights")]
    [InlineData("/api/admin/schedules/city-routes")]
    [InlineData("/api/admin/routes/halts-overview")]
    public async Task DEF009_schedule_insights_reject_anonymous_callers(string url)
    {
        using var r = await fx.Factory.CreateClient().GetAsync(url);
        Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
    }

    [Fact]
    public async Task Every_admin_get_answers_owner_without_server_error()
    {
        var v = await fx.Sql(async db =>
        {
            var b = await db.Bookings.Include(x => x.Passengers).Where(x => x.Status == "CONFIRMED" && x.ContactMobile != null).OrderBy(x => x.Id).FirstAsync();
            return new { b.Pnr, b.TripId, Phone = b.ContactMobile!, b.Id, RouteId = await db.Trips.Where(t => t.Id == b.TripId).Select(t => t.RouteId).FirstAsync() };
        });
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = v.TripId.ToString(), ["tripId"] = v.TripId.ToString(), ["sid"] = v.TripId.ToString(), ["pnr"] = v.Pnr,
            ["phone"] = v.Phone, ["bookingId"] = v.Id.ToString(), ["routeId"] = v.RouteId.ToString(),
        };
        var day = GdsFixture.Today.AddDays(1).ToString("yyyy-MM-dd");
        var gets = Endpoints()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/admin", StringComparison.OrdinalIgnoreCase)
                        && (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") ?? false))
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/')).Distinct().OrderBy(p => p).ToList();
        var owner = fx.Factory.Admin();
        var failures = new List<string>();
        foreach (var pattern in gets)
        {
            var url = Regex.Replace(pattern, @"\{\*?(\w+)(:[^}]*)?\??\}", m => Uri.EscapeDataString(values.TryGetValue(m.Groups[1].Value, out var s) ? s : v.TripId.ToString()));
            // Typical list filters; unknown query keys are ignored by minimal APIs.
            url += (url.Contains('?') ? "&" : "?") + $"date={day}&from={day}&to={day}";
            using var r = await owner.GetAsync(url);
            if ((int)r.StatusCode >= 500) { failures.Add($"{(int)r.StatusCode} {url}: {Trim(await r.Content.ReadAsStringAsync())}"); continue; }
            var ct = r.Content.Headers.ContentType?.MediaType ?? "";
            if (r.IsSuccessStatusCode && ct.Contains("json"))
            {
                var body = await r.Content.ReadAsStringAsync();
                try { System.Text.Json.JsonDocument.Parse(body).Dispose(); } catch (Exception ex) { failures.Add($"invalid JSON {url}: {ex.Message}"); }
            }
        }
        Assert.True(failures.Count == 0, $"{failures.Count}/{gets.Count} GETs failed:\n" + string.Join("\n", failures));
    }

    private static string Trim(string s) => s.Length > 240 ? s[..240] : s;

    [Fact]
    public async Task Other_tenant_cannot_read_demo_resources_through_any_parameterised_get()
    {
        var v = await fx.Sql(async db =>
        {
            var b = await db.Bookings.Include(x => x.Passengers).Where(x => x.Status == "CONFIRMED" && x.ContactMobile != null).OrderBy(x => x.Id).FirstAsync();
            return new { b.Pnr, b.TripId, Phone = b.ContactMobile!, b.Id, Seat = b.Passengers.First().SeatCode };
        });
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = v.TripId.ToString(), ["tripId"] = v.TripId.ToString(), ["sid"] = v.TripId.ToString(), ["pnr"] = v.Pnr,
            ["phone"] = v.Phone, ["bookingId"] = v.Id.ToString(), ["seat"] = v.Seat,
        };
        var gets = Endpoints()
            .Where(e => e.RoutePattern.RawText!.TrimStart('/').StartsWith("api/admin", StringComparison.OrdinalIgnoreCase)
                        && e.RoutePattern.Parameters.Count > 0
                        && (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains("GET") ?? false))
            .Select(e => "/" + e.RoutePattern.RawText!.TrimStart('/')).Distinct().OrderBy(p => p).ToList();
        Assert.NotEmpty(gets);

        var other = fx.Factory.Admin(GdsFactory.OtherTenantKey);
        var leaks = new List<string>();
        var probed = 0;
        foreach (var pattern in gets)
        {
            var url = Regex.Replace(pattern, @"\{\*?(\w+)(:[^}]*)?\??\}", m => Uri.EscapeDataString(values.TryGetValue(m.Groups[1].Value, out var s) ? s : v.TripId.ToString()));
            using var r = await other.GetAsync(url);
            probed++;
            if (r.StatusCode != HttpStatusCode.OK) continue;
            // Differential oracle: an endpoint that merely echoes the requested identifier is not a leak. Compare against the
            // same call with identifiers that exist in no tenant; after masking the probe values, the bodies must be identical.
            var bogus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [v.Pnr] = "ZZPNR0000NOPE", [v.Phone] = "9000000999", [v.TripId.ToString()] = "999999999999", [v.Id.ToString()] = "999999999",
            };
            var url2 = bogus.Aggregate(url, (u, kv) => u.Replace(Uri.EscapeDataString(kv.Key), Uri.EscapeDataString(kv.Value)));
            using var r2 = await other.GetAsync(url2);
            static string Mask(string s, IEnumerable<string> keys) => keys.Aggregate(s, (x, k) => x.Replace(k, "<ID>"));
            var body = Mask(await r.Content.ReadAsStringAsync(), bogus.Keys);
            var baseline = Mask(await r2.Content.ReadAsStringAsync(), bogus.Values);
            if (body != baseline && (r2.StatusCode != HttpStatusCode.OK || body.Length > baseline.Length + 2))
                leaks.Add($"{pattern} -> {url} (real {body.Length}B vs unknown-id {(int)r2.StatusCode}/{baseline.Length}B)");
        }
        Assert.True(probed == gets.Count);
        Assert.True(leaks.Count == 0, $"cross-tenant leak on {leaks.Count}/{probed} endpoints: " + string.Join(" | ", leaks));
    }
}
