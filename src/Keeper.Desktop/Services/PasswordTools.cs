using System.Security.Cryptography;

namespace Keeper.Desktop.Services;

public static class PasswordTools
{
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Lower = "abcdefghijkmnopqrstuvwxyz";
    private const string Digits = "23456789";
    private const string Symbols = "!@#$%^&*()-_=+[]{}?";

    public static string Generate(int length = 20)
    {
        if (length < 12)
            throw new ArgumentOutOfRangeException(nameof(length), "Generated passwords must be at least 12 characters.");

        var groups = new[] { Upper, Lower, Digits, Symbols };
        var all = string.Concat(groups);
        var chars = new char[length];

        for (var i = 0; i < groups.Length; i++)
            chars[i] = groups[i][RandomNumberGenerator.GetInt32(groups[i].Length)];

        for (var i = groups.Length; i < length; i++)
            chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];

        for (var i = chars.Length - 1; i > 0; i--)
        {
            var j = RandomNumberGenerator.GetInt32(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }

        return new string(chars);
    }

    public static string Describe(string password)
    {
        if (string.IsNullOrEmpty(password))
            return "Password strength: not set";

        var score = 0;
        if (password.Length >= 8) score++;
        if (password.Length >= 12) score++;
        if (password.Any(char.IsLower) && password.Any(char.IsUpper)) score++;
        if (password.Any(char.IsDigit)) score++;
        if (password.Any(ch => !char.IsLetterOrDigit(ch))) score++;

        return score switch
        {
            <= 1 => "Password strength: weak",
            2 => "Password strength: fair",
            3 => "Password strength: good",
            _ => "Password strength: strong"
        };
    }
}
