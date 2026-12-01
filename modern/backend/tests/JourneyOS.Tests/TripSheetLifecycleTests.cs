using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>
/// TRIPSHEET-CERT: passenger boarding state machine (status + call status + boarding OTP), stop arrival/departure events and
/// the communications history, verified against the database.
/// </summary>
[Collection("gds")]
public sealed class TripSheetLifecycleTests(GdsFixture fx)
{
    [Fact]
    public async Task Passenger_boarding_states_otp_call_status_stop_events_and_communications()
    {
        var rb = fx.Factory.CreateClient(); var c = fx.Factory.Admin();
        var f = await FindTrip(rb, 1);
        var seat = f.Seats[0]!;
        var pnr = await Book(rb, f, seat);
        var seatCode = await fx.Sql(db => db.Bookings.Where(b => b.Pnr == pnr).SelectMany(b => b.Passengers).Select(p => p.SeatCode).FirstAsync());
        var tripId = await fx.Sql(db => db.Bookings.Where(b => b.Pnr == pnr).Select(b => b.TripId).FirstAsync());
        var u = $"/api/admin/trip-sheets/{tripId}/passengers/{pnr}/{seatCode}";
        async Task<(string? bs, string? cs)> Row() => await fx.Sql(async db =>
        {
            var p = await db.Bookings.Where(b => b.Pnr == pnr).SelectMany(b => b.Passengers).FirstAsync();
            return (p.BoardingStatus, p.CallStatus);
        });

        // Validation
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync(u, new { status = "teleported" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync(u, new { callStatus = "maybe" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PatchAsJsonAsync($"/api/admin/trip-sheets/{tripId}/passengers/{pnr}/ZZ99", new { status = "boarded" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.PatchAsJsonAsync($"/api/admin/trip-sheets/{tripId + 999999}/passengers/{pnr}/{seatCode}", new { status = "boarded" })).StatusCode);

        // Call status then check-in, wrong OTP refused, correct OTP boards
        Assert.Equal(HttpStatusCode.OK, (await c.PatchAsJsonAsync(u, new { callStatus = "called" })).StatusCode);
        Assert.Equal("called", (await Row()).cs);
        Assert.Equal(HttpStatusCode.OK, (await c.PatchAsJsonAsync(u, new { status = "checked_in" })).StatusCode);
        Assert.Equal("Checked-In", (await Row()).bs);
        var wrongOtp = pnr[^4..] == "0000" ? "1111" : "0000";
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync(u, new { status = "boarded", boardingOtp = wrongOtp })).StatusCode);
        Assert.Equal("Checked-In", (await Row()).bs); // refused change leaves state untouched
        Assert.Equal(HttpStatusCode.OK, (await c.PatchAsJsonAsync(u, new { status = "boarded", boardingOtp = pnr[^4..] })).StatusCode);
        Assert.Equal("Boarded", (await Row()).bs);
        Assert.Equal(HttpStatusCode.OK, (await c.PatchAsJsonAsync(u, new { callStatus = "" })).StatusCode);
        Assert.Null((await Row()).cs);

        // Sheet reflects state
        var sheet = await c.GetJson($"/api/admin/trip-sheets/{tripId}");
        Assert.Equal("boarded", (string)sheet["passengers"]!.AsArray().First(p => (string)p!["pnr"]! == pnr)!["status"]!);

        // Stop events: arrival then departure on a stage of this route; foreign stage refused
        var stageId = (long)sheet["stops"]!.AsArray().First()!["id"]!;
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync($"/api/admin/trip-sheets/{tripId}/stop-event", new { stageId, kind = "arrived" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync($"/api/admin/trip-sheets/{tripId}/stop-event", new { stageId, kind = "departed" })).StatusCode);
        var stop = (await c.GetJson($"/api/admin/trip-sheets/{tripId}"))["stops"]!.AsArray().First(s => (long)s!["id"]! == stageId)!;
        Assert.NotNull((string?)stop["arrivedAt"]);
        Assert.NotNull((string?)stop["departedAt"]);
        // Isolation: departed stops are frozen for delays; clear the stamps so other tests on this shared trip are unaffected.
        await fx.Sql(async db => { await db.Trips.Where(t => t.Id == tripId).ExecuteUpdateAsync(s => s.SetProperty(t => t.StopEventsJson, (string?)null)); return 0; });
        var foreign = await fx.Sql(async db =>
        {
            var routeId = await db.Trips.Where(t => t.Id == tripId).Select(t => t.RouteId).FirstAsync();
            return await db.Set<RouteStage>().Where(s => s.RouteId != routeId).Select(s => s.Id).FirstAsync();
        });
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"/api/admin/trip-sheets/{tripId}/stop-event", new { stageId = foreign, kind = "arrived" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsJsonAsync($"/api/admin/trip-sheets/{tripId}/stop-event", new { stageId, kind = "teleported" })).StatusCode);

        // Communications history answers (shape) and 404s for a PNR on another trip
        var comm = await c.GetJson($"/api/admin/trip-sheets/{tripId}/passengers/{pnr}/communications");
        Assert.NotNull(comm["rows"]);
        Assert.Equal(HttpStatusCode.NotFound, (await c.GetAsync($"/api/admin/trip-sheets/{tripId + 999999}/passengers/{pnr}/communications")).StatusCode);

        // Cancelled passengers cannot be marked
        Assert.Equal(HttpStatusCode.OK, (await c.PostAsJsonAsync($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { seatCode }, by = "operator" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PatchAsJsonAsync(u, new { status = "no_show" })).StatusCode);
    }
}
