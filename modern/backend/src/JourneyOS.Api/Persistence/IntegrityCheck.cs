using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace JourneyOS.Api.Persistence;

/// <summary>
/// Read-only invariants of the authoritative store, across all tenants. Used after deployments, restores (PITR/snapshot),
/// load tests and Redis-outage drills: `dotnet JourneyOS.Api.dll verify-integrity` (exit 3 on any violation).
/// Runs in a READ ONLY transaction; never modifies data.
/// </summary>
public static class IntegrityCheck
{
    public sealed record Report(Dictionary<string, long> Checks, Dictionary<string, string> Facts, long Violations);

    private static readonly (string Name, string Sql)[] Invariants =
    [
        ("overlapping_active_seat_allocations", """
            SELECT count(*) FROM seat_allocations a JOIN seat_allocations b ON a.trip_id=b.trip_id AND a.coach_seat_id=b.coach_seat_id
             AND a.id<b.id AND a.is_active AND b.is_active AND a.from_seq<b.to_seq AND b.from_seq<a.to_seq
            """),
        ("live_passengers_without_exactly_one_allocation", """
            SELECT count(*) FROM booking_passengers p JOIN bookings b ON b.id=p.booking_id
             WHERE b.status<>'CANCELLED' AND p.status='CONFIRMED'
               AND (SELECT count(*) FROM seat_allocations s WHERE s.booking_passenger_id=p.id AND s.is_active AND s.kind=2 AND s.trip_id=b.trip_id)<>1
            """),
        ("duplicate_pnr_per_tenant", "SELECT count(*) FROM (SELECT tenant_id, pnr FROM bookings WHERE pnr IS NOT NULL GROUP BY 1,2 HAVING count(*)>1) d"),
        ("negative_booking_totals", "SELECT count(*) FROM bookings WHERE total_fare < 0"),
    ];

    public static async Task<Report> RunAsync(GdsDbContext db)
    {
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead);
        await using (var ro = new NpgsqlCommand("SET TRANSACTION READ ONLY", conn, tx)) await ro.ExecuteNonQueryAsync();
        async Task<object?> Scalar(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn, tx) { CommandTimeout = 300 };
            return await cmd.ExecuteScalarAsync();
        }
        var checks = new Dictionary<string, long>();
        foreach (var (name, sql) in Invariants) checks[name] = Convert.ToInt64(await Scalar(sql));
        var facts = new Dictionary<string, string>
        {
            ["last_migration"] = (await Scalar("SELECT max(\"MigrationId\") FROM \"__EFMigrationsHistory\""))?.ToString() ?? "",
            ["tenants"] = (await Scalar("SELECT count(*) FROM tenants"))!.ToString()!,
            ["bookings"] = (await Scalar("SELECT count(*) FROM bookings"))!.ToString()!,
            ["sum_total_fare"] = (await Scalar("SELECT coalesce(sum(total_fare),0)::text FROM bookings"))!.ToString()!,
            ["pending_outbox"] = (await Scalar("SELECT count(*) FROM outbox_messages WHERE status IN (1,2)"))!.ToString()!, // Pending, Delivering
            ["failed_outbox"] = (await Scalar("SELECT count(*) FROM outbox_messages WHERE status = 4"))!.ToString()!,
        };
        await tx.RollbackAsync();
        return new Report(checks, facts, checks.Values.Sum());
    }
}
