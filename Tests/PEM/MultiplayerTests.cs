using System.Collections.Generic;
using System.Linq;
using OIDDA;
using OIDDA.Data;

// What master learns about one player, kept for each player of this branch: the skill, the saved learning and the holdouts.
static partial class PemTests
{
    static World SkillWorld(float probability = 0f)
    {
        var w = new World(7, probability, 0f);
        w.Config.ExperienceSettings.UseSkillEstimate = true;
        // A measured Difficulty, for the attempts that do not give one (BeginAttempt). It does not count in the score.
        w.Config.Metrics.Add(new Metrics { MetricName = "d", Dimension = ExperienceDimension.Difficulty, Weight = 1, ThresholdMin = 0, ThresholdMax = 100 });
        w.Globals.Values["d"] = 50f;
        return w;
    }

    static int SavedAttempts(string state) => OIDDAManager.ReadLearningState(state)?.Skill?.Attempts ?? 0;

    static void MultiplayerTests()
    {
        // ---- Skill: each player has an estimate of their own.
        {
            var w = SkillWorld().Start();
            var m = w.Manager;
            var p1 = m.RegisterPlayer(1);
            for (int i = 0; i < 6; i++) p1.ReportAttempt(i % 2 == 0, 50f);
            w.Run(5f);

            Check("MP S1 the attempts of a player go to their own estimate", SavedAttempts(m.ExportLearningState(1)) == 6, $"{SavedAttempts(m.ExportLearningState(1))}");
            Check("MP S2 ... not to the default player's", SavedAttempts(m.ExportLearningState()) == 0, $"{SavedAttempts(m.ExportLearningState())}");

            // The same challenge id open for two players: ending it for one leaves it open for the other.
            m.BeginAttempt("boss"); p1.BeginAttempt("boss");
            p1.EndAttempt("boss", true);
            m.EndAttempt("boss", false);
            Check("MP S3 one challenge id, one attempt for each player", SavedAttempts(m.ExportLearningState(1)) == 7 && SavedAttempts(m.ExportLearningState()) == 1,
                $"{SavedAttempts(m.ExportLearningState(1))} {SavedAttempts(m.ExportLearningState())}");
        }

        // ---- Saved learning by player.
        {
            var w = SkillWorld().Start();
            var m = w.Manager;
            var p1 = m.RegisterPlayer(1);
            var p2 = m.RegisterPlayer(2);
            for (int i = 0; i < 5; i++) p1.ReportAttempt(true, 40f);
            w.Run(2f);

            var saved = m.ExportLearningState(1);
            Check("MP L1 a player's state can be imported into another player", m.ImportLearningState(2, saved) && SavedAttempts(m.ExportLearningState(2)) == 5);
            Check("MP L2 ... and the default player is not touched", SavedAttempts(m.ExportLearningState()) == 0);

            m.ClearLearningState(1);
            Check("MP L3 clearing a player forgets only that player", SavedAttempts(m.ExportLearningState(1)) == 0 && SavedAttempts(m.ExportLearningState(2)) == 5);

            Check("MP L4 a player that is not registered: nothing to export, nothing imported",
                m.ExportLearningState(9) == null && !m.ImportLearningState(9, saved));

            // A player who leaves and comes back (parked and resumed) keeps what was learned.
            var parked = m.ParkPlayer(2);
            m.ResumePlayer(3, parked);
            Check("MP L5 a parked player keeps their learning under the new id", SavedAttempts(m.ExportLearningState(3)) == 5);
        }

        // ---- Holdouts: the cases of a player are theirs alone.
        {
            var w = SkillWorld(0.5f).Start(30f);
            var m = w.Manager;
            var p1 = m.RegisterPlayer(1); // the score of this player never moves: none of their rules is about to fire
            w.Run(1200f);

            var mine = new List<HoldoutCase>(); m.GetHoldoutCases(mine);
            var theirs = new List<HoldoutCase>(); p1.GetHoldoutCases(theirs);
            Check("MP H1 the default player has holdout cases", mine.Count > 0, $"{mine.Count}");
            Check("MP H2 another player has none of them", theirs.Count == 0, $"{theirs.Count}");

            // The rules of the default player act on the default player only.
            Check("MP H3 the rules of the default player never change the values of another player", p1.QuickReceiver<float>("v0") == 0f, $"{p1.QuickReceiver<float>("v0")}");
        }

        // ---- Smoothing of the Directors: the config sets it for every player, the group config for the group.
        {
            (float mine, float theirs) Directed(bool director, bool over, float speed)
            {
                var (x, g, c) = Game(100f, 5f, RuleOn("v", new GameplayValue(5f), type: RuleType.Director)); c.UseDirector = true; c.SmoothingSpeed = 0.1f;
                c.UseDirectorSmoothing = director; c.OverrideDirectorSmoothing = over; c.DirectorSmoothingSpeed = speed;
                var m = x.Of(x.Load(null)); var d = m.Director; d.StressRiseRate = d.StressDecayRate = d.FatigueGainRate = 0f; c.DirectorUpdateInterval = 1f;
                var p1 = m.RegisterPlayer(1); x.Run(5f); return (V(g), p1.QuickReceiver<float>("v"));
            }
            var common = Directed(true, false, 0.9f); var own = Directed(true, true, 0.9f); var atOnce = Directed(false, true, 0.9f);
            Check("MP D1 the Director of every player uses the smoothing and the speed of the config", atOnce.theirs < own.theirs && own.theirs < common.theirs && common.theirs < 100f, $"{atOnce} {own} {common}");
            Check("MP D2 ... the same as the default player", Near(common.mine, common.theirs) && Near(own.mine, own.theirs) && Near(atOnce.mine, atOnce.theirs), $"{atOnce} {own} {common}");

            float Grouped(bool group, float speed, bool director)
            {
                var rule = RuleOn("v0", new GameplayValue(1f)); rule.IgnoreScoreFilter = true;
                var w = new World(5, 0f, 0f); w.Config.UseDirector = true; w.Config.UseDirectorSmoothing = w.Config.OverrideDirectorSmoothing = director; w.Config.DirectorSmoothingSpeed = 0.9f;
                w.Start(30f, m => m.GroupConfig = new FlaxEngine.JsonAssetReference<OIDDAGroupConfig> { Instance = new OIDDAGroupConfig { UpdateInterval = 1f, UseSmoothing = group, SmoothingSpeed = speed, GroupRules = new() { rule } } });
                w.Run(5f); return w.Manager.Group.GetValue<float>("v0");
            }
            float whole = Grouped(false, 0.1f, true), slow = Grouped(true, 0.1f, true), fast = Grouped(true, 0.5f, true);
            Check("MP D3 the group uses the smoothing and the speed of its own config", whole < fast && fast < slow && slow < 0f && whole == System.MathF.Round(whole), $"{whole} {fast} {slow}");
            Check("MP D4 ... whatever the config of the players says", Grouped(false, 0.1f, false) == whole && Grouped(true, 0.1f, false) == slow);
        }

        // ---- A player's values without the variables of the level: nothing to read or write, no exception.
        {
            var m = new OIDDAManager();
            var ctx = m.DefaultContext;
            bool ok = true;
            try
            {
                ctx.SetGlobal("x", 1f); ctx.QuickSender("x", 1f); ctx.WriteGlobal("x", 1f);
                ok = ctx.GetGlobal<float>("x") == 0f && ctx.QuickReceiver<float>("x") == 0f;
            }
            catch { ok = false; }
            Check("MP V1 no variables yet: values are default and writes are ignored", ok);
        }
    }
}
