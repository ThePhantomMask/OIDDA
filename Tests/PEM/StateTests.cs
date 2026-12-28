#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// Phase 3: what is kept between sessions.
static partial class PemTests
{
    const long Day = 86400;
    static long _clock = 1_800_000_000;

    static List<HoldoutEffect> EffectsOf(HoldoutExperiment x) { var l = new List<HoldoutEffect>(); x.GetEffects(l); return l; }
    static string Show(IEnumerable<HoldoutEffect> l) => string.Join("|", l.Select(e => $"{e.RuleName} {e.Direction} {e.HasDirector} {e.DirectorState} {e.Strength:F4} {e.AppliedCount}/{e.HeldOutCount} {e.AppliedMean:F5} {e.HeldOutMean:F5} {e.Effect:F5} {e.StandardError:F5} {e.IsSufficient}"));
    static int Warnings(string text) => Debug.Lines.Count(l => l.StartsWith("W ") && l.Contains(text));

    static void StateTests()
    {
        var realClock = LearningSession.Now;
        LearningSession.Now = () => _clock;
        LearningSession.Renew();
        try { StateTestsWithClock(); }
        finally { LearningSession.Now = realClock; LearningSession.Renew(); }
    }

    static void StateTestsWithClock()
    {
        World Player(int seed, float p, float[] push, Action<OIDDAConfig> tweak = null)
        {
            var w = new World(seed, p, push);
            w.Config.ExperienceSettings.UseSkillEstimate = true;
            w.Config.Metrics.Add(new Metrics { MetricName = "diff", Dimension = ExperienceDimension.Difficulty, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 });
            w.Globals.Values["diff"] = 50f;
            tweak?.Invoke(w.Config);
            return w;
        }
        void Attempts(World w, int n) { for (int i = 0; i < n; i++) w.Manager.ReportAttempt(i % 3 != 0, 55f); }

        // ---- Round trip.
        LearningSession.Renew();
        var first = Player(1, 0.5f, new[] { -0.15f, 0f }).Start(); first.Run(3590f); Attempts(first, 30); first.Run(10f);
        string save = first.Manager.ExportLearningState(), effects = Show(first.Effects);
        float skill = first.Manager.Experience.Skill, conf = first.Manager.Experience.SkillConfidence;
        first.Manager.OnDisable();
        {
            var w = Player(2, 0.5f, new[] { -0.15f, 0f }).Start();
            bool ok = w.Manager.ImportLearningState(save);
            Check("STATE A1 export, import: the same holdouts", ok && Show(w.Effects) == effects && w.Effects.Count == 2 && w.Effects.All(e => e.IsSufficient && e.SessionCount == 1), Show(w.Effects) + " / " + effects);
            Check("STATE A2 export, import, export: the same text", w.Manager.ExportLearningState() == save);
            w.Run(2f);
            Check("STATE A3 ... and the same skill", Near(w.Manager.Experience.Skill, skill, 0.05f) && Near(w.Manager.Experience.SkillConfidence, conf, 0.01f) && conf > 0.3f, $"{w.Manager.Experience.Skill} {skill} {w.Manager.Experience.SkillConfidence} {conf}");
            Check("STATE A4 the text has no single event, no time of the game, no name but those of the rules", !save.Contains("Before") && !save.Contains("Cases") && !save.Contains("\"Time\"") && save.Contains("\"Version\": 1"));
            w.Manager.OnDisable();
            Check("STATE A5 no manager running: null, not an empty state that would overwrite the save", w.Manager.ExportLearningState() == null);
        }

        // ---- One session, several levels.
        {
            LearningSession.Renew();
            var a = Player(3, 0.5f, new[] { 0f }).Start().Run(3600f); var s = a.Manager.ExportLearningState(); int n1 = a.Effects[0].AppliedCount + a.Effects[0].HeldOutCount; a.Manager.OnDisable();
            var b = Player(4, 0.5f, new[] { 0f }).Start(); b.Manager.ImportLearningState(s); b.Run(3600f);
            var e = b.Effects[0]; int cases = b.Cases.Count(c => c.Status == HoldoutCaseStatus.Measured);
            var state = LearningState.FromJson(b.Manager.ExportLearningState(), out _);
            Check("STATE B1 two levels of one run are one session, and no case is lost or counted twice", e.SessionCount == 1 && e.AppliedCount + e.HeldOutCount == n1 + cases && state.Sessions.Count == 1);
            b.Manager.ImportLearningState(b.Manager.ExportLearningState());
            Check("STATE B2 importing one's own export changes nothing", Show(b.Effects) == Show(new[] { e }));
            LearningSession.Renew(); _clock += Day;
            var c = Player(5, 0.5f, new[] { 0f }).Start(); c.Manager.ImportLearningState(b.Manager.ExportLearningState() ?? s); c.Run(3600f);
            Check("STATE B3 the game started again: another session", c.Effects[0].SessionCount == 2);

            // Imported before there is a manager.
            typeof(OIDDAPlugin).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, null);
            var ors = ORS.Instance; LearningSession.Pending = s;
            var d = Player(6, 0.5f, new[] { 0f }).Start();
            Check("STATE B4 a state imported before the manager is there is read when it starts", d.Effects.Count == 1 && LearningSession.Pending == null && ORS.Instance.ExportLearningState() != null);
        }

