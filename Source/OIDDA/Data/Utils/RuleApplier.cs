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
    /// Tells if <see cref="ApplyRule"/> would fire the rule now. Changes nothing.
    /// </summary>
    public static bool WouldFire(Rule rule, Dictionary<string, object> currentValues, in DifficultyContext ctx)
    {
        foreach (var _ in rule.GetValuesToApply(currentValues, ctx)) return true;
        return false;
    }

    /// <summary>
    /// Evaluates a rule and applies every value it produces.
    /// </summary>
    /// <param name="applied">When not null, receives every rule value that was applied (it is not cleared first).</param>
    /// <param name="strength">How far the rule moves each value, as a multiple of normal (1 = as the rule says).</param>
    /// <returns><see langword="true"/> if the rule produced at least one value.</returns>
    public static bool ApplyRule(
        Rule rule,
        Dictionary<string, object> currentValues,
        in DifficultyContext ctx,
        bool useSmoothing,
        SmoothingManager smoothing,
        float smoothingSpeed,
        bool debug,
        List<RuleValue> applied = null,
        float strength = 1f)
    {
        var anyApplied = false;

        foreach (var rv in rule.GetValuesToApply(currentValues, ctx))
        {
            anyApplied = true;
            applied?.Add(rv);

            if (useSmoothing) ApplySmooth(rv, currentValues, smoothing, smoothingSpeed, debug, strength);
            else
            {
                // Changed at once: a smoothing that was still going on would take the change back.
                smoothing?.Release(rv.TargetGlobal);
                rv.ApplyToGlobals(strength);
            }
        }

        return anyApplied;
    }

    static void ApplySmooth(RuleValue rv, Dictionary<string, object> currentValues, SmoothingManager smoothing, float smoothingSpeed, bool debug, float strength)
    {
        if (string.IsNullOrEmpty(rv.TargetGlobal)) return;

        try
        {
            // Rules of the same cycle add up, as they do without smoothing: the second one starts from where the first one is going.
            if (!smoothing.TryGetCycleTarget(rv.TargetGlobal, out var targetValue) && !GameplayValue.TryConvert(currentValues[rv.TargetGlobal], rv.Value.Type, out targetValue))
            {
                RuleValue.WarnUnknown(rv.TargetGlobal, currentValues[rv.TargetGlobal]);
                return;
            }

            var newValue = GameplayValueOperations.Apply(targetValue, rv.Value, rv.Operator);
            if (strength != 1f) newValue = StrengthScaler.Scale(targetValue, newValue, strength);
            newValue = rv.ClampResult(newValue);
            smoothing.SetTarget(rv.TargetGlobal, newValue, smoothingSpeed);

            if (debug)
                Debug.Log($"[OIDDA] Smoothing: {rv.TargetGlobal} {targetValue.Value} -> {newValue.Value} (speed: {smoothingSpeed})");
        }
        catch (Exception e)
        {
            Debug.LogError($"[OIDDA] Error in smooth apply ({rv.TargetGlobal}): {e.Message}");
        }
    }
}
