using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class WindowsFileAssociationTests
{
    [Fact]
    public void ProtectedFileExtension_IsKeeperOnly()
    {
        Assert.Equal(".KEEPER", WindowsFileAssociation.ProtectedFileExtension);
    }

    [Fact]
    public void IsKeeperFileAssociationRegistered_IsReadOnlyAndDoesNotThrow()
    {
        var exception = Record.Exception(
            () => WindowsFileAssociation.IsKeeperFileAssociationRegistered());

        Assert.Null(exception);
    }

    [Fact]
    public void IsKeeperOpenCommandCurrent_AcceptsTheExactCurrentCommand()
    {
        const string command =
            "\"C:\\Program Files\\Keeper\\Keeper.exe\" --open-file \"%1\"";

        Assert.True(WindowsFileAssociation.IsKeeperOpenCommandCurrent(command, command));
        Assert.True(WindowsFileAssociation.IsKeeperOpenCommandCurrent(command, command.ToLowerInvariant()));
    }

    [Theory]
    [InlineData(
        "\"C:\\Old Location\\Keeper.exe\" --open-file \"%1\"",
        "\"C:\\Current Location\\Keeper.exe\" --open-file \"%1\"")]
    [InlineData(
        "\"C:\\Keeper\\Keeper.exe\"",
        "\"C:\\Keeper\\Keeper.exe\" --open-file \"%1\"")]
    [InlineData("", "\"C:\\Keeper\\Keeper.exe\" --open-file \"%1\"")]
    public void IsKeeperOpenCommandCurrent_RejectsMissingOrStaleCommands(
        string registeredCommand,
        string expectedCommand)
    {
        Assert.False(
            WindowsFileAssociation.IsKeeperOpenCommandCurrent(
                registeredCommand,
                expectedCommand));
    }

    [Fact]
    public void IsLegacyKeeperAssociationRegistered_IsReadOnlyAndDoesNotThrow()
    {
        var exception = Record.Exception(
            () => WindowsFileAssociation.IsLegacyKeeperAssociationRegistered());

        Assert.Null(exception);
    }

    [Fact]
    public void GetDefaultApplication_QueriesKnownWindowsExtensionWithoutThrowing()
    {
        var exception = Record.Exception(
            () => WindowsFileAssociation.GetDefaultApplication(".txt"));

        Assert.Null(exception);
    }

    [Fact]
    public void GetDefaultApplication_DoesNotCrashWhenExtensionHasNoAssociation()
    {
        var extension = ".keeper-test-" + Guid.NewGuid().ToString("N");

        var exception = Record.Exception(
            () => WindowsFileAssociation.GetDefaultApplication(extension));

        Assert.Null(exception);
    }

    [Fact]
    public void GetDefaultApplication_NormalizesExtensionWithoutThrowing()
    {
        var extension = "KEEPER-TEST-" + Guid.NewGuid().ToString("N");

        var exception = Record.Exception(
            () => WindowsFileAssociation.GetDefaultApplication(extension));

        Assert.Null(exception);
    }
}
