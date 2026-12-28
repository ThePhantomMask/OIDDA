using System;
using System.Security.Cryptography;
using System.Text;

namespace OIDDA;

/// <summary>
/// Encrypts a saved learning state with a secret of the game, and refuses one that was changed. AES-256-CBC, then HMAC-SHA256 over everything (encrypt-then-MAC);
/// the two keys come from the secret through HKDF-SHA256 with a salt that is new at every save. Only .NET's own implementations.
/// </summary>
/// <remarks>
/// The secret is inside the game, so who takes the game apart can find it: this stops reading and editing a save, not a determined attacker.
/// HKDF does not make a weak secret strong: it must be long and random.
/// </remarks>
internal static class LearningCipher
{
    /// <summary> Start of an encrypted state. The number is the version of this format. </summary>
    public const string Header = "OIDDA-ENC1:";
    public const int MinSecretLength = 16;
    const int SaltSize = 16, IvSize = 16, KeySize = 32, MacSize = 32;

    public static bool IsValidSecret(string secret) => secret != null && secret.Length >= MinSecretLength;

    public static bool IsEncrypted(string text) => text != null && text.StartsWith(Header, StringComparison.Ordinal);

    public static string Encrypt(string text, string secret)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var iv = RandomNumberGenerator.GetBytes(IvSize);
        var (key, macKey) = Keys(secret, salt);

        using var aes = Aes.Create();
        aes.Key = key;
        var cipher = aes.EncryptCbc(Encoding.UTF8.GetBytes(text), iv);

        var data = new byte[SaltSize + IvSize + cipher.Length + MacSize];
        salt.CopyTo(data, 0);
        iv.CopyTo(data, SaltSize);
        cipher.CopyTo(data, SaltSize + IvSize);
        Mac(macKey, data).CopyTo(data, data.Length - MacSize);
        return Header + Convert.ToBase64String(data);
    }

    /// <summary> Null when it is not an encrypted state, the secret is another one, or anything in it was changed. Never throws. </summary>
    public static string Decrypt(string text, string secret)
    {
        if (!IsEncrypted(text)) return null;
        try
        {
            var data = Convert.FromBase64String(text.Substring(Header.Length));
            if (data.Length <= SaltSize + IvSize + MacSize) return null;

            var (key, macKey) = Keys(secret, data.AsSpan(0, SaltSize).ToArray());
            // First of all: nothing is decrypted unless it is exactly what was written.
            if (!CryptographicOperations.FixedTimeEquals(Mac(macKey, data), data.AsSpan(data.Length - MacSize))) return null;

            using var aes = Aes.Create();
            aes.Key = key;
            var plain = aes.DecryptCbc(data.AsSpan(SaltSize + IvSize, data.Length - SaltSize - IvSize - MacSize), data.AsSpan(SaltSize, IvSize));
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception e) when (e is FormatException or CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    static (byte[] Key, byte[] MacKey) Keys(string secret, byte[] salt)
    {
        var keys = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret), KeySize * 2, salt, Encoding.ASCII.GetBytes(Header));
        return (keys.AsSpan(0, KeySize).ToArray(), keys.AsSpan(KeySize).ToArray());
    }

    // Of all the data but the last bytes, which are its own place.
    static byte[] Mac(byte[] key, byte[] data) => HMACSHA256.HashData(key, data.AsSpan(0, data.Length - MacSize));
}
