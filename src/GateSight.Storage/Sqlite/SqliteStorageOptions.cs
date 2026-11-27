namespace GateSight.Storage.Sqlite;

public sealed record SqliteStorageOptions
{
    public string DatabasePath { get; init; } = "data/gatesight-edge.db";
    public int BusyTimeoutMs { get; init; } = 3000;
    public int CacheSizeKb { get; init; } = 16000;
}
