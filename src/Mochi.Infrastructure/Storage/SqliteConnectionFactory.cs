using Microsoft.Data.Sqlite;

namespace Mochi.Infrastructure.Storage;

/// <summary>
/// Creates configured SQLite connections with WAL mode and busy timeout enabled.
/// </summary>
public sealed class SqliteConnectionFactory
{
    private readonly string _connectionString;

    public SqliteConnectionFactory(string? databasePath = null)
    {
        DatabasePath = string.IsNullOrWhiteSpace(databasePath)
            ? GetDefaultDatabasePath()
            : databasePath;

        string? directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        };
        _connectionString = builder.ToString();
    }

    public string DatabasePath { get; }

    public async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken = default)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return conn;
    }

    private static readonly object MigrationGate = new();

    public static string GetDefaultDatabasePath(string? localAppDataOverride = null)
    {
        EnsureLegacyDataMigrated(localAppDataOverride);
        string localAppData = ResolveLocalAppData(localAppDataOverride);
        return Path.Combine(localAppData, "Mochi", "mochi.db");
    }

    public static void EnsureLegacyDataMigrated(string? localAppDataOverride = null)
    {
        string localAppData = ResolveLocalAppData(localAppDataOverride);
        string legacyRoot = Path.Combine(localAppData, "SysMonitor");
        if (!Directory.Exists(legacyRoot))
            return;

        lock (MigrationGate)
        {
            try
            {
                string targetRoot = Path.Combine(localAppData, "Mochi");
                Directory.CreateDirectory(targetRoot);

                string legacyDb = Path.Combine(legacyRoot, "sysmonitor.db");
                string targetDb = Path.Combine(targetRoot, "mochi.db");

                if (!File.Exists(targetDb) && File.Exists(legacyDb))
                {
                    foreach (string suffix in new[] { "", "-wal", "-shm" })
                    {
                        string src = legacyDb + suffix;
                        string dst = targetDb + suffix;
                        if (File.Exists(src) && !File.Exists(dst))
                            MoveWithCopyFallback(src, dst);
                    }
                }

                string legacyReports = Path.Combine(legacyRoot, "reports");
                string targetReports = Path.Combine(targetRoot, "reports");
                if (Directory.Exists(legacyReports))
                {
                    Directory.CreateDirectory(targetReports);
                    foreach (string srcFile in Directory.EnumerateFiles(legacyReports))
                    {
                        string dstFile = Path.Combine(targetReports, Path.GetFileName(srcFile));
                        if (!File.Exists(dstFile))
                            MoveWithCopyFallback(srcFile, dstFile);
                    }
                }
            }
            catch
            {
                // Keep startup resilient if legacy files are locked by an older instance.
            }
        }
    }

    private static string ResolveLocalAppData(string? overrideRoot)
        => string.IsNullOrWhiteSpace(overrideRoot)
            ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : overrideRoot;

    private static void MoveWithCopyFallback(string sourcePath, string destPath)
    {
        try
        {
            File.Move(sourcePath, destPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            File.Copy(sourcePath, destPath, overwrite: false);
        }
    }
}

