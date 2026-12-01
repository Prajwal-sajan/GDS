using System.Net;
using JourneyOS.Api.Outbox;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>
/// Background-worker certification: the hold-expiry sweeper racing confirmations, and crash/restart
/// semantics of both the sweeper and the outbox dispatcher (lease reclaim, exactly-once under two workers).
/// Oracle: direct PostgreSQL reads of seat_holds / bookings / seat_allocations / outbox_attempts.
/// </summary>
[Collection("gds")]
public sealed class WorkerResilienceTests(GdsFixture fx)
{
    private HttpClient Rb => fx.Factory.CreateClient();

    private sealed record HoldState(HoldStatus Status, int Bookings, int ActiveAllocs, int BookedAllocs, int Seats);

    private Task<HoldState> State(string key) => fx.Sql(async db =>
    {
        var h = await db.SeatHolds.IgnoreQueryFilters().AsNoTracking().FirstAsync(x => x.BlockKey == key);
        var bookings = await db.Bookings.IgnoreQueryFilters().CountAsync(b => b.HoldId == h.Id);
        var active = await db.SeatAllocations.IgnoreQueryFilters().CountAsync(a => a.HoldId == h.Id && a.IsActive);
        var booked = await db.SeatAllocations.IgnoreQueryFilters().CountAsync(a => a.HoldId == h.Id && a.IsActive && a.Kind == AllocationKind.Booked);
        var seats = await db.SeatAllocations.IgnoreQueryFilters().CountAsync(a => a.HoldId == h.Id);
        return new HoldState(h.Status, bookings, active, booked, seats);
    });

