// Code-behind for Settings.razor: the page's state and handlers. Members that contain Razor inline templates (@<...>) stay in the .razor file.
using Microsoft.AspNetCore.Components;
using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using static Microsoft.AspNetCore.Components.Web.RenderMode;
using Microsoft.AspNetCore.Components.Web.Virtualization;
using Microsoft.JSInterop;
using AiPulse;
using AiPulse.Components;
using AiPulse.Components.Shared;
using AiPulse.Models;
using AiPulse.Services;

namespace AiPulse.Components.Pages;

public partial class Settings
{
    [SupplyParameterFromQuery(Name = "section")]

    public string? SectionParam { get; set; }

    /// <summary>Set by the redirect for an account still on the random bootstrap password.</summary>
    [SupplyParameterFromQuery(Name = "mustchange")]
    public string? MustChangeParam { get; set; }

    private bool _isAdmin;

    private string _theme = "light";

    private string _accent = "";

    private string _logo = "v1";

    private IJSObjectReference? _ui;

    private static readonly (string Key, string Label, string Background)[] _accents =
    {
        ("", "Indigo (default)", "linear-gradient(135deg, oklch(54% .23 285), oklch(66% .15 220))"),
        ("cyan", "Cyan", "oklch(52% .13 200)"),
        ("violet", "Violet", "oklch(56% .19 300)"),
        ("rose", "Rose", "oklch(55% .2 20)"),
        ("amber", "Amber", "oklch(62% .15 75)"),
        ("emerald", "Emerald", "oklch(55% .14 155)"),
    };

    private sealed record AppearanceState(string Theme, string Accent, string Logo, string CustomCss);

    /// <summary>Section rail / mobile select: scroll the section into view and move focus to it.</summary>
    private async Task GoTo(string? id)
    {
        var target = SettingsNav.Resolve(id, _isAdmin);
        try
        {
            _ui ??= await JS.InvokeAsync<IJSObjectReference>("import", "./js/page-ui.js");
            await _ui.InvokeAsync<bool>("scrollToId", target, true);
        }
        catch (JSDisconnectedException) { }
        catch (JSException) { }
    }

    private async Task SetTheme(string theme)
    {
        if (theme == _theme) return;
        try { await JS.InvokeVoidAsync("toggleTheme"); _theme = theme; } catch (JSException) { } catch (JSDisconnectedException) { }
    }

    private async Task ConfirmRemoveWidget(Guid id, string title)
    {
        if (await ConfirmAsync($"Remove the \"{title}\" widget from your Dashboard?")) RemoveWidget(id);
    }

    private async Task ConfirmRemoveRoute(Guid id)
    {
        if (await ConfirmAsync("Remove this keyword webhook? Alerts for its keywords will go to the catch-all webhook instead.")) RemoveWebhookRoute(id);
    }

    private async Task<bool> ConfirmAsync(string message)
    {
        try { return await JS.InvokeAsync<bool>("confirm", message); }
        catch (JSException) { return false; }
        catch (JSDisconnectedException) { return false; }
    }

    public async ValueTask DisposeAsync()
    {
        if (_ui is not null)
        {
            try { await _ui.DisposeAsync(); } catch (JSDisconnectedException) { }
        }
    }

    [SupplyParameterFromQuery(Name = "restored")]

    public string? RestoredParam { get; set; }

    private string _newKeyword = "";

    private string _newFollowedTag = "";

    private int _userId;

    private HashSet<string> _followedTags = new(StringComparer.OrdinalIgnoreCase);

    private string? _profileDisplayName;

    private string? _profileWebsiteUrl;

    private string? _profileAvatarUrl;

    private string? _profileBio;

    private string _newFilterPattern = "";

    private bool _newFilterIsRegex;

    private string? _exportPath;

    private string _permission = "unknown";

    private string _customCss = "";

    private string _webhookUrl = "";

    private string _feverPassword = "";

    private bool _feverSaved;

    private string _username = "";

    private string _feverEndpointUrl = "";

    private string _newWidgetTitle = "";

    private string _newWidgetType = "Iframe";

    private string _newWidgetContent = "";

    private string _currentPassword = "";

    private string _newPassword = "";

    private string _confirmPassword = "";

    private string? _passwordChangeMessage;

    private List<OAuthFormRow> _oauthForms = new();

    protected override void OnInitialized()
    {
        _exportPath = Reading.ObsidianExportPath ?? Export.TargetDir;
        _webhookUrl = Reading.WebhookUrl ?? "";
        _feverEndpointUrl = new Uri(new Uri(Nav.Uri), "/fever/").ToString();
    }

