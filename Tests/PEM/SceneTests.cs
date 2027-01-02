#if PEM
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FlaxEngine;
using OIDDA;
using OIDDA.Data;

// Levels loaded one after the other or on top of each other, and the connections of the ORS. The order of the events is the one of the engine
// (Level.cpp): the scripts of a scene are enabled before SceneLoaded, and disabled before SceneUnloaded.
static partial class PemTests
{
    sealed class Levels
    {
        public readonly OIDDAPlugin Plugin = new();
        public float Cooldown = 5f;
        readonly Dictionary<Scene, (Guid id, OIDDAManager manager)> _loaded = new();

        public Levels(GlobalType type)
        {
            Time.GameTime = 0f; Debug.Lines.Clear();
            typeof(OIDDAPlugin).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static).SetValue(null, Plugin);
            Plugin.Settings = new OIDDASettings { UpdateInterval = 0.5f, GlobalType = type, Globals = new(), Configs = new(), StaticORSGroup = new() };
        }

        public static GameplayGlobals Variables() { var g = new GameplayGlobals(); g.Values["s"] = 0.95f; g.Values["v"] = 100f; return g; }

        /// <summary> A config whose only rule takes "step" from v while the game is too hard. </summary>
        public static OIDDAConfig Config(float step)
        {
            var c = new OIDDAConfig { UseDirector = false, UseDDASmoothing = false, UseDirectorSmoothing = false, DirectorUpdateInterval = 0f };
            c.Metrics.Add(new Metrics { MetricName = "s", Weight = 1, ThresholdMin = 0, ThresholdMax = 1 });
            c.Rules.Add(new Rule { RuleName = "r", Values = new() { new RuleValue { TargetGlobal = "v", Value = new GameplayValue(step), Operator = AdjustmentOperator.Subtract } } });
            return c;
        }

        public GameplayGlobals Add(string tag, float step)
        {
            var g = Variables();
            Plugin.Settings.Globals.Add(new MultipleGlobals { Tag = tag, GlobalValue = g });
            Plugin.Settings.Configs.Add(new JsonAssetReference<OIDDAConfig> { Instance = Config(step) });
            Plugin.Settings.StaticORSGroup.Add(new() { new StaticORSAgentEntry { Key = "agent", Value = new IORSAgentS { GlobalVariable = "v", ORSType = ORSType.ReceiverSender } } });
            return g;
        }

        void Raise(string handler, Scene s, Guid id) =>
            typeof(OIDDAPlugin).GetMethod(handler, BindingFlags.NonPublic | BindingFlags.Instance)?.Invoke(Plugin, new object[] { s, id });

        public Scene Load(string tag, bool withManager = true)
        {
            var m = withManager ? new OIDDAManager { AdjustmentCooldown = Cooldown } : null; var s = new Scene { SceneTag = tag, Found = m }; var id = Guid.NewGuid();
            _loaded[s] = (id, m);
            m?.OnEnable(); m?.OnStart();
            Raise("OnSceneLoaded", s, id);
            return s;
        }

        public void Unload(Scene s)
        {
            var (id, m) = _loaded[s]; _loaded.Remove(s);
            m?.OnDisable();
            Raise("OnSceneUnloaded", s, id);
        }

        public OIDDAManager Of(Scene s) => _loaded[s].manager;

