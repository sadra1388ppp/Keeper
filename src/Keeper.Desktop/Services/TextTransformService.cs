using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Keeper.Desktop.Services;

public sealed record TextTransformResult(
    string Output,
    bool JwtSignatureChecked = false,
    bool JwtSignatureValid = false);

public static class TextTransformService
{
    private const string Base58Alphabet = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz";
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const int Pbkdf2Iterations = 600_000;
    private const int SaltSizeBytes = 16;
    private const int NonceSizeBytes = 12;
    private const int TagSizeBytes = 16;
    private const int KeySizeBytes = 32;
    private static readonly byte[] AesPackageMagic = Encoding.ASCII.GetBytes("KTX1");

    public static IReadOnlyList<string> Formats { get; } =
    [
        "Base64", "URL", "Hex", "Base32", "Base58", "HTML",
        "Binary", "ROT13", "JSON Escape", "JWT", "AES-256-GCM"
    ];

    public static string GetHint(string format) => format switch
    {
        "Base64" => "Plain text to encode, or Base64 to decode.",
        "URL" => "Plain text to encode, or URL-encoded text to decode.",
        "Hex" => "Plain text to encode, or hexadecimal bytes to decode.",
        "Base32" => "Plain text to encode, or Base32 to decode.",
        "Base58" => "Plain text to encode, or Base58 to decode.",
        "HTML" => "Text to encode as HTML entities, or HTML entities to decode.",
        "Binary" => "Text to encode, or groups of 8 binary digits to decode.",
        "ROT13" => "Rotate English letters by 13 places. Applying it again reverses it.",
        "JSON Escape" => "Text to escape for a JSON string, or an escaped JSON string to decode.",
        "JWT" => "Create an HS256-signed JWT from a JSON object, or decode and optionally verify a token.",
        "AES-256-GCM" => "Real authenticated text encryption. Use the same password to decrypt the result.",
        _ => "Enter text to convert."
    };

    public static bool RequiresSecret(string format) =>
        format is "JWT" or "AES-256-GCM";

    public static string GetSecretLabel(string format) =>
        format == "AES-256-GCM" ? "ENCRYPTION PASSWORD" : "JWT SECRET";

    public static string GetSecretHint(string format) =>
        format == "AES-256-GCM"
            ? "Use a strong password and keep it safe. KEEPER does not store or recover it."
            : "JWT uses HS256 signing. Leaving this empty decodes without verifying the signature.";

    public static string Encode(string input, string format, string secret = "") =>
        format switch
        {
            "Base64" => Convert.ToBase64String(Encoding.UTF8.GetBytes(input)),
            "URL" => Uri.EscapeDataString(input),
            "Hex" => Convert.ToHexString(Encoding.UTF8.GetBytes(input)),
            "Base32" => EncodeBase32(Encoding.UTF8.GetBytes(input)),
            "Base58" => EncodeBase58(Encoding.UTF8.GetBytes(input)),
            "HTML" => WebUtility.HtmlEncode(input),
            "Binary" => EncodeBinary(Encoding.UTF8.GetBytes(input)),
            "ROT13" => Rot13(input),
            "JSON Escape" => JsonSerializer.Serialize(input)[1..^1],
            "JWT" => EncodeJwt(input, secret),
            "AES-256-GCM" => EncryptText(input, secret),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported format.")
        };

    public static TextTransformResult Decode(string input, string format, string secret = "")
    {
        if (format == "JWT")
            return DecodeJwt(input, secret);

        string output = format switch
        {
            "Base64" => Encoding.UTF8.GetString(Convert.FromBase64String(input)),
            "URL" => Uri.UnescapeDataString(input),
            "Hex" => Encoding.UTF8.GetString(Convert.FromHexString(input)),
            "Base32" => Encoding.UTF8.GetString(DecodeBase32(input)),
            "Base58" => Encoding.UTF8.GetString(DecodeBase58(input)),
            "HTML" => WebUtility.HtmlDecode(input),
            "Binary" => Encoding.UTF8.GetString(DecodeBinary(input)),
            "ROT13" => Rot13(input),
            "JSON Escape" => JsonSerializer.Deserialize<string>("\"" + input + "\"") ?? string.Empty,
            "AES-256-GCM" => DecryptText(input, secret),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported format.")
        };

        return new TextTransformResult(output);
    }

    private static string EncryptText(string plaintext, string password)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("An encryption password is required.", nameof(password));

        byte[] plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        byte[] ciphertext = new byte[plaintextBytes.Length];
        byte[] tag = new byte[TagSizeBytes];
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(
            passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, KeySizeBytes);

