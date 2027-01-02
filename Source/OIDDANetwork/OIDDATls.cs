using System;
using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace OIDDA.Network;

/// <summary>
/// The settings of <see cref="OIDDATlsDriver"/>. Set them before the network starts: they are read when it does. A setting that is missing or wrong stops the start, with an error in the log: nothing
/// is ever sent in clear, and no certificate is accepted without a check.
/// </summary>
public static class OIDDATls
{
    /// <summary>
    /// Server: its certificate, with the private key. Load it from a file or a store that only the server can read, never from the files of the game. On Windows the key must come from a PFX or a store
    /// (a key that exists only in memory is refused by the system).
    /// </summary>
    public static X509Certificate2 ServerCertificate { get; set; }

    /// <summary> Server: the certificates between its own and the root, which the clients may not have. Null: none. </summary>
    public static X509Certificate2Collection ServerCertificateChain { get; set; }

    /// <summary> Server: the local address to listen on. Null (the default): all of them. </summary>
    public static IPAddress ListenAddress { get; set; }

    /// <summary> Server: most connections from one address at the same time, those not yet protected included. Players behind one router, or one proxy, count together. At least 1. </summary>
    public static int MaxConnectionsPerAddress { get; set; } = 16;

    /// <summary> Client: the name that must be in the certificate of the server. Null (the default): the address of the Network Settings. Not used with <see cref="ServerFingerprints"/>. </summary>
    public static string ServerName { get; set; }

    /// <summary>
    /// Client: the SHA-256 fingerprints of the certificates it accepts (64 hexadecimal digits each, colons and spaces allowed), in place of the name and of the authority that signed: for a server with a
    /// certificate of its own. More than one lets a new certificate take over. The dates of the certificate count all the same. Null (the default): the certificate must be good for the system.
    /// </summary>
    public static string[] ServerFingerprints { get; set; }

    /// <summary> The fingerprint of a certificate, as <see cref="ServerFingerprints"/> wants it. </summary>
    public static string FingerprintOf(X509Certificate2 certificate) => certificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256);

    /// <summary> The fingerprints in one form. False if there is none, or one is not a SHA-256: a list with a mistake must not count as no list. </summary>
    internal static bool TryNormalize(string[] fingerprints, out string[] normal)
    {
        normal = null;
        if (fingerprints == null || fingerprints.Length == 0) return false;

        var all = new string[fingerprints.Length];
        for (int i = 0; i < all.Length; i++)
        {
            var one = fingerprints[i]?.Replace(":", "").Replace(" ", "").ToUpperInvariant();
            if (one == null || one.Length != 64) return false;
            foreach (var c in one)
                if (!Uri.IsHexDigit(c)) return false;
            all[i] = one;
        }
        normal = all;
        return true;
    }

    internal static void ResetForTests()
    {
        ServerCertificate = null;
        ServerCertificateChain = null;
        ListenAddress = null;
        MaxConnectionsPerAddress = 16;
        ServerName = null;
        ServerFingerprints = null;
    }
}
