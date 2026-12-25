using System.Security.Cryptography;
using System.Text.Json;
using Xunit;
using Keeper.Desktop.Services;

namespace Keeper.Tests;

public sealed class TextTransformServiceTests
{
    [Theory]
    [InlineData("Base64", "Hello, KEEPER!")]
    [InlineData("URL", "Hello world / سلام")]
    [InlineData("Hex", "Text with symbols: !?")]
    [InlineData("Base32", "Hello, KEEPER!")]
    [InlineData("Base58", "Hello, KEEPER!")]
    [InlineData("HTML", "<title>سلام & welcome</title>")]
    [InlineData("Binary", "Hello, world!")]
    [InlineData("ROT13", "Hello, World!")]
    [InlineData("JSON Escape", "Line one\n\"quoted\" — سلام")]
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
    public void Rot13_matches_expected_output()
    {
        Assert.Equal("Uryyb, Jbeyq!", TextTransformService.Encode("Hello, World!", "ROT13"));
    }

    [Fact]
    public void Jwt_round_trip_verifies_hs256_signature()
    {
        const string json = "{\"role\":\"reader\",\"name\":\"سلام\"}";
        string token = TextTransformService.Encode(json, "JWT", "correct horse battery staple");

        TextTransformResult decoded =
            TextTransformService.Decode(token, "JWT", "correct horse battery staple");

        Assert.True(decoded.JwtSignatureChecked);
        Assert.True(decoded.JwtSignatureValid);

        using JsonDocument document = JsonDocument.Parse(decoded.Output);
        Assert.Equal("reader", document.RootElement.GetProperty("payload").GetProperty("role").GetString());
    }

    [Fact]
    public void Jwt_wrong_secret_is_reported_as_invalid()
    {
        string token = TextTransformService.Encode("{\"role\":\"reader\"}", "JWT", "right-secret");

        TextTransformResult decoded = TextTransformService.Decode(token, "JWT", "wrong-secret");

        Assert.True(decoded.JwtSignatureChecked);
        Assert.False(decoded.JwtSignatureValid);
        using JsonDocument document = JsonDocument.Parse(decoded.Output);
        Assert.False(document.RootElement.GetProperty("signatureVerified").GetBoolean());
    }

    [Fact]
    public void Jwt_without_secret_decodes_but_does_not_claim_verification()
    {
        string token = TextTransformService.Encode("{\"role\":\"reader\"}", "JWT", "secret");

        TextTransformResult decoded = TextTransformService.Decode(token, "JWT");

        Assert.False(decoded.JwtSignatureChecked);
        Assert.False(decoded.JwtSignatureValid);
        using JsonDocument document = JsonDocument.Parse(decoded.Output);
        Assert.False(document.RootElement.TryGetProperty("signatureVerified", out _));
    }

    [Fact]
    public void Jwt_requires_json_object_and_secret()
    {
        Assert.Throws<ArgumentException>(() => TextTransformService.Encode("{\"role\":1}", "JWT"));
        Assert.Throws<InvalidOperationException>(() => TextTransformService.Encode("[1,2,3]", "JWT", "secret"));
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
        string first = TextTransformService.Encode(original, "AES-256-GCM", "password");
        string second = TextTransformService.Encode(original, "AES-256-GCM", "password");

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
        string encrypted = TextTransformService.Encode("secret text", "AES-256-GCM", "password");
        byte[] package = Convert.FromBase64String(encrypted);
        package[^1] ^= 0x01;
        string tampered = Convert.ToBase64String(package);

        Assert.ThrowsAny<CryptographicException>(
            () => TextTransformService.Decode(tampered, "AES-256-GCM", "password"));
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

    [Fact]
    public void Base58_rejects_ambiguous_invalid_characters()
    {
        Assert.Throws<FormatException>(() => TextTransformService.Decode("10", "Base58"));
    }

    [Fact]
    public void Unsupported_format_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TextTransformService.Encode("test", "unknown"));
    }
}
