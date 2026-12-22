using System.Net;
using System.Net.Sockets;

namespace AiPulse.Services.Security;

/// <summary>
/// Outbound-request guard for everything AiPulse fetches on a user's say-so (feed URLs, article links, webhooks, the reader).
/// The check runs where the TCP connection is made, on the address DNS actually returned, so it cannot be dodged with a
/// hostname that resolves to 127.0.0.1 / 169.254.169.254, nor with a redirect (every hop opens its own connection).
/// </summary>
public static class SsrfGuard
{
    /// <summary>True for addresses a public web request should never reach: loopback, private, link-local (cloud metadata), CGNAT, multicast, unspecified.</summary>
    public static bool IsBlocked(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.None)) return true;

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast) return true;
            var v6 = ip.GetAddressBytes();
            // 64:ff9b::/96 (NAT64) embeds an IPv4 address in the last 4 bytes; check that address too.
            if (v6[0] == 0x00 && v6[1] == 0x64 && v6[2] == 0xff && v6[3] == 0x9b) return IsBlocked(new IPAddress(v6[12..16]));
            return false;
        }

        var b = ip.GetAddressBytes();
        return b[0] == 0 || b[0] == 10 || b[0] == 127
            || (b[0] == 100 && b[1] is >= 64 and <= 127)       // CGNAT 100.64.0.0/10
            || (b[0] == 169 && b[1] == 254)                    // link-local incl. cloud metadata 169.254.169.254
            || (b[0] == 172 && b[1] is >= 16 and <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 192 && b[1] == 0 && b[2] == 0)         // 192.0.0.0/24
            || (b[0] == 198 && b[1] is 18 or 19)               // benchmarking
            || b[0] >= 224;                                    // multicast + reserved + broadcast
    }

    /// <summary>A <see cref="SocketsHttpHandler.ConnectCallback"/> that resolves the host itself and refuses blocked addresses.</summary>
    public static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var addresses = IPAddress.TryParse(host, out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(host, ct);

        var allowed = addresses.Where(a => !IsBlocked(a)).ToArray();
        if (allowed.Length == 0)
            throw new HttpRequestException($"Blocked request to a private or local address ({host}).");

        // Connect to an address we just vetted - never re-resolve (that would reopen a DNS-rebinding window).
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, ct);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
