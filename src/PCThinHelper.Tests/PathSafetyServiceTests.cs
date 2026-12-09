using PCThinHelper.Core.Cleanup;
using Xunit;

namespace PCThinHelper.Tests;

public sealed class PathSafetyServiceTests
{
    private static readonly string WindowsRoot =
        Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";

    [Fact]
    public void Normalize_TrimsTrailingSeparator()
    {
        var service = new PathSafetyService();

        var normalized = service.Normalize(Path.Combine(WindowsRoot, "Temp") + Path.DirectorySeparatorChar);

        Assert.Equal(Path.Combine(WindowsRoot, "Temp"), normalized);
    }

    [Fact]
    public void ProtectedRoot_IsProtected()
    {
        var service = new PathSafetyService();

        Assert.True(service.IsProtected(WindowsRoot));
        Assert.True(service.IsProtected(Path.Combine(WindowsRoot, "System32", "drivers")));
    }

    [Fact]
    public void PrefixSpoofedPath_IsNotProtected()
    {
        var service = new PathSafetyService();
        var evil = WindowsRoot + "Evil";

        Assert.False(service.IsProtected(evil));
    }

    [Fact]
    public void AllowlistedTempLeaf_IsNotProtectedAndIsAllowedJunkTarget()
    {
        var service = new PathSafetyService();
        var tempFile = Path.Combine(WindowsRoot, "Temp", "probe.tmp");

        Assert.False(service.IsProtected(tempFile));
        Assert.True(service.IsAllowedJunkTarget(tempFile));
    }

    [Fact]
    public void UnknownTempPath_IsNotProtected()
    {
        using var fixture = new TempDirFixture();
        var service = new PathSafetyService();

        Assert.False(service.IsProtected(fixture.Root));
    }
}
