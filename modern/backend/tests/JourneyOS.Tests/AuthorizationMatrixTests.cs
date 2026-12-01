using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JourneyOS.Tests;

/// <summary>
/// H-04 function-level authorization matrix. Enumerates EVERY registered mutating admin endpoint and calls it as a read-only
/// viewer and as an agent. Authorization runs before body binding/handler code, so anything except 401/403 means the caller
/// got past the policy. Explicit self-service endpoints are allow-listed with a reason.
/// </summary>
[Collection("gds")]
public sealed class AuthorizationMatrixTests(GdsFixture fx)
{
    // Endpoints any signed-in user may call on their own account (reason documented per entry).
    private static readonly (string Method, string Pattern, string Why)[] SelfService =
    [
        ("POST", "/api/admin/auth/logout", "own session"),
        ("DELETE", "/api/admin/auth/sessions/{id:long}", "revokes only own sessions (tested: Sessions_list_own_devices_and_revoke_only_own)"),
        ("POST", "/api/admin/auth/sessions/revoke-others", "own sessions"),
        ("POST", "/api/admin/me/password", "own password"),
        ("PUT", "/api/admin/me/password", "own password"),
        ("PUT", "/api/admin/me", "own profile"),
        ("PUT", "/api/admin/me/preferences", "own preferences"),
        ("POST", "/api/admin/sarathi/ask", "read-only Q&A over reports the role can already see; persists own conversation"),
        ("DELETE", "/api/admin/sarathi/conversations/{id:long}", "own conversation"),
        ("POST", "/api/admin/view-as", "server re-checks eligibility (View_as_switches_identity_only_for_eligible_targets_and_keeps_real_user)"),
    ];

    // Agent-only self-service (H-20): skipped for the agent role, still enforced for viewer.
    private static readonly (string Method, string Pattern, string Why)[] AgentSelf =
    [
        ("POST", "/api/admin/agent/bookings", "sells only as itself on agent_credit (Agent_self_service_sells_only_as_itself_on_own_credit)"),
    ];

    private async Task<HttpClient> Session(string role)
    {
        var admin = fx.Factory.Admin();
        var phone = "9" + Random.Shared.NextInt64(100_000_000, 999_999_999);
        var u = await admin.PostAsJsonAsync("/api/admin/iam/users", new { phone, name = $"Matrix {role}", role, status = "ACTIVE" });
        Assert.True(u.IsSuccessStatusCode, await u.Content.ReadAsStringAsync());
        var id = (long)JsonNode.Parse(await u.Content.ReadAsStringAsync())!["id"]!;
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/admin/iam/users/{id}/password", new { password = "correct-horse-1" })).StatusCode);
        var c = fx.Factory.CreateClient();
        var r = await c.PostAsJsonAsync("/api/auth/login", new { tenant = "demo", phone, password = "correct-horse-1" });
        Assert.True(r.IsSuccessStatusCode, await r.Content.ReadAsStringAsync());
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (string)JsonNode.Parse(await r.Content.ReadAsStringAsync())!["token"]!);
        return c;
    }

    private List<(string Method, string Pattern)> MutatingAdminEndpoints()
    {
        var ds = fx.Factory.Services.GetRequiredService<EndpointDataSource>();
        return ds.Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } p && p.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (m, "/" + e.RoutePattern.RawText!.TrimStart('/'))))
            .Where(x => x.m is "POST" or "PUT" or "PATCH" or "DELETE")
            .Distinct().OrderBy(x => x.Item2).ToList();
    }

    private async Task<Dictionary<string, string>> Values() => await fx.Sql(async db =>
    {
        var b = await db.Bookings.Include(x => x.Passengers).Where(x => x.Status == "CONFIRMED").OrderBy(x => x.Id).FirstAsync();
        var t = await db.Trips.FirstAsync(x => x.Id == b.TripId);
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["id"] = t.Id.ToString(), ["sid"] = t.Id.ToString(), ["pnr"] = b.Pnr, ["seat"] = b.Passengers.First().SeatCode, ["phone"] = b.ContactMobile ?? "9000000000",
            ["stageId"] = (await db.Routes.Where(r => r.Id == t.RouteId).SelectMany(r => r.Stages).Select(s => s.Id).FirstAsync()).ToString(),
            ["blockId"] = "1", ["docId"] = "1", ["rid"] = "1", ["section"] = "business", ["asset"] = "logo", ["provider"] = "redbus", ["action"] = "approve",
        };
    });

    private static string Fill(string pattern, Dictionary<string, string> v) =>
        Regex.Replace(pattern, @"\{(\w+)(:[^}]*)?\}", m => v.TryGetValue(m.Groups[1].Value, out var s) ? s : "1");

    [Theory]
    [InlineData("viewer")]
    [InlineData("agent")]
    public async Task Low_privilege_roles_are_refused_by_every_mutating_admin_endpoint(string role)
    {
        var c = await Session(role);
        var v = await Values();
        var endpoints = MutatingAdminEndpoints();
        Assert.True(endpoints.Count > 50, $"endpoint discovery looks broken: {endpoints.Count}");
        var allowed = SelfService.Concat(role == "agent" ? AgentSelf : []).Select(s => (s.Method, s.Pattern)).ToHashSet();
        var gaps = new List<string>();
        foreach (var (m, p) in endpoints)
        {
            if (allowed.Contains((m, p))) continue;
            var req = new HttpRequestMessage(new HttpMethod(m), Fill(p, v)) { Content = m == "DELETE" ? null : JsonContent.Create(new { }) };
            var r = await c.SendAsync(req);
            if (r.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized))
                gaps.Add($"{(int)r.StatusCode} {m} {p}");
        }
        Assert.True(gaps.Count == 0, $"{role} passed authorization on {gaps.Count} mutating endpoint(s):\n" + string.Join("\n", gaps));
    }

    /// <summary>Control: proves the harness reaches handlers (otherwise a broken URL fill would make the matrix pass vacuously).
    /// Uses a session-less owner on a fresh, non-existent id so no real data is modified.</summary>
    [Fact]
    public async Task Control_owner_passes_authorization_on_the_same_endpoints()
    {
        var c = await Session("owner");
        var v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["pnr"] = "NOPE000000", ["phone"] = "9000000000", ["seat"] = "ZZ", ["section"] = "nope", ["asset"] = "nope", ["provider"] = "nope", ["action"] = "approve" };
        var endpoints = MutatingAdminEndpoints().Where(e => !e.Pattern.Contains("/auth/") && !e.Pattern.Contains("/me")).ToList();
        var refused = new List<string>();
        foreach (var (m, p) in endpoints)
        {
            var url = Regex.Replace(p, @"\{(\w+)(:[^}]*)?\}", x => v.TryGetValue(x.Groups[1].Value, out var s) ? s : "987654321987");
            var r = await c.SendAsync(new HttpRequestMessage(new HttpMethod(m), url) { Content = m == "DELETE" ? null : JsonContent.Create(new { }) });
            if (r.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized) refused.Add($"{(int)r.StatusCode} {m} {p}");
        }
        // Owner-only refusals are legitimate only for documented owner guards (e.g. view-as / self-protection).
        Assert.True(refused.Count <= endpoints.Count / 10, $"owner refused on {refused.Count}/{endpoints.Count}:\n" + string.Join("\n", refused));
    }
}
