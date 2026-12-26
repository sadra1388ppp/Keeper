using System.Security.Cryptography;
using Xunit;
using Keeper.Desktop.Services;

namespace Keeper.Tests;

public sealed class TextTransformServiceTests
{
    [Theory]
    [InlineData("Base64", "Hello, KEEPER!")]
    [InlineData("Hex", "Text with symbols: !?")]
    [InlineData("Base32", "Hello, KEEPER!")]
    [InlineData("Base58", "Hello, KEEPER!")]
    [InlineData("Binary", "Hello, world!")]
    public void Text_formats_round_trip(string format, string original)
    {
        string encoded = TextTransformService.Encode(original, format);
        TextTransformResult decoded = TextTransformService.Decode(encoded, format);

        Assert.Equal(original, decoded.Output);
    }

    [Fact]
    public void Base64_encoding_matches_Zyven_output()
    {
        Assert.Equal("SGVsbG8=", TextTransformService.Encode("Hello", "Base64"));
    }

    [Fact]
    public void Hex_encoding_matches_Zyven_output()
    {
        Assert.Equal("4869", TextTransformService.Encode("Hi", "Hex"));
    }

    [Fact]
    public void Base32_encoding_matches_RFC4648_example()
    {
        Assert.Equal("JBSWY3DP", TextTransformService.Encode("Hello", "Base32"));
    }

    [Fact]
    public void Binary_encoding_matches_expected_byte_groups()
    {
        Assert.Equal("01001000 01101001", TextTransformService.Encode("Hi", "Binary"));
    }

    [Fact]
    public void Aes256Gcm_encrypts_and_decrypts_unicode_text()
    {
        const string original = "KEEPER secure text — سلام 🌱";
        string encrypted = TextTransformService.Encode(original, "AES-256-GCM", "a strong password");

        TextTransformResult decrypted =
            TextTransformService.Decode(encrypted, "AES-256-GCM", "a strong password");

        Assert.NotEqual(original, encrypted);
        Assert.Equal(original, decrypted.Output);
    }

    [Fact]
    public void Aes256Gcm_uses_random_salt_and_nonce()
    {
        const string original = "same input";
        string first = TextTransformService.Encode(original, "AES-256-GCM", "secure-test-password");
        string second = TextTransformService.Encode(original, "AES-256-GCM", "secure-test-password");

        Assert.NotEqual(first, second);
    }

    [Fact]
    public void Aes256Gcm_rejects_wrong_password()
    {
        string encrypted = TextTransformService.Encode("secret text", "AES-256-GCM", "right-password");

        Assert.ThrowsAny<CryptographicException>(
            () => TextTransformService.Decode(encrypted, "AES-256-GCM", "wrong-password"));
    }

    [Fact]
    public void Aes256Gcm_detects_tampering()
    {
        string encrypted = TextTransformService.Encode("secret text", "AES-256-GCM", "secure-test-password");
        byte[] package = Convert.FromBase64String(encrypted);
        package[^1] ^= 0x01;
        string tampered = Convert.ToBase64String(package);

        Assert.ThrowsAny<CryptographicException>(
            () => TextTransformService.Decode(tampered, "AES-256-GCM", "secure-test-password"));
    }

    [Fact]
    public void Aes256Gcm_rejects_short_new_passwords()
    {
        Assert.Throws<ArgumentException>(() =>
            TextTransformService.Encode("new text", "AES-256-GCM", "1234"));
    }

    [Fact]
    public void Aes256Gcm_keeps_legacy_short_password_decryption_compatible()
    {
        const string legacyCiphertext =
            "S1RYMTjXr63okFS8I8ONmh03Dj9n97O7iyS3IpdlqrKjmGTCgyUzhld4nnCSqoV00JIAzmwBGE4=";

        Assert.Equal(
            "I Love U",
            TextTransformService.Decode(legacyCiphertext, "AES-256-GCM", "1234").Output);
    }

    [Fact]
    public void Aes256Gcm_requires_password()
    {
        Assert.Throws<ArgumentException>(() => TextTransformService.Encode("text", "AES-256-GCM"));
        Assert.Throws<ArgumentException>(() => TextTransformService.Decode("not-a-package", "AES-256-GCM"));
    }

    [Fact]
    public void Binary_rejects_invalid_input()
    {
        Assert.Throws<FormatException>(() => TextTransformService.Decode("0102", "Binary"));
    }

    [Theory]
    [InlineData("JBSWY3DP", "Hello")]
    [InlineData("JBSW-Y3DP", "Hello")]
    [InlineData("IE======", "A")]
    public void Base32_accepts_valid_padded_unpadded_and_grouped_input(string encoded, string expected)
    {
        Assert.Equal(expected, TextTransformService.Decode(encoded, "Base32").Output);
    }

    [Theory]
    [InlineData("AB======")]
    [InlineData("JBS= WY3D")]
    [InlineData("JBSWY3D")]
    [InlineData("JBSWY3DP===")]
    public void Base32_rejects_invalid_padding_length_or_unused_bits(string encoded)
    {
        Assert.Throws<FormatException>(() => TextTransformService.Decode(encoded, "Base32"));
    }

    [Fact]
    public void Base58_rejects_ambiguous_invalid_characters()
    {
        Assert.Throws<FormatException>(() => TextTransformService.Decode("10", "Base58"));
    }

    [Fact]
    public void Only_requested_text_formats_are_available()
    {
        Assert.Equal(
            new[] { "Base64", "Hex", "Base32", "Base58", "Binary", "AES-256-GCM" },
            TextTransformService.Formats);
    }

    [Theory]
    [InlineData("URL")]
    [InlineData("HTML")]
    [InlineData("ROT13")]
    [InlineData("JSON Escape")]
    [InlineData("JWT")]
    public void Removed_formats_are_rejected(string format)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TextTransformService.Encode("test", format));
        Assert.Throws<ArgumentOutOfRangeException>(() => TextTransformService.Decode("test", format));
    }

    [Fact]
    public void Unsupported_format_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TextTransformService.Encode("test", "unknown"));
    }
}
