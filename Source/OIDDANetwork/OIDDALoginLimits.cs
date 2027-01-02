using FlaxEngine;
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace OIDDA.Network;

/// <summary>
/// How many credentials may be tried (see <see cref="OIDDAPlayerAuth.Limits"/>). Each limit is so many at once, then so many per minute, and they all apply together. A value that is not a finite
/// number, a burst under 1 or a rate that is not above 0 is replaced with the default, with an error in the log: a limit cannot be turned off by mistake.
/// </summary>
/// <remarks>
/// On the connection every new credential counts, and those beyond the limit are refused. On the others only the credentials that turn out not to be good count, so that many players behind
/// one address do not hold each other back, and a credential beyond the limit is not refused: it waits (<see cref="OIDDAAuthStatus.Throttled"/>).
/// </remarks>
public sealed class OIDDALoginLimits
{
    /// <summary> For one connection. A client that connects again starts anew: that is why there are the others. </summary>
    public float ConnectionBurst { get; set; } = 5f;
    public float ConnectionPerMinute { get; set; } = 6f;

    /// <summary> For all the connections of one address. Only when the address is known (see <see cref="OIDDAPlayerAuth.AddressOf"/>). </summary>
    public float AddressBurst { get; set; } = 20f;
    public float AddressPerMinute { get; set; } = 20f;

    /// <summary> For one account, wherever the credentials come from. Only with <see cref="OIDDAPlayerAuth.AccountOf"/>. </summary>
    public float AccountBurst { get; set; } = 10f;
    public float AccountPerMinute { get; set; } = 10f;

    /// <summary> For the whole server. High, because whoever uses it up makes everybody wait: it is there to protect the account service. </summary>
    public float ServerBurst { get; set; } = 600f;
    public float ServerPerMinute { get; set; } = 3000f;
}

/// <summary>
/// What the server remembers of the credentials beyond one connection and one level: how many were tried, and which ones must not be used again. Kept in memory only, and bounded.
/// It never keeps a credential, only its HMAC-SHA256 with a random key of this process.
/// </summary>
internal sealed class OIDDALoginGuard
{
    /// <summary> Most addresses, and most accounts, with a limit of their own. Beyond it the new ones share one. </summary>
    public const int MaxTracked = 4096;

    /// <summary> Most credentials remembered as good, and as spent. Beyond it the oldest is forgotten, and only the account service can refuse it. </summary>
    public const int MaxCredentials = 8192;

    /// <summary> The longest address or account kept as it is. They can be what a client wrote: of a longer one only the hash is kept. </summary>
    const int MaxKeyLength = 64;

    const string Others = "\0others";

    readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    readonly OIDDATokenBuckets<string> _addresses = new(), _accounts = new();
    readonly OIDDATokenBuckets<int> _server = new();

    // Only credentials that the authenticator has accepted get in, so a client cannot fill them with made up ones.
    readonly Dictionary<string, string> _accepted = new();
    readonly HashSet<string> _spent = new();
    readonly Queue<string> _acceptedOrder = new(), _spentOrder = new();
    OIDDALoginLimits _limits = new();

    public int SpentCount => _spent.Count;
    public int TrackedCount => _addresses.Count + _accounts.Count;

    static double Now => OIDDAProviderGuard.Clock();

    public float ConnectionBurst => _limits.ConnectionBurst;
    public float ConnectionPerSecond => _limits.ConnectionPerMinute / 60f;

