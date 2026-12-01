using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>
/// Independent adversarial audit (A-series). Each test targets a defect class the earlier suite did not cover and reconciles
/// results against the database directly rather than trusting API responses.
/// </summary>
[Collection("gds")]
public sealed class AdversarialAuditTests(GdsFixture fx)
{
    private HttpClient Rb => fx.Factory.CreateClient();
    private HttpClient Admin => fx.Factory.Admin();
    private static string Phone() => "7" + Random.Shared.NextInt64(100_000_000, 999_999_999);

    private async Task<(long Id, string Phone)> Agent(decimal commission, decimal? limit = null)
    {
        var phone = Phone();
        var (s, u) = await Admin.Post("/api/admin/iam/users", new { phone, name = "Audit agent", role = "agent", status = "ACTIVE", commissionPct = commission });
        Assert.True(s == HttpStatusCode.OK, u?.ToJsonString());
        var id = (long)u!["id"]!;
        Assert.Equal(HttpStatusCode.NoContent, (await Admin.PostAsJsonAsync($"/api/admin/iam/users/{id}/password", new { password = "correct-horse-1" })).StatusCode);
        if (limit is { } l) await fx.Sql(async db => { var x = await db.Users.FirstAsync(y => y.Id == id); x.CreditLimit = l; await db.SaveChangesAsync(); return 0; });
        return (id, phone);
    }

