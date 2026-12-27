using System.Text;
using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class AppLockServiceTests
{
    [Fact]
    public void NewStore_HasNoPasswordAndReminderIsNotShown()
    {
        using var directory = new TemporaryDirectory();
        var service = new AppLockService(directory.Path);

        Assert.False(service.HasPassword);
        Assert.False(service.HasDismissedReminder);
    }

    [Fact]
    public void SetPassword_StoresVerifierAndCanVerifyAcrossInstances()
    {
        using var directory = new TemporaryDirectory();
        var service = new AppLockService(directory.Path);

        service.SetPassword("A-strong-master-password-42");

        Assert.True(service.HasPassword);
        Assert.True(service.VerifyPassword("A-strong-master-password-42"));
        Assert.False(service.VerifyPassword("incorrect-password"));

        var reopened = new AppLockService(directory.Path);
        Assert.True(reopened.HasPassword);
        Assert.True(reopened.VerifyPassword("A-strong-master-password-42"));
    }

    [Fact]
    public void IncorrectAttempts_DoNotDisableLaterCorrectUnlock()
    {
        using var directory = new TemporaryDirectory();
        var service = new AppLockService(directory.Path);
        service.SetPassword("A-strong-master-password-42");

        for (int attempt = 0; attempt < 4; attempt++)
            Assert.False(service.VerifyPassword("wrong-password"));

        Assert.True(service.VerifyPassword("A-strong-master-password-42"));
    }

    [Fact]
    public void ChangePassword_RequiresCurrentPasswordAndPersistsReplacement()
    {
        using var directory = new TemporaryDirectory();
        var service = new AppLockService(directory.Path);
        service.SetPassword("Original-master-password-42");

        Assert.False(service.ChangePassword("incorrect-current-password", "Replacement-password-73"));
        Assert.True(service.VerifyPassword("Original-master-password-42"));

        Assert.True(service.ChangePassword(
            "Original-master-password-42",
            "Replacement-password-73"));

        Assert.False(service.VerifyPassword("Original-master-password-42"));
        Assert.True(service.VerifyPassword("Replacement-password-73"));
        Assert.True(new AppLockService(directory.Path).VerifyPassword("Replacement-password-73"));
    }

    [Fact]
    public void RemovePassword_RequiresCurrentPasswordAndRestoresSetupReminder()
    {
        using var directory = new TemporaryDirectory();
        var service = new AppLockService(directory.Path);
        service.SetPassword("Original-master-password-42");

        Assert.False(service.RemovePassword("incorrect-current-password"));
        Assert.True(service.HasPassword);

        Assert.True(service.RemovePassword("Original-master-password-42"));
        Assert.False(service.HasPassword);
        Assert.False(service.HasDismissedReminder);

        var reopened = new AppLockService(directory.Path);
        Assert.False(reopened.HasPassword);
        Assert.False(reopened.HasDismissedReminder);
    }

    [Fact]
    public void SetPassword_CannotSilentlyReplaceAnExistingMasterPassword()
    {
        using var directory = new TemporaryDirectory();
        var service = new AppLockService(directory.Path);
        service.SetPassword("Original-master-password-42");

        Assert.Throws<InvalidOperationException>(() =>
            service.SetPassword("Replacement-password-73"));
        Assert.True(service.VerifyPassword("Original-master-password-42"));
    }

    [Fact]
    public void ReminderDismissal_IsPersistedAcrossInstances()
    {
        using var directory = new TemporaryDirectory();
        var service = new AppLockService(directory.Path);

        service.MarkReminderDismissed();

        var reopened = new AppLockService(directory.Path);
        Assert.True(reopened.HasDismissedReminder);
        reopened.MarkReminderDismissed();
        Assert.True(new AppLockService(directory.Path).HasDismissedReminder);
    }

    [Fact]
    public void LegacyReminderShownFlag_DoesNotCountAsUserDismissal()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllText(
            Path.Combine(directory.Path, "app-lock.json"),
            """{"Version":1,"HasShownReminder":true}""",
            Encoding.UTF8);

        var service = new AppLockService(directory.Path);

        Assert.False(service.HasPassword);
        Assert.False(service.HasDismissedReminder);
    }

    [Fact]
    public void CorruptedState_FailsClosedInsteadOfTreatingPasswordAsUnset()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllText(
            Path.Combine(directory.Path, "app-lock.json"),
            "{ invalid json",
            Encoding.UTF8);

        Assert.Throws<InvalidDataException>(() => new AppLockService(directory.Path));
    }

    [Fact]
    public void SetPassword_RequiresAtLeastTwelveCharacters()
    {
        using var directory = new TemporaryDirectory();
        var service = new AppLockService(directory.Path);

        Assert.Throws<ArgumentException>(() => service.SetPassword("too-short"));
        Assert.False(service.HasPassword);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "Keeper.AppLock.Tests",
            Guid.NewGuid().ToString("N"));

        public TemporaryDirectory() => Directory.CreateDirectory(Path);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