        // ---- Real time.
        {
            float After(long seconds, float perDay = 5f)
            {
                LearningSession.Renew(); var t0 = _clock; _clock = LearningState.FromJson(save, out _).Skill.EndedAt + seconds;
                var w = Player(2, 0f, new[] { 0f, 0f }, c => c.ExperienceSettings.SkillUncertaintyGrowthPerDay = perDay).Start(); w.Manager.ImportLearningState(save);
                var u = (float)LearningState.FromJson(w.Manager.ExportLearningState(), out _).Skill.Uncertainty; _clock = t0; return u;
            }
            float u0 = After(0), u1 = After(Day), u4 = After(4 * Day), uy = After(365 * Day);
            Console.WriteLine($"     uncertainty of the skill after a break: {u0:F1} at once, {u1:F1} after a day, {u4:F1} after 4 days, {uy:F1} after a year");
            Check("STATE C1 the uncertainty grows with the real time, up to the initial one", Near(u1 * u1 - u0 * u0, 25f, 0.1f) && Near(u4 * u4 - u0 * u0, 100f, 0.1f) && Near(uy, 25f));
            Check("STATE C2 a clock that goes back adds nothing", Near(After(-10 * Day), u0));
            Check("STATE C3 growth 0: a break changes nothing", Near(After(365 * Day, 0f), u0));
        }

