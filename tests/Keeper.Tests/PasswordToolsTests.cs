using Keeper.Desktop.Services;
using Xunit;

namespace Keeper.Tests;

public sealed class PasswordToolsTests
{
    [Theory]
    [InlineData(12)]
    [InlineData(20)]
    [InlineData(32)]
    public void Generate_ReturnsRequestedLengthAndAllCharacterGroups(int length)
    {
        var password = PasswordTools.Generate(length);

        Assert.Equal(length, password.Length);
        Assert.Contains(password, char.IsUpper);
        Assert.Contains(password, char.IsLower);
        Assert.Contains(password, char.IsDigit);
        Assert.Contains(password, character => !char.IsLetterOrDigit(character));
    }

    [Fact]
    public void ValidateNewPassword_RequiresAtLeastTwelveCharacters()
    {
        Assert.Throws<ArgumentException>(() => PasswordTools.ValidateNewPassword("short"));
        PasswordTools.ValidateNewPassword("long-enough-password");
    }

    [Fact]
    public void ValidateExistingPassword_AllowsLegacyLengthsButBoundsInputLength()
    {
        PasswordTools.ValidateExistingPassword("1234");
        PasswordTools.ValidateExistingPassword(new string('x', PasswordTools.MaximumPasswordLength + 1));
        Assert.Throws<ArgumentException>(() =>
            PasswordTools.ValidateExistingPassword(new string('x', PasswordTools.MaximumExistingPasswordLength + 1)));
        Assert.Throws<ArgumentException>(() =>
            PasswordTools.ValidateNewPassword(new string('x', PasswordTools.MaximumPasswordLength + 1)));
    }

    [Fact]
    public void Generate_RejectsLengthsBelowTwelve()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PasswordTools.Generate(11));
    }

    [Theory]
    [InlineData("", "Password strength: not set")]
    [InlineData("abc", "Password strength: weak — use at least 12 characters")]
    [InlineData("Abcdefgh", "Password strength: weak — use at least 12 characters")]
    [InlineData("Abcdef12", "Password strength: weak — use at least 12 characters")]
    [InlineData("Abcdefgh1!yz", "Password strength: strong")]
    public void Describe_ReturnsExpectedStrength(string password, string expected)
    {
        Assert.Equal(expected, PasswordTools.Describe(password));
    }
}