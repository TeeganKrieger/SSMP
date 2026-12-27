// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Linq;
using SSMP.Game.Server.World;
using SSMP.Game.Settings;
using SSMP.Game.World;
using SSMP.Util;

namespace SSMP.Game.Client.World;

/// <summary>
/// The stand-in for the menus in tests: picks by the names given with the launch options (or the settings). Used when
/// one of them, or a join slot (automation from before the worlds), is set.
/// </summary>
internal class OptionsWorldUi : IWorldUi {
    private const string DefaultWorld = "Test world";

    private readonly ModSettings _modSettings;

    private Action<CharacterPick?>? _onPicked;

    public OptionsWorldUi(ModSettings modSettings) => _modSettings = modSettings;

    public static bool Applies(ModSettings modSettings) =>
        LaunchOptions.World != null || LaunchOptions.Character != null ||
        modSettings.World != null || modSettings.Character != null || modSettings.EffectiveJoinSlot.Slot != null;

    public void PickWorld(WorldStore store, Action<string?> onPicked) {
        var name = LaunchOptions.World ?? _modSettings.World ?? DefaultWorld;
        Later(() => {
            string? folder = null;
            try {
                folder = CreateWithOptions(store, name) ?? ServerWorldManager.OpenOrCreate(store, name);
            } catch (Exception e) {
                Logging.Logger.Error($"Could not pick the world '{name}':\n{e}");
            }

            TestEventLog.Log("world_auto_pick", ("world", name), ("folder", folder));
            onPicked(folder);
        });
    }

    public void PickCharacter(
        CharacterList list, string? lastUsedId, string username, bool canEdit, string? notice,
        Action<CharacterPick?> onPicked, Action<CharacterEdit> onEdit
    ) {
        _onPicked = onPicked;
        var name = LaunchOptions.Character ?? _modSettings.Character ?? username;
        var found = list.Characters.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        TestEventLog.Log("world_auto_character", ("name", name), ("new", found == null), ("notice", notice != null));
        // The server takes it for a new character and for one without any, otherwise it ignores it
        var difficulty = LaunchOptions.Difficulty is { } preset &&
                         DifficultyProfile.TryCreateFromPreset(preset, out var chosen)
            ? chosen
            : _modSettings.Difficulty.Clone();
        Later(() => onPicked(found != null
            ? new CharacterPick { Id = found.Id, Difficulty = difficulty }
            : new CharacterPick { NewName = name, Difficulty = difficulty }));
    }

    /// <summary>
    /// A new world of the gamemode of the launch options, if they name one and there is no world of this name yet.
    /// </summary>
    private string? CreateWithOptions(WorldStore store, string name) {
        if (LaunchOptions.Gamemode is not { } text || !Enum.TryParse<Gamemode>(text, true, out var mode)) return null;

        name = name.Trim();
        if (store.List().Any(w => w.Folder.Equals(name, StringComparison.OrdinalIgnoreCase) ||
                                  w.Meta.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ||
            store.Unreadable().Any(f => f.Equals(name, StringComparison.OrdinalIgnoreCase))) return null;

        var preset = RuleCatalog.Presets(mode).FirstOrDefault(p => p.Id == LaunchOptions.Preset);
        var rules = preset?.Create() ?? new WorldRules();
        foreach (var pair in (LaunchOptions.Rules ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) {
            var parts = pair.Split('=');
            if (parts.Length != 2 || RuleCatalog.Find(parts[0].Trim())?.Write(rules, parts[1]) != null) {
                Logging.Logger.Warn($"Ignoring the rule '{pair}'");
            }
        }

        var host = _modSettings.ServerSettings ?? new ServerSettings();
        var settings = host.GetCopy();
        RuleCatalog.ApplyModeDefaults(mode, settings, host);
        return store.Create(WorldSave.Create(name, mode, rules, settings));
    }

    public void UpdateCharacters(CharacterList list) { }

    public void ShowPickError(CharacterPickError error) {
        TestEventLog.Log("world_auto_refused", ("error", error.ToString()));
        var onPicked = _onPicked;
        _onPicked = null;
        Later(() => onPicked?.Invoke(null));
    }

    public void CloseCharacters() => _onPicked = null;

    /// <summary>Like a menu: the answer comes in a later frame.</summary>
    private static void Later(Action action) {
        MonoBehaviourUtil.Instance.StartCoroutine(Routine());
        return;

        IEnumerator Routine() {
            yield return null;
            action();
        }
    }
}