    protected override async Task OnInitializedAsync()
    {
        var state = await AuthState.GetAuthenticationStateAsync();
        _username = state.User.Identity?.Name ?? "";

        var idClaim = state.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (int.TryParse(idClaim, out var uid))
        {
            _userId = uid;
            _followedTags = await Follow.GetFollowedTagsAsync(uid);

            var profile = await Profile.GetProfileAsync(uid);
            _profileDisplayName = profile.DisplayName;
            _profileWebsiteUrl = profile.WebsiteUrl;
            _profileAvatarUrl = profile.AvatarUrl;
            _profileBio = profile.Bio;
        }

        _isAdmin = state.User.IsInRole("Admin");
        if (_isAdmin)
        {
            var rows = await OAuthSettings.GetAllAsync();
            LoadSite();
            _packs = Kb.Packs.All();
            var clerk = rows.FirstOrDefault(r => r.Provider == ClerkAuthService.Provider);
            _clerkEnabled = clerk?.Enabled ?? false;
            _clerkKey = clerk?.ClientId ?? "";
            _oauthForms = rows.Where(r => r.Provider != ClerkAuthService.Provider).Select(r => new OAuthFormRow { Provider = r.Provider, Enabled = r.Enabled, ClientId = r.ClientId, ClientSecret = r.ClientSecret }).ToList();
        }
    }

    private bool _clerkEnabled;

    private string _clerkKey = "";

    private IReadOnlyList<PackInfo> _packs = Array.Empty<PackInfo>();

    private bool _packBusy;

    private string? _packError;

    private async Task TogglePack(string id, bool enabled)
    {
        _packBusy = true;
        _packError = await Kb.SetPackEnabledAsync(id, enabled);
        _packs = Kb.Packs.All();
        _packBusy = false;
        if (_packError is null) Toasts.Show(enabled ? "Pack turned on. Its feeds are in Sources." : "Pack turned off.");
    }

    private string _siteName = "", _siteTagline = "", _siteDescription = "", _siteTopic = "";

    private string? _siteError;

    private void LoadSite()
    {
        var s = Site.Current;
        (_siteName, _siteTagline, _siteDescription, _siteTopic) = (s.Name, s.Tagline, s.Description, s.Topic);
    }

    private void SaveSite()
    {
        _siteError = Site.Save(_siteName, _siteTagline, _siteDescription, _siteTopic);
        if (_siteError is null) { LoadSite(); Toasts.Show("Site identity saved."); }
    }

    private void ResetSite()
    {
        Site.Reset();
        _siteError = null;
        LoadSite();
        Toasts.Show("Site identity reset to the defaults.");
    }

    private async Task SaveClerk()
    {
        var key = _clerkKey.Trim();
        if (_clerkEnabled && !ClerkKey.TryGetFrontendHost(key, out _))
        {
            Toasts.Show("Paste a valid Clerk publishable key (pk_test_… or pk_live_…) before enabling.");
            return;
        }
        await OAuthSettings.SaveAsync(ClerkAuthService.Provider, _clerkEnabled, key, "");
        Toasts.Show(_clerkEnabled ? "Clerk sign-in is on." : "Clerk sign-in is off.");
    }

    private async Task SaveOAuthProvider(OAuthFormRow p)
    {
        await OAuthSettings.SaveAsync(p.Provider, p.Enabled, p.ClientId, p.ClientSecret);
        Toasts.Show($"{p.Provider} sign-in settings saved.");
    }

    private sealed class OAuthFormRow
    {
        public string Provider { get; set; } = "";
        public bool Enabled { get; set; }
        public string ClientId { get; set; } = "";
        public string ClientSecret { get; set; } = "";
    }

    private async Task ChangePassword()
    {
        if (_newPassword != _confirmPassword)
        {
            _passwordChangeMessage = "New password and confirmation don't match.";
            return;
        }

        var (success, error) = await UserSvc.ChangeOwnPasswordAsync(_username, _currentPassword, _newPassword);
        _passwordChangeMessage = success ? null : error;
        if (success)
        {
            Toasts.Show("Password changed.");
            _currentPassword = "";
            _newPassword = "";
            _confirmPassword = "";
        }
    }

    private void SaveFeverPassword()
    {
        if (string.IsNullOrWhiteSpace(_feverPassword)) return;
        Reading.SetFeverApiPassword(_username, _feverPassword);
        _feverPassword = "";
        _feverSaved = true;
        Toasts.Show("Fever API password saved.");
    }

    private string CaptureBookmarklet
    {
        get
        {
            var captureUrl = $"{Nav.BaseUri.TrimEnd('/')}/capture";
            var js = $"(function(){{var u=encodeURIComponent(location.href),t=encodeURIComponent(document.title);" +
                     $"window.open('{captureUrl}?key={Reading.CaptureKey}&url='+u+'&title='+t,'{Site.Name.ToLowerInvariant()}capture','width=380,height=180');}})();";
            return "javascript:" + js;
        }
    }

    private void GenerateCaptureKey()
    {
        Reading.GenerateCaptureKey();
        Toasts.Show("Quick capture is set up - drag the link to your bookmarks bar.");
    }

    private void RevokeCaptureKey()
    {
        Reading.ClearCaptureKey();
        Toasts.Show("Capture link reset. The old bookmarklet no longer works.");
    }

