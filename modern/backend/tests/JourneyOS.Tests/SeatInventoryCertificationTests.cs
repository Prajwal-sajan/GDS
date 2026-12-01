using System.Net;
using System.Text.Json.Nodes;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>
/// SEAT-CERT: randomized, concurrent segment-booking certification against real PostgreSQL.
/// For several reproducible seeds, many clients race to block+confirm the SAME physical seat on random [from,to) segments of one trip.
/// Expected outcomes are derived independently (interval arithmetic over authoritative seat_allocations rows), never from the service:
///   I-1  no two active allocations of the seat overlap (the core double-booking invariant);
///   I-2  every confirmed PNR has exactly the allocations for its segment, and every active booked allocation belongs to a confirmed PNR;
///   I-3  no false rejection: every rejected request overlaps at least one segment that won;
///   I-4  the winning set is maximal — no free gap remains that a rejected request could have taken.
/// The seed of a failing round is printed so the race can be replayed.
/// </summary>
[Collection("gds")]
public sealed class SeatInventoryCertificationTests(GdsFixture fx)
{
    private HttpClient Rb => fx.Factory.CreateClient();

    private sealed record Seg(int From, int To, long SrcCity, long DstCity)
    {
        public bool Overlaps(Seg o) => From < o.To && o.From < To;
    }

