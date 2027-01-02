using FlaxEngine;
using System;
using System.IO;
using System.Security.Cryptography;

namespace OIDDA.Network;

/// <summary>
/// The secret a client sends to the server to be recognised when it reconnects. The engine gives a client a new id every time it
/// connects, so the id cannot identify a returning player. By default the key is a random 128-bit value created on first use and
/// kept in a small file on the client; it is not related to the user.
/// </summary>
/// <remarks>
/// The key is at once the name of the player and the only proof of it: whoever knows it is that player. That is enough to find one's state again among friends, not for
/// a competitive game or for anything worth stealing. There, set <see cref="OIDDAPlayerAuth.Authenticator"/> on the server and <see cref="OIDDAPlayerCredential.Provider"/> on the client.
/// </remarks>
public static class OIDDAPlayerKey
{
    public const int MinLength = 8;
    public const int MaxLength = 64;
    const string FileName = "player.key";

    static string _cached;
    static Func<string> _provider;
    static OIDDAProviderGuard _guard = NewGuard();

    /// <summary>
    /// Supplies the key instead of the generated one. Must return a key that passes <see cref="IsValid"/>, otherwise (or if it throws) the generated key is used.
    /// It must be a secret, for example a random value kept in a cloud save. Never an account id, or anything else that others can know or guess: they could play as this player.
    /// </summary>
    public static Func<string> Provider
    {
        get => _provider;
        set
        {
            _provider = value;
            _guard = NewGuard();
        }
    }

    static OIDDAProviderGuard NewGuard() => new("The player key provider of this client", "the generated key is used instead");

    /// <summary> A key is 8 to 64 letters, digits, '-' or '_'. </summary>
    public static bool IsValid(string key)
    {
        if (key == null || key.Length < MinLength || key.Length > MaxLength) return false;

        foreach (var c in key)
        {
            bool ok = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
            if (!ok) return false;
        }
        return true;
    }

    /// <summary>
    /// The key to send: the provider's if it gives a valid one, otherwise the generated key (created and saved on first use).
    /// </summary>
    public static string Current(string directory = null)
    {
        if (_provider != null && _guard.CanCall)
        {
            try
            {
                var custom = _provider();
                if (IsValid(custom))
                {
                    _guard.Succeeded();
                    return custom;
                }
                _guard.Failed(new FormatException());
            }
            catch (Exception e)
            {
                _guard.Failed(e);
            }
        }

        return _cached ??= LoadOrCreate(directory ?? DefaultDirectory);
    }

    /// <summary>
    /// Folder of the key file: OIDDA's folder (company, product and the folder name from the OIDDA settings) in the user's local
    /// application data. If the plugin has no folder yet (no settings, not initialised) the key goes in an "OIDDA" folder there.
    /// </summary>
    public static string DefaultDirectory
    {
        get
        {
            var folder = OIDDAPlugin.Instance?.FolderPath;
            return string.IsNullOrEmpty(folder)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OIDDA")
                : folder;
        }
    }

    /// <summary>
    /// Reads the saved key, or creates and saves a new one. If the file cannot be written the key still works for this session.
    /// </summary>
    public static string LoadOrCreate(string directory)
    {
        var path = Path.Combine(directory, FileName);

        try
        {
            if (File.Exists(path))
            {
                var saved = File.ReadAllText(path).Trim();
                if (IsValid(saved)) return saved;
            }
        }
        catch (Exception)
        {
            // Unreadable: a new key is created below.
        }

        var key = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(path, key);
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[OIDDA Network] The player key could not be saved ({e.GetType().Name}): this client will not be recognised after the game is closed.");
        }

        return key;
    }

    /// <summary> Forgets the key kept in memory (tests, or after the provider changes). </summary>
    public static void ResetCache() => _cached = null;
}
