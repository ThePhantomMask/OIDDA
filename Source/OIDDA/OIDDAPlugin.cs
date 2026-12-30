using FlaxEditor.Content.Settings;
using FlaxEngine;
using OIDDA.Data;
using System;
using System.Collections.Generic;
using System.IO;

namespace OIDDA;

/// <summary>
/// OIDDA Plugin
/// </summary>
public class OIDDAPlugin : GamePlugin
{
    private static OIDDAPlugin _instance;

    /// <summary>
    /// Cached plugin instance (PluginManager lookup only happens until Initialize runs).
    /// </summary>
    public static OIDDAPlugin Instance => _instance ??= PluginManager.GetPlugin<OIDDAPlugin>();

    public OIDDASettings Settings;
    public OIDDAManager Manager;

    public GameplayGlobals CurrentGlobals;
    public List<StaticORSAgentEntry> CurrentStaticORSAgents;
    public JsonAssetReference<OIDDAConfig> CurrentOIDDAConfig;

    // What a loaded scene with an OIDDAManager uses. The Current... fields are those of the last one loaded: the others wait until it is unloaded.
    private sealed class SceneBinding
    {
        public Guid Scene;
        public OIDDAManager Manager;
        public GameplayGlobals Globals;
        public List<StaticORSAgentEntry> StaticORSAgents;
        public JsonAssetReference<OIDDAConfig> Config;
    }

    private readonly List<SceneBinding> _scenes = new();

    public OIDDAPlugin()
    {
        const string description =
            "A plugin that adds intelligent difficulty adaptation system designed to create personalised and seamless gaming experiences.\n" +
            "Simple and out-of-the-box way.\n";

        _description = new PluginDescription()
        {
            Name = "OIDDA",
            Category = "Other",
            Author = "Phantom Raptor Studio",
            RepositoryUrl = "https://github.com/ThePhantomMask/OIDDA",
            Description = description,
            Version = new Version(0, 9, 2550),
            IsAlpha = false,
            IsBeta = true,
        };
    }

    private int FindIndex(Scene scene)
    {
        if (Settings.GlobalType == GlobalType.Single) return 0;
        return Settings.Globals == null ? -1 : Settings.Globals.FindIndex(mg => scene.HasTag(Tags.Get(mg.Tag)));
    }

    private static bool HasIndex<T>(List<T> list, int index) => list != null && index >= 0 && index < list.Count;

    public override void Initialize()
    {
        base.Initialize();

        _instance = this;
        LearningSession.Renew(); // in the editor the code can stay loaded from one play to the next
        var settingsAsset = Engine.GetCustomSettings("OIDDASettings");
        if (!settingsAsset)
        {
            Debug.LogError("OIDDA settings asset not found. Open Plugins > Open OIDDA Settings in the editor.");
            return;
        }

        Settings = settingsAsset.CreateInstance<OIDDASettings>();
        var settings = GameSettings.Load();
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), settings.CompanyName, settings.ProductName, Settings.FolderName);
        if (!Directory.Exists(path)) Directory.CreateDirectory(path);
        
        Level.SceneLoaded += OnSceneLoaded;
        Level.SceneUnloaded += OnSceneUnloaded;
    }

    public override void Deinitialize()
    {
        Level.SceneLoaded -= OnSceneLoaded;
        Level.SceneUnloaded -= OnSceneUnloaded;
        _scenes.Clear();
        Activate();
        _instance = null;
        base.Deinitialize();
    }

    private void OnSceneLoaded(Scene currentscene, Guid guid)
    {
        _scenes.RemoveAll(s => s.Scene == guid || !s.Manager);

        var manager = Settings != null ? currentscene.FindScript<OIDDAManager>() : null;
        if (!manager)
        {
            // A piece of a level loaded on top of it: the level below goes on. With nothing below, nothing of the previous scene is kept.
            Activate();
            #if FLAX_EDITOR
                if (Settings != null && !Manager) Debug.LogError("No actor with OIDDAManager script found in scene!");
            #endif
            return;
        }

        var binding = new SceneBinding { Scene = guid, Manager = manager };
        Bind(binding, currentscene);
        _scenes.Add(binding);
        Activate();
    }

    private void OnSceneUnloaded(Scene scene, Guid guid)
    {
        if (_scenes.RemoveAll(s => s.Scene == guid) > 0) Activate();
    }

    // The last scene loaded is the one in use. Its scripts were enabled before the engine said that it is loaded, so the manager starts from here.
    private void Activate()
    {
        var binding = _scenes.Count > 0 ? _scenes[^1] : null;
        Manager = binding?.Manager;
        CurrentGlobals = binding?.Globals;
        CurrentStaticORSAgents = binding?.StaticORSAgents;
        CurrentOIDDAConfig = binding != null ? binding.Config : default;
        if (Manager) Manager.OnSceneReady();
    }

    private void Bind(SceneBinding binding, Scene currentscene)
    {
        // One OIDDAManager for each scene: with more, the plugin uses only the one found first and the others would never be connected.
        if (Level.GetScripts<OIDDAManager>(currentscene).Length > 1)
            Debug.LogWarning($"[OIDDA] Scene '{currentscene.Name}' has more than one OIDDAManager. Only one is used: remove the others.");

        int currentIndex = FindIndex(currentscene);
        if (currentIndex < 0) return;

        bool single = Settings.GlobalType == GlobalType.Single;

        binding.StaticORSAgents = HasIndex(Settings.StaticORSGroup, currentIndex) ? Settings.StaticORSGroup[currentIndex] : null;

        binding.Globals = single ? Settings.Global
            : HasIndex(Settings.Globals, currentIndex) ? Settings.Globals[currentIndex].GlobalValue : null;

        if (!binding.Globals)
        {
           #if FLAX_EDITOR
                Debug.LogError($"No OIDDA {(single ? "Global" : "Globals")} found.\nPlease check your OIDDA settings.");
           #endif
            return;
        }

        binding.Config = single ? Settings.Config
            : HasIndex(Settings.Configs, currentIndex) ? Settings.Configs[currentIndex] : default;

        if (!binding.Config)
        {
           #if FLAX_EDITOR
                Debug.LogError($"No OIDDA {(single ? "Config" : "Configs")} found.\nPlease check your OIDDA settings.");
           #endif
        }
    }
}
