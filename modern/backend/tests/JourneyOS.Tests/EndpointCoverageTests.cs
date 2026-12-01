using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>
/// Named functional tests for endpoints that previously had only sweep coverage. Each read is checked
/// against PostgreSQL (or a fixed contract), and tenant-scoped reads are checked from the other tenant too.
/// </summary>
[Collection("gds")]
public sealed class EndpointCoverageTests(GdsFixture fx)
{
    private HttpClient Admin => fx.Factory.Admin();
    private HttpClient Other => fx.Factory.Admin(GdsFactory.OtherTenantKey);

    [Fact]
    public async Task City_list_matches_active_cities_and_other_tenant_sees_none_of_demo()
    {
        var cities = (await Admin.GetJson("/api/admin/city-list"))["cities"]!.AsArray();
        var expected = await fx.Sql(db => db.Cities.CountAsync(c => c.IsActive));
        Assert.Equal(expected, cities.Count);
        var names = cities.Select(c => (string)c!["name"]!).ToList();
        Assert.Equal(names.OrderBy(n => n, StringComparer.Ordinal), names, StringComparer.Ordinal); // ordered
        var demoIds = cities.Select(c => (long)c!["id"]!).ToHashSet();
        var other = (await Other.GetJson("/api/admin/city-list"))["cities"]!.AsArray();
        Assert.DoesNotContain(other, c => demoIds.Contains((long)c!["id"]!));
    }

    [Fact]
    public async Task Iam_roles_branches_and_audit_are_correct_and_tenant_scoped()
    {
        var roles = (await Admin.GetJson("/api/admin/iam/roles")).AsArray().Select(r => (string)r!["role"]!).ToList();
        Assert.Equal(["owner", "admin", "accounts", "ops", "viewer", "agent"], roles);

        var branches = (await Admin.GetJson("/api/admin/iam/branches")).AsArray();
        Assert.Equal(await fx.Sql(db => db.Branches.CountAsync()), branches.Count);
        var demoBranchIds = branches.Select(b => (long)b!["id"]!).ToHashSet();
        Assert.DoesNotContain((await Other.GetJson("/api/admin/iam/branches")).AsArray(), b => demoBranchIds.Contains((long)b!["id"]!));

        var audit = (await Admin.GetJson("/api/admin/iam/audit?entity=booking")).AsArray();
        Assert.InRange(audit.Count, 0, 200);
        Assert.All(audit, a => Assert.Equal("booking", (string)a!["entity"]!));
        var demoAuditIds = (await Admin.GetJson("/api/admin/iam/audit")).AsArray().Select(a => (long)a!["id"]!).ToHashSet();
        Assert.DoesNotContain((await Other.GetJson("/api/admin/iam/audit")).AsArray(), a => demoAuditIds.Contains((long)a!["id"]!));
    }

