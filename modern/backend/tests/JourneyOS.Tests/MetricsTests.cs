using System.Net;
using System.Net.Http.Json;
using static JourneyOS.Tests.RedBusClient;

namespace JourneyOS.Tests;

/// <summary>H-15: business metrics are exported and the scrape endpoint is not anonymous.</summary>
[Collection("gds")]
public sealed class MetricsTests(GdsFixture fx)
{
    [Fact]
    public async Task Metrics_endpoint_requires_auth_and_exposes_domain_counters()
    {
        await using var f = new GdsFactory(fx.Pg.GetConnectionString(), fx.Redis.GetConnectionString(), new() { ["Observability:Prometheus"] = "true" });
        var rb = f.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await f.CreateClient().GetAsync("/metrics")).StatusCode);

        var trip = await FindTrip(rb, 1);
        var body = BlockBody(trip, trip.Seats[0]!);
        var first = await rb.PostAsJsonAsync("/redbus/blockticket", body);
        Assert.True(first.IsSuccessStatusCode, await first.Content.ReadAsStringAsync());
        var dup = await rb.PostAsJsonAsync("/redbus/blockticket", body);
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);

        await Task.Delay(400); // exporter response cache (300 ms)
        var r = await f.Admin().GetAsync("/metrics");
        var text = await r.Content.ReadAsStringAsync();
        Assert.True(r.IsSuccessStatusCode, text);
        Assert.Matches(@"gds_holds_total\{[^}]*channel=""redbus""[^}]*\} [1-9]", text);
        Assert.Matches(@"gds_errors_total\{[^}]*code=""SEAT_UNAVAILABLE""", text);
        Assert.Contains("http_server_request_duration_seconds", text);
        // no seat/PNR-level labels (label-based: a bare seat name such as "1" also occurs inside le="0.01" buckets)
        Assert.DoesNotMatch(@"[{,](seat|seat_name|pnr|block_key)=""", text);
        Assert.DoesNotMatch(@"[{,](?!le=)\w+=""" + System.Text.RegularExpressions.Regex.Escape(trip.Seats[0]!["name"]!.ToString()) + @"""", text);

        // release the hold so shared trips stay clean
        var key = (await first.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>())!["blockKey"]!.ToString();
        await rb.GetAsync($"/redbus/tentativerelease?blockKey={key}");
    }
}
