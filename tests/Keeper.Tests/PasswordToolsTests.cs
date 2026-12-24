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
    public void Generate_RejectsLengthsBelowTwelve()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => PasswordTools.Generate(11));
    }

    [Theory]
    [InlineData("", "Password strength: not set")]
    [InlineData("abc", "Password strength: weak")]
    [InlineData("Abcdefgh", "Password strength: fair")]
    [InlineData("Abcdef12", "Password strength: good")]
    [InlineData("Abcdefgh1!yz", "Password strength: strong")]
    public void Describe_ReturnsExpectedStrength(string password, string expected)
    {
        Assert.Equal(expected, PasswordTools.Describe(password));
    }
}