using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace CodexUsageMonitor;

internal sealed class UsageCache : IDisposable
{
    private readonly SqliteConnection _connection;

    public UsageCache(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString());
        _connection.Open();
        using var command = _connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=NORMAL;
            CREATE TABLE IF NOT EXISTS file_cache (
                path TEXT PRIMARY KEY,
                length INTEGER NOT NULL,
                last_write_ticks INTEGER NOT NULL,
                byte_offset INTEGER NOT NULL,
                payload TEXT NOT NULL,
                indexed_at TEXT NOT NULL
            );
            """;
        command.ExecuteNonQuery();
    }

    public FileParseResult? TryGet(FileInfo file)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "SELECT payload FROM file_cache WHERE path=$path AND length=$length AND last_write_ticks=$ticks";
        command.Parameters.AddWithValue("$path", file.FullName);
        command.Parameters.AddWithValue("$length", file.Length);
        command.Parameters.AddWithValue("$ticks", file.LastWriteTimeUtc.Ticks);
        var value = command.ExecuteScalar() as string;
        return value is null ? null : JsonSerializer.Deserialize<FileParseResult>(value, JsonDefaults.Compact);
    }

    public void Put(FileInfo file, FileParseResult result)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = """
            INSERT INTO file_cache(path,length,last_write_ticks,byte_offset,payload,indexed_at)
            VALUES($path,$length,$ticks,$offset,$payload,$indexed)
            ON CONFLICT(path) DO UPDATE SET
                length=excluded.length,
                last_write_ticks=excluded.last_write_ticks,
                byte_offset=excluded.byte_offset,
                payload=excluded.payload,
                indexed_at=excluded.indexed_at
            """;
        command.Parameters.AddWithValue("$path", file.FullName);
        command.Parameters.AddWithValue("$length", file.Length);
        command.Parameters.AddWithValue("$ticks", file.LastWriteTimeUtc.Ticks);
        command.Parameters.AddWithValue("$offset", file.Length);
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(result, JsonDefaults.Compact));
        command.Parameters.AddWithValue("$indexed", DateTimeOffset.UtcNow.ToString("O"));
        command.ExecuteNonQuery();
    }

    public void Clear()
    {
        using var command = _connection.CreateCommand();
        command.CommandText = "DELETE FROM file_cache";
        command.ExecuteNonQuery();
    }

    public void Dispose() => _connection.Dispose();
}
