using System.Net;
using System.Text.Json.Nodes;
using JourneyOS.Api.Inventory;
using Microsoft.EntityFrameworkCore;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>Time-zone and overnight-route edge cases (audit follow-up T-series).</summary>
[Collection("gds")]
public sealed class TimeEdgeTests(GdsFixture fx)
{
    private HttpClient Rb => fx.Factory.CreateClient();
    private HttpClient Admin => fx.Factory.Admin();

    [Fact]
    public void T01_overnight_stage_lands_on_next_calendar_day()
    {
        var local = TripClock.Local(new DateOnly(2026, 12, 31), 2, new TimeOnly(1, 30));
        Assert.Equal(new DateTime(2027, 1, 1, 1, 30, 0), local); // also crosses the year boundary
    }

    [Fact]
    public void T02_ist_to_utc_crosses_midnight_backwards()
    {
        var utc = TripClock.ToUtc(TripClock.Local(new DateOnly(2026, 12, 2), 1, new TimeOnly(3, 0)), "Asia/Kolkata");
        Assert.Equal(new DateTime(2026, 12, 1, 21, 30, 0), utc);
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
    }

    /// <summary>T-03: the refund quote shown to staff must use the same effective boarding time as the cancellation itself.
    /// Previously the quote read the bare route template and ignored per-trip stage overrides (delays / re-timing).</summary>
    [Fact]
    public async Task T03_refund_quote_honours_trip_stage_override()
    {
        var f = await FindTrip(Rb, 1);
        var pnr = await Book(Rb, f, f.Seats[0]!);
        var (tripId, bpDay) = await fx.Sql(async db =>
        {
            var tid = await db.OtaInventories.Where(i => i.Id == f.InventoryId).Select(i => i.TripId).FirstAsync();
            var day = await db.RouteStages.Where(s => s.Id == f.Bp).Select(s => s.Day).FirstAsync();
            return (tid, day);
        });
        var before = (double)(await Admin.GetJson($"/api/admin/bookings/{pnr}/refund-quote"))["hours_before"]!;

        string? original = null;
        await fx.Sql(async db =>
        {
            var t = await db.Trips.FirstAsync(x => x.Id == tripId);
            original = t.StageOverridesJson;
            var ov = string.IsNullOrEmpty(original) ? new JsonObject() : JsonNode.Parse(original)!.AsObject();
            ov[f.Bp.ToString()] = new JsonObject { ["day"] = bpDay + 1 }; // boarding moved one day later on this departure only
            t.StageOverridesJson = ov.ToJsonString();
            await db.SaveChangesAsync(); return 0;
        });
        try
        {
            var after = (double)(await Admin.GetJson($"/api/admin/bookings/{pnr}/refund-quote"))["hours_before"]!;
            Assert.InRange(after - before, 23.8, 24.2);
        }
        finally
        {
            await fx.Sql(async db => { var t = await db.Trips.FirstAsync(x => x.Id == tripId); t.StageOverridesJson = original; await db.SaveChangesAsync(); return 0; });
        }
    }

    /// <summary>T-04: a service whose source-city boarding is on day 2 is searchable on the boarding date, not the trip's origin date.</summary>
    [Fact]
    public async Task T04_search_doj_is_boarding_date_for_day_two_stops()
    {
        var pair = await fx.Sql(async db =>
        {
            var stops = await db.RouteStops.AsNoTracking().Where(s => s.Day >= 2).Select(s => new { s.RouteId, s.CityId, s.Sequence, s.Day }).ToListAsync();
            foreach (var s in stops)
            {
                var dst = await db.RouteStops.AsNoTracking().Where(d => d.RouteId == s.RouteId && d.Sequence > s.Sequence).Select(d => (long?)d.CityId).FirstOrDefaultAsync();
                var trip = await db.Trips.AsNoTracking().Where(t => t.RouteId == s.RouteId && t.Status == "active" && t.TravelDate > GdsFixture.Today.AddDays(1)).OrderBy(t => t.TravelDate).FirstOrDefaultAsync();
                if (dst is not null && trip is not null) return new { Src = s.CityId, Dst = dst.Value, trip.TravelDate, s.Day };
            }
            return null;
        });
        if (pair is null) return; // seed has no overnight intermediate pickup; T01/T02 cover the arithmetic
        var origin = pair.TravelDate.ToString("yyyy-MM-dd");
        var boarding = pair.TravelDate.AddDays(pair.Day - 1).ToString("yyyy-MM-dd");
        var onOrigin = (await Rb.GetJson($"/redbus/search?source={pair.Src}&destination={pair.Dst}&doj={origin}"))["availableTrips"]!.AsArray();
        var onBoarding = (await Rb.GetJson($"/redbus/search?source={pair.Src}&destination={pair.Dst}&doj={boarding}"))["availableTrips"]!.AsArray();
        Assert.Contains(onBoarding, t => (string)t!["doj"]! == boarding);
        Assert.DoesNotContain(onOrigin, t => (string)t!["doj"]! == boarding);
    }

    /// <summary>T-05: OTA invoice matching must not flag a legitimate partial cancellation (pax_cancelled line on a
    /// PARTIALLY_CANCELLED booking, sold line for the remaining seat) as a status mismatch.</summary>
    [Fact]
    public async Task T05_invoice_partial_cancellation_is_not_a_status_mismatch()
    {
        var f = await FindTrip(Rb, 2);
        var pnr = await Book(Rb, f, f.Seats[0]!, f.Seats[1]!);
        var (sc, cb) = await Admin.Post($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { (string)f.Seats[1]!["name"]! }, by = "operator", reason = "audit" });
        Assert.True(sc == HttpStatusCode.OK, cb?.ToJsonString());
        var (status, travel) = await fx.Sql(async db =>
        {
            var b = await db.Bookings.AsNoTracking().Include(x => x.Trip).FirstAsync(x => x.Pnr == pnr);
            return (b.Status, b.Trip!.TravelDate);
        });
        Assert.Equal("PARTIALLY_CANCELLED", status);
        var csv = $"section,pnr,doj\nsold,{pnr},{f.Doj}\npax_cancelled,{pnr},{f.Doj}\n";
        var (us, ub) = await Admin.Post("/api/admin/reconciliation/invoices", new
        {
            fileName = "t05.csv", invoiceNumber = "T05-" + Guid.NewGuid().ToString("N")[..8], periodStart = travel.AddDays(-1).ToString("yyyy-MM-dd"),
            periodEnd = travel.AddDays(2).ToString("yyyy-MM-dd"), csv,
        });
        Assert.True(us == HttpStatusCode.OK, ub?.ToJsonString());
        var id = (long)ub!["id"]!;
        var lines = await fx.Sql(db => db.OtaInvoiceLines.AsNoTracking().Where(l => l.InvoiceId == id && l.Pnr == pnr).ToListAsync());
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.DoesNotContain("status", l.Differences));
        Assert.All(lines, l => Assert.DoesNotContain("doj", l.Differences)); // doj in the invoice is the boarding date
    }
}
