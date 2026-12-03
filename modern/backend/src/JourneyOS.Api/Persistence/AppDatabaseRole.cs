using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace JourneyOS.Api.Persistence;

/// <summary>
/// Least-privilege runtime role for cloud deployments. The migrate task (schema owner) calls this after migrations:
/// the role can read/write rows and use sequences, but cannot create, alter or drop schema objects, and is not a superuser.
/// Idempotent; also re-applies grants for tables added by the migration just run, and rotates the password.
/// </summary>
public static class AppDatabaseRole
{
    public static async Task EnsureAsync(GdsDbContext db, string role, string password)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(role, "^[a-z_][a-z0-9_]{0,62}$"))
            throw new ArgumentException("Database:AppRole must be a lower-case SQL identifier");
        if (password.Length < 24) throw new ArgumentException("Database:AppRolePassword must be at least 24 characters");
        var conn = (NpgsqlConnection)db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        async Task Exec(string sql)
        {
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            await cmd.ExecuteNonQueryAsync();
        }
        // Password goes through a quoted literal produced by the server (format %L), never string-concatenated SQL.
        await using (var cmd = new NpgsqlCommand(
            "SELECT format('%s ROLE %I LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT PASSWORD %L', " +
            "CASE WHEN EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @r) THEN 'ALTER' ELSE 'CREATE' END, @r, @p)", conn, tx))
        {
            cmd.Parameters.AddWithValue("r", role);
            cmd.Parameters.AddWithValue("p", password);
            await Exec((string)(await cmd.ExecuteScalarAsync())!);
        }
        var r = "\"" + role + "\"";
        await Exec($"GRANT CONNECT ON DATABASE \"{conn.Database}\" TO {r}");
        await Exec($"GRANT USAGE ON SCHEMA public TO {r}");
        await Exec($"REVOKE CREATE ON SCHEMA public FROM {r}");
        await Exec($"GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO {r}");
        await Exec($"GRANT USAGE, SELECT, UPDATE ON ALL SEQUENCES IN SCHEMA public TO {r}");
        await Exec($"GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO {r}");
        await Exec($"REVOKE ALL ON TABLE \"__EFMigrationsHistory\" FROM {r}");
        await Exec($"GRANT SELECT ON TABLE \"__EFMigrationsHistory\" TO {r}");
        await tx.CommitAsync();
    }
}
