using System.Net;
using System.Net.Http.Json;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace JourneyOS.Tests;

/// <summary>
/// H-03 adversarial tenant isolation. An authenticated OWNER of tenant "other" targets real objects of tenant "demo" by id / PNR /
/// phone on every parameterised admin route. Any 2xx is a cross-tenant leak or write. Afterwards the demo rows must be unchanged.
/// </summary>
[Collection("gds")]
public sealed class TenantIsolationTests(GdsFixture fx)
{
    private HttpClient Other => fx.Factory.Admin(GdsFactory.OtherTenantKey);

    private sealed record Ids(long Trip, long Route, long Stage, long Vehicle, long Coach, long Staff, long User, long Ledger, long Outbox, string Pnr, string Seat, string CustomerPhone, long? Invoice);

    private Task<Ids> DemoIds() => fx.Sql(async db =>
    {
        var b = await db.Bookings.Include(x => x.Passengers).Where(x => x.Status == "CONFIRMED").OrderByDescending(x => x.Id).FirstAsync();
        var trip = await db.Trips.FirstAsync(t => t.Id == b.TripId);
        return new Ids(trip.Id, trip.RouteId, await db.Routes.Where(r => r.Id == trip.RouteId).SelectMany(r => r.Stages).Select(s => s.Id).FirstAsync(),
            await db.Vehicles.Select(v => v.Id).FirstAsync(), await db.CoachTemplates.Select(c => c.Id).FirstAsync(),
            await db.Staff.Select(s => s.Id).FirstAsync(), await db.Users.Select(u => u.Id).FirstAsync(),
            await db.LedgerEntries.Select(l => l.Id).FirstOrDefaultAsync(), await db.Outbox.Select(o => o.Id).FirstOrDefaultAsync(),
            b.Pnr, b.Passengers.First().SeatCode, await db.Customers.Select(c => c.Phone).FirstAsync(),
            await db.OtaInvoices.Select(i => (long?)i.Id).FirstOrDefaultAsync());
    });

    [Fact]
    public async Task Other_tenant_owner_cannot_read_any_demo_object()
    {
        var d = await DemoIds();
        var urls = new List<string>
        {
            $"/api/admin/bookings/{d.Pnr}", $"/api/admin/crm/booking/{d.Pnr}", $"/api/admin/bookings/{d.Pnr}/history", $"/api/admin/bookings/{d.Pnr}/refund-quote",
            $"/api/admin/bookings/{d.Pnr}/shift-options", $"/api/admin/bookings/{d.Pnr}/stops", $"/api/admin/bookings/{d.Pnr}/ticket/v41",
            $"/api/admin/crm/customers/{d.CustomerPhone}", $"/api/admin/settings/config-v30/delivery-log/{d.Pnr}",
            $"/api/admin/schedule-detail/{d.Trip}", $"/api/admin/schedules/{d.Trip}/seat-layout", $"/api/admin/schedules/{d.Trip}/history",
            $"/api/admin/schedules/{d.Trip}/manage-bookings/v48", $"/api/admin/schedules/{d.Trip}/pnl", $"/api/admin/schedules/{d.Trip}/fares",
            $"/api/admin/schedules/{d.Trip}/booking-share", $"/api/admin/schedules/{d.Trip}/update-v51", $"/api/admin/trip-sheets/{d.Trip}",
            $"/api/admin/trips/{d.Trip}/seats", $"/api/admin/trips/{d.Trip}/assignments",
            $"/api/admin/route-detail/{d.Route}", $"/api/admin/routes/{d.Route}/history", $"/api/admin/routes/{d.Route}/validate", $"/api/admin/routes/{d.Route}/expense-template",
            $"/api/admin/coaches/{d.Coach}", $"/api/admin/payroll/staff/{d.Staff}/ledger", $"/api/admin/accounts/ledger?channelKey=ota:redbus",
        };
        if (d.Outbox > 0) urls.Add($"/api/admin/integrations/redbus/outbox/{d.Outbox}/attempts");
        if (d.Invoice is { } inv) urls.AddRange([$"/api/admin/reconciliation/invoices/{inv}", $"/api/admin/reconciliation/invoices/{inv}/lines", $"/api/admin/reconciliation/v43/invoices/{inv}"]);

        var leaks = new List<string>();
        foreach (var u in urls)
        {
            var r = await Other.GetAsync(u);
            var body = await r.Content.ReadAsStringAsync();
            // 2xx is only acceptable if nothing of demo leaks: empty payload that at most echoes the requested key.
            if (r.IsSuccessStatusCode && (!LooksEmpty(body) || body.Contains(d.CustomerPhone) || (body.Contains(d.Pnr) && !u.EndsWith(d.Pnr))))
                leaks.Add($"{(int)r.StatusCode} {u} :: {body[..Math.Min(160, body.Length)]}");
        }
        Assert.True(leaks.Count == 0, "Cross-tenant reads:\n" + string.Join("\n", leaks));
    }

