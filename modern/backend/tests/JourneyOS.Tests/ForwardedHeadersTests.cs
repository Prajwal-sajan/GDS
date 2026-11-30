using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace JourneyOS.Tests;

/// <summary>H-17 prerequisite: behind an ALB the client IP must come from X-Forwarded-For of a TRUSTED proxy only.</summary>
[Collection("gds")]
public sealed class ForwardedHeadersTests(GdsFixture fx)
{
    /// <summary>TestServer has no TCP peer; this filter simulates one from a test-only header before any app middleware.</summary>
    private sealed class FakePeer : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((HttpContext ctx, Func<Task> n) =>
            {
                if (ctx.Request.Headers.TryGetValue("X-Test-Peer", out var p)) ctx.Connection.RemoteIpAddress = IPAddress.Parse(p!);
                return n();
            });
            next(app);
        };
    }

    private async Task<HttpStatusCode> Call(HttpClient c, string peer, string? xff)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/redbus/cities");
        req.Headers.Add("X-Test-Peer", peer);
        if (xff is not null) req.Headers.Add("X-Forwarded-For", xff);
        return (await c.SendAsync(req)).StatusCode;
    }

    [Fact]
    public async Task RedBus_ip_allow_list_uses_forwarded_client_ip_only_from_trusted_proxies()
    {
        await using var f = new GdsFactory(fx.Pg.GetConnectionString(), fx.Redis.GetConnectionString(),
            new() { ["RedBus:AllowedIps:0"] = "203.0.113.7", ["Network:TrustedProxies:0"] = "10.0.0.0/8" },
            services: s => s.AddTransient<IStartupFilter, FakePeer>());
        var c = f.CreateClient();

        Assert.Equal(HttpStatusCode.OK, await Call(c, "10.1.2.3", "203.0.113.7"));            // via ALB, allowed client
        Assert.Equal(HttpStatusCode.Forbidden, await Call(c, "10.1.2.3", "198.51.100.1"));     // via ALB, other client
        Assert.Equal(HttpStatusCode.Forbidden, await Call(c, "198.51.100.9", "203.0.113.7"));  // direct caller spoofing XFF
        Assert.Equal(HttpStatusCode.OK, await Call(c, "203.0.113.7", null));                   // direct allowed caller
        Assert.Equal(HttpStatusCode.OK, await Call(c, "::ffff:203.0.113.7", null));            // IPv4-mapped IPv6 peer
        Assert.Equal(HttpStatusCode.Forbidden, await Call(c, "10.1.2.3", null));               // ALB itself is not the client
    }
}
