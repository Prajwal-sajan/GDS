using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>
/// SIM: deterministic business simulator. A seeded RNG drives a mix of OTA customer and operator actions against the real
/// pipeline (HTTP + PostgreSQL). After EVERY step the authoritative database is checked against invariants and against a
/// shadow model maintained only from the simulator's own inputs (never from service read-backs):
///   I-1 no overlapping active allocations per (trip, seat)
///   I-2 confirmed passenger &lt;=&gt; exactly one active Booked allocation (segment from the booked inventory)
///   F-1 for every cancellation: refund + charge == sum of fares the simulator paid for those seats; 0 &lt;= refund
///   F-2 refund rows sum to the cancellation refund
///   M-1 the set of live (pnr, seat) the simulator believes it owns equals the confirmed passengers in the DB
///   R-1 rejected actions changed nothing (duplicate confirm, fare mismatch, double cancel)
/// The event log is written to qa/evidence/simulation-{seed}.jsonl so any failing seed can be replayed.
/// </summary>
[Collection("gds")]
public sealed class BusinessSimulationTests(GdsFixture fx)
{
    private sealed record Offer(Found F, long TripId, int FromSeq, int ToSeq, bool PrimaryCancellable);
    private sealed record Sold(string Pnr, long TripId, Dictionary<string, decimal> Live, string BlockKey, decimal Total, string Primary, bool PrimaryCancellable);