        /// <summary> Every manager that is loaded updates, as in the engine. Returns how many updates threw. </summary>
        public int Run(float seconds)
        {
            int thrown = 0; const float dt = 0.1f;
            for (float t = 0f; t < seconds; t += dt)
            {
                Time.DeltaTime = dt; Time.GameTime += dt;
                foreach (var (_, m) in _loaded.Values.ToList())
                    try { m?.OnUpdate(); } catch (Exception) { thrown++; }
            }
            return thrown;
        }
    }

    static string Thrown(Action a) { try { a(); return ""; } catch (Exception e) { return (e.InnerException ?? e).GetType().Name; } }
    static float V(GameplayGlobals g) => (float)g.Values["v"];

    static void SceneTests()
    {
        // ---- One level after the other.
        {
            var x = new Levels(GlobalType.Multiple); var a = x.Add("A", 1f); var b = x.Add("B", 10f);
            var first = x.Load("A"); x.Run(6f); x.Unload(first); float left = V(a);
            var second = x.Load("B"); int thrown = x.Run(6f);
            Check("SCENE A1 Multiple: the second level acts on its own variables, with its own config", left == 99f && V(a) == 99f && V(b) == 90f && thrown == 0, $"A {left} -> {V(a)}, B {V(b)}, {thrown} exceptions");
            Check("SCENE A2 ... also the config of the Director", ReferenceEquals(x.Of(second).Director.currentConfig, x.Plugin.Settings.Configs[1].Instance));

            x = new Levels(GlobalType.Multiple); a = x.Add("A", 1f); b = x.Add("B", 10f);
            first = x.Load("A"); x.Run(6f); second = x.Load("B"); x.Unload(first); x.Run(6f);
            Check("SCENE A3 the new level loaded before the old one is unloaded", V(b) == 90f && ReferenceEquals(x.Plugin.Manager, x.Of(second)), $"B {V(b)}");

            x.Unload(second);
            Check("SCENE A4 no level left: nothing of it stays, and the ORS does nothing", x.Plugin.Manager is null && x.Plugin.CurrentGlobals is null && Thrown(() => ORS.Instance.QuickSender("v", 1f)) == "" && V(b) == 90f);

            var g = Levels.Variables(); x = new Levels(GlobalType.Single); x.Plugin.Settings.Global = g; x.Plugin.Settings.Config = new JsonAssetReference<OIDDAConfig> { Instance = Levels.Config(1f) };
            first = x.Load(null); x.Run(6f); x.Unload(first); x.Load(null); x.Run(6f);
            Check("SCENE A5 Single: every level uses the same variables, as before", V(g) == 98f, $"{V(g)}");
        }

        // ---- One scene on top of the other.
        {
            var x = new Levels(GlobalType.Multiple); var a = x.Add("A", 1f); var b = x.Add("B", 10f);
            var level = x.Load("A"); x.Run(1f);
            var piece = x.Load("piece", withManager: false); int thrown = x.Run(5f);
            Check("SCENE B1 a scene with no manager on top: the level goes on", thrown == 0 && V(a) == 99f && ReferenceEquals(x.Plugin.Manager, x.Of(level)), $"{thrown} exceptions, v {V(a)}");
            x.Unload(piece); thrown = x.Run(5f);
            Check("SCENE B2 ... also after it is unloaded", thrown == 0 && V(a) == 98f && ReferenceEquals(x.Plugin.Manager, x.Of(level)), $"{thrown} exceptions, v {V(a)}");

            var top = x.Load("B"); x.Run(6f);
            Check("SCENE B3 a scene with its own manager on top: only that one acts, on its own variables", V(a) == 98f && V(b) == 90f, $"A {V(a)}, B {V(b)}");
            x.Unload(top); thrown = x.Run(6f);
            Check("SCENE B4 ... and when it is unloaded the level below goes on, on its own", V(a) == 97f && V(b) == 90f && thrown == 0 && ReferenceEquals(x.Plugin.CurrentGlobals, a), $"A {V(a)}, B {V(b)}, {thrown} exceptions");
        }

        {
            var x = new Levels(GlobalType.Multiple); var a = x.Add("A", 1f); x.Add("B", 10f);
            var level = x.Load("A"); x.Run(6f); var top = x.Load("B"); var m = x.Of(level);
            m.OnDisable(); m.OnEnable(); x.Unload(top); x.Run(6f); var o = new ORS(); o.ConnectORSAgent("agent");
            Check("SCENE B5 disabled and enabled again under another scene: it starts again when that one is unloaded", V(a) == 98f && o.IsConnected && m.ExportLearningState() != null, $"{V(a)} {o.IsConnected}");
        }

        // ---- The game speaks first.
        {
            var x = new Levels(GlobalType.Multiple); var a = x.Add("A", 1f); x.Load("A");
            string thrown = Thrown(() => ORS.Instance.QuickSender("v", 50f));
            Check("SCENE C1 a value sent before the first update of the manager arrives", thrown == "" && V(a) == 50f && ORS.Instance.QuickReceiver<float>("v") == 50f, thrown);
            var o = new ORS(); o.ConnectORSAgent("agent");
            Check("SCENE C2 ... and a static agent can connect", o.IsConnected && o.TrySenderValue(40f) && V(a) == 40f);

            x = new Levels(GlobalType.Multiple); x.Load("no such level"); o = new ORS(); var y = new ORS(); bool sent = true; float read = 1f;
            thrown = Thrown(() => { y.QuickSender("v", 1f); read = y.QuickReceiver<float>("v"); o.ConnectORSAgent(ORSType.ReceiverSender); sent = o.TrySenderValue("v", 1f) || o.TryReceiverValue<float>("v", out _); });
            Check("SCENE C3 a level with no variables: nothing is sent nor read, and nothing throws", thrown == "" && !sent && read == 0f, thrown);
        }

        // ---- Connections.
        {
            var x = new Levels(GlobalType.Multiple); x.Add("A", 1f); var level = x.Load("A"); x.Run(0.2f);
            string thrown = Thrown(() => new ORS().DisconnectORSAgent()) + Thrown(() => new ORS().DisconnectORSAgent(ORSType.ReceiverSender)) + Thrown(() => new ORS().ConnectORSAgent(null));
            Check("SCENE D1 disconnecting what was never connected, or connecting to no name, does nothing", thrown == "", thrown);
            var o = new ORS(); o.ConnectORSAgent("agent"); o.DisconnectORSAgent(); o.DisconnectORSAgent(); bool off = !o.IsConnected; o.ConnectORSAgent("agent");
            Check("SCENE D2 disconnected twice, the next connection works", off && o.IsConnected);
            var p = new ORS(); p.ConnectORSAgent("agent"); o.DisconnectORSAgent();
            Check("SCENE D3 two connected, one leaves: the other stays", p.IsConnected && p.TrySenderValue(1f));
            var d = new ORS(); d.ConnectORSAgent(ORSType.ReceiverSender); d.DisconnectORSAgent(ORSType.ReceiverSender); d.DisconnectORSAgent(ORSType.ReceiverSender);
            Check("SCENE D4 a dynamic agent disconnected twice", !d.IsConnected);
        }
    }
}
#endif
