using FlaxEditor;
using FlaxEditor.Content;
using FlaxEditor.Content.Settings;
using FlaxEditor.GUI;
using FlaxEditor.GUI.ContextMenu;
using FlaxEngine;
using OIDDA;
using System.IO;

namespace OIDDAEditor;

/// <summary>
/// OIDDA Editor
/// </summary>
public class OIDDAEditor : EditorPlugin
{
    string _settingsPath, _settingName= "OIDDASettings";
    JsonAsset _jsonAsset;
    CustomSettingsProxy _settingsProxy;
    MainMenuButton _pluginButton;
    ContextMenuButton _openButton;

    public override void InitializeEditor()
    {
        base.InitializeEditor();

        _settingsPath = Path.Combine(Globals.ProjectContentFolder, "Settings", $"{_settingName}.json");
        if (!File.Exists(_settingsPath))
        {
            Editor.SaveJsonAsset(_settingsPath, new OIDDASettings());
        }
        _jsonAsset = Engine.GetCustomSettings(_settingName);
        if (!_jsonAsset)
        {
            _jsonAsset = Content.LoadAsync<JsonAsset>(_settingsPath);
            GameSettings.SetCustomSettings(_settingName, _jsonAsset);
        }

        _settingsProxy = new CustomSettingsProxy(typeof(OIDDASettings), _settingName);
        Editor.ContentDatabase.AddProxy(_settingsProxy);

        // There is no menu when the editor runs without a window (-headless, as build servers do).
        var menu = Editor.UI?.MainMenu;
        if (menu != null)
        {
            _pluginButton = menu.GetButton("Plugins") ?? menu.AddButton("Plugins");
            _openButton = _pluginButton.ContextMenu.AddButton("Open OIDDA Settings", () =>
            {
                Editor.ContentEditing.Open(_jsonAsset);
            });
        }

        GameCooker.Event += OnBuildEvent;
        Editor.ContentDatabase.Rebuild(true);
    }

    // A competitive game with the default network driver is not built: it would end as soon as it starts.
    void OnBuildEvent(GameCooker.EventType type)
    {
        if (type != GameCooker.EventType.BuildStarted) return;

        var problem = Engine.GetCustomSettings(_settingName)?.GetInstance<OIDDASettings>()?.ProblemWithDriver(GameSettings.Load<NetworkSettings>()?.NetworkDriver);
        if (problem == null) return;

        Debug.LogError($"[OIDDA] The game is not built. {problem}.");
        // The editor still ends with the exit code 0, as for any build that fails: a build server must look for the game, or for this error.
        GameCooker.Cancel();
    }

    public override void DeinitializeEditor()
    {
        GameCooker.Event -= OnBuildEvent;
        Editor.ContentDatabase.RemoveProxy(_settingsProxy);
        _openButton?.Dispose();
        _openButton = null;
        _pluginButton = null;
        Content.UnloadAsset(_jsonAsset);

        base.DeinitializeEditor();
    }

}
