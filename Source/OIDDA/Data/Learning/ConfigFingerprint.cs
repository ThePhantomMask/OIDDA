using OIDDA.Data;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OIDDA;

/// <summary>
/// Fingerprints of the parts of the config that saved data depend on: when one changes, the old data are about something else.
/// The same on every machine and at every start (<c>GetHashCode</c> is not). The order of the rules and of the metrics does not count.
/// </summary>
internal static class ConfigFingerprint
{
    /// <summary> A rule, and all that decides when it fires, how it acts and how its effect is measured. Its name is not part of it. </summary>
    /// <param name="director">The Director that runs the rule too, when it does. Not read for a rule of the DDA alone.</param>
    public static string OfRule(Rule rule, OIDDAConfig config, float easyThreshold, float difficultThreshold, float windowSeconds, float adjustmentCooldown,
        DDEE director = null)
    {
        var b = new StringBuilder();
        AddRule(b, rule);
        AddMetrics(b, config, null);
        AddForecasts(b, rule, config);
        var experience = config.UseExperienceModel && config.ExperienceSettings != null && config.ExperienceSettings.DdaScoreSource == DdaScoreSource.Model;
        Add(b, easyThreshold, difficultThreshold, windowSeconds, adjustmentCooldown, config.UseDDASmoothing, config.UseDDASmoothing ? config.SmoothingSpeed : 0f, experience);
        // The first saves of these rules came from holdouts that did not stop the Director: they cannot be compared.
        if (config.UseDirector && rule.RunsIn(RuleType.DDA) && rule.RunsIn(RuleType.Director))
        {
            Add(b, "held out in the Director too");
            AddDirector(b, rule, config, director ?? new DirectorManager());
        }
        // Over this frustration a holdout is interrupted: another limit is another experiment.
        Add(b, "interrupted over", config.LearningSettings?.HoldoutMaxFrustration ?? 0f);
        if (experience)
        {
            // What the score of the model is made of: it decides when a rule fires.
            var s = config.ExperienceSettings;
            Add(b, s.GapWeight, s.FrustrationWeight, s.StressWeight, s.BoredomWeight, s.MeasuredWeight, s.UseSkillEstimate, s.FlowLevelWeight);
            if (s.FlowLevelWeight > 0f) Add(b, s.FlowLevelReference);
        }
        if (config.UseFuzzyLogic) AddFuzzyMargins(b, rule.Condition);
        return Hash(b);
    }

    // Only when a margin has an effect, so that without fuzzy logic, or with sharp thresholds, the saves made before still match. The exceptions do not use theirs.
    static void AddFuzzyMargins(StringBuilder b, ConditionBase c)
    {
        static float InUse(float margin) => margin > 0f && float.IsFinite(margin) ? margin : 0f;
        static float Of(ConditionClause x) => x.CompareValue.Type is ValueType.Float or ValueType.Int ? InUse(x.FuzzyMargin) : 0f;

        if (!(c?.Clauses?.Exists(x => x != null && Of(x) > 0f) ?? false) && !(c?.ExperienceClauses?.Exists(x => x != null && InUse(x.FuzzyMargin) > 0f) ?? false)) return;

        // One for each clause, in their order: the same margin in another clause is another condition.
        Add(b, "fuzzy margins");
        if (c.Clauses != null)
            foreach (var x in c.Clauses)
                if (x != null) Add(b, Of(x));
        if (c.ExperienceClauses != null)
            foreach (var x in c.ExperienceClauses)
                if (x != null) Add(b, InUse(x.FuzzyMargin));
    }

    // When and how the Director applies the rule. What is left out, and why, is in Docs/SavedLearning.md: keep the two in step.
    static void AddDirector(StringBuilder b, Rule rule, OIDDAConfig config, DDEE d)
    {
        // The score of the rule. The Director reads the emotion of the rule itself, never that of its exceptions.
        Add(b, (int)rule.Emotion);

        // How much a value moves, and how many times in a window.
        var smoothing = config.UseDirectorSmoothing;
        Add(b, smoothing, smoothing ? config.DirectorSpeedInUse : 0f, Math.Max(0f, config.DirectorUpdateInterval));

        // Its thresholds are the stress and the fatigue ...
        Add(b, d.StressRiseRate, d.StressDecayRate, d.FatigueGainRate, d.FatigueRecoveryRate);
        // ... and the fatigue rises or falls with the intensity and the state: so does everything that decides how long each state lasts.
        Add(b, d.IntensityDecayRate, d.IntensityFromMetrics, d.IntensityFromMetrics ? d.IntensityRiseRate : 0f,
            d.PeakThreshold, d.RelaxThreshold, d.MinRelaxDuration, d.MaxPeakDuration);

        // With the model the stress follows the challenge gap and the frustration moves the states, whatever score the DDA reads.
        var s = config.UseExperienceModel ? config.ExperienceSettings : null;
        Add(b, s != null);
        if (s != null) Add(b, s.MeasuredWeight, s.UseSkillEstimate, s.PeakFrustrationLimit, s.RelaxFrustrationThreshold, s.RelaxExitFrustration);

        // A custom Director works in its own way. The standard one adds nothing, so the saves made before still match.
        if (!d.UseEmotions) Add(b, "no emotions");
        if (!d.UsePlayerProfile) Add(b, "no styles");
        if (d.CombatHoldSeconds > 0f) Add(b, "combat hold", d.CombatHoldSeconds);
        if (d.GetType() != typeof(DirectorManager)) Add(b, "custom Director", d.GetType().FullName, d.LearningFingerprint);
    }

