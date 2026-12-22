using System.IO.Compression;
using AiPulse.Services;
using Xunit;

namespace AiPulse.Tests;

public class HighSeverityFixesTests : IDisposable
{
    private readonly TempEnvironment _env = new();

    public void Dispose() => _env.Dispose();

    private static MemoryStream Zip(params (string Name, string Content)[] entries)
    {
        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open());
                w.Write(content);
            }
        ms.Position = 0;
        return ms;
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("sub/../../evil.txt")]
    [InlineData("..\\evil.txt")]
    [InlineData("/etc/evil.txt")]
    [InlineData("C:/evil.txt")]
    public async Task Restore_rejects_entries_that_escape_App_Data_and_writes_nothing(string evil)
    {
        var backup = new BackupService(_env);
        using var zip = Zip(("ok.txt", "fine"), (evil, "pwned"));

        await Assert.ThrowsAsync<InvalidDataException>(() => backup.RestoreFromZipAsync(zip));

        Assert.False(File.Exists(Path.Combine(_env.ContentRootPath, "App_Data", "ok.txt")), "nothing is applied when any entry is unsafe");
        Assert.False(File.Exists(Path.Combine(_env.ContentRootPath, "evil.txt")));
    }

    [Fact]
    public async Task Restore_accepts_normal_and_windows_style_entries()
    {
        var backup = new BackupService(_env);
        using var zip = Zip(("a.txt", "1"), ("users\\bob\\reading-state.json", "{}"));

        await backup.RestoreFromZipAsync(zip);

        var data = Path.Combine(_env.ContentRootPath, "App_Data");
        Assert.True(File.Exists(Path.Combine(data, "a.txt")));
        Assert.True(File.Exists(Path.Combine(data, "users", "bob", "reading-state.json")));
    }

    [Fact]
    public void Corrupt_reading_state_is_quarantined_not_wiped_and_writes_are_atomic()
    {
        var store = new MobileReadingStore(_env);
        var dir = Path.Combine(_env.ContentRootPath, "App_Data", "users", "bob");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "reading-state.json");
        File.WriteAllText(file, "{ not json");

        store.MarkRead("bob", "https://x/1");

        Assert.Single(Directory.GetFiles(dir, "reading-state.json.corrupt-*"));
        Assert.False(File.Exists(file + ".tmp"));
        Assert.True(store.IsRead("bob", "https://x/1"));
    }

    [Fact]
    public async Task Concurrent_mobile_writes_do_not_lose_updates()
    {
        var store = new MobileReadingStore(_env);
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() => store.MarkRead("amy", $"https://x/{i}"))));
        for (var i = 0; i < 40; i++) Assert.True(store.IsRead("amy", $"https://x/{i}"));
    }
}
