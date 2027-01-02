using FlaxEngine;
using OIDDA.Data;
using System;
using System.Collections.Generic;

namespace OIDDA;

/// <summary>
/// Applies rule values to the gameplay globals, directly or through a <see cref="SmoothingManager"/>.
/// Shared by the DDA manager and the Director so the logic lives in one place.
/// </summary>
internal static class RuleApplier
{
    /// <summary>
    /// Tells if <see cref="ApplyRule"/> would fire the rule now, with the same arguments. Changes nothing.
    /// </summary>
    public static bool WouldFire(Rule rule, Dictionary<string, object> currentValues, in DifficultyContext ctx,
        bool useSmoothing = false, IValueStore store = null, SmoothingManager smoothing = null, float strength = 1f, bool useFuzzyLogic = false)
    {
        var source = rule.GetActiveRule(currentValues, ctx, useFuzzyLogic, out var degree);
        if (source?.Values == null) return false;

        foreach (var rv in source.Values)
            if (source.Applies(rv, ctx) && TryCompute(rv, currentValues, useSmoothing, store, smoothing, strength, degree, out _, out _, out var changes) && changes) return true;
        return false;
    }

    /// <summary>
    /// Evaluates a rule and applies every value it produces.
    /// </summary>
    /// <param name="applied">When not null, receives every rule value that changed something (it is not cleared first).</param>
    /// <param name="strength">How far the rule moves each value, as a multiple of normal (1 = as the rule says).</param>
    /// <param name="hold">A value that changes nothing counts too, and keeps the variable where it is. For the Director, which asks again at every step:
    /// when the game moves a variable that is at its limit, it goes back at once. The DDA counts what fires and learns from it: there it must be off.</param>
    /// <param name="useFuzzyLogic">For the DDA: a rule whose condition is met in part acts in proportion, on top of <paramref name="strength"/>.</param>
    /// <returns><see langword="true"/> if the rule changed at least one variable: one that has nothing to do has not fired.</returns>
    public static bool ApplyRule(
        Rule rule,
        Dictionary<string, object> currentValues,
        in DifficultyContext ctx,
        bool useSmoothing,
        IValueStore store,
        SmoothingManager smoothing,
        float smoothingSpeed,
        bool debug,
        List<RuleValue> applied = null,
        float strength = 1f,
        bool hold = false,
        bool useFuzzyLogic = false)
    {
        var source = rule.GetActiveRule(currentValues, ctx, useFuzzyLogic, out var degree);
        if (source?.Values == null) return false;

        var anyApplied = false;

        foreach (var rv in source.Values)
        {
            if (!source.Applies(rv, ctx)) continue;
            if (!TryCompute(rv, currentValues, useSmoothing, store, smoothing, strength, degree, out var from, out var to, out var changes) || !changes && !hold) continue;

            anyApplied = true;
            applied?.Add(rv);

            if (useSmoothing)
            {
                smoothing.SetTarget(rv.TargetGlobal, to, smoothingSpeed);
                if (debug)
                    Debug.Log($"[OIDDA] Smoothing: {rv.TargetGlobal} {from.Value} -> {to.Value} (speed: {smoothingSpeed})");
            }
            else
            {
                // Changed at once: a smoothing that was still going on would take the change back.
                smoothing?.Release(rv.TargetGlobal);
                // Internal write: must not trigger a new analysis while rules are being applied.
                Write(store, rv.TargetGlobal, to.Value);
            }
        }

        return anyApplied;
    }

    // False when the value cannot be computed at all.
    static bool TryCompute(RuleValue rv, Dictionary<string, object> currentValues, bool useSmoothing, IValueStore store, SmoothingManager smoothing, float strength, float degree,
        out GameplayValue from, out GameplayValue to, out bool changes)
    {
        from = to = default;
        changes = false;
        if (string.IsNullOrEmpty(rv.TargetGlobal)) return false;

        try
        {
            // Rules of the same cycle add up: the second one starts from what the first one wrote or, with smoothing, from where the first one is going.
            if (!useSmoothing || !smoothing.TryGetCycleTarget(rv.TargetGlobal, out from))
            {
                object raw = null;
                if (currentValues.TryGetValue(rv.TargetGlobal, out var read)) raw = useSmoothing ? read : Read(store, rv.TargetGlobal);
                if (!rv.TryRead(raw, out from)) return false;
            }

            changes = rv.TryChange(from, strength, out to, degree) && !(useSmoothing && smoothing.IsSettled(rv.TargetGlobal, from, to));
            // The variable is already going, or has gone, all the way (in the Director's part of the rule, or at a higher degree): going part of it is nothing to do.
            if (changes && useSmoothing && degree < 1f && rv.TryChange(from, strength, out var full) && smoothing.IsSettled(rv.TargetGlobal, from, full)) changes = false;
            return true;
        }
        catch (Exception e)
        {
            Debug.LogError($"[OIDDA] Error while applying a rule ({rv.TargetGlobal}): {e.Message}");
            return false;
        }
    }

    // The player's own values when there is a store (multiplayer), otherwise the default ORS (single player).
    static object Read(IValueStore store, string name) => store != null ? store.GetValue<object>(name) : ORS.Instance.QuickReceiver<object>(name);

    static void Write(IValueStore store, string name, object value)
    {
        if (store != null) store.SetValue(name, value);
        else ORS.Instance.WriteValue(name, value);
    }
}