    private void SaveWebhook()
    {
        Reading.SetWebhookUrl(_webhookUrl);
        Toasts.Show(string.IsNullOrWhiteSpace(_webhookUrl) ? "Webhook removed." : "Webhook saved.");
    }

    private async Task TestWebhook()
    {
        var (success, error) = await Webhooks.SendTestAsync(_webhookUrl);
        Toasts.Show(success ? "Test message sent — check your channel." : $"Webhook test failed: {error ?? "unknown error"}");
    }

    private string _newRouteUrl = "";

    private string _newRouteKeywords = "";

    private void AddWebhookRoute()
    {
        var keywords = _newRouteKeywords.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Reading.AddWebhookRoute(_newRouteUrl, keywords);
        _newRouteUrl = "";
        _newRouteKeywords = "";
    }

    private void RemoveWebhookRoute(Guid id) => Reading.RemoveWebhookRoute(id);

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender) return;
        try { _permission = await JS.InvokeAsync<string>("aipulseNotify.permission"); } catch { }
        try
        {
            _ui ??= await JS.InvokeAsync<IJSObjectReference>("import", "./js/page-ui.js");
            var a = await _ui.InvokeAsync<AppearanceState>("appearance");
            _theme = a.Theme;
            _accent = a.Accent;
            _logo = a.Logo;
            _customCss = a.CustomCss;
            await _ui.InvokeVoidAsync("spy", ".settings-nav", "#settings-jump", ".settings-section");
            if (!string.IsNullOrWhiteSpace(SectionParam))
                await _ui.InvokeAsync<bool>("scrollToId", SettingsNav.Resolve(SectionParam, _isAdmin), false);
        }
        catch { }
        StateHasChanged();
    }

    private async Task SetAccent(string name)
    {
        try { await JS.InvokeVoidAsync("setAccent", name); _accent = name; } catch { }
    }

    private async Task SetLogo(string version)
    {
        try { await JS.InvokeVoidAsync("setLogo", version); _logo = version; } catch { }
    }

    private async Task SaveCustomCss()
    {
        try { await JS.InvokeVoidAsync("setCustomCss", _customCss); Toasts.Show("Custom CSS applied."); } catch { }
    }

    private void AddKeyword()
    {
        Reading.AddKeyword(_newKeyword);
        _newKeyword = "";
    }

    private void Remove(string k) => Reading.RemoveKeyword(k);

    private async Task SaveProfileAsync()
    {
        await Profile.UpsertProfileAsync(_userId, _profileBio, _profileAvatarUrl, _profileWebsiteUrl, _profileDisplayName);
        Toasts.Show("Public profile saved.");
    }

    private async Task AddFollowedTagAsync()
    {
        if (string.IsNullOrWhiteSpace(_newFollowedTag)) return;
        var tag = _newFollowedTag.Trim();
        _newFollowedTag = "";
        if (_followedTags.Contains(tag)) return; // already following - Add shouldn't silently toggle it off

        if (await Follow.ToggleFollowTagAsync(_userId, tag))
            _followedTags.Add(tag.ToLowerInvariant());
    }

    private async Task RemoveFollowedTagAsync(string tag)
    {
        if (!await Follow.ToggleFollowTagAsync(_userId, tag))
            _followedTags.Remove(tag);
    }

    private void AddExcludeFilter()
    {
        Reading.AddExcludeFilter(_newFilterPattern, _newFilterIsRegex);
        _newFilterPattern = "";
        _newFilterIsRegex = false;
    }

    private void RemoveExcludeFilter(Guid id) => Reading.RemoveExcludeFilter(id);

    private void AddWidget()
    {
        if (string.IsNullOrWhiteSpace(_newWidgetTitle) || string.IsNullOrWhiteSpace(_newWidgetContent)) return;
        Reading.AddDashboardWidget(_newWidgetTitle, _newWidgetType, _newWidgetContent);
        _newWidgetTitle = "";
        _newWidgetContent = "";
    }

    private void RemoveWidget(Guid id) => Reading.RemoveDashboardWidget(id);

    private async Task RequestPermission()
    {
        try { _permission = await JS.InvokeAsync<string>("aipulseNotify.requestPermission"); } catch { }
    }

    private async Task TestNotification()
    {
        string result;
        try { result = await JS.InvokeAsync<string>("aipulseNotify.show", "AiPulse", "Notifications are working.", ""); }
        catch (Exception ex) { result = "error: " + ex.Message; }

        Toasts.Show(result switch
        {
            "shown" => "Test notification sent — check your OS notification area if you didn't see it pop up.",
            "denied" => "Blocked by the browser. See the message above for how to unblock it.",
            "unsupported" => "This browser doesn't support desktop notifications.",
            _ => $"Couldn't show a notification ({result})."
        });
    }

    private void SavePath()
    {
        Reading.SetObsidianExportPath(_exportPath);
        Toasts.Show("Export folder saved.");
    }

    private void ExportNow()
    {
        var path = Export.ExportReadingList();
        Toasts.Show($"Exported {Reading.Bookmarks.Count} item(s) to {path}");
    }
}
