using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Data.Sqlite;
using PCThinHelper.Core.Data;

namespace PCThinHelper.Core.Configuration;

/// <summary>
/// 配置优先级：SQLite 用户覆盖 > appsettings.json 默认 > 代码内置默认。
/// </summary>
public sealed class SettingsService
{
    private readonly SqliteStore _store;
    private readonly IReadOnlyDictionary<string, string> _defaults;
    private readonly ConcurrentDictionary<string, string> _values;

    private SettingsService(SqliteStore store, IDictionary<string, string> defaults)
    {
        _store = store;
        _defaults = new Dictionary<string, string>(defaults, StringComparer.OrdinalIgnoreCase);
        _values = new ConcurrentDictionary<string, string>(defaults, StringComparer.OrdinalIgnoreCase);
    }

    public static async Task<SettingsService> CreateAsync(
        SqliteStore store,
        string? defaultsJsonPath = null)
    {
        var defaults = SettingsDefaults.Load(defaultsJsonPath);
        var service = new SettingsService(store, defaults);
        await service.ReloadAsync().ConfigureAwait(false);
        return service;
    }

    public async Task ReloadAsync()
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT key, value FROM settings;";
        using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            _values[reader.GetString(0)] = reader.GetString(1);
        }
    }

    public string GetString(string key, string? fallback = null)
    {
        if (_values.TryGetValue(key, out var value))
        {
            return value;
        }

        return fallback ?? string.Empty;
    }

    public int GetInt(string key, int fallback = 0)
    {
        return int.TryParse(GetString(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }

    public long GetLong(string key, long fallback = 0)
    {
        return long.TryParse(GetString(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }

    public double GetDouble(string key, double fallback = 0)
    {
        return double.TryParse(GetString(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    }

    public bool GetBool(string key, bool fallback = false)
    {
        return bool.TryParse(GetString(key), out var value) ? value : fallback;
    }

    public async Task SetAsync(string key, string value)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO settings(key, value, updated_at)
            VALUES ($key, $value, $now)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", value);
        command.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        _values[key] = value;
    }

    /// <summary>删除用户覆盖值，让它回退到 appsettings.json / 内置默认。</summary>
    public async Task DeleteAsync(string key)
    {
        using var connection = _store.CreateConnection();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM settings WHERE key = $key;";
        command.Parameters.AddWithValue("$key", key);
        await command.ExecuteNonQueryAsync().ConfigureAwait(false);
        if (_defaults.TryGetValue(key, out var defaultValue))
        {
            _values[key] = defaultValue;
        }
        else
        {
            _values.TryRemove(key, out _);
        }
    }
}