        // ---- What has changed is not inherited.
        {
            (int n, int warn, bool skillKept) With(Action<OIDDAConfig> tweak, Action<OIDDAManager> manager = null)
            {
                LearningSession.Renew();
                var w = Player(2, 0.5f, new[] { -0.15f, 0f }, tweak);
                w.Start(); manager?.Invoke(w.Manager);
                if (manager != null) { w.Manager.OnDisable(); w.Manager.OnEnable(); }
                Debug.Lines.Clear(); w.Manager.ImportLearningState(save); w.Run(1f);
                return (w.Effects.Count, Warnings("were discarded"), w.Manager.Experience.SkillConfidence > 0.3f);
            }
            Check("STATE D1 nothing changed: all kept", With(null) == (2, 0, true));
            Check("STATE D2 a rule acts by another amount: its cases are dropped, those of the other rule are not", With(c => c.Rules[0].Values[0].Value = new GameplayValue(2f)) == (1, 1, true) && Debug.Lines.Any(l => l.Contains("holdouts of r0 were discarded")));
            Check("STATE D3 a condition added", With(c => c.Rules[0].Condition = new RuleCondition { StyleClauses = { new StyleClause { MinConfidence = 0f, Mode = StyleClauseMode.IsNotStyle } } }).n == 1);
            Check("STATE D3b an empty condition is no condition", With(c => c.Rules[0].Condition = new RuleCondition()) == (2, 0, true));
            Check("STATE D4 the observation window", With(c => c.LearningSettings.OutcomeWindowSeconds = 40f) == (0, 1, true));
            Check("STATE D5 the thresholds", With(null, m => m.DifficultThreshold = 0.8f) == (0, 1, true));
            Check("STATE D6 a metric", With(c => c.Metrics[0].ThresholdMax = 2f).n == 0);
            var moved = With(c => c.Metrics[1].ThresholdMax = 80f);
            Check("STATE D7 the Difficulty metric: the skill is on another scale, so it starts with confidence 0, with a warning", !moved.skillKept && Warnings("confidence 0") == 1);

            LearningSession.Renew();
            var order = Player(2, 0.5f, new[] { 0f, -0.15f }, c => { c.Rules.Reverse(); }).Start(); order.Manager.ImportLearningState(save);
            Check("STATE D8 the rules in another order: each finds its own cases", order.Effects.Count == 2 && order.Effects[0].RuleName == "r1" && order.Effects[1].RuleName == "r0" && Show(order.Effects.OrderBy(e => e.RuleName)) == effects);

            // A rule of another level.
            LearningSession.Renew();
            var other = Player(2, 0.5f, new[] { 0f }, c => c.Rules[0].RuleName = "elsewhere").Start(); Debug.Lines.Clear(); other.Manager.ImportLearningState(save);
            int shown = other.Effects.Count; var back = other.Manager.ExportLearningState();
            var again = Player(2, 0.5f, new[] { -0.15f, 0f }).Start(); again.Manager.ImportLearningState(back);
            Check("STATE D9 rules this level does not have: not shown, not lost, no warning", shown == 0 && Warnings("discarded") == 0 && Show(again.Effects) == effects);

            LearningSession.Renew();
            var twins = Player(2, 0.5f, new[] { 0f, 0f, 0f }, c => { c.Rules[1].RuleName = "r0"; }).Start().Run(1800f);
            var names = LearningState.FromJson(twins.Manager.ExportLearningState(), out _).Sessions.SelectMany(s => s.Groups).Select(g => g.Rule).Distinct().ToList();
            Check("STATE D10 two rules with the same name are measured but not saved, with one warning", names.SequenceEqual(new[] { "r2" }) && twins.Effects.Count == 3 && Warnings("Some DDA rules have no name") == 1, string.Join(",", names));
        }