    [Fact]
    public async Task Hold_expiry_sweeper_racing_confirm_never_yields_a_half_state()
    {
        var c = Rb;
        var sweeper = fx.Factory.Services.GetRequiredService<HoldExpirySweeper>();
        var f = await FindTrip(c, 8);
        int confirmed = 0, expired = 0;
        for (var i = 0; i < 8; i++)
        {
            var (key, total) = await Block(c, f, f.Seats[i]!);
            // Expiry lands inside the race window.
            var ms = 40 * (i % 4);
            await fx.Sql(db => db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE seat_holds SET expires_at = now() + make_interval(secs => {ms / 1000.0}) WHERE block_key = {key}"));
            var confirm = c.Post("/redbus/confirmticket", new { Blockkey = key, Fare = total });
            var sweeps = Enumerable.Range(0, 3).Select(async n => { await Task.Delay(n * 20); return await sweeper.SweepAsync(CancellationToken.None); }).ToArray();
            var (st, body) = await confirm;
            await Task.WhenAll(sweeps);
            await sweeper.SweepAsync(CancellationToken.None);

            var s = await State(key);
            if (st == HttpStatusCode.OK)
            {
                confirmed++;
                Assert.Equal(HoldStatus.Confirmed, s.Status);
                Assert.Equal(1, s.Bookings);
                Assert.Equal(1, s.BookedAllocs);
                Assert.Equal(1, s.ActiveAllocs);
                Assert.Equal(1, await fx.Sql(db => db.Bookings.CountAsync(b => b.Pnr == (string)body!["pnr"]!)));
            }
            else
            {
                expired++;
                Assert.True(st == HttpStatusCode.Gone, $"confirm {st}: {body?.ToJsonString()}");
                Assert.Equal("HOLD_EXPIRED", (string)body!["errorCode"]!);
                Assert.Equal(HoldStatus.Expired, s.Status);
                Assert.Equal(0, s.Bookings);
                Assert.Equal(0, s.ActiveAllocs);
            }
        }
        Assert.Equal(8, confirmed + expired);
    }

    [Fact]
    public async Task Fresh_sweeper_after_downtime_releases_holds_that_expired_while_it_was_down()
    {
        var c = Rb;
        var f = await FindTrip(c, 1);
        var (key, _) = await Block(c, f, f.Seats[0]!);
        await fx.Sql(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE seat_holds SET expires_at = now() - interval '10 minutes' WHERE block_key = {key}"));
        Assert.Equal(HoldStatus.Held, (await State(key)).Status); // nobody swept while "down"

        var restarted = ActivatorUtilities.CreateInstance<HoldExpirySweeper>(fx.Factory.Services);
        Assert.True(await restarted.SweepAsync(CancellationToken.None) >= 1);
        var s = await State(key);
        Assert.Equal(HoldStatus.Expired, s.Status);
        Assert.Equal(0, s.ActiveAllocs);
        Assert.StartsWith("JOS", await Book(c, f, f.Seats[0]!)); // seat is sellable again
    }

    private async Task<long> SeedOutbox(OutboxStatus status, string nextAttemptSql)
    {
        var id = await fx.Sql(async db =>
        {
            var tenant = await db.Tenants.FirstAsync(t => t.Code == "demo");
            var m = new OutboxMessage
            {
                TenantId = tenant.Id, Provider = "REDBUS", ActionType = RedBusActions.UpdateService, DedupKey = $"UPDATE_SERVICE:restart:{Guid.NewGuid()}",
                PayloadJson = "{\"action_type\":\"UPDATE_SERVICE\"}", Status = status,
                // Inserted already parked a day out: the factory's hosted dispatcher must never see it claimable before the
                // test sets the intended lease below (an insert-at-now window let it claim and deliver concurrently).
                NextAttemptAt = DateTime.UtcNow.AddDays(1), CreatedAt = DateTime.UtcNow,
            };
            db.Outbox.Add(m);
            await db.SaveChangesAsync();
            return m.Id;
        });
        await fx.Sql(db => db.Database.ExecuteSqlRawAsync($"UPDATE outbox_messages SET next_attempt_at = {nextAttemptSql} WHERE id = {id}"));
        return id;
    }

    private Task<OutboxMessage> Msg(long id) => fx.Sql(db => db.Outbox.IgnoreQueryFilters().AsNoTracking().FirstAsync(m => m.Id == id));
    private Task<int> Attempts(long id) => fx.Sql(db => db.OutboxAttempts.CountAsync(a => a.OutboxMessageId == id));

    private async Task PrepareOutbox()
    {
        await fx.Sql(db => db.Database.ExecuteSqlRawAsync("UPDATE outbox_messages SET next_attempt_at = now() + interval '1 day' WHERE status IN (1,2)"));
        var put = await fx.Factory.Admin().PutAsync("/api/admin/integrations/redbus/config",
            System.Net.Http.Json.JsonContent.Create(new { operatorCode = "TESTOP", callbackUrl = "https://mock.redbus.test/callback", outboundEnabled = true }));
        Assert.True(put.IsSuccessStatusCode);
        fx.Factory.RedBus.Respond = (_, _) => MockRedBusHandler.Ok("{\"status\":\"ok\"}");
    }

    [Fact]
    public async Task Dispatcher_crash_mid_delivery_is_reclaimed_only_after_lease_expiry_by_a_restarted_worker()
    {
        await PrepareOutbox();
        // A worker claimed this message (status Delivering, lease 1 h ahead) and then crashed.
        var id = await SeedOutbox(OutboxStatus.Delivering, "now() + interval '1 hour'");
        var restarted = ActivatorUtilities.CreateInstance<OutboxDispatcher>(fx.Factory.Services);
        await restarted.RunOnceAsync(CancellationToken.None);
        Assert.Equal(OutboxStatus.Delivering, (await Msg(id)).Status); // live lease respected
        Assert.Equal(0, await Attempts(id));

        await fx.Sql(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE outbox_messages SET next_attempt_at = now() - interval '1 second' WHERE id = {id}"));
        await restarted.RunOnceAsync(CancellationToken.None);
        var m = await Msg(id);
        Assert.Equal(OutboxStatus.Acknowledged, m.Status);
        Assert.Equal(1, m.Attempts);
        Assert.Equal(1, await Attempts(id));
    }

    [Fact]
    public async Task Two_dispatcher_instances_deliver_each_message_exactly_once()
    {
        await PrepareOutbox();
        var ids = new List<long>();
        for (var i = 0; i < 6; i++) ids.Add(await SeedOutbox(OutboxStatus.Pending, "now() - interval '1 second'"));
        var a = ActivatorUtilities.CreateInstance<OutboxDispatcher>(fx.Factory.Services);
        var b = ActivatorUtilities.CreateInstance<OutboxDispatcher>(fx.Factory.Services);
        await Task.WhenAll(a.RunOnceAsync(CancellationToken.None), b.RunOnceAsync(CancellationToken.None), a.RunOnceAsync(CancellationToken.None), b.RunOnceAsync(CancellationToken.None));
        for (var k = 0; k < 3; k++) await Task.WhenAll(a.RunOnceAsync(CancellationToken.None), b.RunOnceAsync(CancellationToken.None));
        foreach (var id in ids)
        {
            Assert.Equal(OutboxStatus.Acknowledged, (await Msg(id)).Status);
            Assert.Equal(1, await Attempts(id));
        }
    }
}
