using System.Security.Cryptography;

namespace Keeper.Desktop.Services;

public static class PasswordTools
{
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Lower = "abcdefghijkmnopqrstuvwxyz";
    private const string Digits = "23456789";
    private const string Symbols = "!@#$%^&*()-_=+[]{}?";

    public const int MinimumNewPasswordLength = 12;
    public const int MaximumPasswordLength = 1024;
    public const int MaximumExistingPasswordLength = 65_536;

    public static string Generate(int length = 20)
    {
        if (length < MinimumNewPasswordLength || length > MaximumPasswordLength)
        {
            throw new ArgumentOutOfRangeException(
                nameof(length),
                $"Generated passwords must be between {MinimumNewPasswordLength} and {MaximumPasswordLength} characters.");
        }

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

    public static void ValidateNewPassword(string password, string parameterName = "password")
    {
        ValidatePasswordLength(password, MaximumPasswordLength, parameterName);

        if (password.Length < MinimumNewPasswordLength)
        {
            throw new ArgumentException(
                $"Use at least {MinimumNewPasswordLength} characters for a new password.",
                parameterName);
        }
    }

    /// <summary>
    /// Accepts existing passwords of any non-empty length for backward-compatible
    /// decryption/unlocking, while bounding input to avoid excessive KDF work.
    /// </summary>
    public static void ValidateExistingPassword(string password, string parameterName = "password")
    {
        ValidatePasswordLength(password, MaximumExistingPasswordLength, parameterName);
    }

    private static void ValidatePasswordLength(
        string password,
        int maximumLength,
        string parameterName)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("A password is required.", parameterName);

        if (password.Length > maximumLength)
        {
            throw new ArgumentException(
                $"Passwords cannot exceed {maximumLength} characters.",
                parameterName);
        }
    }

    public static string Describe(string password)
    {
        if (string.IsNullOrEmpty(password))
            return "Password strength: not set";

        if (password.Length < MinimumNewPasswordLength)
            return "Password strength: weak — use at least 12 characters";

        var score = 0;
        if (password.Length >= 12) score += 2;
        if (password.Any(char.IsLower) && password.Any(char.IsUpper)) score++;
        if (password.Any(char.IsDigit)) score++;
        if (password.Any(ch => !char.IsLetterOrDigit(ch))) score++;

        return score switch
        {
            <= 2 => "Password strength: fair",
            3 => "Password strength: good",
            _ => "Password strength: strong"
        };
    }
}