    [Theory]
    [InlineData(11)]
    [InlineData(2027)]
    [InlineData(424242)]
    [InlineData(90001)]
    public async Task Concurrent_random_segments_on_one_seat_never_double_book(int seed)
    {
        var rng = new Random(seed);
        // A future, active trip whose route has >= 3 stops; stops ordered by sequence.
        var pick = await fx.Sql(async db =>
        {
            var from = GdsFixture.Today.AddDays(1);
            var candidates = await db.Trips.AsNoTracking()
                .Where(t => t.TravelDate >= from && t.TravelDate <= from.AddDays(13) && t.Status == "active" && t.DeletedAt == null)
                .Select(t => new { t.Id, t.RouteId, t.TravelDate, Stops = db.RouteStops.Count(s => s.RouteId == t.RouteId) })
                .Where(x => x.Stops >= 3).OrderBy(x => x.Id).Take(40).ToListAsync();
            return candidates;
        });
        Assert.NotEmpty(pick);
        var trip = pick[rng.Next(pick.Count)];
        var stops = await fx.Sql(db => db.RouteStops.AsNoTracking().Where(s => s.RouteId == trip.RouteId).OrderBy(s => s.Sequence)
            .Select(s => new { s.Sequence, s.CityId, s.Day }).ToListAsync());

        // Every bookable segment of the route that the public search actually offers for this trip.
        // Search returns OTA inventory ids (one per trip+segment); map them back to the trip authoritatively.
        var offered = new List<(Seg Seg, Found F)>();
        for (var i = 0; i < stops.Count; i++)
        for (var j = i + 1; j < stops.Count; j++)
        {
            var doj = trip.TravelDate.AddDays(stops[i].Day - 1).ToString("yyyy-MM-dd");
            var search = await Rb.GetAsync($"/redbus/search?source={stops[i].CityId}&destination={stops[j].CityId}&doj={doj}");
            if (!search.IsSuccessStatusCode) continue;
            var invIds = await fx.Sql(db => db.OtaInventories.AsNoTracking().Where(v => v.TripId == trip.Id).Select(v => v.Id).ToListAsync());
            var t = JsonNode.Parse(await search.Content.ReadAsStringAsync())!["availableTrips"]!.AsArray().FirstOrDefault(x => invIds.Contains((long)x!["id"]!) && (bool)x["bookable"]!);
            if (t is null) continue;
            var layout = await Rb.GetJson($"/redbus/seatlayout?id={(long)t["id"]!}&doj={doj}");
            var free = new JsonArray(layout["seats"]!.AsArray().Where(x => (bool)x!["available"]! && !(bool)x["ladiesSeat"]! && !(bool)x["malesSeat"]!).Select(x => x!.DeepClone()).ToArray());
            offered.Add((new Seg(stops[i].Sequence, stops[j].Sequence, stops[i].CityId, stops[j].CityId),
                new Found((long)t["id"]!, (long)t["source"]!, (long)t["destination"]!, doj, (long)t["boardingTimes"]![0]!["bpId"]!, (long)t["droppingTimes"]!.AsArray()[^1]!["bpId"]!, free)));
        }
        if (offered.Count < 2) { Assert.Fail($"seed {seed}: trip {trip.Id} offers <2 segments; pick another"); return; }

        // A seat that is free on the whole route right now (authoritative: no active allocation on this trip).
        var busy = await fx.Sql(db => db.SeatAllocations.AsNoTracking().Where(a => a.TripId == trip.Id && a.IsActive).Select(a => a.SeatCode).Distinct().ToListAsync());
        var common = offered.Select(o => o.F.Seats.Select(s => (string)s!["name"]!).ToHashSet()).Aggregate((a, b) => { a.IntersectWith(b); return a; });
        common.ExceptWith(busy);
        Assert.True(common.Count > 0, $"seed {seed}: no seat free on every segment of trip {trip.Id}");
        var seat = common.OrderBy(s => s).ElementAt(rng.Next(common.Count));

        // 12 racers on random offered segments (duplicates allowed: identical segments must yield exactly one winner).
        var racers = Enumerable.Range(0, 12).Select(_ => offered[rng.Next(offered.Count)]).ToList();
        var gate = new TaskCompletionSource();
        var tasks = racers.Select(async r =>
        {
            var c = fx.Factory.CreateClient();
            var s = r.F.Seats.First(x => (string)x!["name"]! == seat)!;
            await gate.Task;
            var (bs, bb) = await c.Post("/redbus/blockticket", BlockBody(r.F, s));
            if (bs != HttpStatusCode.OK) return (r.Seg, Pnr: (string?)null, Why: $"block {(int)bs}");
            var (cs, cb) = await c.Post("/redbus/confirmticket", new { Blockkey = (string)bb!["blockKey"]!, Fare = decimal.Parse((string)bb["totalFare"]!, System.Globalization.CultureInfo.InvariantCulture) });
            return cs == HttpStatusCode.OK ? (r.Seg, Pnr: (string?)cb!["pnr"]!.ToString(), Why: "ok") : (r.Seg, Pnr: (string?)null, Why: $"confirm {(int)cs}");
        }).ToList();
        gate.SetResult();
        var results = await Task.WhenAll(tasks);

        // Authoritative state.
        var alloc = await fx.Sql(db => db.SeatAllocations.AsNoTracking()
            .Where(a => a.TripId == trip.Id && a.SeatCode == seat && a.IsActive)
            .Select(a => new { a.FromSeq, a.ToSeq, a.Kind, Pnr = (from p in db.BookingPassengers join b in db.Bookings on p.BookingId equals b.Id where p.Id == a.BookingPassengerId select b.Pnr).FirstOrDefault() })
            .ToListAsync());
        var ctx = $"seed={seed} trip={trip.Id} seat={seat} results=[{string.Join("; ", results.Select(r => $"{r.Seg.From}-{r.Seg.To}:{r.Why}"))}] alloc=[{string.Join("; ", alloc.Select(a => $"{a.FromSeq}-{a.ToSeq}:{a.Kind}:{a.Pnr}"))}]";

        // I-1 no overlap among active allocations (independent pairwise check).
        for (var i = 0; i < alloc.Count; i++)
        for (var j = i + 1; j < alloc.Count; j++)
            Assert.False(alloc[i].FromSeq < alloc[j].ToSeq && alloc[j].FromSeq < alloc[i].ToSeq, "I-1 overlap " + ctx);

        // I-2 confirmed PNRs <-> booked allocations, segment-exact.
        var won = results.Where(r => r.Pnr is not null).ToList();
        var booked = alloc.Where(a => a.Kind == AllocationKind.Booked).ToList();
        Assert.True(booked.All(a => a.Pnr is not null && won.Any(w => w.Pnr == a.Pnr)), "I-2 orphan booked allocation " + ctx);
        foreach (var w in won)
        {
            var mine = booked.Where(a => a.Pnr == w.Pnr).ToList();
            Assert.True(mine.Count == 1 && mine[0].FromSeq == w.Seg.From && mine[0].ToSeq == w.Seg.To, $"I-2 PNR {w.Pnr} allocation mismatch " + ctx);
        }
        Assert.DoesNotContain(alloc, a => a.Kind == AllocationKind.Hold); // every hold was either confirmed or released

        // I-3 no false rejection.
        foreach (var l in results.Where(r => r.Pnr is null))
            Assert.True(won.Any(w => w.Seg.Overlaps(l.Seg)), $"I-3 request {l.Seg.From}-{l.Seg.To} rejected ({l.Why}) with no overlapping winner " + ctx);

        // I-4 maximality over the requested segments: any requested segment disjoint from all winners would have been accepted.
        foreach (var r in racers.Select(x => x.Seg).Distinct())
            Assert.True(won.Any(w => w.Seg.Overlaps(r)), $"I-4 segment {r.From}-{r.To} is still free " + ctx);

        Assert.NotEmpty(won);
    }
}
