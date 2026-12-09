using PCThinHelper.Core.Configuration;
using PCThinHelper.Core.Data;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class SettingsServiceTests
{
    [Fact]
    public async Task Defaults_AreLoadedFromBuiltInValues()
    {
        using var fixture = new TempDirFixture();
        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var settings = await SettingsService.CreateAsync(store, defaultsJsonPath: null);

        Assert.Equal(90, settings.GetInt("disk_used_alert_percent"));
        Assert.Equal(1_048_576, settings.GetLong("duplicate_min_bytes"));
        Assert.Equal("disk_used", settings.GetString("ratio_denominator"));
        Assert.True(settings.GetBool("browser_cache_enabled"));
    }

    [Fact]
    public async Task JsonTemplate_OverridesBuiltInDefaults()
    {
        using var fixture = new TempDirFixture();
        var jsonPath = Path.Combine(fixture.Root, "appsettings.json");
        await File.WriteAllTextAsync(jsonPath, """{"top_n":"7","ratio_denominator":"parent"}""");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var settings = await SettingsService.CreateAsync(store, jsonPath);

        Assert.Equal(7, settings.GetInt("top_n"));
        Assert.Equal("parent", settings.GetString("ratio_denominator"));
        Assert.Equal(90, settings.GetInt("disk_used_alert_percent"));
    }

    [Fact]
    public async Task UserOverrides_PersistAndWinOverDefaults()
    {
        using var fixture = new TempDirFixture();
        var jsonPath = Path.Combine(fixture.Root, "appsettings.json");
        await File.WriteAllTextAsync(jsonPath, """{"disk_used_alert_percent":"80"}""");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var first = await SettingsService.CreateAsync(store, jsonPath);
        await first.SetAsync("disk_used_alert_percent", "75");

        var second = await SettingsService.CreateAsync(store, jsonPath);
        Assert.Equal(75, second.GetInt("disk_used_alert_percent"));
    }

    [Fact]
    public async Task DeleteAsync_RemovesOverrideAndRestoresDefault()
    {
        using var fixture = new TempDirFixture();
        var jsonPath = Path.Combine(fixture.Root, "appsettings.json");
        await File.WriteAllTextAsync(jsonPath, """{"developer_name":"默认开发者"}""");

        var store = await SqliteStore.InitializeAsync(fixture.DatabasePath);
        var settings = await SettingsService.CreateAsync(store, jsonPath);
        await settings.SetAsync("developer_name", "张三");
        Assert.Equal("张三", settings.GetString("developer_name"));

        await settings.DeleteAsync("developer_name");
        Assert.Equal("默认开发者", settings.GetString("developer_name"));

        var second = await SettingsService.CreateAsync(store, jsonPath);
        Assert.Equal("默认开发者", second.GetString("developer_name"));
    }
}