    /// <summary> Takes a copy, with the values that make no sense put back to the default. Null: the defaults. </summary>
    public void Configure(OIDDALoginLimits limits)
    {
        var d = new OIDDALoginLimits();
        limits ??= d;
        bool wrong = false;
        float Burst(float value, float standard) => float.IsFinite(value) && value >= 1f ? value : Wrong(standard);
        float Rate(float value, float standard) => float.IsFinite(value) && value > 0f ? value : Wrong(standard);
        float Wrong(float standard)
        {
            wrong = true;
            return standard;
        }

        _limits = new OIDDALoginLimits
        {
            ConnectionBurst = Burst(limits.ConnectionBurst, d.ConnectionBurst), ConnectionPerMinute = Rate(limits.ConnectionPerMinute, d.ConnectionPerMinute),
            AddressBurst = Burst(limits.AddressBurst, d.AddressBurst), AddressPerMinute = Rate(limits.AddressPerMinute, d.AddressPerMinute),
            AccountBurst = Burst(limits.AccountBurst, d.AccountBurst), AccountPerMinute = Rate(limits.AccountPerMinute, d.AccountPerMinute),
            ServerBurst = Burst(limits.ServerBurst, d.ServerBurst), ServerPerMinute = Rate(limits.ServerPerMinute, d.ServerPerMinute)
        };
        if (wrong) Debug.LogError("[OIDDA Network] OIDDAPlayerAuth.Limits has values that are not finite numbers above 0 (or a burst under 1): the default is used for them.");
    }

    /// <summary> Takes one attempt from each limit that applies, or from none when one of them is used up. A null address or account has no limit of its own. </summary>
    public bool TryBegin(ref string address, ref string account)
    {
        double now = Now, addressRate = _limits.AddressPerMinute / 60.0, accountRate = _limits.AccountPerMinute / 60.0, serverRate = _limits.ServerPerMinute / 60.0;
        address = Tracked(_addresses, address, addressRate, _limits.AddressBurst, now);
        account = Tracked(_accounts, account, accountRate, _limits.AccountBurst, now);

        if (!_server.CanTake(0, serverRate, _limits.ServerBurst, now)) return false;
        if (address != null && !_addresses.CanTake(address, addressRate, _limits.AddressBurst, now)) return false;
        if (account != null && !_accounts.CanTake(account, accountRate, _limits.AccountBurst, now)) return false;

        _server.TryTake(0, serverRate, _limits.ServerBurst, now);
        if (address != null) _addresses.TryTake(address, addressRate, _limits.AddressBurst, now);
        if (account != null) _accounts.TryTake(account, accountRate, _limits.AccountBurst, now);
        return true;
    }

    /// <summary> The credential was good: it does not count. </summary>
    public void WasGood(string address, string account)
    {
        _server.GiveBack(0, _limits.ServerBurst);
        if (address != null) _addresses.GiveBack(address, _limits.AddressBurst);
        if (account != null) _accounts.GiveBack(account, _limits.AccountBurst);
    }

    string Tracked(OIDDATokenBuckets<string> buckets, string key, double perSecond, double burst, double now)
    {
        if (key?.Length > MaxKeyLength) key = MarkOf(key);
        if (key == null || buckets.Contains(key) || buckets.Count < MaxTracked) return key;

        buckets.Purge(perSecond, burst, now);
        return buckets.Count < MaxTracked ? key : Others;
    }

    /// <summary> The authenticator accepted this credential for this profile: <see cref="SpendAllOf"/> finds it again. </summary>
    public void Remember(string credential, string profileId)
    {
        var mark = MarkOf(credential);
        if (_accepted.ContainsKey(mark))
        {
            _accepted[mark] = profileId;
            return;
        }

        while (_accepted.Count >= MaxCredentials) _accepted.Remove(_acceptedOrder.Dequeue());
        _accepted[mark] = profileId;
        _acceptedOrder.Enqueue(mark);
    }

    /// <summary> This credential must not be used again. </summary>
    public void Spend(string credential)
    {
        if (credential != null) SpendMark(MarkOf(credential));
    }

    /// <summary> Nor must any credential accepted for this profile. </summary>
    public void SpendAllOf(string profileId)
    {
        foreach (var pair in _accepted)
            if (pair.Value == profileId) SpendMark(pair.Key);
    }

    public bool IsSpent(string credential) => _spent.Contains(MarkOf(credential));

    void SpendMark(string mark)
    {
        if (_spent.Contains(mark)) return;

        while (_spent.Count >= MaxCredentials) _spent.Remove(_spentOrder.Dequeue());
        _spent.Add(mark);
        _spentOrder.Enqueue(mark);
    }

    string MarkOf(string credential) => Convert.ToBase64String(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(credential)));
}
