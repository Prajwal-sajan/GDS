namespace JourneyOS.Api.Outbox;

/// <summary>
/// Environment-level kill switch for every call that leaves the platform: RedBus inventory callbacks (OTA publication),
/// the Meta Graph API (WhatsApp passenger notifications) and any HttpClient added later.
///
/// Fail-closed: only Development and Testing (local mocks) default to Enabled. Every other environment, including Staging,
/// QA and Production, delivers nothing unless <c>Safety:ExternalDelivery=Enabled</c> is set explicitly. This is an
/// infrastructure guarantee that does not depend on per-tenant database flags an operator could flip.
/// </summary>
public static class ExternalDelivery
{
    public const string Key = "Safety:ExternalDelivery";

    public static bool IsEnabled(IConfiguration cfg, IHostEnvironment env)
    {
        var v = cfg[Key];
        if (!string.IsNullOrWhiteSpace(v)) return v.Equals("Enabled", StringComparison.OrdinalIgnoreCase);
        return env.IsDevelopment() || env.IsEnvironment("Testing");
    }
}

public sealed class ExternalDeliveryDisabledException(string host)
    : HttpRequestException($"External delivery to {host} is disabled in this environment ({ExternalDelivery.Key}).");

/// <summary>Outermost handler on every HttpClient: refuses the request before any socket is opened.</summary>
public sealed class ExternalDeliveryGuardHandler(IConfiguration cfg, IHostEnvironment env, ILogger<ExternalDeliveryGuardHandler> log) : DelegatingHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (ExternalDelivery.IsEnabled(cfg, env)) return base.SendAsync(request, ct);
        var host = request.RequestUri?.Host ?? "?";
        log.LogWarning("Blocked outbound {Method} to {Host}: {Key} is not Enabled", request.Method, host, ExternalDelivery.Key);
        throw new ExternalDeliveryDisabledException(host);
    }
}
