using System.Text.Json.Nodes;
using JourneyOS.Api.Caching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JourneyOS.Tests;

/// <summary>
/// Redis is non-authoritative: with Redis unreachable the API must keep serving search, seat layout and
/// booking from PostgreSQL, and a booking made while Redis was down must not leave a stale seat layout
/// visible on a Redis-connected instance afterwards.
/// </summary>
[Collection("gds")]
public sealed class RedisOutageTests(GdsFixture fx)
{
    private static bool SeatAvailable(JsonNode layout, string name) =>
        layout["seats"]!.AsArray().Any(s => (string)s!["name"]! == name && (bool)s["available"]!);

    [Fact]
    public async Task Api_serves_and_books_with_redis_down_and_stale_cache_is_bounded_and_never_oversells()
    {
        var healthy = fx.Factory.CreateClient();
        var f = await RedBusClient.FindTrip(healthy, 1);
        var seat = f.Seats[0]!;
        var name = (string)seat["name"]!;
        var layoutUrl = $"/redbus/seatlayout?id={f.InventoryId}&doj={f.Doj}";
        // Warm the Redis cache on the connected instance.
        Assert.True(SeatAvailable(await healthy.GetJson(layoutUrl), name));
        Assert.True(SeatAvailable(await healthy.GetJson(layoutUrl), name));

        await using var down = new GdsFactory(fx.Pg.GetConnectionString(), "127.0.0.1:1,abortConnect=false,connectTimeout=500",
            new() { ["Database:MigrateOnStartup"] = "false" });
        var c = down.CreateClient();
        Assert.False(down.Services.GetRequiredService<IGdsCache>().IsConnected);

        Assert.Equal(200, (int)(await c.GetAsync("/health/live")).StatusCode);
        await c.GetJson("/redbus/cities");
        await c.GetJson($"/redbus/search?source={f.Source}&destination={f.Destination}&doj={f.Doj}");
        var pnr = await RedBusClient.Book(c, f, seat);
        Assert.False(string.IsNullOrEmpty(pnr));
        Assert.False(SeatAvailable(await c.GetJson(layoutUrl), name));

        // Independent oracle: PostgreSQL holds the booking.
        var count = await fx.Sql(db => db.Bookings.CountAsync(b => b.Pnr == pnr));
        Assert.Equal(1, count);

        // Invalidation could not be published while Redis was down, so a connected instance may serve the
        // pre-outage layout for at most the seat-layout TTL (10 s). It must never let that stale seat be sold.
        var staleBlock = await healthy.Post("/redbus/blockticket", RedBusClient.BlockBody(f, seat));
        Assert.NotEqual(System.Net.HttpStatusCode.OK, staleBlock.Status);
        Assert.Equal(1, await fx.Sql(db => db.Bookings.CountAsync(b => b.Pnr == pnr)));

        await Task.Delay(TimeSpan.FromSeconds(11));
        Assert.False(SeatAvailable(await healthy.GetJson(layoutUrl), name), "stale seat layout outlived its 10 s TTL after a Redis outage");
    }
}
