using Dapper;
using SysMonitor.Core.Interfaces;

namespace SysMonitor.Infrastructure.Storage;

public sealed class SqliteSettingsRepository : ISettingsRepository
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SqliteSchemaInitializer _schemaInitializer;

    public SqliteSettingsRepository(SqliteConnectionFactory connectionFactory, SqliteSchemaInitializer schemaInitializer)
    {
        _connectionFactory = connectionFactory;
        _schemaInitializer = schemaInitializer;
    }

    public async Task<string?> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        return await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT value FROM app_settings WHERE key = @Key;",
            new { Key = key },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }

    public async Task SetAsync(string key, string value, CancellationToken cancellationToken = default)
    {
        await _schemaInitializer.EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        await using var conn = await _connectionFactory.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

        await conn.ExecuteAsync(new CommandDefinition(
            """
            INSERT INTO app_settings (key, value) VALUES (@Key, @Value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """,
            new { Key = key, Value = value },
            cancellationToken: cancellationToken)).ConfigureAwait(false);
    }
}