    private static bool LooksEmpty(string body)
    {
        var n = System.Text.Json.Nodes.JsonNode.Parse(body);
        return n switch
        {
            System.Text.Json.Nodes.JsonArray a => a.Count == 0,
            System.Text.Json.Nodes.JsonObject o => o.Where(kv => kv.Value is System.Text.Json.Nodes.JsonArray).All(kv => ((System.Text.Json.Nodes.JsonArray)kv.Value!).Count == 0)
                                                    && !o.Any(kv => kv.Value is System.Text.Json.Nodes.JsonObject),
            _ => true,
        };
    }

    [Fact]
    public async Task Other_tenant_owner_cannot_modify_any_demo_object()
    {
        var d = await DemoIds();
        var before = await Snapshot(d);
        var calls = new List<(HttpMethod M, string U, object? B)>
        {
            (HttpMethod.Post, $"/api/admin/bookings/{d.Pnr}/cancel", new { seats = new[] { d.Seat }, by = "operator", reason = "x" }),
            (HttpMethod.Put, $"/api/admin/bookings/{d.Pnr}", new { mobile = "9999999999" }),
            (HttpMethod.Post, $"/api/admin/bookings/{d.Pnr}/comments", new { text = "x" }),
            (HttpMethod.Post, $"/api/admin/bookings/{d.Pnr}/boarding", new { seat = d.Seat, status = "BOARDED" }),
            (HttpMethod.Post, $"/api/admin/trips/{d.Trip}/cancel", new { reason = "x" }),
            (HttpMethod.Post, $"/api/admin/trips/{d.Trip}/delay", new { minutes = 30, reason = "x" }),
            (HttpMethod.Post, $"/api/admin/trips/{d.Trip}/notify", new { template = "delay", text = "x" }),
            (HttpMethod.Post, $"/api/admin/trips/{d.Trip}/blocks", new { seats = new[] { d.Seat }, reason = "x" }),
            (HttpMethod.Post, $"/api/admin/trips/{d.Trip}/expenses", new { category = "fuel", amount = 1 }),
            (HttpMethod.Post, $"/api/admin/schedules/{d.Trip}/toggle", new { }),
            (HttpMethod.Put, $"/api/admin/schedules/{d.Trip}/stage-overrides", new { overrides = new Dictionary<string, object> { [d.Stage.ToString()] = new { name = "PWNED" } } }),
            (HttpMethod.Put, $"/api/admin/schedules/{d.Trip}/seat-fare-rules", new { rules = Array.Empty<object>() }),
            (HttpMethod.Put, $"/api/admin/schedules/{d.Trip}/fares", new { fares = Array.Empty<object>() }),
            (HttpMethod.Delete, $"/api/admin/schedules/{d.Trip}", null),
            (HttpMethod.Put, $"/api/admin/routes/{d.Route}/status", new { status = "inactive" }),
            (HttpMethod.Put, $"/api/admin/routes/{d.Route}/fares", new { fares = Array.Empty<object>() }),
            (HttpMethod.Put, $"/api/admin/routes/{d.Route}/settings", new { }),
            (HttpMethod.Delete, $"/api/admin/routes/{d.Route}/stages/{d.Stage}", null),
            (HttpMethod.Post, $"/api/admin/routes/{d.Route}/generate", new { from = GdsFixture.Today, to = GdsFixture.Today.AddDays(1) }),
            (HttpMethod.Post, $"/api/admin/routes/{d.Route}/duplicate", new { }),
            (HttpMethod.Delete, $"/api/admin/routes/{d.Route}", null),
            (HttpMethod.Put, $"/api/admin/vehicles/{d.Vehicle}/status", new { status = "inactive" }),
            (HttpMethod.Delete, $"/api/admin/vehicles/{d.Vehicle}", null),
            (HttpMethod.Delete, $"/api/admin/coaches/{d.Coach}", null),
            (HttpMethod.Put, $"/api/admin/staff/{d.Staff}", new { name = "PWNED" }),
            (HttpMethod.Put, $"/api/admin/users/{d.User}", new { name = "PWNED", role = "viewer" }),
            (HttpMethod.Post, $"/api/admin/users/{d.User}/password", new { password = "pwned-password-1" }),
            (HttpMethod.Post, $"/api/admin/crm/customers/{d.CustomerPhone}/notes", new { text = "x" }),
        };
        if (d.Ledger > 0) calls.Add((HttpMethod.Post, $"/api/admin/accounts/ledger/{d.Ledger}/void", new { }));
        if (d.Outbox > 0) calls.Add((HttpMethod.Post, $"/api/admin/integrations/redbus/outbox/{d.Outbox}/retry", new { }));

        var writes = new List<string>();
        foreach (var (m, u, b) in calls)
        {
            var req = new HttpRequestMessage(m, u) { Content = b is null ? null : JsonContent.Create(b) };
            var r = await Other.SendAsync(req);
            if (r.IsSuccessStatusCode) writes.Add($"{(int)r.StatusCode} {m} {u} :: {(await r.Content.ReadAsStringAsync())[..Math.Min(160, (int)(r.Content.Headers.ContentLength ?? 160))]}");
        }
        Assert.True(writes.Count == 0, "Cross-tenant writes accepted:\n" + string.Join("\n", writes));
        Assert.Equal(before, await Snapshot(d));
    }