        // ---- Damaged saves.
        {
            var bad = new Dictionary<string, string>
            {
                ["garbage"] = "%%%", ["cut"] = save.Substring(0, save.Length / 2), ["list"] = "[1,2]", ["empty object"] = "{}", ["version 2"] = save.Replace("\"Version\": 1", "\"Version\": 2"),
                ["no sessions"] = "{\"Version\":1}", ["null session"] = "{\"Version\":1,\"Sessions\":[null]}", ["null groups"] = "{\"Version\":1,\"Sessions\":[{\"Id\":\"a\",\"EndedAt\":1}]}",
                ["text for a number"] = System.Text.RegularExpressions.Regex.Replace(save, "\"Count\": \\d+", "\"Count\": \"x\""), ["negative count"] = System.Text.RegularExpressions.Regex.Replace(save, "\"Count\": \\d+", "\"Count\": -5"),
                ["mean out of range"] = System.Text.RegularExpressions.Regex.Replace(save, "\"Mean\": [-0-9.E]+", "\"Mean\": 7"), ["NaN"] = System.Text.RegularExpressions.Regex.Replace(save, "\"Mean\": [-0-9.E]+", "\"Mean\": \"NaN\""),
                ["a field missing"] = System.Text.RegularExpressions.Regex.Replace(save, "\"Variance\": [-0-9.E]+", "\"Other\": 1"), ["skill out of range"] = System.Text.RegularExpressions.Regex.Replace(save, "\"Skill\": [0-9.]+", "\"Skill\": 900"),
                ["unknown direction"] = System.Text.RegularExpressions.Regex.Replace(save, "\"Direction\": \\d", "\"Direction\": 9")
            };
            var wrong = new List<string>();
            foreach (var (name, text) in bad)
            {
                LearningSession.Renew();
                try
                {
                    var w = Player(2, 0.5f, new[] { -0.15f, 0f }).Start(); Attempts(w, 5); w.Run(600f); Debug.Lines.Clear();
                    bool read = w.Manager.ImportLearningState(text);
                    if (read || w.Effects.Count != 0 || Warnings("the state was not used") != 1) wrong.Add(name);
                    w.Run(60f);
                    if (w.Manager.Experience.SkillConfidence != 0f || LearningState.FromJson(w.Manager.ExportLearningState(), out _) == null) wrong.Add(name + " (after)");
                }
                catch (Exception e) { wrong.Add(name + ": " + e.GetType().Name); }
            }
            Check($"STATE E1 {bad.Count} damaged saves: from zero, one warning, no exception, and the game goes on", wrong.Count == 0, string.Join(", ", wrong));

            // Any single damaged character, and any cut.
            int thrown = 0; var r = new Random(5);
            for (int i = 0; i < 3000; i++)
            {
                var chars = save.ToCharArray(); chars[r.Next(chars.Length)] = (char)r.Next(32, 127);
                var text = i % 3 == 0 ? save.Substring(0, r.Next(save.Length)) : new string(chars);
                try { LearningState.FromJson(text, out _); } catch { thrown++; }
            }
            Check("STATE E2 3000 random damages: never an exception", thrown == 0, thrown.ToString());
            LearningSession.Renew(); Debug.Lines.Clear();
            var none = Player(2, 0.5f, new[] { 0f }).Start(); int before = Debug.Lines.Count; bool a = none.Manager.ImportLearningState(null), b = none.Manager.ImportLearningState("");
            Check("STATE E3 no save yet: nothing to read, and no warning", !a && !b && Debug.Lines.Count == before);
        }

        // ---- Encryption.
        {
            const string secret = "a long random secret 7F2k"; const string otherSecret = "a long random secret 7F2K";
            LearningSession.Renew(); var w = Player(2, 0.5f, new[] { -0.15f, 0f }).Start(); w.Manager.ImportLearningState(save);
            var ors = ORS.Instance; string a = ors.ExportLearningState(secret), b = ors.ExportLearningState(secret), plain = ors.ExportLearningState();
            Check("STATE J1 encrypted: nothing of it can be read, and it is different every time", a != b && !a.Contains("Rule") && !Text(a).Contains("Rule") && !Text(a).Contains("Skill"));
            string Text(string t) => System.Text.Encoding.Latin1.GetString(Convert.FromBase64String(t.Substring(LearningCipher.Header.Length)));
            w.Manager.ClearLearningState();
            Check("STATE J2 imported with the same secret: the same state", ors.ImportLearningState(a, secret) && Show(w.Effects) == effects && ors.ExportLearningState() == plain);

            bool Refused(Func<bool> import, string warning) { w.Manager.ImportLearningState(save); Debug.Lines.Clear(); return !import() && w.Effects.Count == 0 && Debug.Lines.Count(l => l.Contains(warning)) == 1 && Debug.Lines.Count == 1; }
            Check("STATE J3 another secret, a state not encrypted: refused, from zero, one warning", Refused(() => ors.ImportLearningState(a, otherSecret), "another secret") && Refused(() => ors.ImportLearningState(plain, secret), "not encrypted"));
            Check("STATE J4 encrypted, but imported without the secret: refused, and the warning says why", Refused(() => ors.ImportLearningState(a), "it is encrypted"));
            Check("STATE J5 a secret that is missing or too short: an error, and null so that the save is not overwritten", Refused(() => ors.ImportLearningState(a, "short"), "at least 16") && ors.ExportLearningState("short") == null && ors.ExportLearningState(null) == null);
            Debug.Lines.Clear(); Check("STATE J6 no save yet: no warning", !ors.ImportLearningState(null, secret) && !ors.ImportLearningState("", secret) && Debug.Lines.Count == 0);

            // Every byte, one at a time: the whole state is protected.
            var data = Convert.FromBase64String(a.Substring(LearningCipher.Header.Length)); int accepted = 0, thrown = 0; var r = new Random(9);
            for (int i = 0; i < data.Length; i++)
            {
                data[i] ^= (byte)(1 << r.Next(8));
                try { if (LearningCipher.Decrypt(LearningCipher.Header + Convert.ToBase64String(data), secret) != null) accepted++; } catch { thrown++; }
                data = Convert.FromBase64String(a.Substring(LearningCipher.Header.Length));
            }
            for (int i = 0; i < 1000; i++) try { if (LearningCipher.Decrypt(a.Substring(0, r.Next(a.Length)), secret) != null) accepted++; } catch { thrown++; }
            Check($"STATE J7 one bit changed in each of the {data.Length} bytes, and 1000 cuts: all refused, no exception", accepted == 0 && thrown == 0, $"{accepted} {thrown}");

            var time = System.Diagnostics.Stopwatch.StartNew(); for (int i = 0; i < 200; i++) LearningCipher.Decrypt(LearningCipher.Encrypt(plain, secret), secret);
            Console.WriteLine($"     encrypting and decrypting {plain.Length} characters: {time.Elapsed.TotalMilliseconds / 200:F2} ms; encrypted {a.Length} characters");
        }

