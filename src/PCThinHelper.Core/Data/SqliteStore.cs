using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Configuration;

namespace PCThinHelper.Core.Data;

/// <summary>
/// SQLite 访问基座：幂等迁移、WAL、短连接。所有写操作由调用方使用短事务。
/// </summary>
public sealed class SqliteStore
{
    private static readonly string[] MigrationResources =
    {
        "PCThinHelper.Core.Data.Migrations.001_init.sql",
        "PCThinHelper.Core.Data.Migrations.002_file_hashes.sql",
        "PCThinHelper.Core.Data.Migrations.003_scan_snapshots.sql"
    };

    public string DatabasePath { get; }

    public string ConnectionString { get; }

    public SqliteStore(string? databasePath = null)
    {
        DatabasePath = databasePath ?? AppPaths.DatabasePath;
        var directory = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        ConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = true,
            DefaultTimeout = 30
        }.ToString();
    }

    public static async Task<SqliteStore> InitializeAsync(string? databasePath = null)
    {
        SQLitePCL.Batteries_V2.Init();
        var store = new SqliteStore(databasePath);
        await store.InitializeSchemaAsync().ConfigureAwait(false);
        return store;
    }

    public SqliteConnection CreateConnection()
    {
        var connection = new SqliteConnection(ConnectionString);
        connection.Open();
        return connection;
    }

    public async Task<string> GetSchemaVersionAsync()
    {
        using var connection = CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT value FROM meta WHERE key = 'schema_version';";
        var value = await command.ExecuteScalarAsync().ConfigureAwait(false);
        return value?.ToString() ?? string.Empty;
    }

    private async Task InitializeSchemaAsync()
    {
        using var connection = CreateConnection();

        foreach (var pragma in new[]
                 {
                     "PRAGMA journal_mode=WAL;",
                     "PRAGMA foreign_keys=ON;",
                     "PRAGMA busy_timeout=5000;"
                 })
        {
            using var pragmaCommand = connection.CreateCommand();
            pragmaCommand.CommandText = pragma;
            await pragmaCommand.ExecuteNonQueryAsync().ConfigureAwait(false);
        }

        foreach (var resource in MigrationResources)
        {
            using var command = connection.CreateCommand();
            command.CommandText = ReadMigrationSql(resource);
            await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
    }

    private static string ReadMigrationSql(string resource)
    {
        using var stream = typeof(SqliteStore).Assembly.GetManifestResourceStream(resource)
                           ?? throw new InvalidOperationException($"找不到嵌入的迁移脚本：{resource}");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
