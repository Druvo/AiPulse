using System.Net;
using AiPulse.Services;
using AiPulse.Services.Security;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace AiPulse.Tests;

public class MediumSeverityFixesTests
{
    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.1.2.3")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.1.1")]
    [InlineData("169.254.169.254")]
    [InlineData("100.64.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fd00::1")]
    [InlineData("::ffff:127.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::a9fe:a9fe")]
    public void SsrfGuard_blocks_private_and_local_addresses(string ip) =>
        Assert.True(SsrfGuard.IsBlocked(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("1.1.1.1")]
    [InlineData("172.32.0.1")]
    [InlineData("2606:4700:4700::1111")]
    public void SsrfGuard_allows_public_addresses(string ip) =>
        Assert.False(SsrfGuard.IsBlocked(IPAddress.Parse(ip)));

    [Theory]
    [InlineData("http://127.0.0.1:5000/x")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("http://localhost/x")]
    public async Task Guarded_client_refuses_to_connect_to_internal_targets(string url)
    {
        using var handler = new SocketsHttpHandler { ConnectCallback = SsrfGuard.ConnectAsync };
        using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(5) };
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync(url));
    }

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("//evil.example")]
    [InlineData("/\\evil.example")]
    [InlineData("\\\\evil.example")]
    [InlineData("javascript:alert(1)")]
    [InlineData("/ok\r\nSet-Cookie: x=1")]
    public void LocalUrl_rejects_anything_that_is_not_a_same_site_path(string url) =>
        Assert.Null(LocalUrl.Sanitize(url));

    [Fact]
    public void LocalUrl_keeps_normal_local_paths() =>
        Assert.Equal("/learn?x=1", LocalUrl.Sanitize("/learn?x=1"));

    [Fact]
    public void Reset_links_never_use_the_request_host_outside_development()
    {
        Assert.Null(PublicUrl.ForEmailLinks(null, false, "https://attacker.example/"));
        Assert.Null(PublicUrl.ForEmailLinks("  ", false, "https://attacker.example/"));
        Assert.Null(PublicUrl.ForEmailLinks("javascript:x", false, "https://attacker.example/"));
        Assert.Equal("https://aipulse.example", PublicUrl.ForEmailLinks("https://aipulse.example/", false, "https://attacker.example/"));
        Assert.Equal("http://localhost:5257", PublicUrl.ForEmailLinks("", true, "http://localhost:5257/"));
    }

    private static DefaultHttpContext Ctx(string peer, string? xff)
    {
        var c = new DefaultHttpContext();
        c.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        if (xff is not null) c.Request.Headers["X-Forwarded-For"] = xff;
        return c;
    }

    [Fact]
    public void Rate_limit_key_ignores_spoofed_forwarded_for_from_a_public_peer() =>
        Assert.Equal("203.0.113.9", SecurityRateLimits.ClientKey(Ctx("203.0.113.9", "1.2.3.4")));

    [Fact]
    public void Rate_limit_key_trusts_forwarded_for_from_a_local_proxy()
    {
        Assert.Equal("198.51.100.7", SecurityRateLimits.ClientKey(Ctx("127.0.0.1", "6.6.6.6, 198.51.100.7")));
        Assert.Equal("198.51.100.7", SecurityRateLimits.ClientKey(Ctx("172.18.0.2", "198.51.100.7")));
    }

    [Fact]
    public void Capture_and_fever_endpoints_are_rate_limited()
    {
        Assert.Same(SecurityRateLimits.Capture, SecurityRateLimits.Match("GET", "/capture"));
        Assert.Same(SecurityRateLimits.Fever, SecurityRateLimits.Match("POST", "/fever/"));
    }

    [Fact]
    public async Task Webhook_rejects_non_http_schemes()
    {
        var svc = new WebhookService(new NoClientFactory(), Microsoft.Extensions.Logging.Abstractions.NullLogger<WebhookService>.Instance);
        var (ok, error) = await svc.SendTestAsync("file:///etc/passwd");
        Assert.False(ok);
        Assert.Contains("http", error);
    }

    private sealed class NoClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => throw new InvalidOperationException("must not be reached");
    }
}
