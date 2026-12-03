using System.Net;

namespace JourneyOS.Api.Security;

/// <summary>Client IP from a CDN viewer-address header (CloudFront-Viewer-Address: "ip:port", IPv6 "[a:b::c]:port" or bare).
/// Honoured only when the TCP peer is a trusted proxy; otherwise null (caller keeps the connection address).</summary>
public static class ClientIp
{
    public static IPAddress? FromHeader(string? header, IPAddress? peer, IReadOnlyList<IPNetwork> trusted)
    {
        if (string.IsNullOrWhiteSpace(header) || peer is null) return null;
        if (peer.IsIPv4MappedToIPv6) peer = peer.MapToIPv4();
        if (!trusted.Any(n => n.Contains(peer))) return null;
        var v = header.Split(',')[0].Trim();
        if (v.StartsWith('['))
        {
            var end = v.IndexOf(']');
            return end > 1 && IPAddress.TryParse(v[1..end], out var v6) ? v6 : null;
        }
        if (IPAddress.TryParse(v, out var bare)) return bare;                       // bare IPv4/IPv6
        var colon = v.LastIndexOf(':');                                              // "ip:port"
        return colon > 0 && IPAddress.TryParse(v[..colon], out var ip) ? ip : null;
    }
}
