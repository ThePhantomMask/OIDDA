using System.Collections.Generic;
using FlaxEngine;

namespace OIDDA;

/// <summary>
/// SmoothingManager class.
/// </summary>
public class SmoothingManager
{
    readonly Dictionary<string, SmoothValue> _smoothedValues = new();
    readonly List<string> toRemove = new();
    readonly HashSet<string> _cycle = new();
    // The last smoothing of each variable that ended: its target, and the value it left (a little short of the target).
    readonly Dictionary<string, (object Target, object Left)> _done = new();

    // A smoothing ends when at most this share of the change is left.
    const float DoneShare = 0.01f;

    // The smoothing of the other system (DDA or Director). A variable is moved by one of them at a time: the last one a rule asked.
    internal SmoothingManager Other { get; set; }

    /// <summary> The rules are about to be applied: the targets set from now on belong to the same cycle. </summary>
    internal void BeginCycle() => _cycle.Clear();

    /// <summary> Where a rule of this cycle is already moving the variable to. </summary>
    internal bool TryGetCycleTarget(string variable, out GameplayValue target)
    {
        target = default;
        if (!_cycle.Contains(variable) || !_smoothedValues.TryGetValue(variable, out var value)) return false;
        target = value.TargetValue;
        return true;
    }

    /// <summary> The variable is already going to <paramref name="target"/>, or it is where a smoothing to it ended: asking for it again changes nothing. </summary>
    internal bool IsSettled(string variable, in GameplayValue current, in GameplayValue target) =>
        IsSettledHere(variable, current, target) || Other != null && Other.IsSettledHere(variable, current, target);

    bool IsSettledHere(string variable, in GameplayValue current, in GameplayValue target) =>
        _smoothedValues.TryGetValue(variable, out var going) ? Equals(going.TargetValue.Value, target.Value)
        : _done.TryGetValue(variable, out var done) && Equals(done.Target, target.Value) && Equals(done.Left, current.Value);

    /// <summary> The variable was changed at once: nothing moves it any more. </summary>
    internal void Release(string variable)
    {
        if (string.IsNullOrEmpty(variable)) return;
        Forget(variable);
        Other?.Forget(variable);
    }

    void Forget(string variable)
    {
        _smoothedValues.Remove(variable);
        _done.Remove(variable);
    }

    /// <summary>
    /// Where smoothed values are read and written. When null, the default ORS (single-player behaviour) is used.
    /// </summary>
    public IValueStore Store { get; set; }

    public SmoothingManager() { }

    public SmoothingManager(IValueStore store) => Store = store;

    public void SetTarget(string variable, GameplayValue targetValue, float smoothingSpeed)
    {
        _cycle.Add(variable);
        _done.Remove(variable);
        Other?.Forget(variable);

        if (_smoothedValues.TryGetValue(variable, out var existing))
        {
            existing.Left = 1f;
            existing.TargetValue = targetValue;
            existing.SmoothSpeed = smoothingSpeed;
            return;
        }

        _smoothedValues[variable] = new SmoothValue
        {
            Variable = variable,
            TargetValue = targetValue,
            SmoothSpeed = smoothingSpeed
        };

    }

    public void SmoothUpdate(float deltaTime)
    {
        if (_smoothedValues == null || _smoothedValues.Count == 0) return;

        foreach(var kvp in _smoothedValues)
        {
            var smoothValue = kvp.Value;

            var raw = Store != null ? Store.GetValue<object>(smoothValue.Variable) : ORS.Instance.QuickReceiver<object>(smoothValue.Variable);
            if (!GameplayValue.TryConvert(raw, smoothValue.TargetValue.Type, out var currentValue))
            {
                toRemove.Add(kvp.Key);
                continue;
            }

            // A speed of 1 or more is at once: the power of a negative number would write NaN in the game.
            var t = smoothValue.SmoothSpeed < 1f ? 1f - Mathf.Pow(1f - Mathf.Max(0f, smoothValue.SmoothSpeed), deltaTime) : 1f;
            smoothValue.Left *= 1f - t;
            var newValue = GameplayValueOperations.Lerp(currentValue, smoothValue.TargetValue, t);

            // Internal write: must not trigger an analysis (it could add targets while we are enumerating).
            if (Store != null) Store.SetValue(smoothValue.Variable, newValue.Value);
            else ORS.Instance.WriteValue(smoothValue.Variable, newValue.Value);

            // Near is not enough: for a small variable, or a small turn, everything is near.
            if (GameplayValueOperations.IsNearTarget(newValue, smoothValue.TargetValue) &&
                (smoothValue.Left <= DoneShare || GameplayValueOperations.IsNearTarget(newValue, smoothValue.TargetValue, 1e-6f)))
            {
                _done[kvp.Key] = (smoothValue.TargetValue.Value, newValue.Value);
                toRemove.Add(kvp.Key);
            }
        }

        toRemove.ForEach(Key => _smoothedValues.Remove(Key));
        toRemove.Clear();
    }

    public bool HasActiveSmoothings => _smoothedValues.Count > 0;

    public int ActiveSmoothingCount => _smoothedValues.Count;

    public void Clear()
    {
        _smoothedValues.Clear();
        _cycle.Clear();
        _done.Clear();
    }
}

class SmoothValue
{
    public string Variable;
    public GameplayValue TargetValue;
    public float SmoothSpeed;
    public float Left = 1f; // share of the change still to do
}
