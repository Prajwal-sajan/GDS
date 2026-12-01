using System.Net.Http.Json;
using JourneyOS.Api.Outbox;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace JourneyOS.Tests;

/// <summary>
/// Staging safety: a non-local environment must never publish OTA inventory or message passengers unless explicitly
/// authorized. Oracles: the mock RedBus endpoint receives nothing, no delivery attempt row is written, and the message
/// stays Pending (it is not consumed, so enabling delivery later still sends it exactly once).
/// </summary>
[Collection("gds")]
public sealed class ExternalDeliveryGuardTests(GdsFixture fx)
{
    private async Task<long> PendingMessage(GdsFactory f, string action)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GdsDbContext>();
        var tenant = await db.Tenants.FirstAsync(t => t.Code == "demo");
        await db.Database.ExecuteSqlRawAsync("UPDATE outbox_messages SET next_attempt_at = now() + interval '1 day' WHERE status IN (1,2)");
        var m = new OutboxMessage
        {
            TenantId = tenant.Id, Provider = "REDBUS", ActionType = action, DedupKey = $"{action}:guard:{Guid.NewGuid()}",
            PayloadJson = $"{{\"action_type\":\"{action}\"}}", Status = OutboxStatus.Pending, NextAttemptAt = DateTime.UtcNow.AddSeconds(-1), CreatedAt = DateTime.UtcNow,
        };
        db.Outbox.Add(m);
        await db.SaveChangesAsync();
        return m.Id;
    }

    private static async Task EnableProvider(GdsFactory f)
    {
        var put = await f.Admin().PutAsync("/api/admin/integrations/redbus/config",
            JsonContent.Create(new { operatorCode = "TESTOP", callbackUrl = "https://mock.redbus.test/callback", outboundEnabled = true }));
        Assert.True(put.IsSuccessStatusCode, await put.Content.ReadAsStringAsync());
    }

    private Task<OutboxMessage> Msg(long id) => fx.Sql(db => db.Outbox.IgnoreQueryFilters().AsNoTracking().FirstAsync(m => m.Id == id));
    private Task<int> Attempts(long id) => fx.Sql(db => db.OutboxAttempts.CountAsync(a => a.OutboxMessageId == id));

    [Theory]
    [InlineData(RedBusActions.UpdateService)]
    [InlineData(RedBusActions.ManualBusCancellation)] // non-repeatable: must not be turned into Blocked/ambiguous either
    public async Task Staging_without_explicit_authorization_publishes_nothing_and_keeps_the_message_pending(string action)
    {
        await using var staging = new GdsFactory(fx.Pg.GetConnectionString(), fx.Redis.GetConnectionString(),
            new() { ["Database:MigrateOnStartup"] = "false" }, "Staging");
        // Provider enabled in the DB on purpose: the per-tenant DB flag alone must not be enough to publish.
        await EnableProvider(fx.Factory);
        var id = await PendingMessage(staging, action);
        staging.RedBus.Received.Clear();

        var n = await ActivatorUtilities.CreateInstance<OutboxDispatcher>(staging.Services).RunOnceAsync(CancellationToken.None);

        Assert.True(n >= 1);
        Assert.Empty(staging.RedBus.Received);
        var m = await Msg(id);
        Assert.Equal(OutboxStatus.Pending, m.Status);
        Assert.Equal(0, m.Attempts);
        Assert.Equal(0, await Attempts(id));
        Assert.Contains(ExternalDelivery.Key, m.LastError);
        await fx.Sql(db => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE outbox_messages SET status = 5 WHERE id = {id}"));
    }

    [Fact]
    public async Task Guard_blocks_every_HttpClient_in_staging_before_a_socket_opens()
    {
        await using var staging = new GdsFactory(fx.Pg.GetConnectionString(), fx.Redis.GetConnectionString(),
            new() { ["Database:MigrateOnStartup"] = "false" }, "Staging");
        var client = staging.Services.GetRequiredService<IHttpClientFactory>().CreateClient(); // the client the Meta Graph calls use
        var ex = await Assert.ThrowsAsync<ExternalDeliveryDisabledException>(() => client.GetAsync("https://graph.facebook.com/v21.0/me"));
        Assert.Contains("graph.facebook.com", ex.Message);
    }

    [Fact]
    public async Task Explicit_authorization_in_staging_delivers_exactly_once()
    {
        await using var staging = new GdsFactory(fx.Pg.GetConnectionString(), fx.Redis.GetConnectionString(),
            new() { ["Database:MigrateOnStartup"] = "false", [ExternalDelivery.Key] = "Enabled" }, "Staging");
        await EnableProvider(fx.Factory);
        var id = await PendingMessage(staging, RedBusActions.UpdateService);
        staging.RedBus.Respond = (_, _) => MockRedBusHandler.Ok("{\"status\":\"ok\"}");

        await ActivatorUtilities.CreateInstance<OutboxDispatcher>(staging.Services).RunOnceAsync(CancellationToken.None);

        Assert.Single(staging.RedBus.Received);
        Assert.Equal(OutboxStatus.Acknowledged, (await Msg(id)).Status);
        Assert.Equal(1, await Attempts(id));
    }

    [Fact]
    public void Default_policy_is_fail_closed_outside_local_environments()
    {
        static bool On(string env, string? v)
        {
            var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [ExternalDelivery.Key] = v }).Build();
            return ExternalDelivery.IsEnabled(cfg, new Env(env));
        }
        Assert.True(On("Development", null));
        Assert.True(On("Testing", null));
        Assert.False(On("Staging", null));
        Assert.False(On("QA", null));
        Assert.False(On("Production", null));
        Assert.False(On("Development", "Disabled"));
        Assert.True(On("Staging", "Enabled"));
    }

    private sealed class Env(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "t";
        public string ContentRootPath { get; set; } = ".";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
