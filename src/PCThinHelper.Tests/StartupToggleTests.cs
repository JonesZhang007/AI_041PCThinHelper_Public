using PCThinHelper.Core.Startup;
using Xunit;

namespace PCThinHelper.Tests;

public class StartupToggleTests
{
    private static StartupItem Item(string source, string name = "quark", string? path = @"D:\app\quark.exe") =>
        new(name, $"\"{path}\" --launch-from=loginitem", source, path, "Vendor", null, true);

    [Theory]
    [InlineData(@"HKCU\Software\Microsoft\Windows\CurrentVersion\Run")]
    [InlineData("用户启动文件夹")]
    public void CanDisable_AllowsCurrentUserSources(string source)
    {
        var verdict = new StartupToggleService().CanDisable(Item(source));
        Assert.True(verdict.Allowed, verdict.Reason);
    }

    [Theory]
    [InlineData(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run")]
    [InlineData("公共启动文件夹")]
    public void CanDisable_BlocksMachineWideSources(string source)
    {
        var verdict = new StartupToggleService().CanDisable(Item(source));
        Assert.False(verdict.Allowed);
        Assert.Contains("所有用户", verdict.Reason);
    }

    [Fact]
    public void CanDisable_BlocksCriticalProcess()
    {
        var verdict = new StartupToggleService().CanDisable(Item(
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            "explorer",
            @"C:\Windows\explorer.exe"));
        Assert.False(verdict.Allowed);
    }

    [Fact]
    public void CanDisable_BlocksWindowsDirectoryProgram()
    {
        var verdict = new StartupToggleService().CanDisable(Item(
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            "sysapp",
            @"C:\Windows\System32\sysapp.exe"));
        Assert.False(verdict.Allowed);
    }

    [Fact]
    public void CanDisable_BlocksRunOnce()
    {
        var verdict = new StartupToggleService().CanDisable(Item(
            @"HKCU\Software\Microsoft\Windows\CurrentVersion\RunOnce"));
        Assert.False(verdict.Allowed);
        Assert.Contains("RunOnce", verdict.Reason);
    }

    [Fact]
    public void Backup_RoundTripsThroughJson()
    {
        var backup = new StartupBackup(
            "abc123", "quark", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run",
            "\"D:\\app\\quark.exe\" --launch-from=loginitem", @"D:\app\quark.exe",
            "registry", "HKCU", @"Software\Microsoft\Windows\CurrentVersion\Run", "quark", "String",
            null, DateTimeOffset.UtcNow);

        var json = StartupToggleService.Serialize(new[] { backup });
        var restored = StartupToggleService.Deserialize(json);

        var single = Assert.Single(restored);
        Assert.Equal(backup.Id, single.Id);
        Assert.Equal(backup.Name, single.Name);
        Assert.Equal(backup.Command, single.Command);
        Assert.Equal(backup.RegistryValueName, single.RegistryValueName);
    }

    [Fact]
    public void Backup_Deserialize_ToleratesBrokenJson()
    {
        Assert.Empty(StartupToggleService.Deserialize("not json"));
        Assert.Empty(StartupToggleService.Deserialize(null));
    }

    [Fact]
    public void MakeId_IsStableAndDistinguishesItems()
    {
        var a = StartupToggleService.MakeId("src", "quark", "cmd");
        var b = StartupToggleService.MakeId("src", "quark", "cmd");
        var c = StartupToggleService.MakeId("src", "other", "cmd");

        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(16, a.Length);
    }

    [Fact]
    public void ToDisabledItem_MarksDescription()
    {
        var backup = new StartupBackup(
            "id", "quark", "用户启动文件夹", "cmd", @"D:\app\quark.exe",
            "folder", null, null, null, null, @"D:\app\quark.exe", DateTimeOffset.UtcNow);

        var item = StartupToggleService.ToDisabledItem(backup);
        Assert.False(item.Exists);
        Assert.Contains("已禁用", item.Description);
    }
}
