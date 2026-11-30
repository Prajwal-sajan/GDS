using System.Diagnostics.Metrics;

namespace JourneyOS.Api.Observability;

/// <summary>
/// H-15 business/reliability metrics (OpenTelemetry meter "JourneyOS.Gds"). Exported via OTLP when
/// OTEL_EXPORTER_OTLP_ENDPOINT is set and on /metrics (Prometheus text) when Observability:Prometheus is true.
/// Labels are low-cardinality only (channel, code, outcome) — never PNR, phone, tenant name or seat.
/// </summary>
public static class GdsMetrics
{
    public const string MeterName = "JourneyOS.Gds";
    private static readonly Meter Meter = new(MeterName, "1.0");

    public static readonly Counter<long> Holds = Meter.CreateCounter<long>("gds.holds", "{hold}", "Seat holds created");
    public static readonly Counter<long> Confirms = Meter.CreateCounter<long>("gds.bookings.confirmed", "{booking}", "Bookings confirmed");
    public static readonly Counter<long> Cancellations = Meter.CreateCounter<long>("gds.cancellations", "{cancellation}", "Cancellations committed");
    public static readonly Counter<decimal> Revenue = Meter.CreateCounter<decimal>("gds.bookings.fare", "INR", "Total fare of confirmed bookings");
    public static readonly Counter<long> Errors = Meter.CreateCounter<long>("gds.errors", "{error}", "Requests failed with a domain/infra error code");
    public static readonly Counter<long> OutboxDeliveries = Meter.CreateCounter<long>("gds.outbox.deliveries", "{attempt}", "OTA callback delivery attempts by outcome");
    public static readonly Counter<long> AuditFallbackFailures = Meter.CreateCounter<long>("gds.audit.fallback_failures", "{failure}", "Safety-net audit rows that could not be written");

    public static void Tag(this Counter<long> c, string key, string? value) => c.Add(1, new KeyValuePair<string, object?>(key, value ?? "unknown"));
}
