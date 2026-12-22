using System.IO.Compression;

namespace AiPulse.Services;

/// <summary>
/// Zips/restores the entire App_Data directory (SQLite DB, feed history, reading state, Obsidian
/// exports) so self-hosters can back up or migrate their data without touching the filesystem directly.
/// </summary>
public sealed class BackupService
{
    private const string DbFileName = "aipulse.db";
    private readonly string _appDataDir;

    public BackupService(IWebHostEnvironment env)
    {
        _appDataDir = Path.Combine(env.ContentRootPath, "App_Data");
    }

    public byte[] CreateBackupZip()
    {
        using var ms = new MemoryStream();
        WriteBackupZip(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Writes the backup straight to <paramref name="output"/> (e.g. the HTTP response) so a large App_Data is never held in memory.
    /// The SQLite database is copied with SQLite's own online-backup API into a temp file first: copying the live file can tear
    /// (pages still in the -wal), so the -wal/-shm sidecars are skipped and the snapshot is consistent on its own.
    /// NOTE: the archive deliberately contains jwt.key and the data-protection keys - without them a restored instance could not
    /// read 2FA secrets or keep sessions - so treat a backup like a password store.
    /// </summary>
    public void WriteBackupZip(Stream output)
    {
        var dbFile = Path.Combine(_appDataDir, DbFileName);
        string? snapshot = null;
        try
        {
            if (File.Exists(dbFile))
            {
                snapshot = Path.Combine(Path.GetTempPath(), $"aipulse-snapshot-{Guid.NewGuid():N}.db");
                using var source = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbFile};Mode=ReadOnly");
                using var target = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={snapshot}");
                source.Open();
                target.Open();
                source.BackupDatabase(target);
            }

            using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var file in Directory.EnumerateFiles(_appDataDir, "*", SearchOption.AllDirectories))
            {
                var relativePath = Path.GetRelativePath(_appDataDir, file).Replace('\\', '/');
                if (relativePath is DbFileName + "-wal" or DbFileName + "-shm") continue;

                var entry = zip.CreateEntry(relativePath, CompressionLevel.Optimal);
                using var entryStream = entry.Open();
                var path = relativePath == DbFileName && snapshot is not null ? snapshot : file;
                // Other files can be briefly held open by the app itself, so open with a permissive share mode.
                using var sourceStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                sourceStream.CopyTo(entryStream);
            }
        }
        finally
        {
            if (snapshot is not null)
            {
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                try { File.Delete(snapshot); } catch (IOException) { /* temp file, best effort */ }
            }
        }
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
