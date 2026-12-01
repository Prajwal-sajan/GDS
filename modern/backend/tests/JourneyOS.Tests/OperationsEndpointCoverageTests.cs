using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>
/// Named functional tests (DB oracle + restore) for the operations/CRM/settings endpoints that previously had only
/// sweep coverage: fare rules, schedule UI settings and P&amp;L expenses, pickup-chart import, staff documents, loyalty
/// upgrades, chat block, rating follow-up, RedBus resync/tripstatus, route delete OTP and WhatsApp onboarding guards.
/// </summary>
[Collection("gds")]
public sealed class OperationsEndpointCoverageTests(GdsFixture fx)
{
    private HttpClient Admin => fx.Factory.Admin();
    private HttpClient Other => fx.Factory.Admin(GdsFactory.OtherTenantKey);
    private static readonly string Pdf = "data:application/pdf;base64," + Convert.ToBase64String("%PDF-1.4\n%staff\n"u8.ToArray());

    private static async Task<JsonNode> Ok(HttpResponseMessage r)
    {
        var body = await r.Content.ReadAsStringAsync();
        Assert.True(r.StatusCode == HttpStatusCode.OK, $"{(int)r.StatusCode} {body}");
        return JsonNode.Parse(body)!;
    }

    private Task<long> FutureActiveTrip() => fx.Sql(db => db.Trips.Where(t => t.Status == "active" && t.DeletedAt == null && t.TravelDate > GdsFixture.Today.AddDays(3))
        .OrderBy(t => t.TravelDate).Select(t => t.Id).FirstAsync());