    [Theory]
    [InlineData(7, 60)]
    [InlineData(31337, 60)]
    public async Task Seeded_operator_day_preserves_all_invariants(int seed, int steps)
    {
        var rng = new Random(seed);
        var c = fx.Factory.CreateClient();
        var admin = fx.Factory.Admin();
        var log = new List<object>();
        var sold = new List<Sold>();
        var simPnrs = new HashSet<string>();
        var simCancellations = new Dictionary<string, decimal>(); // pnr -> sum of fares the sim cancelled

        // Offerings: a handful of real (trip, segment) inventories discovered through the public contract.
        var offers = new List<Offer>();
        var cities = (await c.GetJson("/redbus/cities"))["cities"]!.AsArray().Select(x => (long)x!["id"]!).OrderBy(x => x).ToList();
        foreach (var s in cities.OrderBy(_ => rng.Next()).Take(4))
        foreach (var d in (await c.GetJson($"/redbus/destinationBySource?source={s}"))["cities"]!.AsArray().Select(x => (long)x!["id"]!).OrderBy(x => x).Take(3))
        {
            var doj = GdsFixture.Today.AddDays(2 + rng.Next(8)).ToString("yyyy-MM-dd");
            foreach (var t in (await c.GetJson($"/redbus/search?source={s}&destination={d}&doj={doj}"))["availableTrips"]!.AsArray().Where(t => (bool)t!["bookable"]!).Take(2))
            {
                var invId = (long)t!["id"]!;
                var inv = await fx.Sql(db => db.OtaInventories.AsNoTracking().Where(i => i.Id == invId).Select(i => new { i.TripId, i.FromSeq, i.ToSeq }).FirstAsync());
                offers.Add(new Offer(new Found(invId, (long)t["source"]!, (long)t["destination"]!, doj, (long)t["boardingTimes"]![0]!["bpId"]!, (long)t["droppingTimes"]!.AsArray()[^1]!["bpId"]!, []), inv.TripId, inv.FromSeq, inv.ToSeq, (bool)t["primaryPaxCancellable"]!));
            }
        }
        Assert.True(offers.Count >= 2, $"seed {seed}: only {offers.Count} offers");

        async Task<JsonArray> Free(Offer o) => new((await c.GetJson($"/redbus/seatlayout?id={o.F.InventoryId}&doj={o.F.Doj}"))["seats"]!.AsArray()
            .Where(x => (bool)x!["available"]! && !(bool)x["ladiesSeat"]! && !(bool)x["malesSeat"]!).Select(x => x!.DeepClone()).ToArray());

        for (var step = 1; step <= steps; step++)
        {
            var roll = rng.Next(100);
            var o = offers[rng.Next(offers.Count)];
            string action; object detail;
            if (roll < 40 || sold.Count == 0)
            {
                action = "book";
                var free = await Free(o);
                if (free.Count == 0) { detail = "sold out"; }
                else
                {
                    var n = Math.Min(free.Count, 1 + rng.Next(3));
                    var seats = free.OrderBy(_ => rng.Next()).Take(n).ToArray();
                    var (key, total) = await Block(c, o.F with { Seats = free }, seats!);
                    var (st, b) = await c.Post("/redbus/confirmticket", new { Blockkey = key, Fare = total });
                    Assert.True(st == HttpStatusCode.OK, $"seed {seed} step {step} confirm {(int)st} {b?.ToJsonString()}");
                    var pnr = (string)b!["pnr"]!;
                    sold.Add(new Sold(pnr, o.TripId, seats.ToDictionary(s => (string)s!["name"]!, s => (decimal)s!["fare"]!), key, total, (string)seats[0]!["name"]!, o.PrimaryCancellable));
                    simPnrs.Add(pnr);
                    Assert.Equal(seats.Sum(s => (decimal)s!["fare"]!), total); // independent fare oracle
                    detail = new { pnr, o.TripId, seats = seats.Select(s => (string)s!["name"]!), total };
                }
            }
            else if (roll < 55)
            {
                action = "cancel-partial";
                var s = sold.Where(x => x.Live.Count > 1).OrderBy(_ => rng.Next()).FirstOrDefault();
                if (s is null) { detail = "none eligible"; }
                else
                {
                    var seat = s.Live.Keys.OrderBy(k => k).ElementAt(rng.Next(s.Live.Count));
                    var (st, r) = await c.Post("/redbus/cancelticket", new { pnr = s.Pnr, seatsToCancel = new[] { seat } });
                    // Business rule: on routes with primaryPaxCancellable=false the primary passenger cannot leave while others remain.
                    if (seat == s.Primary && !s.PrimaryCancellable)
                    {
                        Assert.True(st == HttpStatusCode.Conflict && (string?)r?["errorCode"] == "PRIMARY_NOT_CANCELLABLE", $"seed {seed} step {step} primary-alone cancel expected 409 PRIMARY_NOT_CANCELLABLE, got {(int)st} {r?.ToJsonString()}");
                        log.Add(new { step, action = "cancel-primary-rejected", detail = new { s.Pnr, seat } });
                        await AssertInvariants(seed, step, sold, simPnrs, simCancellations); // R-1: nothing changed
                        continue;
                    }
                    Assert.True(st == HttpStatusCode.OK, $"seed {seed} step {step} partial cancel {(int)st} {r?.ToJsonString()}");
                    Assert.Equal(s.Live[seat], (decimal)r!["refundAmount"]! + (decimal)r["cancellationCharge"]!);
                    simCancellations[s.Pnr] = simCancellations.GetValueOrDefault(s.Pnr) + s.Live[seat];
                    s.Live.Remove(seat);
                    detail = new { s.Pnr, seat };
                }
            }
            else if (roll < 65)
            {
                action = "cancel-full";
                var s = sold.Where(x => x.Live.Count > 0).OrderBy(_ => rng.Next()).FirstOrDefault();
                if (s is null) { detail = "none eligible"; }
                else
                {
                    var seats = s.Live.Keys.ToArray();
                    var (st, r) = await c.Post("/redbus/cancelticket", new { pnr = s.Pnr, seatsToCancel = seats });
                    Assert.True(st == HttpStatusCode.OK, $"seed {seed} step {step} full cancel {(int)st} {r?.ToJsonString()}");
                    Assert.Equal(s.Live.Values.Sum(), (decimal)r!["refundAmount"]! + (decimal)r["cancellationCharge"]!);
                    simCancellations[s.Pnr] = simCancellations.GetValueOrDefault(s.Pnr) + s.Live.Values.Sum();
                    s.Live.Clear();
                    detail = new { s.Pnr, seats };
                }
            }
            else if (roll < 72)
            {
                action = "double-cancel";
                var s = sold.Where(x => x.Live.Count == 0).OrderBy(_ => rng.Next()).FirstOrDefault();
                if (s is null) { detail = "none eligible"; }
                else
                {
                    var (st, _) = await c.Post("/redbus/cancelticket", new { pnr = s.Pnr, seatsToCancel = new[] { s.Live.Keys.FirstOrDefault() ?? "1" } });
                    Assert.True((int)st is >= 400 and < 500, $"seed {seed} step {step} double cancel accepted {(int)st}");
                    detail = new { s.Pnr, status = (int)st };
                }
            }
            else if (roll < 80)
            {
                action = "duplicate-confirm";
                var s = sold[rng.Next(sold.Count)];
                var before = await fx.Sql(db => db.Bookings.CountAsync());
                var (st, b) = await c.Post("/redbus/confirmticket", new { Blockkey = s.BlockKey, Fare = s.Total });
                var after = await fx.Sql(db => db.Bookings.CountAsync());
                Assert.Equal(before, after);
                if (st == HttpStatusCode.OK) Assert.Equal(s.Pnr, (string)b!["pnr"]!); // idempotent replay returns the same PNR
                detail = new { s.Pnr, status = (int)st };
            }
            else if (roll < 87)
            {
                action = "fare-mismatch";
                var free = await Free(o);
                if (free.Count == 0) { detail = "sold out"; }
                else
                {
                    var seat = free[rng.Next(free.Count)]!;
                    var (key, total) = await Block(c, o.F with { Seats = free }, seat);
                    var before = await fx.Sql(db => db.Bookings.CountAsync());
                    var (st, _) = await c.Post("/redbus/confirmticket", new { Blockkey = key, Fare = total - 1 });
                    Assert.NotEqual(HttpStatusCode.OK, st);
                    Assert.Equal(before, await fx.Sql(db => db.Bookings.CountAsync()));
                    detail = new { key, offered = total - 1, status = (int)st };
                }
            }
            else if (roll < 94)
            {
                action = "abandoned-hold";
                var free = await Free(o);
                if (free.Count == 0) { detail = "sold out"; }
                else { var seat = free[rng.Next(free.Count)]!; var (key, _) = await Block(c, o.F with { Seats = free }, seat); detail = new { key, seat = (string)seat["name"]! }; }
            }
            else
            {
                action = "operator-block-release";
                var free = await Free(o);
                if (free.Count == 0) { detail = "sold out"; }
                else
                {
                    var seat = (string)free[rng.Next(free.Count)]!["name"]!;
                    var blk = await admin.PostAsJsonAsync($"/api/admin/trips/{o.TripId}/blocks", new { seats = new[] { seat }, reason = $"sim {seed}" });
                    Assert.True(blk.IsSuccessStatusCode, $"seed {seed} step {step} admin block {(int)blk.StatusCode} {await blk.Content.ReadAsStringAsync()}");
                    var stillFree = (await Free(o)).Any(x => (string)x!["name"]! == seat);
                    Assert.False(stillFree, $"seed {seed} step {step}: blocked seat {seat} still offered to OTA");
                    var rel = await admin.DeleteAsync($"/api/admin/trips/{o.TripId}/blocks/{Uri.EscapeDataString(seat)}");
                    Assert.True(rel.IsSuccessStatusCode, $"seed {seed} step {step} admin release {(int)rel.StatusCode}");
                    detail = new { o.TripId, seat };
                }
            }
            log.Add(new { step, action, detail });
            await AssertInvariants(seed, step, sold, simPnrs, simCancellations);
        }

        var root = Environment.GetEnvironmentVariable("GDS_REPO");
        if (root is not null && Directory.Exists(Path.Combine(root, "modern", "qa")))
        {
            var dir = Path.Combine(root, "modern", "qa", "evidence");
            Directory.CreateDirectory(dir);
            var sb = new StringBuilder();
            foreach (var e in log) sb.AppendLine(JsonSerializer.Serialize(e));
            File.WriteAllText(Path.Combine(dir, $"simulation-{seed}.jsonl"), sb.ToString());
        }
        Assert.Contains(log, e => JsonSerializer.Serialize(e).Contains("\"book\""));
    }

