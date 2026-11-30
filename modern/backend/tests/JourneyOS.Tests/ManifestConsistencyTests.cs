using System.Net;
using System.Text.Json.Nodes;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>H-09 / invariant 9: the trip sheet (manifest) always equals the confirmed seat inventory — after booking,
/// partial cancellation and shifting to another service — on both the source and the target trip.</summary>
[Collection("gds")]
public sealed class ManifestConsistencyTests(GdsFixture fx)
{
    private HttpClient Rb => fx.Factory.CreateClient();
    private HttpClient Admin => fx.Factory.Admin();
    private Task<long> TripOf(long inventoryId) => fx.Sql(db => db.OtaInventories.Where(i => i.Id == inventoryId).Select(i => i.TripId).FirstAsync());

    /// <summary>Seats of <paramref name="pnr"/> as listed (non-cancelled) on the trip sheet.</summary>
    private async Task<string[]> ManifestSeats(long trip, string pnr) =>
        (await Admin.GetJson($"/api/admin/trip-sheets/{trip}"))["passengers"]!.AsArray()
            .Where(p => (string)p!["pnr"]! == pnr && (string)p["status"]! != "cancelled").Select(p => (string)p!["seat"]!).Order().ToArray();

    /// <summary>Seats held by active Booked allocations of <paramref name="pnr"/>'s confirmed passengers on the trip.</summary>
    private Task<string[]> InventorySeats(long trip, string pnr) => fx.Sql(async db =>
    {
        var pids = await db.Bookings.Where(b => b.Pnr == pnr).SelectMany(b => b.Passengers).Where(p => p.Status == "CONFIRMED").Select(p => (long?)p.Id).ToListAsync();
        return (await db.SeatAllocations.Where(a => a.TripId == trip && a.IsActive && a.Kind == AllocationKind.Booked && pids.Contains(a.BookingPassengerId))
            .Select(a => a.SeatCode).ToListAsync()).Order().ToArray();
    });

    private async Task<HashSet<string>> SeatMapBooked(long trip) =>
        (await Admin.GetJson($"/api/admin/trips/{trip}/seats")).AsArray().Where(s => (string)s!["state"]! == "booked").Select(s => (string)s!["seatCode"]!).ToHashSet();

    private async Task AssertConsistent(long trip, string pnr, params string[] expected)
    {
        var want = expected.Order().ToArray();
        Assert.Equal(want, await ManifestSeats(trip, pnr));
        Assert.Equal(want, await InventorySeats(trip, pnr));
        var booked = await SeatMapBooked(trip);
        Assert.All(want, s => Assert.Contains(s, booked));
    }

    [Fact]
    public async Task Manifest_tracks_inventory_through_partial_cancel_and_shift()
    {
        var a = await FindTrip(Rb, 3);
        var tripA = await TripOf(a.InventoryId);
        var seats = a.Seats.Take(3).Select(s => (string)s!["name"]!).ToArray();
        var pnr = await Book(Rb, a, a.Seats[0]!, a.Seats[1]!, a.Seats[2]!);
        await AssertConsistent(tripA, pnr, seats);

        var b = await FindTrip(Rb, 3, t => (long)t["id"]! != a.InventoryId, a.Source, a.Destination);
        var tripB = await TripOf(b.InventoryId);
        Assert.NotEqual(tripA, tripB);
        var target = b.Seats.Take(3).Select(s => (string)s!["name"]!).ToArray();
        // only fully confirmed tickets may be shifted (product rule), so shift first, then partially cancel on the target
        var (ss, rs) = await Admin.Post($"/api/admin/bookings/{pnr}/shift-to", new { scheduleId = tripB, seatMap = new Dictionary<string, string> { [seats[0]] = target[0], [seats[1]] = target[1], [seats[2]] = target[2] } });
        Assert.True(ss == HttpStatusCode.OK, rs?.ToJsonString());

        await AssertConsistent(tripA, pnr);              // gone from the source manifest and inventory
        await AssertConsistent(tripB, pnr, target);      // present on the target
        var bookedA = await SeatMapBooked(tripA);
        Assert.All(seats, s => Assert.DoesNotContain(s, bookedA));

        var (sc, rc) = await Admin.Post($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { target[2] }, by = "operator", reason = "manifest test" });
        Assert.True(sc == HttpStatusCode.OK, rc?.ToJsonString());
        await AssertConsistent(tripB, pnr, target[0], target[1]);
        Assert.DoesNotContain(target[2], await SeatMapBooked(tripB));

        var (sf, rf) = await Admin.Post($"/api/admin/bookings/{pnr}/cancel", new { seats = new[] { target[0], target[1] }, by = "operator", reason = "manifest test" });
        Assert.True(sf == HttpStatusCode.OK, rf?.ToJsonString());
        await AssertConsistent(tripB, pnr);
    }

    [Fact]
    public async Task Every_trip_manifest_equals_active_booked_allocations()
    {
        // Global invariant over the whole demo dataset (imported + test-created): each confirmed passenger on a confirmed /
        // partially-cancelled booking has exactly one active Booked allocation on the booking's trip, and no active Booked
        // allocation exists for a cancelled passenger or on a different trip.
        var bad = await fx.Sql(async db =>
        {
            var pax = await db.Bookings.SelectMany(b => b.Passengers.Select(p => new { b.Pnr, b.TripId, BStatus = b.Status, p.Id, p.Status, p.SeatCode })).ToListAsync();
            var alloc = await db.SeatAllocations.Where(a => a.IsActive && a.Kind == AllocationKind.Booked && a.BookingPassengerId != null)
                .Select(a => new { a.TripId, Pid = a.BookingPassengerId!.Value, a.SeatCode }).ToListAsync();
            var byPid = alloc.ToLookup(a => a.Pid);
            var issues = new List<string>();
            foreach (var p in pax)
            {
                var live = p.BStatus != "CANCELLED" && p.Status == "CONFIRMED";
                var a = byPid[p.Id].ToList();
                if (live && (a.Count != 1 || a[0].TripId != p.TripId || !string.Equals(a[0].SeatCode, p.SeatCode, StringComparison.OrdinalIgnoreCase)))
                    issues.Add($"{p.Pnr}/{p.SeatCode}: live passenger with {a.Count} allocation(s) {string.Join(",", a.Select(x => $"{x.TripId}:{x.SeatCode}"))}, booking trip {p.TripId}");
                if (!live && a.Count > 0) issues.Add($"{p.Pnr}/{p.SeatCode}: cancelled passenger still holds {a.Count} allocation(s)");
            }
            return issues;
        });
        Assert.True(bad.Count == 0, $"{bad.Count} manifest/inventory mismatches:\n" + string.Join("\n", bad.Take(30)));
    }
}