    [Fact]
    public async Task Demo_user_cannot_sign_in_to_other_tenant()
    {
        var admin = fx.Factory.Admin();
        var phone = "9" + Random.Shared.NextInt64(100_000_000, 999_999_999);
        var u = await admin.PostAsJsonAsync("/api/admin/iam/users", new { phone, name = "Iso user", role = "viewer", status = "ACTIVE" });
        Assert.True(u.IsSuccessStatusCode, await u.Content.ReadAsStringAsync());
        var id = (long)System.Text.Json.Nodes.JsonNode.Parse(await u.Content.ReadAsStringAsync())!["id"]!;
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsJsonAsync($"/api/admin/iam/users/{id}/password", new { password = "correct-horse-1" })).StatusCode);
        var c = fx.Factory.CreateClient();
        Assert.True((await c.PostAsJsonAsync("/api/auth/login", new { tenant = "demo", phone, password = "correct-horse-1" })).IsSuccessStatusCode); // control
        Assert.False((await c.PostAsJsonAsync("/api/auth/login", new { tenant = "other", phone, password = "correct-horse-1" })).IsSuccessStatusCode);
    }

    private Task<string> Snapshot(Ids d) => fx.Sql(async db =>
    {
        var b = await db.Bookings.AsNoTracking().Include(x => x.Passengers).FirstAsync(x => x.Pnr == d.Pnr);
        var t = await db.Trips.AsNoTracking().FirstAsync(x => x.Id == d.Trip);
        var r = await db.Routes.AsNoTracking().FirstAsync(x => x.Id == d.Route);
        var v = await db.Vehicles.AsNoTracking().FirstAsync(x => x.Id == d.Vehicle);
        var u = await db.Users.AsNoTracking().FirstAsync(x => x.Id == d.User);
        var s = await db.Staff.AsNoTracking().FirstAsync(x => x.Id == d.Staff);
        var l = d.Ledger > 0 ? (await db.LedgerEntries.AsNoTracking().FirstAsync(x => x.Id == d.Ledger)).Voided : false;
        return string.Join("|", b.Status, b.ContactMobile, string.Join(",", b.Passengers.Select(p => p.Status + p.BoardingStatus)),
            t.Status, t.DeletedAt, t.DelayMinutes, t.StageOverridesJson, t.SeatFareRulesJson, r.Status, v.Status, u.Name, u.Role, u.PasswordHash, s.Name, l,
            await db.RouteStages.CountAsync(x => x.RouteId == d.Route), await db.SeatAllocations.CountAsync(a => a.TripId == d.Trip && a.IsActive));
    });
}
