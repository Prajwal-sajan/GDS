namespace JourneyOS.Api.Security;

/// <summary>
/// Adds a correlation id to every request (echoed as X-Correlation-Id and pushed into the logging scope so booking,
/// payment and OTA log lines can be joined) and applies baseline security response headers (OWASP secure headers).
/// The API serves JSON only, so a deny-all CSP is safe here; the React app's CSP is set by its own host.
/// </summary>
public sealed class RequestHardeningMiddleware(RequestDelegate next, ILogger<RequestHardeningMiddleware> log)
{
    public const string Header = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext ctx)
    {
        var incoming = ctx.Request.Headers[Header].ToString();
        // Accept a caller id only if it is short and safe to log; otherwise mint one (prevents log injection).
        var id = incoming.Length is > 0 and <= 64 && incoming.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.')
            ? incoming : Guid.NewGuid().ToString("N");
        ctx.TraceIdentifier = id;
        ctx.Response.OnStarting(() =>
        {
            var h = ctx.Response.Headers;
            h[Header] = id;
            h["X-Content-Type-Options"] = "nosniff";
            h["X-Frame-Options"] = "DENY";
            h["Referrer-Policy"] = "no-referrer";
            h["Cross-Origin-Resource-Policy"] = "same-origin";
            h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            if (!ctx.Request.Path.StartsWithSegments("/hubs")) h["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";
            if (ctx.Request.Path.StartsWithSegments("/api") || ctx.Request.Path.StartsWithSegments("/redbus")) h["Cache-Control"] = "no-store";
            if (ctx.Request.IsHttps) h["Strict-Transport-Security"] = "max-age=31536000; includeSubDomains";
            return Task.CompletedTask;
        });
        using (log.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = id, ["Path"] = ctx.Request.Path.Value ?? "" }))
            await next(ctx);
    }
}
