using System.Text.Json;
using JourneyOS.Api.Persistence;

namespace JourneyOS.Api.Security;

/// <summary>
/// Audit safety net (H-05). Every successful mutating request under /api/admin must leave an audit row.
/// Handlers that write their own domain-specific audit entry are left untouched; for any that did not,
/// a generic "HTTP_{METHOD}" row is recorded with actor, route pattern, path, status and correlation id.
/// Request bodies are deliberately NOT stored (may carry PII / secrets).
/// </summary>
public sealed class AuditTrailMiddleware(RequestDelegate next, ILogger<AuditTrailMiddleware> log)
{
    static readonly HashSet<string> Mutating = new(StringComparer.OrdinalIgnoreCase) { "POST", "PUT", "PATCH", "DELETE" };

    public async Task InvokeAsync(HttpContext ctx, GdsDbContext db, TenantContext tenant, TimeProvider clock)
    {
        await next(ctx);

        if (!Mutating.Contains(ctx.Request.Method) || !ctx.Request.Path.StartsWithSegments("/api/admin")) return;
        if (ctx.Response.StatusCode is < 200 or >= 300) return;
        if (tenant.TenantId == 0 || db.AuditRowsWritten > 0) return;

        var pattern = (ctx.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? ctx.Request.Path.Value ?? "";
        try
        {
            db.ChangeTracker.Clear();
            db.AuditLogs.Add(new AuditLog
            {
                TenantId = tenant.TenantId,
                Actor = ctx.User.Identity?.Name ?? "anonymous",
                Action = "HTTP_" + ctx.Request.Method.ToUpperInvariant(),
                Entity = "endpoint",
                EntityId = pattern.Length > 200 ? pattern[..200] : pattern,
                DataJson = JsonSerializer.Serialize(new
                {
                    path = ctx.Request.Path.Value,
                    status = ctx.Response.StatusCode,
                    correlation_id = ctx.Response.Headers[RequestHardeningMiddleware.Header].ToString(),
                }),
                At = clock.GetUtcNow().UtcDateTime,
            });
            await db.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            // The business change is already committed; never turn a success into a failure, but make it loud.
            log.LogError(ex, "AUDIT_FALLBACK_FAILED {Method} {Path}", ctx.Request.Method, ctx.Request.Path);
            JourneyOS.Api.Observability.GdsMetrics.AuditFallbackFailures.Add(1);
        }
    }
}