    [Fact]
    public async Task Route_seat_fare_rules_replace_validate_and_restore()
    {
        var (routeId, seat) = await fx.Sql(async db =>
        {
            var r = await db.Routes.Include(x => x.CoachTemplate).ThenInclude(c => c!.Seats).Where(x => x.CoachTemplate != null && x.CoachTemplate.Seats.Any()).OrderBy(x => x.Id).FirstAsync();
            return (r.Id, r.CoachTemplate!.Seats.OrderBy(s => s.Code).First().Code);
        });
        var original = await fx.Sql(db => db.SeatFareRules.AsNoTracking().Where(s => s.RouteId == routeId).ToListAsync());
        var url = $"/api/admin/routes/{routeId}/seat-fare-rules";
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PutAsJsonAsync(url, new { rules = new[] { new { seats = new[] { "ZZ99" }, kind = "amount", value = 50 } } })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PutAsJsonAsync(url, new { rules = new[] { new { seats = new[] { seat }, kind = "percent", value = 150 } } })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PutAsJsonAsync(url, new { notRules = 1 })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Admin.PutAsJsonAsync("/api/admin/routes/999999999/seat-fare-rules", new { rules = Array.Empty<object>() })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Other.PutAsJsonAsync(url, new { rules = Array.Empty<object>() })).StatusCode);

            var res = await Ok(await Admin.PutAsJsonAsync(url, new { rules = new object[]
            {
                new { seats = new[] { seat.ToLowerInvariant() }, kind = "amount", value = 75, label = "QA premium", days = new[] { "Sat" } },
                new { seats = new[] { seat }, kind = "amount", value = 0 }, // zero-value rules are dropped (legacy)
            } }));
            Assert.Equal(1, (int)res["rules"]!);
            var saved = await fx.Sql(db => db.SeatFareRules.AsNoTracking().Where(s => s.RouteId == routeId).ToListAsync());
            var rule = Assert.Single(saved);
            Assert.Equal(new[] { seat.ToUpperInvariant() }, rule.Seats);
            Assert.Equal(75m, rule.Value);
            Assert.Equal("QA premium", rule.Label);
        }
        finally
        {
            await Ok(await Admin.PutAsJsonAsync(url, new { rules = original.Select(o => new { seats = o.Seats, days = o.Days, kind = o.Kind, value = o.Value, label = o.Label }).ToArray() }));
        }
        Assert.Equal(original.Count, await fx.Sql(db => db.SeatFareRules.CountAsync(s => s.RouteId == routeId)));
    }

    [Fact]
    public async Task Route_delete_otp_is_issued_only_for_real_routes_and_wrong_otp_never_deletes()
    {
        var routeId = await fx.Sql(db => db.Routes.OrderBy(r => r.Id).Select(r => r.Id).FirstAsync());
        await Ok(await Admin.PostAsync($"/api/admin/routes/{routeId}/delete-otp", null));
        Assert.Equal(HttpStatusCode.NotFound, (await Admin.PostAsync("/api/admin/routes/999999999/delete-otp", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Other.PostAsync($"/api/admin/routes/{routeId}/delete-otp", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Admin.DeleteAsync($"/api/admin/routes/{routeId}?otp=000000")).StatusCode);
        Assert.True(await fx.Sql(db => db.Routes.AnyAsync(r => r.Id == routeId)));
    }

    [Fact]
    public async Task Schedule_ui_settings_validate_persist_and_restore()
    {
        var id = await FutureActiveTrip();
        var before = await fx.Sql(db => db.Trips.Where(t => t.Id == id).Select(t => t.UiSettingsJson).FirstAsync());
        var url = $"/api/admin/schedules/{id}/ui-settings";
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PutAsJsonAsync(url, new { min_price = 500, max_price = 100 })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PutAsJsonAsync(url, new { curve = "Random" })).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PutAsJsonAsync(url, new { rates = new Dictionary<string, int> { ["1-2"] = 150 } })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Other.PutAsJsonAsync(url, new { curve = "Balanced" })).StatusCode);
            await Ok(await Admin.PutAsJsonAsync(url, new { curve = "Balanced", min_price = 100, max_price = 900, rates = new Dictionary<string, int> { ["1-2"] = 40 } }));
            var saved = JsonNode.Parse((await fx.Sql(db => db.Trips.Where(t => t.Id == id).Select(t => t.UiSettingsJson).FirstAsync()))!)!;
            Assert.Equal("Balanced", (string)saved["curve"]!);
            Assert.Equal(900m, (decimal)saved["max_price"]!);
            Assert.Equal(40m, (decimal)saved["rates"]!["1-2"]!);
        }
        finally
        {
            await fx.Sql(db => db.Trips.Where(t => t.Id == id).ExecuteUpdateAsync(s => s.SetProperty(t => t.UiSettingsJson, before)));
        }
    }

    [Fact]
    public async Task Pnl_expenses_use_optimistic_versioning_and_persist_manual_rows()
    {
        var id = await FutureActiveTrip();
        var v = (int)(await Admin.GetJson($"/api/admin/schedules/{id}/pnl"))["expense_version"]!;
        var url = $"/api/admin/schedules/{id}/pnl-expenses";
        object Body(int version, object[] manual) => new { expected_version = version, overrides = new { }, sources = new { }, manual };

        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PutAsJsonAsync(url, Body(v + 7, []))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PutAsJsonAsync(url, Body(v, [new { label = "x", amount = 1, type = "weird", source = "Cash" }]))).StatusCode);
        var manualBefore = await fx.Sql(db => db.TripExpenses.Where(e => e.TripId == id && e.Kind != "override").Select(e => e.Id).ToListAsync());
        var existing = await fx.Sql(db => db.TripExpenses.AsNoTracking().Where(e => e.TripId == id && e.Kind != "override").ToListAsync());
        object[] Kept() => existing.Select(e => (object)new { id = e.Id, label = e.Category, amount = e.Amount, type = e.Type, source = e.Source ?? "" }).ToArray();

        await Ok(await Admin.PutAsJsonAsync(url, Body(v, [.. Kept(), new { label = "QA fuel top-up", amount = 123.45m, type = "running", source = "Cash" }])));
        var row = await fx.Sql(db => db.TripExpenses.AsNoTracking().FirstOrDefaultAsync(e => e.TripId == id && e.Category == "QA fuel top-up"));
        Assert.NotNull(row);
        Assert.Equal(123.45m, row!.Amount);
        Assert.Equal("Cash", row.Source);
        Assert.Equal(v + 1, await fx.Sql(db => db.Trips.Where(t => t.Id == id).Select(t => t.PnlExpenseVersion).FirstAsync()));
        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PutAsJsonAsync(url, Body(v, Kept()))).StatusCode); // stale version

        await Ok(await Admin.PutAsJsonAsync(url, Body(v + 1, Kept())));
        Assert.False(await fx.Sql(db => db.TripExpenses.AnyAsync(e => e.TripId == id && e.Category == "QA fuel top-up")));
        Assert.Equal(manualBefore.Count, await fx.Sql(db => db.TripExpenses.CountAsync(e => e.TripId == id && e.Kind != "override")));
    }

    [Fact]
    public async Task Pickup_chart_csv_preview_commit_and_imported_view_never_touch_inventory()
    {
        var id = await FutureActiveTrip();
        var allocs = await fx.Sql(db => db.SeatAllocations.CountAsync(a => a.TripId == id && a.IsActive));
        HttpRequestMessage Req(string mime, string file, string body)
        {
            var m = new HttpRequestMessage(HttpMethod.Post, $"/api/admin/schedules/{id}/pickup-chart/preview") { Content = new StringContent(body, Encoding.UTF8) };
            m.Content.Headers.ContentType = new MediaTypeHeaderValue(mime);
            m.Headers.Add("X-Pickup-Chart-Filename", file);
            m.Headers.Add("X-Pickup-Chart-GDS", "Detect automatically");
            return m;
        }
        var csv = "Seat,PNR,Name,Mobile,Gender\nA1,QAPNR001,Ravi Kumar,9876543210,M\nA2,QAPNR002,Sita Devi,98765,F\n";
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Admin.SendAsync(Req("text/plain", "c.csv", csv))).StatusCode);
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, (await Admin.SendAsync(Req("text/csv", "c.pdf", csv))).StatusCode);
        Assert.Equal(422, (int)(await Admin.SendAsync(Req("text/csv", "c.csv", "foo,bar\n1,2\n"))).StatusCode);

        var pv = await Ok(await Admin.SendAsync(Req("text/csv", "chart.csv", csv)));
        var previewId = (long)pv["preview_id"]!;
        try
        {
            Assert.Equal(2, (int)pv["passenger_count"]!);
            Assert.False((bool)pv["inventory_will_change"]!);
            Assert.Contains(pv["warnings"]!.AsArray(), w => ((string)w!).Contains("phone"));
            Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PostAsJsonAsync($"/api/admin/schedules/{id}/pickup-chart/commit", new { previewId, confirm = false })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Other.PostAsJsonAsync($"/api/admin/schedules/{id}/pickup-chart/commit", new { previewId, confirm = true })).StatusCode);
            var cm = await Ok(await Admin.PostAsJsonAsync($"/api/admin/schedules/{id}/pickup-chart/commit", new { previewId, confirm = true }));
            Assert.False((bool)cm["inventory_changed"]!);
            Assert.Equal(HttpStatusCode.NotFound, (await Admin.PostAsJsonAsync($"/api/admin/schedules/{id}/pickup-chart/commit", new { previewId, confirm = true })).StatusCode); // single use
            var imported = (await Admin.GetJson($"/api/admin/schedules/{id}/pickup-chart/imported"))["imported"]!;
            Assert.Equal(previewId, (long)imported["id"]!);
            Assert.Equal(2, imported["rows"]!.AsArray().Count);
            Assert.Equal("committed", await fx.Sql(db => db.PickupChartImports.Where(x => x.Id == previewId).Select(x => x.Status).FirstAsync()));
            Assert.Equal(allocs, await fx.Sql(db => db.SeatAllocations.CountAsync(a => a.TripId == id && a.IsActive)));
        }
        finally
        {
            await fx.Sql(db => db.PickupChartImports.Where(x => x.Id == previewId).ExecuteDeleteAsync());
        }
    }

    [Fact]
    public async Task Staff_documents_upload_replace_download_and_are_tenant_scoped()
    {
        var staffId = await fx.Sql(db => db.Staff.OrderBy(s => s.Id).Select(s => s.Id).FirstAsync());
        var url = $"/api/admin/staff/{staffId}/documents";
        var created = new List<long>();
        try
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PostAsJsonAsync(url, new { documentType = "PASSPORT", fileName = "x.pdf", fileData = Pdf })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Admin.PostAsJsonAsync("/api/admin/staff/999999999/documents", new { documentType = "PAN", fileName = "x.pdf", fileData = Pdf })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Other.GetAsync(url)).StatusCode);

            var first = (long)(await Ok(await Admin.PostAsJsonAsync(url, new { documentType = "pan", fileName = "pan.pdf", fileData = Pdf })))["document"]!["id"]!;
            created.Add(first);
            var second = await Ok(await Admin.PostAsJsonAsync(url, new { documentType = "PAN", fileName = "pan2.pdf", fileData = Pdf }));
            var sid = (long)second["document"]!["id"]!;
            created.Add(sid);
            Assert.Equal(1, (int)second["replaced"]!);
            Assert.Equal("replaced", await fx.Sql(db => db.ComplianceDocuments.Where(d => d.Id == first).Select(d => d.ArchiveReason).FirstAsync()));

            var list = (await Admin.GetJson(url))["documents"]!.AsArray();
            Assert.Contains(list, d => (long)d!["id"]! == sid);
            Assert.DoesNotContain(list, d => (long)d!["id"]! == first);

            var f = await Admin.GetAsync($"{url}/{sid}/file");
            Assert.Equal(HttpStatusCode.OK, f.StatusCode);
            Assert.Equal("nosniff", f.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.StartsWith("%PDF-", await f.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.NotFound, (await Other.GetAsync($"{url}/{sid}/file")).StatusCode);
        }
        finally
        {
            await fx.Sql(db => db.ComplianceDocuments.Where(d => created.Contains(d.Id)).ExecuteDeleteAsync());
        }
    }

    [Fact]
    public async Task Loyalty_upgrade_flow_is_guarded_and_decline_records_outcome()
    {
        var rb = fx.Factory.CreateClient();
        var f = await FindTrip(rb, 1);
        var pnr = await Book(rb, f, f.Seats[0]!);
        var (sid, seat, pid) = await fx.Sql(async db =>
        {
            var b = await db.Bookings.Include(x => x.Passengers).FirstAsync(x => x.Pnr == pnr);
            return (b.TripId, b.Passengers[0].SeatCode, b.Passengers[0].Id);
        });
        var u = $"/api/admin/trip-sheets/{sid}/loyalty-upgrades/{pnr}/{seat}";

        var view = await Admin.GetJson(u);
        Assert.Equal(seat, (string)view["current_seat"]!);
        Assert.True((bool)view["requires_passenger_consent"]!);
        Assert.NotNull((string?)view["reason"]); // far from boarding: honestly not eligible
        Assert.Empty(view["options"]!.AsArray());
        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PostAsJsonAsync($"{u}/offer", new { targetSeat = (string)f.Seats[0]!["name"]! })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PostAsJsonAsync($"{u}/decline", new { reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PostAsJsonAsync($"{u}/accept", new { consentConfirmed = true, consentMethod = "phone", consentReference = "call-123" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Admin.GetAsync($"/api/admin/trip-sheets/{sid}/loyalty-upgrades/NOPE0000/{seat}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Other.GetAsync(u)).StatusCode);

        // A pending offer (seeded directly: eligibility needs a 20-minute pre-boarding window) can be declined; consent is mandatory to accept.
        var offer = new JsonObject { ["status"] = "offered", ["from_seat"] = seat, ["to_seat"] = "ZZ1", ["offered_at"] = DateTime.UtcNow.ToString("O"), ["expires_at"] = DateTime.UtcNow.AddMinutes(5).ToString("O") };
        await fx.Sql(db => db.BookingPassengers.Where(p => p.Id == pid).ExecuteUpdateAsync(s => s.SetProperty(p => p.SeatUpgradeJson, offer.ToJsonString())));
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PostAsJsonAsync($"{u}/accept", new { consentConfirmed = false, consentMethod = "phone", consentReference = "call-123" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PostAsJsonAsync($"{u}/accept", new { consentConfirmed = true, consentMethod = "telepathy", consentReference = "call-123" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Admin.PostAsJsonAsync($"{u}/accept", new { consentConfirmed = true, consentMethod = "phone", consentReference = "call-123" })).StatusCode); // eligibility re-checked
        Assert.Equal(seat, await fx.Sql(db => db.BookingPassengers.Where(p => p.Id == pid).Select(p => p.SeatCode).FirstAsync())); // seat unchanged
        var dec = await Ok(await Admin.PostAsJsonAsync($"{u}/decline", new { reason = "Prefers window" }));
        Assert.Equal("declined", (string)dec["offer"]!["status"]!);
        var stored = JsonNode.Parse((await fx.Sql(db => db.BookingPassengers.Where(p => p.Id == pid).Select(p => p.SeatUpgradeJson).FirstAsync()))!)!;
        Assert.Equal("declined", (string)stored["status"]!);
        Assert.Equal("Prefers window", (string)stored["reason"]!);
    }

    [Fact]
    public async Task Chat_block_toggles_in_db_and_rating_follow_up_persists()
    {
        var last = await fx.Sql(db => db.ChatMessages.OrderByDescending(m => m.Ts).Select(m => new { m.ConversationId, m.Phone }).FirstAsync());
        var (conv, phone) = (last.ConversationId, last.Phone);
        var wasBlocked = await fx.Sql(db => db.ChatBlocks.AnyAsync(b => b.Phone == phone));
        var r1 = await Ok(await Admin.PostAsync($"/api/admin/chats/{Uri.EscapeDataString(conv)}/block?reason=spam", null));
        Assert.Equal(!wasBlocked, (bool)r1["blocked"]!);
        Assert.Equal(!wasBlocked, await fx.Sql(db => db.ChatBlocks.AnyAsync(b => b.Phone == phone)));
        var r2 = await Ok(await Admin.PostAsync($"/api/admin/chats/{Uri.EscapeDataString(conv)}/block", null));
        Assert.Equal(wasBlocked, (bool)r2["blocked"]!);
        Assert.Equal(wasBlocked, await fx.Sql(db => db.ChatBlocks.AnyAsync(b => b.Phone == phone)));
        Assert.Equal(HttpStatusCode.NotFound, (await Admin.PostAsync("/api/admin/chats/no-such-conversation/block", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Other.PostAsync($"/api/admin/chats/{Uri.EscapeDataString(conv)}/block", null)).StatusCode);

        var rating = await fx.Sql(db => db.OtaRatings.AsNoTracking().OrderBy(r => r.Id).FirstAsync());
        try
        {
            await Ok(await Admin.PutAsJsonAsync($"/api/admin/ratings/{rating.Id}/follow-up", new { status = "called_back", note = "QA follow-up note" }));
            var saved = await fx.Sql(db => db.OtaRatings.AsNoTracking().FirstAsync(r => r.Id == rating.Id));
            Assert.Equal("called_back", saved.FollowUpStatus);
            Assert.Equal("QA follow-up note", saved.FollowUpNote);
            Assert.NotNull(saved.FollowUpAt);
            Assert.Equal(HttpStatusCode.NotFound, (await Admin.PutAsJsonAsync("/api/admin/ratings/999999999/follow-up", new { status = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Other.PutAsJsonAsync($"/api/admin/ratings/{rating.Id}/follow-up", new { status = "x" })).StatusCode);
        }
        finally
        {
            await fx.Sql(db => db.OtaRatings.Where(r => r.Id == rating.Id).ExecuteUpdateAsync(s => s
                .SetProperty(r => r.FollowUpStatus, rating.FollowUpStatus).SetProperty(r => r.FollowUpNote, rating.FollowUpNote)
                .SetProperty(r => r.FollowUpBy, rating.FollowUpBy).SetProperty(r => r.FollowUpAt, rating.FollowUpAt)));
        }
    }

    [Fact]
    public async Task Redbus_resync_enqueues_notifications_and_tripstatus_reports_confirmed_seats()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PostAsJsonAsync("/api/admin/integrations/redbus/resync", new { from = "2026-12-10", to = "2026-12-01" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin.PostAsJsonAsync("/api/admin/integrations/redbus/resync", new { from = "2026-01-01", to = "2026-12-01" })).StatusCode);
        var before = await fx.Sql(db => db.Outbox.CountAsync());
        var res = await Ok(await Admin.PostAsJsonAsync("/api/admin/integrations/redbus/resync",
            new { from = GdsFixture.Today.ToString("yyyy-MM-dd"), to = GdsFixture.Today.AddDays(7).ToString("yyyy-MM-dd") }));
        Assert.True((int)res["sourceDestinations"]! > 0);
        Assert.True(await fx.Sql(db => db.Outbox.CountAsync()) > before);
        Assert.True(await fx.Sql(db => db.AuditLogs.AnyAsync(a => a.Action == "REDBUS_RESYNC")));
        // Park what we enqueued so outbox tests only see their own messages.
        await fx.Sql(db => db.Database.ExecuteSqlRawAsync("UPDATE outbox_messages SET next_attempt_at = now() + interval '1 day' WHERE status = 1"));

        var rb = fx.Factory.CreateClient();
        var f = await FindTrip(rb, 2);
        var pnr = await Book(rb, f, f.Seats[0]!, f.Seats[1]!);
        var rows = (await rb.Post("/redbus/tripstatus", new { pnr })).Body!.AsArray();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(pnr, (string)r!["pnr_number"]!));
        var seats = await fx.Sql(db => db.BookingPassengers.Where(p => db.Bookings.Any(b => b.Pnr == pnr && b.Id == p.BookingId)).Select(p => p.SeatCode).OrderBy(x => x).ToListAsync());
        Assert.Equal(seats, rows.Select(r => (string)r!["seat_number"]!).OrderBy(x => x).ToList());
        var (st, _) = await rb.Post("/redbus/tripstatus", new { pnr = "NOPE0000" });
        Assert.Equal(HttpStatusCode.NotFound, st);
    }

    [Fact]
    public async Task Whatsapp_onboarding_finish_register_disconnect_are_guarded_without_a_meta_connection()
    {
        var phone = "8" + Random.Shared.NextInt64(100_000_000, 999_999_999);
        var (s, u) = await Admin.Post("/api/admin/iam/users", new { phone, name = "WA QA admin", role = "admin", status = "ACTIVE" });
        Assert.True(s == HttpStatusCode.OK, u?.ToJsonString());
        var id = (long)u!["id"]!;
        try
        {
            Assert.Equal(HttpStatusCode.NoContent, (await Admin.PostAsJsonAsync($"/api/admin/iam/users/{id}/password", new { password = "correct-horse-1" })).StatusCode);
            var c = fx.Factory.CreateClient();
            var (ls, lb) = await c.Post("/api/auth/login", new { tenant = "demo", phone, password = "correct-horse-1" });
            Assert.Equal(HttpStatusCode.OK, ls);
            c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (string)lb!["token"]!);

            // Service keys are not people.
            Assert.Equal(HttpStatusCode.Forbidden, (await Admin.PostAsJsonAsync("/api/admin/settings/whatsapp/onboarding/finish", new { state = "x" })).StatusCode);
            // Unknown signup state, register before authorization, idempotent disconnect when nothing is connected.
            Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync("/api/admin/settings/whatsapp/onboarding/finish", new { state = "forged", code = "abcdefgh123", waba_id = "123456", phone_number_id = "654321" })).StatusCode);
            Assert.Equal(HttpStatusCode.Conflict, (await c.PostAsJsonAsync("/api/admin/settings/whatsapp/onboarding/register", new { pin = "123456" })).StatusCode);
            var d = await Ok(await c.PostAsJsonAsync("/api/admin/settings/whatsapp/onboarding/disconnect", new { }));
            Assert.Equal("not_connected", (string)d["connection"]!["status"]!);
        }
        finally
        {
            await fx.Sql(async db =>
            {
                await db.UserSessions.IgnoreQueryFilters().Where(x => x.UserId == id).ExecuteDeleteAsync();
                await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM staff WHERE phone = {phone}");
                return await db.Users.IgnoreQueryFilters().Where(x => x.Id == id).ExecuteDeleteAsync();
            });
        }
    }
}
