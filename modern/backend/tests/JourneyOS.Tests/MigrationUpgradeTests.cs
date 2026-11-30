using JourneyOS.Api.Import;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace JourneyOS.Tests;

/// <summary>H-12: schema migrations are safe to roll forward on a populated database, roll back one step and re-apply
/// without losing data, and the model snapshot has no un-migrated changes.</summary>
[Collection("gds")]
public sealed class MigrationUpgradeTests(GdsFixture fx)
{
    private static readonly string[] Tables = ["bookings", "booking_passengers", "seat_allocations", "payments", "cancellations", "trips", "routes", "app_users", "audit_logs"];

    [Fact]
    public async Task Model_has_no_pending_changes()
    {
        await fx.Sql(db => { Assert.False(db.Database.HasPendingModelChanges(), "Model differs from the last migration snapshot — add a migration"); return Task.FromResult(0); });
    }

    [Fact]
    public async Task Latest_migration_rolls_back_and_forward_on_a_populated_database_without_data_loss()
    {
        var dbName = "mig_" + Guid.NewGuid().ToString("N")[..8];
        var adminCs = fx.Pg.GetConnectionString();
        await using (var c = new NpgsqlConnection(adminCs)) { await c.OpenAsync(); await new NpgsqlCommand($"CREATE DATABASE {dbName}", c).ExecuteNonQueryAsync(); }
        var cs = new NpgsqlConnectionStringBuilder(adminCs) { Database = dbName }.ConnectionString;

        await using var factory = new GdsFactory(cs, fx.Redis.GetConnectionString());
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GdsDbContext>();
        await db.Database.MigrateAsync(); // empty → head
        await scope.ServiceProvider.GetRequiredService<LegacyImporter>().ImportAsync(GdsFixture.LegacyDbPath(), "demo", new DateOnly(2026, 11, 18), "MIGOP");

        async Task<Dictionary<string, long>> Counts()
        {
            var d = new Dictionary<string, long>();
            await using var c = new NpgsqlConnection(cs); await c.OpenAsync();
            foreach (var t in Tables) d[t] = (long)(await new NpgsqlCommand($"SELECT count(*) FROM {t}", c).ExecuteScalarAsync())!;
            return d;
        }
        var before = await Counts();
        Assert.True(before["bookings"] > 0, "import produced no bookings");

        var all = db.Database.GetMigrations().ToList();
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Equal(all, applied);
        Assert.True(all.Count >= 2);

        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(all[^2]);   // down one step on real data
        Assert.Equal(all[..^1], (await db.Database.GetAppliedMigrationsAsync()).ToList());
        Assert.Equal(before, await Counts());
        await migrator.MigrateAsync(all[^1]);   // and up again
        Assert.Equal(all, (await db.Database.GetAppliedMigrationsAsync()).ToList());
        Assert.Equal(before, await Counts());

        // re-running is a no-op (idempotent deploy step)
        await db.Database.MigrateAsync();
        Assert.Equal(before, await Counts());

        await factory.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        await using (var c = new NpgsqlConnection(adminCs)) { await c.OpenAsync(); await new NpgsqlCommand($"DROP DATABASE IF EXISTS {dbName} WITH (FORCE)", c).ExecuteNonQueryAsync(); }
    }
}
