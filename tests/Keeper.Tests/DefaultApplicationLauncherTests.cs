using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class DefaultApplicationLauncherTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "Keeper.DefaultApplicationLauncher.Tests", Guid.NewGuid().ToString("N"));

    public DefaultApplicationLauncherTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void CreateStartInfo_UsesWindowsShellForPackagedAppAndExecutableFileTypes()
    {
        var filePath = Path.Combine(_root, "photo.png");
        File.WriteAllBytes(filePath, new byte[] { 1, 2, 3 });

        var startInfo = DefaultApplicationLauncher.CreateStartInfo(
            DefaultApplicationLauncher.ShellDefaultApplication,
            filePath);

        Assert.Equal(Path.GetFullPath(filePath), startInfo.FileName);
        Assert.True(startInfo.UseShellExecute);
        Assert.Empty(startInfo.ArgumentList);
    }

    [Fact]
    public void CreateStartInfo_PreservesExplicitDesktopApplicationLaunch()
    {
        var filePath = Path.Combine(_root, "document.pdf");
        var applicationPath = Path.Combine(_root, "viewer.exe");
        File.WriteAllText(filePath, "test document");
        File.WriteAllText(applicationPath, "test application");

        var startInfo = DefaultApplicationLauncher.CreateStartInfo(applicationPath, filePath);

        Assert.Equal(Path.GetFullPath(applicationPath), startInfo.FileName);
        Assert.True(startInfo.UseShellExecute);
        Assert.Equal(new[] { Path.GetFullPath(filePath) }, startInfo.ArgumentList);
    }

    [Fact]
    public void IsShellDefaultApplication_RecognizesOnlyThePersistedSentinel()
    {
        Assert.True(DefaultApplicationLauncher.IsShellDefaultApplication(
            DefaultApplicationLauncher.ShellDefaultApplication));
        Assert.False(DefaultApplicationLauncher.IsShellDefaultApplication(string.Empty));
        Assert.False(DefaultApplicationLauncher.IsShellDefaultApplication("C:\\Apps\\Viewer.exe"));
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