        // ---- Clearing.
        {
            LearningSession.Renew(); var id = LearningSession.Id;
            var w = Player(2, 0.5f, new[] { -0.15f, 0f }).Start(); w.Manager.ImportLearningState(save); w.Run(600f);
            w.Manager.ClearLearningState(); var s = LearningState.FromJson(w.Manager.ExportLearningState(), out _); int shown = w.Effects.Count;
            w.Run(1800f);
            Check("STATE F1 clear: no skill, no session, a new identity; then it learns again", s.Skill == null && s.Sessions.Count == 0 && shown == 0 && LearningSession.Id != id && w.Effects.Count == 2 && w.Effects[0].SessionCount == 1);
        }

        // ---- Limits: sessions kept, half-life.
        {
            HoldoutExperiment X(float halfLife, int max, int min = 3) { var x = new HoldoutExperiment(); x.Configure(true, 0.5f, 1, 30f, min); x.ConfigureSessions(new (string, string)?[] { ("r", "f") }, "now", () => _clock, halfLife, max); return x; }
            SavedSession S(string id, long daysAgo, double applied, double held, int n = 10, int strength = 0, double p = 0.5) => new() { Id = id, EndedAt = _clock - daysAgo * Day, Groups = new() { new SavedGroup {
                Rule = "r", Fingerprint = "f", Direction = (int)DecisionDirection.Easier, State = 0, StrengthClass = strength, Strength = Math.Pow(1.4, strength), Probability = p,
                Applied = new() { Count = n, Mean = applied, Variance = 0.01 }, HeldOut = new() { Count = n, Mean = held, Variance = 0.01 }, HeldOutChange = new() { Count = n, Mean = held, Variance = 0.01 } } } };
            var x = X(30f, 5); x.Import(Enumerable.Range(0, 12).Select(i => S("s" + i, i, 0.2, 0.1)).ToList(), new List<string>());
            Check("STATE G1 only the latest sessions are kept", x.Export().Count == 5 && x.Export().All(s => s.EndedAt >= _clock - 4 * Day));
            x = X(30f, 20); x.Import(new() { S("new", 0, 0.3, 0.1), S("old", 30, 0.0, 0.1) }, new List<string>());
            Check("STATE G2 a session one half-life old weighs half", Near(EffectsOf(x)[0].Effect, 0.2f * 2 / 3 - 0.1f / 3), Show(EffectsOf(x)));
            x = X(0f, 20); x.Import(new() { S("new", 0, 0.3, 0.1), S("old", 30, 0.0, 0.1) }, new List<string>());
            Check("STATE G3 half-life 0: they never fade", Near(EffectsOf(x)[0].Effect, 0.05f));
            x = X(30f, 20, 8); x.Import(new() { S("old", 60, 0.3, 0.1) }, new List<string>()); bool faded = !EffectsOf(x)[0].IsSufficient;
            x.Import(new() { S("old", 60, 0.3, 0.1), S("new", 0, 0.3, 0.1, 6) }, new List<string>());
            Check("STATE G4 old cases stop being enough by themselves, and new ones always add to them", faded && EffectsOf(x)[0].IsSufficient);
            x = X(30f, 20); x.Import(new() { S("a", 0, 0.3, 0.1), S("b", 0, 0.1, 0.1, strength: 4) }, new List<string>());
            Check("STATE G5 very different strengths stay apart", EffectsOf(x).Count == 2 && EffectsOf(x).All(e => e.SessionCount == 1));
            // Sessions that differ in level and in probability: the plain means would mix the two up.
            x = X(0f, 20); var s1 = S("a", 0, 0.5, 0.4, 100, 0, 0.5); var s2 = S("b", 0, 0.1, 0.0, 100, 0, 0.1); s2.Groups[0].Applied.Count = 180; s2.Groups[0].HeldOut.Count = s2.Groups[0].HeldOutChange.Count = 20;
            x.Import(new() { s1, s2 }, new List<string>());
            double plain = (0.5 * 100 + 0.1 * 180) / 280 - 0.4 * 100 / 120;
            Check("STATE G6 sessions with another probability of a holdout do not bias the effect", Near(EffectsOf(x)[0].Effect, 0.1f), $"{EffectsOf(x)[0].Effect}, plain {plain:F3}");
        }

