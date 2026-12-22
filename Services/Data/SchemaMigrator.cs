using System.Collections.Concurrent;
using System.Data.Common;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;

namespace AiPulse.Services.Data;

/// <summary>What <see cref="SchemaMigrator.MigrateAsync"/> found and did.</summary>
public enum SchemaMigrationOutcome
{
    /// <summary>The database had none of this context's tables: every migration was applied from scratch.</summary>
    Created,
    /// <summary>The database was built by the old hand-written DDL (tables, no migrations history): it was brought up to the
    /// InitialCreate shape and marked as having applied it, then any later migrations were applied.</summary>
    Baselined,
    /// <summary>The database already had a migrations history: only pending migrations (possibly none) were applied.</summary>
    Migrated,
}

/// <summary>
/// Applies EF Core migrations at startup and safely adopts databases created before migrations existed.
/// <list type="bullet">
/// <item>Fresh database (none of the context's tables): <c>Migrate()</c> creates everything.</item>
/// <item>Legacy database (tables exist, nothing recorded in the migrations history): the tables and columns the old code would
/// have created on first use are added when missing (without touching existing rows), then the InitialCreate row is written to the
/// history instead of running that migration, then later migrations run normally.</item>
/// <item>Already migrated: only pending migrations run.</item>
/// </list>
/// The legacy step is derived from the InitialCreate migration itself (its SQL is replayed into a scratch in-memory database to learn
/// the expected tables, columns, defaults and indexes), so it stays correct as later migrations are added.
/// </summary>
public static class SchemaMigrator
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly ConcurrentDictionary<string, bool> Done = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>NOT NULL columns have no usable implicit default for ALTER TABLE ADD COLUMN; these override the per-type fallback.</summary>
    private static readonly Dictionary<string, string> LegacyBackfillDefaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sources.Tags"] = "'[]'", // a primitive-collection column: JSON, and '' would not parse
    };

    /// <summary>
    /// Migrates once per process per database file (cheap to call before every operation). If the file has been deleted since, it
    /// is migrated again, which is what a re-created database needs.
    /// </summary>
    public static async Task EnsureAsync(DbContext db, CancellationToken ct = default)
    {
        var key = db.GetType().FullName + "|" + db.Database.GetConnectionString();
        var file = DataSourceFile(db.Database.GetConnectionString());
        if (Done.ContainsKey(key) && (file is null || File.Exists(file))) return;

        await Gate.WaitAsync(ct);
        try
        {
            if (Done.ContainsKey(key) && (file is null || File.Exists(file))) return;
            await MigrateAsync(db, ct);
            Done[key] = true;
        }
        finally { Gate.Release(); }
    }

    public static async Task<SchemaMigrationOutcome> MigrateAsync(DbContext db, CancellationToken ct = default)
    {
        var connection = db.Database.GetDbConnection();
        var openedHere = connection.State != System.Data.ConnectionState.Open;
        if (openedHere) await connection.OpenAsync(ct);
        try
        {
            var history = db.GetService<IHistoryRepository>();
            var applied = await history.ExistsAsync(ct) ? await history.GetAppliedMigrationsAsync(ct) : new List<HistoryRow>();
            var outcome = applied.Count > 0 ? SchemaMigrationOutcome.Migrated : SchemaMigrationOutcome.Created;

            if (applied.Count == 0)
            {
                var initialId = db.Database.GetMigrations().FirstOrDefault();
                if (initialId is not null && await BaselineLegacyAsync(db, history, connection, initialId, ct))
                    outcome = SchemaMigrationOutcome.Baselined;
            }

            await db.Database.MigrateAsync(ct);
            return outcome;
        }
        finally
        {
            if (openedHere) await connection.CloseAsync();
        }
    }

    /// <summary>Returns false (and does nothing) when the database has none of the InitialCreate tables.</summary>
    private static async Task<bool> BaselineLegacyAsync(DbContext db, IHistoryRepository history, DbConnection connection, string initialId, CancellationToken ct)
    {
        var existingTables = await ScalarListAsync(connection, null, "SELECT name FROM sqlite_master WHERE type = 'table'", ct);
        var reference = BuildReference(db, initialId);
        if (!reference.Tables.Keys.Any(t => existingTables.Contains(t, StringComparer.OrdinalIgnoreCase)))
            return false;

        await using var tx = await connection.BeginTransactionAsync(ct);
        var usersLackedStamp = false;
        foreach (var (table, spec) in reference.Tables)
        {
            if (!existingTables.Contains(table, StringComparer.OrdinalIgnoreCase))
            {
                await ExecuteAsync(connection, tx, spec.CreateSql, ct);
                continue;
            }

            var have = (await ScalarListAsync(connection, tx, $"SELECT name FROM pragma_table_info('{table}')", ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var col in spec.Columns.Where(c => !have.Contains(c.Name)))
            {
                await ExecuteAsync(connection, tx, $"ALTER TABLE \"{table}\" ADD COLUMN \"{col.Name}\" {ColumnDefinition(table, col)}", ct);
                if (table == "Users" && col.Name == "SecurityStamp") usersLackedStamp = true;
            }
        }

        if (usersLackedStamp) await BackfillSecurityStampsAsync(connection, tx, ct);

        foreach (var index in reference.IndexSql)
            await ExecuteAsync(connection, tx, index, ct);

        await ExecuteAsync(connection, tx, history.GetCreateIfNotExistsScript(), ct);
        await ExecuteAsync(connection, tx, history.GetInsertScript(new HistoryRow(initialId, ProductVersion())), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    // Every pre-existing user row just received the same '' stamp; give each a distinct one (as the old column patching did).
    private static async Task BackfillSecurityStampsAsync(DbConnection connection, DbTransaction tx, CancellationToken ct)
    {
        var ids = await ScalarListAsync(connection, tx, """SELECT "Id" FROM "Users" WHERE "SecurityStamp" = ''""", ct);
        foreach (var id in ids)
        {
            await using var update = connection.CreateCommand();
            update.Transaction = tx;
            update.CommandText = """UPDATE "Users" SET "SecurityStamp" = @stamp WHERE "Id" = @id""";
            var stamp = update.CreateParameter(); stamp.ParameterName = "@stamp"; stamp.Value = Guid.NewGuid().ToString("N");
            var rowId = update.CreateParameter(); rowId.ParameterName = "@id"; rowId.Value = long.Parse(id);
            update.Parameters.Add(stamp); update.Parameters.Add(rowId);
            await update.ExecuteNonQueryAsync(ct);
        }
    }

    private sealed record Column(string Name, string Type, bool NotNull, string? Default, string? ClrFallbackLiteral);
    private sealed record TableSpec(string CreateSql, List<Column> Columns);
    private sealed record Reference(Dictionary<string, TableSpec> Tables, List<string> IndexSql);

    /// <summary>Replays the SQL of migrations up to and including the InitialCreate one into a scratch in-memory database.</summary>
    private static Reference BuildReference(DbContext db, string initialId)
    {
        var script = db.GetService<IMigrator>().GenerateScript(fromMigration: null, toMigration: initialId);
        var statements = Regex.Split(script, @";[ \t]*\r?\n").Select(s => s.Trim()).Where(s => s.Length > 0);

        var tables = new Dictionary<string, TableSpec>(StringComparer.OrdinalIgnoreCase);
        var indexes = new List<string>();
        var clrTypes = ClrTypesByTableColumn(db);
        var mappingSource = db.GetService<IRelationalTypeMappingSource>();
        using var scratch = new SqliteConnection("Data Source=:memory:");
        scratch.Open();

        foreach (var statement in statements)
        {
            var create = Regex.Match(statement, @"^CREATE TABLE (IF NOT EXISTS )?""(?<name>[^""]+)""", RegexOptions.IgnoreCase);
            var isIndex = Regex.IsMatch(statement, @"^CREATE (UNIQUE )?INDEX ", RegexOptions.IgnoreCase);
            if (create.Success && !create.Groups["name"].Value.StartsWith("__EFMigrationsHistory", StringComparison.Ordinal))
            {
                using var cmd = scratch.CreateCommand();
                cmd.CommandText = statement;
                cmd.ExecuteNonQuery();
                var name = create.Groups["name"].Value;
                tables[name] = new TableSpec(Regex.Replace(statement, @"^CREATE TABLE (IF NOT EXISTS )?", "CREATE TABLE IF NOT EXISTS ", RegexOptions.IgnoreCase), new List<Column>());
            }
            else if (isIndex)
            {
                indexes.Add(Regex.Replace(statement, @"^CREATE (UNIQUE )?INDEX (IF NOT EXISTS )?", m => $"CREATE {m.Groups[1].Value}INDEX IF NOT EXISTS ", RegexOptions.IgnoreCase));
            }
            // Later statements (DROP/RENAME for migrations after InitialCreate never reach here: the script stops at InitialCreate).
        }

        foreach (var (name, spec) in tables)
        {
            using var cmd = scratch.CreateCommand();
            cmd.CommandText = $"SELECT name, type, \"notnull\", dflt_value FROM pragma_table_info('{name}')";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var columnName = r.GetString(0);
                clrTypes.TryGetValue(name, out var tableClrTypes);
                string? clrFallback = null;
                if (tableClrTypes is not null && tableClrTypes.TryGetValue(columnName, out var clrType))
                    clrFallback = ClrFallbackLiteral(mappingSource, clrType);
                spec.Columns.Add(new Column(columnName, r.GetString(1), r.GetInt64(2) != 0, r.IsDBNull(3) ? null : r.GetString(3), clrFallback));
            }
        }
        return new Reference(tables, indexes);
    }

    /// <summary>Every property's actual CLR type, keyed by table name then column name, straight from the EF model - the only
    /// way to tell "this TEXT column holds a DateTimeOffset" from "this TEXT column holds a plain string" (SQLite itself has
    /// no such distinction; pragma_table_info only ever reports the storage affinity, e.g. "TEXT" for both).</summary>
    private static Dictionary<string, Dictionary<string, Type>> ClrTypesByTableColumn(DbContext db)
    {
        var result = new Dictionary<string, Dictionary<string, Type>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entityType in db.Model.GetEntityTypes())
        {
            var tableName = entityType.GetTableName();
            if (tableName is null) continue;
            var storeObject = StoreObjectIdentifier.Table(tableName, entityType.GetSchema());
            if (!result.TryGetValue(tableName, out var columns))
                result[tableName] = columns = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in entityType.GetProperties())
            {
                var columnName = property.GetColumnName(storeObject);
                if (columnName is not null) columns[columnName] = property.ClrType;
            }
        }
        return result;
    }

    /// <summary>A sentinel value for a CLR type that safely round-trips through EF's own type mapping - e.g.
    /// <see cref="DateTimeOffset.MinValue"/> for a date column, not an empty string that would throw a
    /// <see cref="FormatException"/> the next time EF reads it back as that type. Null when the type isn't one this method
    /// knows a safe sentinel for (the caller falls back to the generic storage-type-based default in that case).</summary>
    private static string? ClrFallbackLiteral(IRelationalTypeMappingSource mappingSource, Type clrType)
    {
        var t = Nullable.GetUnderlyingType(clrType) ?? clrType;
        object? sentinel = t switch
        {
            _ when t == typeof(string) => "",
            _ when t == typeof(DateTime) => DateTime.MinValue,
            _ when t == typeof(DateTimeOffset) => DateTimeOffset.MinValue,
            _ when t == typeof(TimeSpan) => TimeSpan.Zero,
            _ when t == typeof(Guid) => Guid.Empty,
            _ when t == typeof(byte[]) => Array.Empty<byte>(),
            _ when t.IsEnum => Activator.CreateInstance(t),
            _ when t.IsValueType => Activator.CreateInstance(t),
            _ => null,
        };
        if (sentinel is null && t != typeof(string)) return null;
        return mappingSource.FindMapping(t)?.GenerateSqlLiteral(sentinel);
    }

    /// <summary>Definition for ALTER TABLE ... ADD COLUMN. SQLite refuses NOT NULL columns without a default, so one is supplied.</summary>
    private static string ColumnDefinition(string table, Column c)
    {
        var def = c.Type;
        if (c.NotNull) def += " NOT NULL";
        if (c.Default is not null) return def + " DEFAULT " + c.Default;
        if (!c.NotNull) return def + " NULL";
        if (LegacyBackfillDefaults.TryGetValue($"{table}.{c.Name}", out var special)) return def + " DEFAULT " + special;
        if (c.ClrFallbackLiteral is not null) return def + " DEFAULT " + c.ClrFallbackLiteral;
        var fallback = c.Type.ToUpperInvariant() switch { "INTEGER" or "REAL" or "NUMERIC" => "0", "BLOB" => "X''", _ => "''" };
        return def + " DEFAULT " + fallback;
    }

    private static async Task ExecuteAsync(DbConnection connection, DbTransaction? tx, string sql, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task<List<string>> ScalarListAsync(DbConnection connection, DbTransaction? tx, string sql, CancellationToken ct)
    {
        var list = new List<string>();
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(Convert.ToString(r.GetValue(0), System.Globalization.CultureInfo.InvariantCulture) ?? "");
        return list;
    }

    private static string ProductVersion()
        => (typeof(DbContext).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "8.0.0").Split('+')[0];

    private static string? DataSourceFile(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        var source = new SqliteConnectionStringBuilder(connectionString).DataSource;
        return string.IsNullOrEmpty(source) || source.Contains(":memory:", StringComparison.OrdinalIgnoreCase) || source.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? null : source;
    }
}
