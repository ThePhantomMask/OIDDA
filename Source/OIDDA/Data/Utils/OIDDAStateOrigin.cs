using System.Collections.Generic;

namespace OIDDA.Data;

/// <summary>
/// Where the state of a player comes from: which of its values a client only said, and whether such a value has ever been used. It is saved with the profile (see <see cref="OIDDAProfile"/>).
/// </summary>
public sealed class OIDDAStateOrigin
{
    readonly HashSet<string> _unverified = new();

    /// <summary> What is known about the state as a whole. It stays <see cref="OIDDAProfileOrigin.Unverified"/> after the value itself is gone: the rules and the Director have worked on it. </summary>
    public OIDDAProfileOrigin Profile { get; private set; }

    /// <summary> True for a variable whose last report nobody verified. It stays so when the code of the game writes the variable: OIDDA does not see who writes. </summary>
    public bool IsUnverified(string name) => name != null && _unverified.Contains(name);

    /// <summary> A client reported this variable, and the value is about to be used. </summary>
    public void Note(string name, bool verified)
    {
        if (verified)
        {
            _unverified.Remove(name);
            return;
        }

        _unverified.Add(name);
        if (Profile < OIDDAProfileOrigin.Unverified) Profile = OIDDAProfileOrigin.Unverified;
    }

    // A profile was put into the player. What the player had before is still there, but for these values.
    internal void Add(OIDDAProfileOrigin origin, IEnumerable<(string Name, bool Unverified)> values)
    {
        foreach (var (name, unverified) in values)
            if (unverified) _unverified.Add(name);
            else _unverified.Remove(name);
        if (origin > Profile) Profile = origin;
    }
}