    private async Task AssertInvariants(int seed, int step, List<Sold> sold, HashSet<string> simPnrs, Dictionary<string, decimal> simCancelled)
    {
        var ctx = $"seed={seed} step={step}";
        var tripIds = sold.Select(s => s.TripId).Distinct().ToList();
        var (alloc, pax, cans, refunds) = await fx.Sql(async db =>
        {
            var a = await db.SeatAllocations.AsNoTracking().Where(x => tripIds.Contains(x.TripId) && x.IsActive)
                .Select(x => new { x.TripId, x.CoachSeatId, x.SeatCode, x.FromSeq, x.ToSeq, x.Kind, x.BookingPassengerId }).ToListAsync();
            var p = await db.BookingPassengers.AsNoTracking().Join(db.Bookings.Where(b => simPnrs.Contains(b.Pnr)), x => x.BookingId, b => b.Id,
                (x, b) => new { x.Id, b.Pnr, x.SeatCode, x.Status, x.Fare }).ToListAsync();
            var cs = await db.Cancellations.AsNoTracking().Join(db.Bookings.Where(b => simPnrs.Contains(b.Pnr)), x => x.BookingId, b => b.Id,
                (x, b) => new { x.Id, b.Pnr, x.Seats, x.Refund, x.Charge }).ToListAsync();
            var ids = cs.Select(x => x.Id).ToList();
            var r = await db.Refunds.AsNoTracking().Where(x => ids.Contains(x.CancellationId)).Select(x => new { x.CancellationId, x.Amount }).ToListAsync();
            return (a, p, cs, r);
        });

        // I-1
        foreach (var g in alloc.GroupBy(x => (x.TripId, x.CoachSeatId)))
        {
            var l = g.OrderBy(x => x.FromSeq).ToList();
            for (var i = 1; i < l.Count; i++)
                Assert.True(l[i - 1].ToSeq <= l[i].FromSeq, $"I-1 overlap trip {g.Key.TripId} seat {l[i].SeatCode} [{l[i - 1].FromSeq},{l[i - 1].ToSeq}) vs [{l[i].FromSeq},{l[i].ToSeq}) {ctx}");
        }
        // I-2
        var bookedByPax = alloc.Where(x => x.Kind == AllocationKind.Booked && x.BookingPassengerId != null).GroupBy(x => x.BookingPassengerId!.Value).ToDictionary(g => g.Key, g => g.Count());
        foreach (var p in pax)
        {
            var n = bookedByPax.GetValueOrDefault(p.Id);
            if (p.Status == "CONFIRMED") Assert.True(n == 1, $"I-2 confirmed {p.Pnr}/{p.SeatCode} has {n} booked allocations {ctx}");
            else Assert.True(n == 0, $"I-2 {p.Status} {p.Pnr}/{p.SeatCode} still holds {n} allocations {ctx}");
        }
        // M-1
        var dbLive = pax.Where(p => p.Status == "CONFIRMED").Select(p => (p.Pnr, p.SeatCode)).OrderBy(x => x).ToList();
        var simLive = sold.SelectMany(s => s.Live.Keys.Select(k => (s.Pnr, k))).OrderBy(x => x).ToList();
        Assert.True(dbLive.SequenceEqual(simLive), $"M-1 live seats differ db=[{string.Join(",", dbLive)}] sim=[{string.Join(",", simLive)}] {ctx}");
        // F-1 / F-2
        foreach (var g in cans.GroupBy(x => x.Pnr))
        {
            Assert.All(g, x => Assert.True(x.Refund >= 0 && x.Charge >= 0, $"F-1 negative amounts {g.Key} {ctx}"));
            Assert.Equal(simCancelled.GetValueOrDefault(g.Key), g.Sum(x => x.Refund + x.Charge));
        }
        foreach (var cn in cans)
            Assert.True(refunds.Where(r => r.CancellationId == cn.Id).Sum(r => r.Amount) == cn.Refund, $"F-2 refund rows != cancellation {cn.Id} {ctx}");
    }
}