        try
        {
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Encrypt(nonce, plaintextBytes, ciphertext, tag, AesPackageMagic);

            byte[] package = new byte[
                AesPackageMagic.Length + salt.Length + nonce.Length + tag.Length + ciphertext.Length];

            int offset = 0;
            Buffer.BlockCopy(AesPackageMagic, 0, package, offset, AesPackageMagic.Length);
            offset += AesPackageMagic.Length;
            Buffer.BlockCopy(salt, 0, package, offset, salt.Length);
            offset += salt.Length;
            Buffer.BlockCopy(nonce, 0, package, offset, nonce.Length);
            offset += nonce.Length;
            Buffer.BlockCopy(tag, 0, package, offset, tag.Length);
            offset += tag.Length;
            Buffer.BlockCopy(ciphertext, 0, package, offset, ciphertext.Length);

            return Convert.ToBase64String(package);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(plaintextBytes);
        }
    }

    private static string DecryptText(string encodedPackage, string password)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("The encryption password is required.", nameof(password));

        byte[] package = Convert.FromBase64String(encodedPackage);
        int headerLength = AesPackageMagic.Length + SaltSizeBytes + NonceSizeBytes + TagSizeBytes;

        if (package.Length < headerLength ||
            !package.AsSpan(0, AesPackageMagic.Length).SequenceEqual(AesPackageMagic))
        {
            throw new FormatException("This is not a supported KEEPER encrypted text package.");
        }

        int offset = AesPackageMagic.Length;
        byte[] salt = package.AsSpan(offset, SaltSizeBytes).ToArray();
        offset += SaltSizeBytes;
        byte[] nonce = package.AsSpan(offset, NonceSizeBytes).ToArray();
        offset += NonceSizeBytes;
        byte[] tag = package.AsSpan(offset, TagSizeBytes).ToArray();
        offset += TagSizeBytes;
        byte[] ciphertext = package.AsSpan(offset).ToArray();
        byte[] plaintext = new byte[ciphertext.Length];
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[] key = Rfc2898DeriveBytes.Pbkdf2(
            passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, KeySizeBytes);

        try
        {
            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, AesPackageMagic);
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(plaintext);
        }
    }

    private static string Rot13(string input)
    {
        char Rotate(char value) => value switch
        {
            >= 'a' and <= 'z' => (char)('a' + (value - 'a' + 13) % 26),
            >= 'A' and <= 'Z' => (char)('A' + (value - 'A' + 13) % 26),
            _ => value
        };

        return string.Create(input.Length, input, (characters, value) =>
        {
            for (int i = 0; i < value.Length; i++)
                characters[i] = Rotate(value[i]);
        });
    }

    private static string EncodeBinary(byte[] bytes) =>
        string.Join(" ", bytes.Select(value => Convert.ToString(value, 2).PadLeft(8, '0')));

    private static byte[] DecodeBinary(string input)
    {
        string normalized = new(input.Where(character => !char.IsWhiteSpace(character)).ToArray());

        if (normalized.Length % 8 != 0 || normalized.Any(character => character is not ('0' or '1')))
            throw new FormatException("Binary input must contain groups of eight 0s and 1s.");

        byte[] bytes = new byte[normalized.Length / 8];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(normalized.Substring(i * 8, 8), 2);

        return bytes;
    }

    private static string EncodeJwt(string json, string secret)
    {
        if (string.IsNullOrWhiteSpace(secret))
            throw new ArgumentException("A JWT secret is required.", nameof(secret));

        JsonNode? node = JsonNode.Parse(json);
        if (node is not JsonObject)
            throw new InvalidOperationException("JWT payload must be a JSON object.");

        const string header = "{\"alg\":\"HS256\",\"typ\":\"JWT\"}";
        string encodedHeader = Base64UrlEncode(Encoding.UTF8.GetBytes(header));
        string encodedPayload = Base64UrlEncode(Encoding.UTF8.GetBytes(node.ToJsonString()));
        string signingInput = $"{encodedHeader}.{encodedPayload}";

        byte[] secretBytes = Encoding.UTF8.GetBytes(secret);
        byte[] signature;
        try
        {
            signature = HMACSHA256.HashData(secretBytes, Encoding.UTF8.GetBytes(signingInput));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(secretBytes);
        }

        return $"{signingInput}.{Base64UrlEncode(signature)}";
    }

    private static TextTransformResult DecodeJwt(string token, string secret)
    {
        string[] parts = token.Split('.');
        if (parts.Length != 3)
            throw new FormatException("JWT must contain three sections.");

        string headerJson = Encoding.UTF8.GetString(Base64UrlDecode(parts[0]));
        string payloadJson = Encoding.UTF8.GetString(Base64UrlDecode(parts[1]));
        byte[] signature = Base64UrlDecode(parts[2]);

        using JsonDocument header = JsonDocument.Parse(headerJson);
        if (!header.RootElement.TryGetProperty("alg", out JsonElement algorithm) ||
            !string.Equals(algorithm.GetString(), "HS256", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException("Only HS256 JWTs are supported.");
        }

        bool signatureChecked = !string.IsNullOrEmpty(secret);
        bool signatureValid = false;

        if (signatureChecked)
        {
            string signingInput = $"{parts[0]}.{parts[1]}";
            byte[] secretBytes = Encoding.UTF8.GetBytes(secret);
            byte[] expected;
            try
            {
                expected = HMACSHA256.HashData(secretBytes, Encoding.UTF8.GetBytes(signingInput));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(secretBytes);
            }

            signatureValid = CryptographicOperations.FixedTimeEquals(expected, signature);
            CryptographicOperations.ZeroMemory(expected);
        }

        using JsonDocument payload = JsonDocument.Parse(payloadJson);
        var output = new JsonObject
        {
            ["header"] = JsonNode.Parse(headerJson),
            ["payload"] = JsonNode.Parse(payloadJson),
            ["signature"] = parts[2]
        };

        if (signatureChecked)
            output["signatureVerified"] = signatureValid;

        return new TextTransformResult(
            output.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            signatureChecked,
            signatureValid);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        string padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch
        {
            0 => "",
            2 => "==",
            3 => "=",
            _ => throw new FormatException("Invalid Base64URL value.")
        };

        return Convert.FromBase64String(padded);
    }

    private static string EncodeBase32(byte[] data)
    {
        if (data.Length == 0)
            return string.Empty;

        StringBuilder result = new();
        int buffer = 0;
        int bitsLeft = 0;

        foreach (byte value in data)
        {
            buffer = (buffer << 8) | value;
            bitsLeft += 8;

            while (bitsLeft >= 5)
            {
                bitsLeft -= 5;
                result.Append(Base32Alphabet[(buffer >> bitsLeft) & 31]);
            }
        }

        if (bitsLeft > 0)
            result.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 31]);

        while (result.Length % 8 != 0)
            result.Append('=');

        return result.ToString();
    }

    private static byte[] DecodeBase32(string input)
    {
        string normalized = input.Trim()
            .Replace(" ", string.Empty)
            .Replace("-", string.Empty)
            .ToUpperInvariant();

        if (normalized.Length == 0)
            return [];

        int buffer = 0;
        int bitsLeft = 0;
        List<byte> bytes = new(normalized.Length * 5 / 8);

        foreach (char character in normalized)
        {
            if (character == '=')
                break;

            int value = Base32Alphabet.IndexOf(character);
            if (value < 0)
                throw new FormatException("Invalid Base32 character.");

            buffer = (buffer << 5) | value;
            bitsLeft += 5;

            if (bitsLeft >= 8)
            {
                bitsLeft -= 8;
                bytes.Add((byte)((buffer >> bitsLeft) & 255));
            }
        }

        return bytes.ToArray();
    }

    private static string EncodeBase58(byte[] data)
    {
        if (data.Length == 0)
            return string.Empty;

        int zeroCount = 0;
        while (zeroCount < data.Length && data[zeroCount] == 0)
            zeroCount++;

        if (zeroCount == data.Length)
            return new string('1', zeroCount);

        byte[] digits = new byte[data.Length * 2];
        int digitLength = 1;

        foreach (byte value in data)
        {
            int carry = value;
            for (int i = 0; i < digitLength; i++)
            {
                carry += digits[i] << 8;
                digits[i] = (byte)(carry % 58);
                carry /= 58;
            }

            while (carry > 0)
            {
                digits[digitLength++] = (byte)(carry % 58);
                carry /= 58;
            }
        }

        StringBuilder result = new(zeroCount + digitLength);
        for (int i = 0; i < zeroCount; i++)
            result.Append('1');

        for (int i = digitLength - 1; i >= 0; i--)
            result.Append(Base58Alphabet[digits[i]]);

        return result.ToString();
    }

    private static byte[] DecodeBase58(string input)
    {
        string value = input.Trim();
        if (value.Length == 0)
            return [];

        int zeroCount = 0;
        while (zeroCount < value.Length && value[zeroCount] == '1')
            zeroCount++;

        if (zeroCount == value.Length)
            return new byte[zeroCount];

        byte[] bytes = new byte[value.Length];
        int byteLength = 1;

        foreach (char character in value)
        {
            int digit = Base58Alphabet.IndexOf(character);
            if (digit < 0)
                throw new FormatException("Invalid Base58 character.");

            int carry = digit;
            for (int i = 0; i < byteLength; i++)
            {
                carry += bytes[i] * 58;
                bytes[i] = (byte)(carry % 256);
                carry /= 256;
            }

            while (carry > 0)
            {
                bytes[byteLength++] = (byte)(carry % 256);
                carry /= 256;
            }
        }

        byte[] result = new byte[zeroCount + byteLength];
        for (int i = 0; i < zeroCount; i++)
            result[i] = 0;

        for (int i = 0; i < byteLength; i++)
            result[result.Length - 1 - i] = bytes[i];

        return result;
    }
}
