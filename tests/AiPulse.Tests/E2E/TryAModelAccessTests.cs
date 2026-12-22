using System.Net;
using Xunit;

namespace AiPulse.Tests.E2E;

/// <summary>
/// Explore's "Try a Model" tab drives the host's own Ollama (installed models, pull, delete) and shows the host's RAM/GPU/disk.
/// It is an operator tool: invisible and unreachable for the public and for ordinary signed-in users, available to admins.
/// </summary>
[Collection(E2ECollection.Name)]
public class TryAModelAccessTests(AiPulseAppFactory app)
{
    private const string Url = "/explore?tab=try";

    private static async Task<string> Body(HttpClient client)
    {
        var response = await client.GetAsync(Url);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadAsStringAsync();
    }

    [Fact]
    public async Task The_public_never_sees_the_tab_or_the_servers_details()
    {
        var html = await Body(app.Anonymous());

        Assert.DoesNotContain("Try a Model", html);
        Assert.DoesNotContain("Installed on this PC", html);
        Assert.DoesNotContain("Ollama", html);
        Assert.DoesNotContain("Checking for a local Ollama", html);
    }

    [Fact]
    public async Task An_ordinary_signed_in_user_does_not_get_it_either()
    {
        var html = await Body(await app.SignedInAs(AiPulseAppFactory.ReaderUser));

        Assert.DoesNotContain("Try a Model", html);
        Assert.DoesNotContain("Installed on this PC", html);
    }

    [Fact]
    public async Task An_admin_still_gets_the_tab()
    {
        var html = await Body(await app.SignedInAs(AiPulseAppFactory.AdminUser));

        Assert.Contains("Try a Model", html);
    }
}