        // ---- The error, when the cases of a session look like each other: 2000 sets of sessions, the effect of a session varies around the true one.
        {
            var r = new Random(12); double Gauss() => Math.Sqrt(-2 * Math.Log(1 - r.NextDouble())) * Math.Cos(2 * Math.PI * r.NextDouble());
            (double pooled, double naive) Cover(int sessions, double spread)
            {
                int ok = 0, okNaive = 0; const int sets = 2000;
                for (int k = 0; k < sets; k++)
                {
                    var l = new List<SessionPool.Entry>(); var a = new SampleStats(); var h = new SampleStats();
                    for (int s = 0; s < sessions; s++)
                    {
                        double level = 0.05 * Gauss(), effect = 0.08 + spread * Gauss(); var e = new SessionPool.Entry { Weight = 1, Probability = 0.5 };
                        for (int i = 0; i < 40; i++) if (r.NextDouble() < 0.5) e.HeldOut.Add(level + 0.05 * Gauss()); else e.Applied.Add(level + effect + 0.05 * Gauss());
                        l.Add(e); a.Add(e.Applied); h.Add(e.HeldOut);
                    }
                    var pa = SessionPool.Applied(l); var ph = SessionPool.HeldOut(l); double err = Math.Abs(pa.Mean - ph.Mean - 0.08);
                    if (err <= 2 * SessionPool.StandardError(l, pa, ph)) ok++;
                    if (err <= 2 * Math.Sqrt(a.Variance / a.Count + h.Variance / h.Count)) okNaive++;
                }
                return (100.0 * ok / sets, 100.0 * okNaive / sets);
            }
            foreach (var n in new[] { 2, 3, 5, 10, 20 })
            {
                var c = Cover(n, 0.05); var same = Cover(n, 0.0);
                Console.WriteLine($"     {n} sessions: truth within 2 standard errors {c.pooled:F0}% (cases taken as independent: {c.naive:F0}%) when the effect varies between sessions, {same.pooled:F0}% when it does not");
                if (n >= 10) Check($"STATE H1 {n} sessions: the error is honest, the one that takes the cases as independent is not", c.pooled >= 90 && c.naive < 85, c.ToString());
            }
        }

