using System.Text.RegularExpressions;
using Xunit;

namespace AiPulse.Tests.E2E;

/// <summary>Things a visitor, or an ordinary member, must not be offered: forcing the server to re-poll, and writing to a server folder.</summary>
[Collection(E2ECollection.Name)]
public class AccountOnlyActionsTests(AiPulseAppFactory app)
{
    private static readonly Regex RefreshButton = new(@"Refresh\s*(<!--[^>]*-->\s*)*</button>");

    [Theory]
    [InlineData("/explore?tab=github")]
    [InlineData("/explore?tab=models")]
    public async Task Explore_offers_Refresh_to_members_but_not_to_visitors(string url)
    {
        var visitor = await app.Anonymous().GetStringAsync(url);
        var member = await (await app.SignedInAs(AiPulseAppFactory.ReaderUser)).GetStringAsync(url);

        Assert.DoesNotMatch(RefreshButton, visitor);
        Assert.Matches(RefreshButton, member);
    }

    [Fact]
    public async Task Only_an_admin_is_offered_a_server_export_folder()
    {
        var member = await (await app.SignedInAs(AiPulseAppFactory.ReaderUser)).GetStringAsync("/settings");
        var admin = await (await app.SignedInAs(AiPulseAppFactory.AdminUser)).GetStringAsync("/settings");

        Assert.Contains("Export to Obsidian", member);
        Assert.DoesNotContain("id=\"export-path\"", member);
        Assert.Contains("id=\"export-path\"", admin);
    }
}
