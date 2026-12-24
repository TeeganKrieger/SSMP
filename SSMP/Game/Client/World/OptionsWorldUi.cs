using System;
using System.Collections;
using System.Collections.Generic;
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
        LaunchOptions.World != null || LaunchOptions.Character != null || LaunchOptions.Export != null ||
        modSettings.World != null || modSettings.Character != null || modSettings.EffectiveJoinSlot.Slot != null;

    public void PickWorld(WorldStore store, Action<string?> onPicked) {
        var name = LaunchOptions.World ?? _modSettings.World ?? DefaultWorld;
        Later(() => {
            string? folder = null;
            try {
                folder = ServerWorldManager.OpenOrCreate(store, name);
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
        Later(() => onPicked(found != null ? new CharacterPick { Id = found.Id } : new CharacterPick { NewName = name }));
    }

    public void UpdateCharacters(CharacterList list) { }

    public void ShowPickError(CharacterPickError error) {
        TestEventLog.Log("world_auto_refused", ("error", error.ToString()));
        var onPicked = _onPicked;
        _onPicked = null;
        Later(() => onPicked?.Invoke(null));
    }

    public void CloseCharacters() => _onPicked = null;

    /// <summary>The option is <c>world|character|slot</c>.</summary>
    public void PickExport(WorldStore store, IReadOnlyList<ExportSlot> slots, Action<ExportChoice?> onPicked) {
        var parts = LaunchOptions.Export?.Split('|');
        ExportChoice? choice = null;
        if (parts is { Length: 3 } && int.TryParse(parts[2], out var slot)) {
            var world = store.List().FirstOrDefault(w => w.Meta.Name.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
            var save = world == null ? null : store.Load(world.Folder, out _);
            var character = save?.Characters.FirstOrDefault(
                c => c.Value.Name.Equals(parts[1], StringComparison.OrdinalIgnoreCase)
            );
            if (character?.Value != null) choice = new ExportChoice(world!.Folder, character.Value.Key, slot);
        }

        TestEventLog.Log("world_auto_export", ("found", choice != null));
        Later(() => onPicked(choice));
    }

    public void ShowExportResult(string? error) => TestEventLog.Log("world_auto_export_result", ("error", error));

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