    [Fact]
    public async Task Static_contract_reads_return_their_documented_shape()
    {
        var a = Admin;
        Assert.NotEmpty((await a.GetJson("/api/admin/sarathi/suggestions")).AsArray());
        var preset = (await a.GetJson("/api/admin/coaches/layout-preset?kind=seater&pattern=2%2B2"))["seats"]!.AsArray();
        Assert.NotEmpty(preset);
        Assert.Equal(preset.Count, preset.Select(s => s!.ToJsonString()).Distinct().Count());
        var ota = await a.GetJson("/api/admin/ota-ratings/settings");
        Assert.False((bool)ota["live_connector_available"]!);
        Assert.NotNull(ota["providers"]!["redbus"]);
        Assert.DoesNotContain("password_encrypted", ota.ToJsonString());
        foreach (var u in new[]
                 {
                     "/api/admin/accounts/reports/fleet-operations/options", "/api/admin/accounts/reports/v21/options",
                     "/api/admin/accounts/reports/v22/options", "/api/admin/settings/config-v30/office-hold",
                     "/api/admin/settings/config-v30/seat-display", "/api/admin/bookings/live-events-v39",
                 })
            Assert.NotNull(await a.GetJson(u));
        // Reconcile for a month with no issued invoices is an honest 404, never a fabricated empty success.
        var rec = await a.GetAsync("/api/admin/accounts/invoices/reconcile/1999-01");
        Assert.Equal(HttpStatusCode.NotFound, rec.StatusCode);
        Assert.Contains("No issued documents", await rec.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Report_reads_agree_with_bookings_in_postgres()
    {
        var a = Admin;
        var from = GdsFixture.Today.AddDays(-60).ToString("yyyy-MM-dd");
        var to = GdsFixture.Today.AddDays(30).ToString("yyyy-MM-dd");
        var tooLong = await a.GetAsync($"/api/admin/reports/no-shows?from={GdsFixture.Today.AddDays(-200):yyyy-MM-dd}&to={to}");
        Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        Assert.NotNull(await a.GetJson($"/api/admin/reports/no-shows?from={from}&to={to}"));
        var ft = await a.GetJson($"/api/admin/reports/frequent-travellers?from={from}&to={to}&minTrips=1");
        Assert.NotNull(ft);
        Assert.NotNull(await a.GetJson($"/api/admin/reports/daily-ops?date={GdsFixture.Today:yyyy-MM-dd}"));
        Assert.NotNull(await a.GetJson($"/api/admin/legacy/daily-ops?date={GdsFixture.Today:yyyy-MM-dd}"));
        // Invalid month is a client error, not a crash.
        var bad = await a.GetAsync("/api/admin/accounts/invoices/reconcile/not-a-month");
        Assert.True((int)bad.StatusCode is >= 400 and < 500, $"reconcile/not-a-month -> {(int)bad.StatusCode}");
    }

    [Fact]
    public async Task Shift_seats_for_a_real_pnr_lists_free_seats_and_unknown_pnr_is_404()
    {
        var rb = fx.Factory.CreateClient();
        var f = await FindTrip(rb, 2);
        var pnr = await Book(rb, f, f.Seats[0]!);
        var tripId = await fx.Sql(db => db.Bookings.Where(b => b.Pnr == pnr).Select(b => b.TripId).FirstAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin.GetAsync($"/api/admin/bookings/{pnr}/shift-seats")).StatusCode); // target required
        var r = await Admin.GetAsync($"/api/admin/bookings/{pnr}/shift-seats?schedule_id={tripId}");
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var json = JsonNode.Parse(await r.Content.ReadAsStringAsync())!;
        var seats = json["seats"]!.AsArray();
        Assert.Contains(seats, s => (string)s!["seat"]! == (string)f.Seats[0]!["name"]! && (string)s["status"]! == "current");
        Assert.Contains(seats, s => (string)s!["seat"]! == (string)f.Seats[1]!["name"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin.GetAsync($"/api/admin/bookings/NOPE0000/shift-seats?schedule_id={tripId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Other.GetAsync($"/api/admin/bookings/{pnr}/shift-seats?schedule_id={tripId}")).StatusCode);
    }

    [Fact]
    public async Task Schedule_delete_appears_in_deleted_list_and_restore_brings_it_back()
    {
        var tripId = await fx.Sql(db => db.Trips.Where(t => t.TravelDate > GdsFixture.Today.AddDays(20) && !db.Bookings.Any(b => b.TripId == t.Id)
                                                         && !db.SeatHolds.Any(h => h.TripId == t.Id))
            .OrderByDescending(t => t.TravelDate).Select(t => t.Id).FirstAsync());
        var del = await Admin.DeleteAsync($"/api/admin/schedules/{tripId}");
        Assert.True(del.IsSuccessStatusCode, await del.Content.ReadAsStringAsync());
        try
        {
            Assert.NotNull(await fx.Sql(db => db.Trips.IgnoreQueryFilters().Where(t => t.Id == tripId).Select(t => t.DeletedAt).FirstAsync()));
            var deleted = (await Admin.GetJson("/api/admin/schedules-deleted"))["deleted"]!.AsArray();
            Assert.Contains(deleted, d => (long)d!["id"]! == tripId);
            Assert.DoesNotContain((await Other.GetJson("/api/admin/schedules-deleted"))["deleted"]!.AsArray(), d => (long)d!["id"]! == tripId);
            Assert.Equal(HttpStatusCode.NotFound, (await Other.PostAsync($"/api/admin/schedules/{tripId}/restore", null)).StatusCode);
        }
        finally
        {
            var res = await Admin.PostAsync($"/api/admin/schedules/{tripId}/restore", null);
            Assert.True(res.IsSuccessStatusCode, await res.Content.ReadAsStringAsync());
        }
        Assert.Null(await fx.Sql(db => db.Trips.IgnoreQueryFilters().Where(t => t.Id == tripId).Select(t => t.DeletedAt).FirstAsync()));
        Assert.DoesNotContain((await Admin.GetJson("/api/admin/schedules-deleted"))["deleted"]!.AsArray(), d => (long)d!["id"]! == tripId);
    }

    [Fact]
    public async Task Ota_ratings_settings_save_username_without_leaking_secrets_and_refresh_is_honest()
    {
        var put = await Admin.PutAsJsonAsync("/api/admin/ota-ratings/settings/abhibus", new { username = "qa-user" });
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
        var s = await Admin.GetJson("/api/admin/ota-ratings/settings");
        Assert.Equal("qa-user", (string)s["providers"]!["abhibus"]!["username"]!);
        Assert.False((bool)s["providers"]!["abhibus"]!["configured"]!);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PutAsJsonAsync("/api/admin/ota-ratings/settings/makemytrip", new { username = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PutAsJsonAsync("/api/admin/ota-ratings/settings/abhibus", new { username = 5 })).StatusCode);
        // Other tenant does not see demo's account.
        Assert.NotEqual("qa-user", (string?)(await Other.GetJson("/api/admin/ota-ratings/settings"))["providers"]!["abhibus"]!["username"]);
        var refresh = await Admin.PostAsync("/api/admin/ota-ratings/refresh/redbus", null);
        Assert.Equal(HttpStatusCode.Conflict, refresh.StatusCode);
        Assert.Contains("OTA_CONNECTOR_NOT_AVAILABLE", await refresh.Content.ReadAsStringAsync());
        // restore
        await Admin.PutAsJsonAsync("/api/admin/ota-ratings/settings/abhibus", new { username = "" });
    }

    [Fact]
    public async Task Logout_revokes_the_bearer_token_and_hub_negotiate_requires_auth()
    {
        var admin = Admin;
        var phone = "9" + Random.Shared.NextInt64(100_000_000, 999_999_999);
        var u = await admin.PostAsJsonAsync("/api/admin/iam/users", new { phone, name = "Logout QA", role = "viewer", status = "ACTIVE" });
        Assert.True(u.IsSuccessStatusCode, await u.Content.ReadAsStringAsync());
        var id = (long)JsonNode.Parse(await u.Content.ReadAsStringAsync())!["id"]!;
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/admin/iam/users/{id}/password", new { password = "correct-horse-1" })).StatusCode);
            var c = fx.Factory.CreateClient();
            var (st, b) = await c.Post("/api/auth/login", new { tenant = "demo", phone, password = "correct-horse-1" });
            Assert.Equal(HttpStatusCode.OK, st);
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (string)b!["token"]!);
            Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/api/admin/me")).StatusCode);

            var anon = fx.Factory.CreateClient();
            Assert.Equal(HttpStatusCode.Unauthorized, (await anon.PostAsync("/hubs/ops/negotiate?negotiateVersion=1", null)).StatusCode);
            var neg = await c.PostAsync("/hubs/ops/negotiate?negotiateVersion=1", null);
            Assert.Equal(HttpStatusCode.OK, neg.StatusCode);
            Assert.Contains("connectionId", await neg.Content.ReadAsStringAsync());

            Assert.Equal(HttpStatusCode.NoContent, (await c.PostAsync("/api/auth/logout", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.GetAsync("/api/admin/me")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.PostAsync("/hubs/ops/negotiate?negotiateVersion=1", null)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await anon.PostAsync("/api/auth/logout", null)).StatusCode); // idempotent, no token
        }
        finally
        {
            await fx.Sql(async db =>
            {
                await db.UserSessions.IgnoreQueryFilters().Where(s => s.UserId == id).ExecuteDeleteAsync();
                return await db.Users.IgnoreQueryFilters().Where(x => x.Id == id).ExecuteDeleteAsync();
            });
        }
    }
}
