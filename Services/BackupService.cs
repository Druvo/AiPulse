using System.IO.Compression;

namespace AiPulse.Services;

/// <summary>
/// Zips/restores the entire App_Data directory (SQLite DB, feed history, reading state, Obsidian
/// exports) so self-hosters can back up or migrate their data without touching the filesystem directly.
/// </summary>
public sealed class BackupService
{
    private readonly string _appDataDir;

    public BackupService(IWebHostEnvironment env)
    {
        _appDataDir = Path.Combine(env.ContentRootPath, "App_Data");
    }

    public byte[] CreateBackupZip()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var file in Directory.EnumerateFiles(_appDataDir, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(_appDataDir, file);
                var entry = zip.CreateEntry(relativePath.Replace('\\', '/'), CompressionLevel.Optimal);
                using var entryStream = entry.Open();
                // The SQLite DB can be briefly held open (read/write) by the app itself - CreateEntryFromFile's
                // default sharing is too restrictive for that, so open it manually with a permissive share mode.
                using var sourceStream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                sourceStream.CopyTo(entryStream);
            }
        }
        return ms.ToArray();
    }

    public async Task RestoreFromZipAsync(Stream zipStream)
    {
        var root = Path.GetFullPath(_appDataDir);
        var rootWithSep = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;

        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read);

        // Validate every entry BEFORE writing anything, so a malicious archive is rejected whole instead of half-applied.
        var targets = new List<(ZipArchiveEntry Entry, string Dest)>();
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue; // directory entry, nothing to extract

            // Zip-slip guard: "../x", rooted paths, drive letters and backslash tricks must never resolve outside App_Data.
            // Backups made on Windows may use backslashes, so normalise them first, then reject anything rooted.
            var name = entry.FullName.Replace('\\', '/');
            if (Path.IsPathRooted(name) || name.StartsWith('/') || name.Contains(':'))
                throw new InvalidDataException($"Backup rejected: unsafe entry path '{entry.FullName}'.");
            var dest = Path.GetFullPath(Path.Combine(root, name));
            if (!dest.StartsWith(rootWithSep, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Backup rejected: entry '{entry.FullName}' escapes the App_Data folder.");
            targets.Add((entry, dest));
        }

        foreach (var (entry, dest) in targets)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            await using var entryStream = entry.Open();
            await using var fileStream = File.Create(dest);
            await entryStream.CopyToAsync(fileStream);
        }
    }
}