    // Only the forecasts that the score or the conditions of the rule read: the others do not reach it.
    static void AddForecasts(StringBuilder b, Rule rule, OIDDAConfig config)
    {
        if (!config.UseForecast || config.Forecasts == null) return;
        foreach (var f in config.Forecasts)
        {
            if (f == null || string.IsNullOrEmpty(f.OutputVariable)) continue;
            bool Reads(ConditionBase c) => c?.Clauses != null && c.Clauses.Exists(x => x != null && x.MetricName == f.OutputVariable);
            if ((config.Metrics?.Exists(m => m != null && m.MetricName == f.OutputVariable) ?? false) || Reads(rule.Condition) ||
                (rule.RuleExceptions?.Exists(e => e != null && Reads(e.Condition)) ?? false))
            {
                Add(b, "forecast", f.OutputVariable, f.VariableName, f.EmptyLevel, f.HorizonSeconds, f.HalfLifeSeconds, f.MinObservedSeconds);
                // Only when it is on, so the saves made before still match.
                if (config.UseSegmentHistory) Add(b, "play segments", config.SegmentHistorySize, config.SegmentPriorSeconds, config.SegmentMaxSeconds);
                if (config.UseSegmentHistory && config.UseAdaptiveSegmentHistory) Add(b, "adaptive play segments");
            }
        }
    }

    /// <summary> The scale the skill is measured on: the Difficulty metrics and the scale of the model. </summary>
    public static string OfDifficulty(OIDDAConfig config)
    {
        var b = new StringBuilder();
        AddMetrics(b, config, ExperienceDimension.Difficulty);
        Add(b, config.ExperienceSettings?.SkillScale ?? 0f);
        return Hash(b);
    }

    static void AddRule(StringBuilder b, Rule rule)
    {
        Add(b, "rule", (int)rule.Type, (int)rule.Context, rule.IgnoreScoreFilter);
        AddCondition(b, rule.Condition);

        if (rule.Values != null)
            foreach (var v in rule.Values)
                if (v != null) Add(b, "value", v.TargetGlobal, (int)v.Operator, Text(v.Value), Text(v.MinValue), Text(v.MaxValue));

        if (rule.RuleExceptions != null)
            foreach (var e in rule.RuleExceptions)
                if (e != null) AddRule(b, e);
        Add(b, "end");
    }

    static void AddCondition(StringBuilder b, ConditionBase c)
    {
        // No condition and one without clauses are the same thing.
        if (c == null || (c.Clauses?.Count ?? 0) + (c.StyleClauses?.Count ?? 0) + (c.ExperienceClauses?.Count ?? 0) == 0) return;
        Add(b, "if", c.RequireAll);
        if (c.Clauses != null)
            foreach (var x in c.Clauses)
                if (x != null) Add(b, "variable", x.MetricName, (int)x.Operator, Text(x.CompareValue));
        if (c.StyleClauses != null)
            foreach (var x in c.StyleClauses)
                if (x != null) Add(b, "style", (int)x.Style, (int)x.Mode, x.Value, x.MinConfidence);
        if (c.ExperienceClauses != null)
            foreach (var x in c.ExperienceClauses)
                if (x != null) Add(b, "experience", (int)x.Dimension, (int)x.Mode, x.Value, x.MinConfidence);
    }

    static void AddMetrics(StringBuilder b, OIDDAConfig config, ExperienceDimension? only)
    {
        var lines = new List<string>();
        if (config.Metrics != null)
        {
            foreach (var m in config.Metrics)
            {
                if (m == null || only.HasValue && m.Dimension != only.Value) continue;
                var line = new StringBuilder();
                Add(line, "metric", m.MetricName, m.Weight, m.ThresholdMin, m.ThresholdMax, m.InverseLogic, (int)m.Dimension, m.CountsInOverallScore);
                lines.Add(line.ToString());
            }
        }
        lines.Sort(string.CompareOrdinal);
        foreach (var line in lines) b.Append(line);
    }

    static string Text(in GameplayValue v)
    {
        var b = new StringBuilder();
        Add(b, (int)v.Type);
        switch (v.Type)
        {
            case ValueType.Vector2: Add(b, v.Vector2Value.X, v.Vector2Value.Y); break;
            case ValueType.Vector3: Add(b, v.Vector3Value.X, v.Vector3Value.Y, v.Vector3Value.Z); break;
            case ValueType.Vector4: Add(b, v.Vector4Value.X, v.Vector4Value.Y, v.Vector4Value.Z, v.Vector4Value.W); break;
            case ValueType.Color: Add(b, v.ColorValue.R, v.ColorValue.G, v.ColorValue.B, v.ColorValue.A); break;
            default: Add(b, v.Value); break;
        }
        return b.ToString();
    }

    // Each part with its length, so that two different lists never give the same text.
    static void Add(StringBuilder b, params object[] parts)
    {
        foreach (var part in parts)
        {
            var text = part switch
            {
                null => "",
                float f => f.ToString("R", CultureInfo.InvariantCulture),
                double d => d.ToString("R", CultureInfo.InvariantCulture),
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => part.ToString()
            };
            b.Append(text.Length).Append(':').Append(text).Append(';');
        }
    }

    // FNV-1a, 64 bits.
    static string Hash(StringBuilder b)
    {
        var hash = 14695981039346656037UL;
        foreach (var c in b.ToString())
        {
            hash = (hash ^ (byte)c) * 1099511628211UL;
            hash = (hash ^ (byte)(c >> 8)) * 1099511628211UL;
        }
        return hash.ToString("x16", CultureInfo.InvariantCulture);
    }
}
