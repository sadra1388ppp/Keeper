using System.Security.Cryptography;
using System.Text;

namespace Keeper.Desktop.Services;

public sealed record TextTransformResult(string Output);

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
        "Base64", "Hex", "Base32", "Base58", "Binary", "AES-256-GCM"
    ];

    public static string GetHint(string format) => format switch
    {
        "Base64" => "Plain text to encode, or Base64 to decode.",
        "Hex" => "Plain text to encode, or hexadecimal bytes to decode.",
        "Base32" => "Plain text to encode, or Base32 to decode.",
        "Base58" => "Plain text to encode, or Base58 to decode.",
        "Binary" => "Text to encode, or groups of 8 binary digits to decode.",
        "AES-256-GCM" => "Authenticated text encryption. Use the same password to decrypt the result.",
        _ => "Enter text to convert."
    };

    public static string Encode(string input, string format, string secret = "") =>
        format switch
        {
            "Base64" => Convert.ToBase64String(Encoding.UTF8.GetBytes(input)),
            "Hex" => Convert.ToHexString(Encoding.UTF8.GetBytes(input)),
            "Base32" => EncodeBase32(Encoding.UTF8.GetBytes(input)),
            "Base58" => EncodeBase58(Encoding.UTF8.GetBytes(input)),
            "Binary" => EncodeBinary(Encoding.UTF8.GetBytes(input)),
            "AES-256-GCM" => EncryptText(input, secret),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported format.")
        };

    public static TextTransformResult Decode(string input, string format, string secret = "")
    {
        string output = format switch
        {
            "Base64" => Encoding.UTF8.GetString(Convert.FromBase64String(input)),
            "Hex" => Encoding.UTF8.GetString(Convert.FromHexString(input)),
            "Base32" => Encoding.UTF8.GetString(DecodeBase32(input)),
            "Base58" => Encoding.UTF8.GetString(DecodeBase58(input)),
            "Binary" => Encoding.UTF8.GetString(DecodeBinary(input)),
            "AES-256-GCM" => DecryptText(input, secret),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Unsupported format.")
        };

        return new TextTransformResult(output);
    }

    private static string EncryptText(string plaintext, string password)
    {
        PasswordTools.ValidateNewPassword(password);

        byte[] plaintextBytes = Encoding.UTF8.GetBytes(plaintext);
        byte[] salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);
        byte[] nonce = RandomNumberGenerator.GetBytes(NonceSizeBytes);
        byte[] ciphertext = new byte[plaintextBytes.Length];
        byte[] tag = new byte[TagSizeBytes];
        byte[] passwordBytes = Encoding.UTF8.GetBytes(password);
        byte[]? key = null;

        try
        {
            key = Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, KeySizeBytes);

            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Encrypt(nonce, plaintextBytes, ciphertext, tag, AesPackageMagic);

            byte[] package = new byte[
                AesPackageMagic.Length + salt.Length + nonce.Length + tag.Length + ciphertext.Length];

            try
            {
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
                CryptographicOperations.ZeroMemory(package);
            }
        }
        finally
        {
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
            CryptographicOperations.ZeroMemory(passwordBytes);
            CryptographicOperations.ZeroMemory(plaintextBytes);
            CryptographicOperations.ZeroMemory(salt);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(tag);
        }
    }

    private static string DecryptText(string encodedPackage, string password)
    {
        PasswordTools.ValidateExistingPassword(password);

        byte[] package = Convert.FromBase64String(encodedPackage);
        byte[]? salt = null;
        byte[]? nonce = null;
        byte[]? tag = null;
        byte[]? ciphertext = null;
        byte[]? plaintext = null;
        byte[]? passwordBytes = null;
        byte[]? key = null;

        try
        {
            int headerLength = AesPackageMagic.Length + SaltSizeBytes + NonceSizeBytes + TagSizeBytes;
            if (package.Length < headerLength ||
                !package.AsSpan(0, AesPackageMagic.Length).SequenceEqual(AesPackageMagic))
            {
                throw new FormatException("This is not a supported KEEPER encrypted text package.");
            }

            int offset = AesPackageMagic.Length;
            salt = package.AsSpan(offset, SaltSizeBytes).ToArray();
            offset += SaltSizeBytes;
            nonce = package.AsSpan(offset, NonceSizeBytes).ToArray();
            offset += NonceSizeBytes;
            tag = package.AsSpan(offset, TagSizeBytes).ToArray();
            offset += TagSizeBytes;
            ciphertext = package.AsSpan(offset).ToArray();
            plaintext = new byte[ciphertext.Length];
            passwordBytes = Encoding.UTF8.GetBytes(password);
            key = Rfc2898DeriveBytes.Pbkdf2(
                passwordBytes, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, KeySizeBytes);

            using var aes = new AesGcm(key, TagSizeBytes);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, AesPackageMagic);
            return Encoding.UTF8.GetString(plaintext);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(package);
            if (salt is not null)
                CryptographicOperations.ZeroMemory(salt);
            if (nonce is not null)
                CryptographicOperations.ZeroMemory(nonce);
            if (tag is not null)
                CryptographicOperations.ZeroMemory(tag);
            if (ciphertext is not null)
                CryptographicOperations.ZeroMemory(ciphertext);
            if (plaintext is not null)
                CryptographicOperations.ZeroMemory(plaintext);
            if (passwordBytes is not null)
                CryptographicOperations.ZeroMemory(passwordBytes);
            if (key is not null)
                CryptographicOperations.ZeroMemory(key);
        }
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
        string normalized = new(input
            .Where(character => !char.IsWhiteSpace(character) && character != '-')
            .ToArray());
        normalized = normalized.ToUpperInvariant();

        if (normalized.Length == 0)
            return [];

        int paddingIndex = normalized.IndexOf('=');
        int dataLength = paddingIndex >= 0 ? paddingIndex : normalized.Length;
        int paddingLength = normalized.Length - dataLength;
        int remainder = dataLength % 8;
        int requiredPadding = remainder switch
        {
            0 => 0,
            2 => 6,
            4 => 4,
            5 => 3,
            7 => 1,
            _ => -1
        };

        if (requiredPadding < 0 ||
            (paddingLength > 0 &&
             (paddingLength != requiredPadding ||
              normalized.Length % 8 != 0)) ||
            (paddingLength == 0 && requiredPadding < 0))
        {
            throw new FormatException("Invalid Base32 length or padding.");
        }

        if (paddingIndex >= 0 &&
            normalized.AsSpan(paddingIndex).IndexOfAnyExcept('=') >= 0)
        {
            throw new FormatException("Base32 padding must appear only at the end.");
        }

        int buffer = 0;
        int bitsLeft = 0;
        List<byte> bytes = new(dataLength * 5 / 8);

        for (int i = 0; i < dataLength; i++)
        {
            int value = Base32Alphabet.IndexOf(normalized[i]);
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

        if (bitsLeft > 0 && (buffer & ((1 << bitsLeft) - 1)) != 0)
            throw new FormatException("Base32 input contains non-zero padding bits.");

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
