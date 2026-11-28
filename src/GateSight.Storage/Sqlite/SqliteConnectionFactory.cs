using Microsoft.Data.Sqlite;

namespace GateSight.Storage.Sqlite;

public sealed class SqliteConnectionFactory
{
    private readonly SqliteStorageOptions _options;
    private readonly string _connectionString;

    public SqliteConnectionFactory(SqliteStorageOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentException.ThrowIfNullOrWhiteSpace(_options.DatabasePath);

        var fullPath = Path.GetFullPath(_options.DatabasePath);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            Pooling = true
        };

        _connectionString = builder.ToString();
    }

    public async Task<SqliteConnection> CreateOpenConnectionAsync(
        bool configureWalMode = false,
        CancellationToken cancellationToken = default)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = configureWalMode
            ? $"""
               PRAGMA journal_mode = WAL;
               PRAGMA synchronous = NORMAL;
               PRAGMA busy_timeout = {_options.BusyTimeoutMs};
               PRAGMA foreign_keys = ON;
               PRAGMA temp_store = MEMORY;
               PRAGMA cache_size = -{_options.CacheSizeKb};
               """
            : $"""
               PRAGMA synchronous = NORMAL;
               PRAGMA busy_timeout = {_options.BusyTimeoutMs};
               PRAGMA foreign_keys = ON;
               PRAGMA temp_store = MEMORY;
               PRAGMA cache_size = -{_options.CacheSizeKb};
               """;
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        return connection;
    }

    public void ClearPool()
    {
        using var connection = new SqliteConnection(_connectionString);
        SqliteConnection.ClearPool(connection);
    }
}