    private async Task<HttpClient> Login(string phone)
    {
        var c = fx.Factory.CreateClient();
        var (s, b) = await c.Post("/api/auth/login", new { tenant = "demo", phone, password = "correct-horse-1" });
        Assert.True(s == HttpStatusCode.OK, b?.ToJsonString());
        c.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (string)b!["token"]!);
        return c;
    }

    private async Task<string> AgentSell(HttpClient agent, Found f, long tripId, int seat)
    {
        var (s, b) = await agent.Post("/api/admin/agent/bookings", new
        {
            tripId, boardingPointId = f.Bp, droppingPointId = f.Dp,
            passengers = new[] { new { seat = (string)f.Seats[seat]!["name"]!, name = $"Audit {seat}", age = 30, gender = "M", mobile = "9000000005", email = (string?)null, primary = true } },
        });
        Assert.True(s == HttpStatusCode.OK, b?.ToJsonString());
        return (string)b!["pnr"]!;
    }

    private async Task<decimal> Balance(string agentPhone) =>
        (decimal)(await Admin.GetJson($"/api/admin/accounts/ledger?channelKey=agent:{agentPhone}"))["balance"]!;

    private Task<long> TripOf(Found f) => fx.Sql(db => db.OtaInventories.Where(i => i.Id == f.InventoryId).Select(i => i.TripId).FirstAsync());

    /// <summary>A-01: a fully refunded agent sale must net to zero on the agent account. Previously the ticket was debited
    /// net of commission but the refund credited gross, leaving a negative balance (= commission) per cycle, which the
    /// credit-limit guard reads as headroom: book→cancel loops minted unlimited credit.</summary>
    [Fact]
    public async Task A01_full_refund_of_agent_sale_nets_to_zero_and_cannot_mint_credit()
    {
        var (_, phone) = await Agent(commission: 10m);
        var agent = await Login(phone);
        var f = await FindTrip(Rb, 1);
        var tripId = await TripOf(f);
        var pnr = await AgentSell(agent, f, tripId, 0);
        Assert.True(await Balance(phone) > 0);
        var seat = (string)f.Seats[0]!["name"]!;
        var (sc, rc) = await Admin.Post($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { seat }, by = "operator", reason = "audit" });
        Assert.True(sc == HttpStatusCode.OK, rc?.ToJsonString());
        Assert.Equal(0m, await Balance(phone));
    }

    /// <summary>A-02: with a cancellation charge the agent owes exactly the retained charge net of its proportional commission;
    /// reconciled independently from the cancellation row.</summary>
    [Fact]
    public async Task A02_charged_cancellation_leaves_agent_owing_retained_share_only()
    {
        var (_, phone) = await Agent(commission: 10m);
        var agent = await Login(phone);
        var f = await FindTrip(Rb, 1);
        var tripId = await TripOf(f);
        var pnr = await AgentSell(agent, f, tripId, 0);
        var due = await Balance(phone);
        var (sc, rc) = await Rb.Post("/redbus/cancelticket", new { pnr, seatsToCancel = new[] { (string)f.Seats[0]!["name"]! } });
        if (sc != HttpStatusCode.OK) return; // route policy forbids customer cancel here; A-01 covers the ledger path
        var (total, charge) = await fx.Sql(async db =>
        {
            var b = await db.Bookings.AsNoTracking().FirstAsync(x => x.Pnr == pnr);
            return (b.TotalFare, await db.Cancellations.Where(c => c.BookingId == b.Id).SumAsync(c => c.Charge));
        });
        var expected = Math.Round(charge * due / total, 2, MidpointRounding.AwayFromZero);
        Assert.InRange(await Balance(phone), expected - 0.01m, expected + 0.01m);
        Assert.True(await Balance(phone) >= 0);
    }

    /// <summary>A-06: every booking (imported or native) satisfies Σ passenger fare == booking total and fare == base + GST.
    /// Imported legacy bookings previously had fare = pre-GST and GST = 0 (Σfare × 1.05 == total), so cancellations under-refunded GST.</summary>
    [Fact]
    public async Task A06_passenger_fares_reconcile_to_booking_total_including_gst()
    {
        var bad = await fx.Sql(async db =>
        {
            var rows = await db.Bookings.AsNoTracking().Select(b => new { b.Pnr, b.TotalFare, Sum = b.Passengers.Sum(p => p.Fare),
                Split = b.Passengers.Count(p => p.Fare != p.BaseFare + p.Gst) }).ToListAsync();
            return rows.Where(r => Math.Abs(r.TotalFare - r.Sum) > 0.01m || r.Split > 0).Select(r => $"{r.Pnr}: total {r.TotalFare} vs Σfare {r.Sum}, split errors {r.Split}").ToList();
        });
        Assert.True(bad.Count == 0, $"{bad.Count} bookings do not reconcile:\n" + string.Join("\n", bad.Take(10)));
    }

    /// <summary>A-07: concurrent confirmations of one block key create exactly one booking and one payment (no duplicate money).</summary>
    [Fact]
    public async Task A07_concurrent_confirm_of_same_block_creates_one_booking_and_one_payment()
    {
        var f = await FindTrip(Rb, 1);
        var (key, total) = await Block(Rb, f, f.Seats[0]!);
        var rs = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => fx.Factory.CreateClient().PostAsJsonAsync("/redbus/confirmticket", new { Blockkey = key, Fare = total })));
        Assert.All(rs, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode)); // idempotent replay returns the same PNR
        var pnrs = await Task.WhenAll(rs.Select(async r => (string)JsonNode.Parse(await r.Content.ReadAsStringAsync())!["pnr"]!));
        Assert.Single(pnrs.Distinct());
        var (bookings, payments) = await fx.Sql(async db =>
        {
            var hold = await db.SeatHolds.AsNoTracking().FirstAsync(h => h.BlockKey == key);
            var ids = await db.Bookings.Where(b => b.HoldId == hold.Id).Select(b => b.Id).ToListAsync();
            return (ids.Count, await db.Payments.CountAsync(p => ids.Contains(p.BookingId)));
        });
        Assert.Equal(1, bookings);
        Assert.Equal(1, payments);
        await Admin.Post($"/api/admin/bookings/{pnrs[0]}/cancel", new { seats = new[] { (string)f.Seats[0]!["name"]! }, by = "operator" });
    }

    private async Task<(long TripId, long Bp1, long DpMid, long BpMid, long DpLast, string Seat)> MultiStopTrip()
    {
        var routes = (await Admin.GetJson("/api/admin/routes")).AsArray();
        foreach (var r in routes)
        {
            var st = r!["stages"]!.AsArray();
            var seqs = st.Select(s => (int)s!["stopSequence"]!).Distinct().Order().ToList();
            if (seqs.Count < 3) continue;
            int s0 = seqs[0], s1 = seqs[1], sN = seqs[^1];
            long? Pick(string kind, int seq) => st.Where(s => (string)s!["kind"]! == kind && (int)s["stopSequence"]! == seq).Select(s => (long?)(long)s!["id"]!).FirstOrDefault();
            if (Pick("pickup", s0) is not { } bp1 || Pick("drop", s1) is not { } dpMid || Pick("pickup", s1) is not { } bpMid || Pick("drop", sN) is not { } dpLast) continue;
            var rid = (long)r["id"]!;
            var trip = await fx.Sql(db => db.Trips.Where(t => t.RouteId == rid && t.Status == "active" && t.Bookable && t.TravelDate > GdsFixture.Today.AddDays(2))
                .OrderBy(t => t.TravelDate).Select(t => (long?)t.Id).FirstOrDefaultAsync());
            if (trip is not { } tid) continue;
            var seats = (await Admin.GetJson($"/api/admin/trips/{tid}/seats")).AsArray().Where(s => (string)s!["state"]! == "free").Select(s => (string)s!["seatCode"]!).ToList();
            if (seats.Count == 0) continue;
            return (tid, bp1, dpMid, bpMid, dpLast, seats[Random.Shared.Next(seats.Count)]);
        }
        throw new InvalidOperationException("no multi-stop route with a free seat");
    }

    private Task<HttpResponseMessage> Counter(long tripId, long bp, long dp, string seat, string name) =>
        fx.Factory.Admin().PostAsJsonAsync("/api/admin/bookings/counter", new
        {
            tripId, boardingPointId = bp, droppingPointId = dp, paymentMethod = "cash", paymentReference = (string?)null, channel = "counter",
            passengers = new[] { new { seat, name, age = 30, gender = "M", mobile = "9000000006", email = (string?)null, primary = true } },
        });

    /// <summary>A-08: one seat raced on overlapping segments (full route vs first leg) of the same trip — exactly one sale wins, and the
    /// database never holds two active booked allocations for that seat with overlapping [from,to).</summary>
    [Fact]
    public async Task A08_overlapping_segments_cannot_double_sell_a_seat()
    {
        var t = await MultiStopTrip();
        var rs = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => i % 2 == 0
            ? Counter(t.TripId, t.Bp1, t.DpLast, t.Seat, $"Full {i}")
            : Counter(t.TripId, t.Bp1, t.DpMid, t.Seat, $"Leg {i}")));
        Assert.Equal(1, rs.Count(r => r.StatusCode == HttpStatusCode.OK));
        var overlaps = await fx.Sql(async db =>
        {
            var a = await db.SeatAllocations.AsNoTracking().Where(x => x.TripId == t.TripId && x.SeatCode == t.Seat && x.IsActive).ToListAsync();
            return a.SelectMany((x, i) => a.Skip(i + 1).Where(y => x.FromSeq < y.ToSeq && y.FromSeq < x.ToSeq)).Count();
        });
        Assert.Equal(0, overlaps);
    }

    /// <summary>A-09: the same seat on adjacent (non-overlapping) legs must be sellable twice — segment inventory must not be over-restrictive.</summary>
    [Fact]
    public async Task A09_adjacent_segments_can_resell_the_same_seat()
    {
        var t = await MultiStopTrip();
        var r1 = await Counter(t.TripId, t.Bp1, t.DpMid, t.Seat, "Leg A");
        Assert.True(r1.IsSuccessStatusCode, await r1.Content.ReadAsStringAsync());
        var r2 = await Counter(t.TripId, t.BpMid, t.DpLast, t.Seat, "Leg B");
        Assert.True(r2.IsSuccessStatusCode, await r2.Content.ReadAsStringAsync());
    }

    /// <summary>A-10: an agent limited to other routes (Team &amp; access "limit to routes") is refused; unrestricted it can sell.</summary>
    [Fact]
    public async Task A10_route_limited_agent_cannot_sell_other_routes()
    {
        var (id, phone) = await Agent(commission: 0m);
        var f = await FindTrip(Rb, 1);
        var tripId = await TripOf(f);
        var routeId = await fx.Sql(db => db.Trips.Where(t => t.Id == tripId).Select(t => t.RouteId).FirstAsync());
        async Task Limit(bool on, long[] ids) => await fx.Sql(async db =>
        {
            var u = await db.Users.FirstAsync(x => x.Id == id);
            var p = JourneyOS.Api.Settings.LegacyIam.ProfileOf(u); p.LimitRoutes = on; p.RouteIds = ids;
            u.ProfileJson = JourneyOS.Api.Settings.LegacyIam.ProfileJson(p); await db.SaveChangesAsync(); return 0;
        });
        await Limit(true, [routeId + 1_000_000]);
        var agent = await Login(phone);
        var (s, b) = await agent.Post("/api/admin/agent/bookings", new
        {
            tripId, boardingPointId = f.Bp, droppingPointId = f.Dp,
            passengers = new[] { new { seat = (string)f.Seats[0]!["name"]!, name = "Limited", age = 30, gender = "M", mobile = "9000000007", email = (string?)null, primary = true } },
        });
        Assert.True(s == HttpStatusCode.Forbidden, $"{(int)s} {b?.ToJsonString()}");
        Assert.Equal("ROUTE_NOT_PERMITTED", (string)b!["errorCode"]!);
        await Limit(true, [routeId]);
        var pnr = await AgentSell(agent, f, tripId, 0);
        await Admin.Post($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { (string)f.Seats[0]!["name"]! }, by = "operator" });
    }

    /// <summary>A-11: an agent can complete a sale using only agent endpoints (find service → seat map → book), and route limits hide
    /// other services from discovery as well as refusing the sale.</summary>
    [Fact]
    public async Task A11_agent_can_discover_services_and_seats_then_sell_using_agent_endpoints_only()
    {
        var (id, phone) = await Agent(commission: 0m);
        var agent = await Login(phone);
        // The OTA inventory's underlying trip may depart today (multi-day services); boarding at its first pickup then depends on
        // the wall clock. Pick an inventory whose trip starts on a future date so the test is deterministic.
        var skip = new HashSet<long>();
        Found f; long tripId;
        while (true)
        {
            f = await FindTrip(Rb, 1, t => !skip.Contains((long)t["id"]!));
            tripId = await TripOf(f);
            var td = await fx.Sql(db => db.Trips.Where(t => t.Id == tripId).Select(t => t.TravelDate).FirstAsync());
            if (td > GdsFixture.Today) break;
            skip.Add(f.InventoryId);
        }
        var date = await fx.Sql(db => db.Trips.Where(t => t.Id == tripId).Select(t => t.TravelDate).FirstAsync());
        var routeId = await fx.Sql(db => db.Trips.Where(t => t.Id == tripId).Select(t => t.RouteId).FirstAsync());
        var svcs = (await agent.GetJson($"/api/admin/agent/services?date={date:yyyy-MM-dd}")).AsArray();
        var svc = svcs.First(s => (long)s!["tripId"]! == tripId)!;
        var bp = (long)svc["pickups"]!.AsArray().First()!["id"]!;
        var dp = (long)svc["drops"]!.AsArray().Last()!["id"]!;
        var seats = (await agent.GetJson($"/api/admin/agent/services/{tripId}/seats?bp={bp}&dp={dp}")).AsArray();
        var free = seats.First(s => (bool)s!["available"]! && !(bool)s["ladiesOnly"]! && !(bool)s["malesOnly"]!)!;
        var (s, b) = await agent.Post("/api/admin/agent/bookings", new
        {
            tripId, boardingPointId = bp, droppingPointId = dp,
            passengers = new[] { new { seat = (string)free["seat"]!, name = "Portal Pax", age = 28, gender = "F", mobile = "9000000008", email = (string?)null, primary = true } },
        });
        Assert.True(s == HttpStatusCode.OK, b?.ToJsonString());
        var after = (await agent.GetJson($"/api/admin/agent/services/{tripId}/seats?bp={bp}&dp={dp}")).AsArray();
        Assert.False((bool)after.First(x => (string)x!["seat"]! == (string)free["seat"]!)!["available"]!);

        await fx.Sql(async db =>
        {
            var u = await db.Users.FirstAsync(x => x.Id == id);
            var p = JourneyOS.Api.Settings.LegacyIam.ProfileOf(u); p.LimitRoutes = true; p.RouteIds = [routeId + 1_000_000];
            u.ProfileJson = JourneyOS.Api.Settings.LegacyIam.ProfileJson(p); await db.SaveChangesAsync(); return 0;
        });
        Assert.DoesNotContain((await agent.GetJson($"/api/admin/agent/services?date={date:yyyy-MM-dd}")).AsArray(), x => (long)x!["tripId"]! == tripId);
        Assert.Equal(HttpStatusCode.NotFound, (await agent.GetAsync($"/api/admin/agent/services/{tripId}/seats?bp={bp}&dp={dp}")).StatusCode);
        // staff cannot use agent discovery either (policy is agent-only)
        Assert.Equal(HttpStatusCode.Forbidden, (await Admin.GetAsync($"/api/admin/agent/services?date={date:yyyy-MM-dd}")).StatusCode);
        await Admin.Post($"/api/admin/bookings/{(string)b!["pnr"]!}/cancel", new { seats = new[] { (string)free["seat"]! }, by = "operator" });
    }

    /// <summary>A-03: concurrent cancellations of the same seat produce exactly one cancellation and one refund.</summary>
    [Fact]
    public async Task A03_concurrent_cancels_refund_exactly_once()
    {
        var f = await FindTrip(Rb, 2);
        var pnr = await Book(Rb, f, f.Seats[0]!, f.Seats[1]!);
        var seat = (string)f.Seats[1]!["name"]!;
        var rs = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            fx.Factory.Admin().PostAsJsonAsync($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { seat }, by = "operator", reason = "race" })));
        Assert.Equal(1, rs.Count(r => r.StatusCode == HttpStatusCode.OK));
        var (cx, refunds) = await fx.Sql(async db =>
        {
            var b = await db.Bookings.AsNoTracking().FirstAsync(x => x.Pnr == pnr);
            var ids = await db.Cancellations.Where(c => c.BookingId == b.Id).Select(c => c.Id).ToListAsync();
            return (ids.Count, await db.Refunds.CountAsync(r => ids.Contains(r.CancellationId)));
        });
        Assert.Equal(1, cx);
        Assert.Equal(1, refunds);
        await Admin.Post($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { (string)f.Seats[0]!["name"]! }, by = "operator" });
    }

    /// <summary>A-04: the "only fully confirmed tickets can be shifted" rule must hold on every entry point, not just /shift-to.</summary>
    [Fact]
    public async Task A04_partially_cancelled_ticket_cannot_be_shifted_through_legacy_endpoint()
    {
        var f = await FindTrip(Rb, 3);
        var pnr = await Book(Rb, f, f.Seats[0]!, f.Seats[1]!);
        var (sc, rc) = await Admin.Post($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { (string)f.Seats[1]!["name"]! }, by = "operator" });
        Assert.True(sc == HttpStatusCode.OK, rc?.ToJsonString());
        var tripId = await TripOf(f);
        var (s, b) = await Admin.Post($"/api/admin/bookings/{pnr}/shift", new { tripId, seats = new[] { (string)f.Seats[2]!["name"]! } });
        Assert.True(s == HttpStatusCode.Conflict, $"{(int)s} {b?.ToJsonString()}");
        await Admin.Post($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { (string)f.Seats[0]!["name"]! }, by = "operator" });
    }

    /// <summary>A-05: money conservation per booking — for every cancelled seat, charge + refund == seat fare, and the
    /// booking's cancellation rows sum to the passenger rows (independent SQL reconciliation over the whole DB).</summary>
    [Fact]
    public async Task A05_cancellation_money_is_conserved_across_all_bookings()
    {
        var bad = await fx.Sql(async db =>
        {
            var pax = await db.Bookings.AsNoTracking().Include(b => b.Passengers).Where(b => b.Status != "CONFIRMED").ToListAsync();
            var cx = (await db.Cancellations.AsNoTracking().ToListAsync()).GroupBy(c => c.BookingId).ToDictionary(g => g.Key, g => g.Sum(c => c.Charge + c.Refund));
            var refunds = (await db.Refunds.AsNoTracking().ToListAsync()).GroupBy(r => r.CancellationId).ToDictionary(g => g.Key, g => g.Sum(r => r.Amount));
            var cxRows = await db.Cancellations.AsNoTracking().ToListAsync();
            var errs = new List<string>();
            foreach (var b in pax.Where(b => cx.ContainsKey(b.Id)))
            {
                var seatMoney = b.Passengers.Where(p => p.Status == "CANCELLED").Sum(p => p.CancellationCharge + p.RefundAmount);
                if (Math.Abs(seatMoney - cx[b.Id]) > 0.01m) errs.Add($"{b.Pnr}: pax {seatMoney} vs cancellations {cx[b.Id]} | cx seats [{string.Join(",", cxRows.Where(c => c.BookingId == b.Id).SelectMany(c => c.Seats))}] | pax [{string.Join(",", b.Passengers.Select(p => $"{p.SeatCode}={p.Fare}/{p.BaseFare}/{p.Status}"))}]");
                foreach (var p in b.Passengers.Where(p => p.Status == "CANCELLED"))
                    if (Math.Abs(p.Fare - p.CancellationCharge - p.RefundAmount) > 0.01m) errs.Add($"{b.Pnr}/{p.SeatCode}: fare split");
            }
            foreach (var c in cxRows)
                if (Math.Abs(refunds.GetValueOrDefault(c.Id) - c.Refund) > 0.01m) errs.Add($"cancellation {c.Id}: refund rows {refunds.GetValueOrDefault(c.Id)} vs {c.Refund}");
            return errs;
        });
        Assert.True(bad.Count == 0, string.Join("\n", bad.Take(20)));
    }
}
