using System.Globalization;
using JourneyOS.Api.Inventory;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace JourneyOS.Tests;

/// <summary>
/// H-07 property-based checks (deterministic seeds, thousands of generated cases) for money invariants:
/// refund never exceeds fare, charge+refund is paisa-exact, slab lookup matches an independent oracle, GST pricing is exact.
/// </summary>
public sealed class FinancialPropertyTests
{
    private const int Cases = 20_000;

    private static decimal Money(Random r, decimal max) => Math.Round((decimal)r.NextDouble() * max, 2);

    [Fact]
    public void Refund_split_never_exceeds_fare_and_is_paisa_exact()
    {
        var r = new Random(20261130);
        for (var i = 0; i < Cases; i++)
        {
            var fare = Money(r, 50_000m);
            var pct = Math.Round((decimal)(r.NextDouble() * 200 - 50), r.Next(0, 4)); // includes invalid <0 and >100
            var (charge, refund) = CancellationPolicy.Split(fare, pct);
            Assert.True(charge >= 0 && refund >= 0, $"negative: fare={fare} pct={pct}");
            Assert.True(refund <= fare, $"refund {refund} > fare {fare} (pct {pct})");
            Assert.Equal(fare, charge + refund);
            Assert.Equal(charge, Math.Round(charge, 2));
            if (pct <= 0) Assert.Equal(fare, refund);
            if (pct >= 100) Assert.Equal(0m, refund);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => CancellationPolicy.Split(-1m, 10));
    }

    [Fact]
    public void Slab_policy_round_trip_matches_independent_oracle()
    {
        var r = new Random(7);
        for (var i = 0; i < 2_000; i++)
        {
            var hours = Enumerable.Range(0, r.Next(1, 6)).Select(_ => r.Next(0, 96)).Distinct().ToList();
            var slabs = hours.Select(h => new RefundSlab { HoursBefore = h, RefundPercent = r.Next(0, 101) }).ToList();
            var policy = CancellationPolicy.FromRefundSlabs(slabs);
            for (var k = 0; k < 20; k++)
            {
                var before = r.NextDouble() * 120 - 5;
                // Oracle: departed => 100% charge; else the slab with the greatest HoursBefore <= hours applies; before the first slab => 100%.
                var applicable = slabs.Where(s => s.HoursBefore <= before).OrderByDescending(s => s.HoursBefore).FirstOrDefault();
                var expected = before < 0 || applicable is null ? 100m : 100m - applicable.RefundPercent;
                var actual = CancellationPolicy.ChargePercent(policy, before);
                Assert.True(expected == actual, string.Create(CultureInfo.InvariantCulture, $"policy {policy} at {before:0.###}h: expected {expected} got {actual}"));
                Assert.InRange(actual, 0m, 100m);
            }
        }
    }

    [Fact]
    public void Gst_pricing_is_exact_and_rounded_half_away_from_zero()
    {
        var r = new Random(11);
        foreach (var gst in new[] { 0m, 5m, 12m, 18m })
            for (var i = 0; i < Cases / 4; i++)
            {
                var listed = Money(r, 10_000m);
                var p = FareCalculator.Price(listed, gst);
                Assert.Equal(listed, p.BaseFare);
                Assert.Equal(p.BaseFare + p.Gst, p.Fare);
                Assert.Equal(Math.Round(listed * gst / 100m, 2, MidpointRounding.AwayFromZero), p.Gst);
                Assert.True(p.Gst >= 0 && p.Gst <= listed * gst / 100m + 0.005m);
            }
        Assert.Equal(0.53m, FareCalculator.Price(10.50m, 5m).Gst); // 0.525 -> 0.53 (not banker's 0.52)
    }
}

/// <summary>Database-level enforcement: even a buggy code path or manual SQL cannot store an over-refund.</summary>
[Collection("gds")]
public sealed class FinancialConstraintTests(GdsFixture fx)
{
    private static async Task<PostgresException> Violates(Func<Task> act)
    {
        var ex = await Assert.ThrowsAnyAsync<Exception>(act);
        for (Exception? e = ex; e is not null; e = e.InnerException) if (e is PostgresException pg) return pg;
        throw new Xunit.Sdk.XunitException("expected a PostgreSQL constraint violation, got " + ex);
    }

    [Fact]
    public async Task Database_rejects_refund_above_fare_negative_payments_and_invalid_slabs()
    {
        var paxId = await fx.Sql(db => db.BookingPassengers.Where(p => p.Fare > 0).Select(p => p.Id).FirstAsync());
        var e1 = await Violates(() => fx.Sql(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE booking_passengers SET refund_amount = fare + 1, cancellation_charge = 0 WHERE id = {paxId}")));
        Assert.Equal("ck_booking_passengers_refund", e1.ConstraintName);
        var e2 = await Violates(() => fx.Sql(db => db.Database.ExecuteSqlRawAsync("UPDATE payments SET amount = -1 WHERE id = (SELECT min(id) FROM payments)")));
        Assert.Equal("ck_payments_amount", e2.ConstraintName);
        var e3 = await Violates(() => fx.Sql(db => db.Database.ExecuteSqlRawAsync("UPDATE refund_slabs SET refund_percent = 150 WHERE id = (SELECT min(id) FROM refund_slabs)")));
        Assert.Equal("ck_refund_slabs_pct", e3.ConstraintName);
        var e4 = await Violates(() => fx.Sql(db => db.Database.ExecuteSqlRawAsync("UPDATE cancellations SET refund = -5 WHERE id = (SELECT min(id) FROM cancellations)")));
        Assert.Equal("ck_cancellations_amounts", e4.ConstraintName);
    }
}
