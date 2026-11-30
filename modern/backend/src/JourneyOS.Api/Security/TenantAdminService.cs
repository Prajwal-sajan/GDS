using System.Text.RegularExpressions;
using JourneyOS.Api.Inventory;
using JourneyOS.Api.Persistence;
using Microsoft.EntityFrameworkCore;

namespace JourneyOS.Api.Security;

/// <summary>
/// H-13 platform-level tenant lifecycle. Deliberately NOT exposed over HTTP: there is no platform-operator role in the
/// tenant API, so these run only via the server CLI (<c>tenant-create</c>, <c>tenant-suspend</c>, <c>tenant-resume</c>),
/// i.e. require infrastructure access. Every action is audited in the affected tenant.
/// </summary>
public sealed partial class TenantAdminService(GdsDbContext db, TenantContext tenant, IamService iam, TimeProvider clock)
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{1,31}$")] private static partial Regex CodeRx();
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public sealed record Created(long TenantId, string Code, long OwnerUserId, string InviteCode, DateTime InviteExpiresAt);

    /// <summary>Creates an empty tenant plus its first owner and returns a one-time invite code for that owner.</summary>
    public async Task<Created> CreateAsync(string code, string name, long operatorId, string ownerPhone, string ownerName, string actor)
    {
        code = (code ?? "").Trim().ToLowerInvariant();
        if (!CodeRx().IsMatch(code)) throw new GdsException("VALIDATION", "Tenant code must be 2-32 chars: a-z, 0-9, '-'");
        if (string.IsNullOrWhiteSpace(name)) throw new GdsException("VALIDATION", "Name is required");
        if (operatorId <= 0) throw new GdsException("VALIDATION", "Operator id must be positive");
        await using var tx = await db.Database.BeginTransactionAsync();
        if (await db.Tenants.AnyAsync(t => t.Code == code)) throw new GdsException("DUPLICATE", "Tenant code already exists", 409);
        if (await db.Tenants.AnyAsync(t => t.OperatorId == operatorId)) throw new GdsException("DUPLICATE", "Operator id already used by another tenant", 409);
        var t = new Tenant { Code = code, Name = name.Trim(), OperatorId = operatorId, CreatedAt = Now };
        db.Tenants.Add(t);
        await db.SaveChangesAsync();
        tenant.TenantId = t.Id;
        var owner = await iam.SaveUserAsync(null, new UserInput(ownerPhone, ownerName, null, "owner", "ACTIVE", null, null), actor, "owner");
        db.AuditLogs.Add(new AuditLog { TenantId = t.Id, Actor = actor, Action = "TENANT_CREATE", Entity = "tenant", EntityId = code, At = Now,
            DataJson = System.Text.Json.JsonSerializer.Serialize(new { name = t.Name, operatorId }) });
        await db.SaveChangesAsync();
        var (invite, exp) = await iam.InviteAsync(owner.Id, actor, "owner");
        await tx.CommitAsync();
        return new Created(t.Id, code, owner.Id, invite, exp);
    }

    /// <summary>Suspends a tenant: blocks admin API, OTA inbound, login and activation; revokes every open session.</summary>
    public async Task<int> SuspendAsync(string code, string reason, string actor)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new GdsException("VALIDATION", "Reason is required");
        await using var tx = await db.Database.BeginTransactionAsync();
        var t = await db.Tenants.FirstOrDefaultAsync(x => x.Code == code) ?? throw new GdsException("NOT_FOUND", "Unknown tenant", 404);
        t.SuspendedAt ??= Now; t.SuspendedReason = reason.Trim();
        var sessions = await db.UserSessions.IgnoreQueryFilters().Where(s => s.TenantId == t.Id && s.RevokedAt == null).ToListAsync();
        foreach (var s in sessions) s.RevokedAt = Now;
        db.AuditLogs.Add(new AuditLog { TenantId = t.Id, Actor = actor, Action = "TENANT_SUSPEND", Entity = "tenant", EntityId = code, At = Now,
            DataJson = System.Text.Json.JsonSerializer.Serialize(new { reason, sessionsRevoked = sessions.Count }) });
        await db.SaveChangesAsync();
        await tx.CommitAsync();
        return sessions.Count;
    }

    public async Task ResumeAsync(string code, string actor)
    {
        var t = await db.Tenants.FirstOrDefaultAsync(x => x.Code == code) ?? throw new GdsException("NOT_FOUND", "Unknown tenant", 404);
        t.SuspendedAt = null; t.SuspendedReason = null;
        db.AuditLogs.Add(new AuditLog { TenantId = t.Id, Actor = actor, Action = "TENANT_RESUME", Entity = "tenant", EntityId = code, At = Now });
        await db.SaveChangesAsync();
    }
}
