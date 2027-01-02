using OIDDA.Data;
using System.Collections.Generic;

namespace OIDDA.Network;

/// <summary>
/// <see cref="IOIDDAPlayerHost"/> over the real <see cref="OIDDAManager"/>.
/// </summary>
public sealed class ManagerPlayerHost : IOIDDAPlayerHost
{
    public OIDDAManager Manager { get; }

    readonly List<OIDDAGroup> _groups = new();

    public ManagerPlayerHost(OIDDAManager manager) => Manager = manager;

    public bool RegisterPlayer(uint playerId) => Manager.RegisterPlayer(playerId) != null;

    public bool UnregisterPlayer(uint playerId) => Manager.UnregisterPlayer(playerId);

    // While the manager is off the players have their starting values: keeping or saving those would replace the real ones.
    public object ParkPlayer(uint playerId) => Manager.IsRunning ? Manager.ParkPlayer(playerId) : null;

    public bool ResumePlayer(uint playerId, object parked) => parked is OIDDAContext context && Manager.ResumePlayer(playerId, context) != null;

    public bool TryGetPlayerState(uint playerId, out OIDDAStateSnapshot snapshot) => Manager.TryGetPlayerState(playerId, out snapshot);

    public bool TryGetGroupState(out OIDDAStateSnapshot snapshot) => Manager.TryGetGroupState(out snapshot);

    public uint GetPlayerGroup(uint playerId) => Manager.GetContext(playerId)?.GroupId ?? OIDDAManager.DefaultGroupId;

    public void GetGroupStates(List<KeyValuePair<uint, OIDDAStateSnapshot>> into)
    {
        Manager.GetGroups(_groups);
        for (int i = 0; i < _groups.Count; i++)
            into.Add(new KeyValuePair<uint, OIDDAStateSnapshot>(_groups[i].Id, OIDDAStateSnapshot.From(_groups[i])));
    }

    public void SetDefaultPlayerIsReal(bool value) => Manager.DefaultPlayerIsReal = value;

    public byte[] CaptureProfile(uint playerId)
    {
        var context = Manager.IsRunning ? Manager.GetContext(playerId) : null;
        return context == null ? null : OIDDAProfile.Capture(context);
    }

    public bool RestoreProfile(uint playerId, byte[] profile)
    {
        var context = Manager.GetContext(playerId);
        return context != null && OIDDAProfile.TryRestore(context, profile);
    }

    public bool RestoreCleaned(uint playerId, byte[] profile, System.Func<string, bool> reportable)
    {
        var context = Manager.GetContext(playerId);
        if (context == null || !OIDDAProfile.TryReadOrigin(profile, out var origin)) return false;

        // What OIDDA writes was computed from the rest, and it computes it again. The profile names what a client said, unless it is an old one.
        bool unknown = origin == OIDDAProfileOrigin.Unknown;
        return OIDDAProfile.TryRestoreCleaned(context, profile, name => IsServerOwned(playerId, name) || (unknown && reportable(name)), out _);
    }

    public bool IsUnverified(uint playerId, string name) => Manager.GetContext(playerId)?.Origin.IsUnverified(name) == true;

    public OIDDAProfileOrigin GetProfileOrigin(uint playerId) => Manager.GetContext(playerId)?.Origin.Profile ?? OIDDAProfileOrigin.Unknown;

    // Whoever does not say it has not verified it.
    public bool WriteMetric(uint playerId, string name, float value) => WriteMetric(playerId, name, value, false);

    public bool WriteMetric(uint playerId, string name, float value, bool verified)
    {
        var context = Manager.GetContext(playerId);
        if (context == null || !context.HasStore) return false;

        // The variable keeps its type: a rule that works on an int does not work on a float. What is not a number cannot be reported.
        object converted;
        switch (context.Store.GetValue<object>(name))
        {
            case null or float: converted = value; break;
            case int: converted = (int)System.Math.Clamp(System.Math.Round((double)value), int.MinValue, int.MaxValue); break;
            case bool: converted = value >= 0.5f; break;
            default: return false;
        }

        context.Origin.Note(name, verified);
        context.QuickSender(name, converted);
        return true;
    }

    public bool TryReadMetric(uint playerId, string name, out float value)
    {
        value = 0f;
        var context = Manager.GetContext(playerId);
        return context != null && context.HasStore && OIDDAValue.TryToFloat(context.Store.GetValue<object>(name), out value);
    }

    // What a rule changes, the risk a forecast writes, and what the group publishes. Looked up each time, because the config can change while the game runs.
    public bool IsServerOwned(uint playerId, string name)
    {
        if (name.StartsWith(OIDDAGroupVariables.Prefix, System.StringComparison.Ordinal)) return true;

        var context = Manager.GetContext(playerId);
        if (context == null) return false;

        var config = context.Director?.currentConfig;
        return Forecasts(config, name) || Changes(config?.Rules, name) || Changes(Manager.GetGroup(context.GroupId)?.Director?.currentConfig?.Rules, name);
    }

    // OIDDA writes the risk only when it changes: a value of a client in its place would stay there.
    static bool Forecasts(OIDDAConfig config, string name)
    {
        if (config == null || !config.UseForecast || config.Forecasts == null) return false;

        for (int f = 0; f < config.Forecasts.Count; f++)
            if (config.Forecasts[f]?.OutputVariable == name) return true;
        return false;
    }

    static bool Changes(List<Rule> rules, string name)
    {
        if (rules == null) return false;

        for (int r = 0; r < rules.Count; r++)
        {
            if (rules[r] == null) continue;
            if (Changes(rules[r].Values, name)) return true;

            // The exceptions of a rule have values of their own.
            var exceptions = rules[r].RuleExceptions;
            if (exceptions == null) continue;
            for (int e = 0; e < exceptions.Count; e++)
                if (exceptions[e] != null && Changes(exceptions[e].Values, name)) return true;
        }
        return false;
    }

    static bool Changes(List<RuleValue> values, string name)
    {
        if (values == null) return false;

        for (int v = 0; v < values.Count; v++)
            if (values[v] != null && values[v].TargetGlobal == name) return true;
        return false;
    }

    public bool ResetPlayer(uint playerId)
    {
        uint group = GetPlayerGroup(playerId);
        Manager.UnregisterPlayer(playerId);
        if (Manager.RegisterPlayer(playerId) == null) return false;

        if (group != OIDDAManager.DefaultGroupId) Manager.SetPlayerGroup(playerId, group);
        return true;
    }
}
