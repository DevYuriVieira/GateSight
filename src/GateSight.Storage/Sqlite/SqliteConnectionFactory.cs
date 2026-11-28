using Microsoft.Data.Sqlite;

namespace GateSight.Storage.Sqlite;

public sealed class SqliteConnectionFactory
{
    private readonly SqliteStorageOptions _options;
    private readonly string _connectionString;
    private readonly string _databaseFullPath;

    public SqliteConnectionFactory(SqliteStorageOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        ArgumentException.ThrowIfNullOrWhiteSpace(_options.DatabasePath);

        _databaseFullPath = Path.GetFullPath(_options.DatabasePath);
        var directory = Path.GetDirectoryName(_databaseFullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = _databaseFullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
            Pooling = true
        };

        _connectionString = builder.ToString();
    }

    public SqliteStorageOptions Options => _options;
    public string DatabaseFullPath => _databaseFullPath;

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
