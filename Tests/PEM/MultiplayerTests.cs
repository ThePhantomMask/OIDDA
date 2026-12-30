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
