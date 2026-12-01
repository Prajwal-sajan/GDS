using System.Net;
using Microsoft.EntityFrameworkCore;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>
/// PAY-CERT: concurrent duplicate cancellation must never produce a double refund.
/// Oracle (independent of the service): sum(refunds) + sum(charges) for the PNR equals the sum of the fares of the seats
/// that were booked, each seat appears in exactly one cancellation, and every refund is &lt;= its seat fare.
/// </summary>
[Collection("gds")]
public sealed class BookingPaymentCertificationTests(GdsFixture fx)
{
    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public async Task Concurrent_duplicate_cancellations_refund_each_seat_exactly_once(int racers)
    {
        var c = fx.Factory.CreateClient();
        var f = await FindTrip(c, 2);
        var s1 = f.Seats[0]!; var s2 = f.Seats[1]!;
        var pnr = await Book(c, f, s1, s2);
        var fares = (decimal)s1["fare"]! + (decimal)s2["fare"]!;
        var codes = new[] { (string)s1["name"]!, (string)s2["name"]! };

        var gate = new TaskCompletionSource();
        var tasks = Enumerable.Range(0, racers).Select(async i =>
        {
            var cl = fx.Factory.CreateClient();
            await gate.Task;
            // Half the racers cancel the whole ticket, half cancel one seat: overlapping requests on the same PNR.
            object body = i % 2 == 0 ? new { pnr, seatsToCancel = codes } : new { pnr, seatsToCancel = new[] { codes[i % 4 == 1 ? 0 : 1] } };
            var (st, _) = await cl.Post("/redbus/cancelticket", body);
            return st;
        }).ToList();
        gate.SetResult();
        var statuses = await Task.WhenAll(tasks);
        Assert.All(statuses, s => Assert.True(s is HttpStatusCode.OK or HttpStatusCode.Conflict, $"unexpected {(int)s}"));
        Assert.Contains(HttpStatusCode.OK, statuses);

        var rows = await fx.Sql(async db =>
        {
            var b = await db.Bookings.AsNoTracking().FirstAsync(x => x.Pnr == pnr);
            var cans = await db.Cancellations.AsNoTracking().Where(x => x.BookingId == b.Id).ToListAsync();
            var ids = cans.Select(x => x.Id).ToList();
            var refunds = await db.Refunds.AsNoTracking().Where(r => ids.Contains(r.CancellationId)).ToListAsync();
            var activeBooked = await db.SeatAllocations.AsNoTracking().CountAsync(a => a.TripId == b.TripId && a.IsActive && codes.Contains(a.SeatCode) && a.Kind == JourneyOS.Api.Persistence.AllocationKind.Booked);
            return (b.Status, cans, refunds, activeBooked);
        });
        var ctx = $"pnr={pnr} racers={racers} statuses=[{string.Join(",", statuses.Select(s => (int)s))}] cancellations=[{string.Join("; ", rows.cans.Select(x => $"{string.Join("+", x.Seats)}:{x.Refund}+{x.Charge}"))}]";

        Assert.Equal("CANCELLED", rows.Status);
        Assert.Equal(0, rows.activeBooked);
        var seatsCancelled = rows.cans.SelectMany(x => x.Seats).ToList();
        Assert.True(seatsCancelled.Count == 2 && seatsCancelled.Distinct().Count() == 2, "each seat cancelled exactly once " + ctx);
        Assert.Equal(fares, rows.cans.Sum(x => x.Refund + x.Charge));
        Assert.Equal(rows.cans.Sum(x => x.Refund), rows.refunds.Sum(r => r.Amount));
        Assert.True(rows.refunds.Sum(r => r.Amount) <= fares, "refund exceeds fare " + ctx);
        Assert.Equal(statuses.Count(s => s == HttpStatusCode.OK), rows.cans.Count);
    }
}
