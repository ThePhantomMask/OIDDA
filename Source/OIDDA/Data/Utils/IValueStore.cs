using FlaxEngine;
using OIDDA.Data;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Where the gameplay values of one OIDDA context live. The single-player store is backed by a
/// <see cref="GameplayGlobals"/> asset; other implementations can keep the values elsewhere (for example one set per player).
/// </summary>
public interface IValueStore
{
    /// <summary> False when the underlying storage is missing or destroyed. </summary>
    bool IsValid { get; }

    /// <summary> Snapshot of every value, keyed by variable name. </summary>
    Dictionary<string, object> Values { get; }

    T GetValue<T>(string name);

    void SetValue(string name, object value);

    /// <summary> Restores every value to its initial state. </summary>
    void ResetValues();
}

/// <summary>
/// An <see cref="IValueStore"/> that can take a variable away again. OIDDA needs it to undo a change that fails half way: writing null is not the same, it leaves a
/// variable that was not there before. A store without it still works, but a profile that would add variables to it is refused (see <see cref="OIDDAProfile.TryRestore(OIDDAContext, byte[])"/>).
/// </summary>
public interface IRemovableValueStore : IValueStore
{
    /// <summary> Takes a variable away: it is no longer in <see cref="IValueStore.Values"/>. Does nothing when it is not there. </summary>
    void Remove(string name);
}

/// <summary>
/// <see cref="IValueStore"/> that keeps its values in a plain dictionary. Used for every player except the default one,
/// because a <see cref="GameplayGlobals"/> asset only has one set of values for the whole game.
/// </summary>
public sealed class DictionaryValueStore : IRemovableValueStore
{
    readonly Dictionary<string, object> _values = new();
    readonly Dictionary<string, object> _initial = new();
    readonly Dictionary<string, object> _snapshot = new();
    bool _changed = true;

    public DictionaryValueStore(IEnumerable<KeyValuePair<string, object>> initialValues = null)
    {
        if (initialValues == null) return;

        foreach (var kv in initialValues)
        {
            _values[kv.Key] = kv.Value;
            _initial[kv.Key] = kv.Value;
        }
    }

    public bool IsValid => true;

    /// <summary>
    /// A copy, as the engine gives for a GameplayGlobals: what the rules write while it is in use does not show, so every player's rules see the
    /// same values. It is the same object every time, refreshed when it is asked for after a change.
    /// </summary>
    public Dictionary<string, object> Values
    {
        get
        {
            if (!_changed) return _snapshot;

            _snapshot.Clear();
            foreach (var kv in _values) _snapshot[kv.Key] = kv.Value;
            _changed = false;
            return _snapshot;
        }
    }

    /// <summary>
    /// Same contract as GameplayGlobals: a missing name or a different type gives the default value. A vector is read as the vector type
    /// asked for (Vector3, Float3 or Double3), as the engine keeps it as one or the other.
    /// </summary>
    public T GetValue<T>(string name) => _values.TryGetValue(name, out var value) ? ValueConversion.Read<T>(value) : default;

    /// <summary> A vector keeps the vector type the variable already has. </summary>
    public void SetValue(string name, object value)
    {
        _values[name] = ValueConversion.Write(value, _values.TryGetValue(name, out var current) ? current : null);
        _changed = true;
    }

    /// <summary> Takes a variable away. If it is part of the initial state, <see cref="ResetValues"/> brings it back. </summary>
    public void Remove(string name)
    {
        if (name != null && _values.Remove(name)) _changed = true;
    }

    public void ResetValues()
    {
        _changed = true;
        _values.Clear();
        foreach (var kv in _initial) _values[kv.Key] = kv.Value;
    }

    /// <summary>
    /// Adds the variables that are not present yet (and makes them part of the initial state). Existing values are kept.
    /// </summary>
    public void SeedMissing(IEnumerable<KeyValuePair<string, object>> defaults)
    {
        if (defaults == null) return;

        _changed = true;
        foreach (var kv in defaults)
        {
            if (_values.ContainsKey(kv.Key)) continue;
            _values[kv.Key] = kv.Value;
            _initial[kv.Key] = kv.Value;
        }
    }
}

/// <summary>
/// <see cref="IValueStore"/> backed by a <see cref="GameplayGlobals"/> asset (the behaviour OIDDA always had).
/// </summary>
/// <remarks> The engine ignores the writing of a variable that is not in the asset: this store changes and removes variables, and never adds one. </remarks>
public sealed class GameplayGlobalsStore : IRemovableValueStore
{
    public GameplayGlobals Globals { get; }

    public GameplayGlobalsStore(GameplayGlobals globals) => Globals = globals;

    public bool IsValid => Globals;

    public Dictionary<string, object> Values => Globals.Values;

    // The engine keeps a vector as a Float or Double one: it is read as the type the game asks for, and written as the type the variable has.
    public T GetValue<T>(string name) => ValueConversion.Read<T>(Globals.GetValue(name));

    public void SetValue(string name, object value) => Globals.SetValue(name, ValueConversion.Write(value, Globals.GetValue(name)));

    public void ResetValues() => Globals.ResetValues();

    /// <summary> Takes a variable away from the values in use. </summary>
    public void Remove(string name)
    {
        // The engine has no call for one variable: what is not in the values it is given is taken away.
        var values = new Dictionary<string, object>(Globals.Values);
        if (name != null && values.Remove(name)) Globals.Values = values;
    }
}

/// <summary> The vector conversions shared by the stores. </summary>
internal static class ValueConversion
{
    public static T Read<T>(object value) => value is T typed ? typed : OIDDAValue.VectorAs(value, typeof(T)) is T vector ? vector : default;

    public static object Write(object value, object current) =>
        OIDDAValue.VectorAs(value, value?.GetType()) != null ? OIDDAValue.VectorAs(value, current?.GetType()) ?? value : value;
}