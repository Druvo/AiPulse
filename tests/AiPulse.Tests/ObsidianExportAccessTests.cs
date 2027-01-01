using System.Security.Claims;
using AiPulse.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Xunit;

namespace AiPulse.Tests;

/// <summary>The export folder is a path on the server. Only an admin may have anything written there.</summary>
public class ObsidianExportAccessTests : IDisposable
{
    private readonly TempEnvironment _env = new();
    private readonly string _chosen = Path.Combine(Path.GetTempPath(), "aipulse-export-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        _env.Dispose();
        if (Directory.Exists(_chosen)) Directory.Delete(_chosen, true);
    }

    private sealed class SignedIn(string name, string role) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.Name, name), new Claim(ClaimTypes.Role, role) }, "test"))));
    }

    /// <summary>Stands in for both the JS runtime and the imported module, recording the calls made to it.</summary>
    private sealed class RecordingJs : IJSRuntime, IJSObjectReference
    {
        public List<(string Name, object?[] Args)> Calls { get; } = new();

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args)
        {
            Calls.Add((identifier, args ?? Array.Empty<object?>()));
            return ValueTask.FromResult(identifier == "import" ? (TValue)(object)this : default!);
        }

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private (ObsidianExportService Export, ReadingStateService Reading) Make(string role)
    {
        var auth = new SignedIn("someone", role);
        var reading = new ReadingStateService(_env, auth);
        reading.SetObsidianExportPath(_chosen);
        return (new ObsidianExportService(reading, _env, auth), reading);
    }

    [Fact]
    public async Task A_member_gets_a_download_and_nothing_is_written_to_the_path_they_saved()
    {
        var (export, _) = Make("User");
        var js = new RecordingJs();

        var path = await export.ExportReadingListAsync(js);

        Assert.Null(path);
        Assert.False(Directory.Exists(_chosen));
        Assert.False(Directory.Exists(Path.Combine(_env.ContentRootPath, "App_Data", "exports")));
        var download = Assert.Single(js.Calls, c => c.Name == "downloadText");
        Assert.Equal("AiPulse Reading List.md", download.Args[0]);
        Assert.Contains("# 🔖 AiPulse Reading List", (string)download.Args[1]!);
    }

    [Fact]
    public async Task A_members_learning_notes_are_a_download_too()
    {
        var (export, _) = Make("User");
        var js = new RecordingJs();

        var path = await export.ExportLearningNotesAsync(Array.Empty<AiPulse.Models.LearningModule>(), js);

        Assert.Null(path);
        Assert.False(Directory.Exists(_chosen));
        Assert.Equal("AiPulse Learning Notes.md", Assert.Single(js.Calls, c => c.Name == "downloadText").Args[0]);
    }

    [Fact]
    public async Task An_admin_still_writes_to_the_folder_they_chose()
    {
        var (export, _) = Make("Admin");
        var js = new RecordingJs();

        var path = await export.ExportReadingListAsync(js);

        Assert.Equal(Path.Combine(_chosen, "AiPulse Reading List.md"), path);
        Assert.True(File.Exists(path));
        Assert.Empty(js.Calls);
    }
}