        // ---- Several short sessions, through the manager and the text.
        {
            float truth = World.Truth(-0.15f); const int players = 30, sessions = 6;
            double errOne = 0, errAll = 0, mean = 0, se1 = 0, seAll = 0; int one = 0, all = 0, cover = 0;
            for (int g = 0; g < players; g++)
            {
                string state = null;
                for (int s = 0; s < sessions; s++)
                {
                    LearningSession.Renew(); _clock += Day;
                    var w = Player(1000 + g * 50 + s, 0.5f, new[] { -0.15f }, c => c.LearningSettings.HoldoutSeed = 5000 + g * 50 + s).Start(); w.Manager.ImportLearningState(state); w.Run(1800f);
                    state = w.Manager.ExportLearningState(); w.Manager.OnDisable();
                    if (s == 0) { var e = w0(state); if (e.IsSufficient) { one++; errOne += Math.Abs(e.Effect - truth); se1 += e.StandardError; } }
                }
                var f = w0(state); if (!f.IsSufficient) continue;
                all++; mean += f.Effect; errAll += Math.Abs(f.Effect - truth); seAll += f.StandardError; if (Math.Abs(f.Effect - truth) <= 2 * f.StandardError) cover++;
            }
            HoldoutEffect w0(string state) { var x = new HoldoutExperiment(); x.Configure(true, 0.5f, 1); var st = LearningState.FromJson(state, out _); x.ConfigureSessions(new (string, string)?[] { ("r0", st.Sessions[0].Groups[0].Fingerprint) }, "-", () => _clock, 30f, 20); x.Import(st.Sessions, new List<string>()); return EffectsOf(x).FirstOrDefault(); }
            Console.WriteLine($"     30 min sessions, truth {truth:F3}: one session sufficient for {one} of {players} players, mean error {errOne / Math.Max(1, one):F4} (standard error {se1 / Math.Max(1, one):F4}); " +
                              $"{sessions} sessions {all} of {players}, mean {mean / all:F3}, mean error {errAll / all:F4} (standard error {seAll / all:F4}), truth within 2 SE {100 * cover / all}%");
            Check("STATE H2 short sessions together: close to the truth, and closer than one alone", all == players && Math.Abs(mean / all - truth) < 0.01 && errAll / all < 0.7 * errOne / Math.Max(1, one) && cover >= 0.85 * all);
        }

        // ---- The skill over short sessions.
        {
            double keep = 0, reset = 0; const int players = 60; var r = new Random(8);
            for (int g = 0; g < players; g++)
            {
                double p = 20 + 60 * r.NextDouble(); var kept = Est(); SkillEstimator last = null;
                for (int s = 0; s < 6; s++)
                {
                    var next = Est(); if (s > 0) next.Restore(kept.Skill, kept.Uncertainty, kept.AttemptCount, 5f); kept = next; last = Est();
                    for (int i = 0; i < 15; i++) { float d = (float)(100 * r.NextDouble()); bool win = r.NextDouble() < 1 / (1 + Math.Exp((d - p) / 15)); kept.AddAttempt(win, d); last.AddAttempt(win, d); }
                }
                keep += Math.Abs(kept.Skill - p); reset += Math.Abs(last.Skill - p);
            }
            Console.WriteLine($"     skill after 6 sessions of 15 attempts, a day apart: mean error {keep / players:F1} points when saved, {reset / players:F1} when each session starts over");
            Check("STATE H3 a saved skill is closer to the truth than one that starts over", keep < 0.85 * reset, $"{keep / players} {reset / players}");
        }

        // ---- Off: nothing changes.
        {
            LearningSession.Renew(); var baseline = Norm(Program.RunGame(null));
            LearningSession.Renew(); int n = 0;
            var used = Norm(Program.RunGame(null, m => { if (n++ % 50 == 0) m.ImportLearningState(m.ExportLearningState()); return ""; }));
            Check("STATE I1 options off: export and import change nothing", baseline.SequenceEqual(used), FirstDiff(baseline.ToArray(), used));
            LearningSession.Renew(); n = 0; string kept = null;
            var foreign = Norm(Program.RunGame(null, m => { if (n++ == 0) m.ImportLearningState(save); kept = m.ExportLearningState(); return ""; }));
            Check("STATE I2 options off, a real save imported: the same game, and the save is not lost", baseline.SequenceEqual(foreign) && LearningState.FromJson(kept, out _) is { Skill: not null } k && k.Sessions.Count == 1, FirstDiff(baseline.ToArray(), foreign));
        }
    }
}
#endif
