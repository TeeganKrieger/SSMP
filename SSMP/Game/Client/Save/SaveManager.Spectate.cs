// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Reflection;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The character while its player watches others (see <see cref="Spectate.WorldSpectator"/>): the watched rooms are
/// loaded by the game as if the player went there, and write into PlayerData and SceneData. Both are taken down at the
/// start and put back at the end, followed by what the server sent meanwhile, so that the world is up to date and
/// nothing else has changed. Nothing is sent in between.
/// </summary>
internal partial class SaveManager {
    /// <summary>
    /// What may change for the character while its player watches: a Steel Soul character that can no longer come back.
    /// </summary>
    private static readonly HashSet<string> KeptWhileSpectating = [nameof(PlayerData.permadeathMode)];

    private (string Player, string Scene)? _atSpectate;

    /// <summary>What the server changed since, in order.</summary>
    private readonly List<Action> _sinceSpectate = [];

    public void BeginSpectating() {
        _atSpectate = (
            SaveDataUtility.SerializeSaveData(PlayerData.instance),
            SaveDataUtility.SerializeSaveData(SceneData.instance)
        );
        _sinceSpectate.Clear();
    }

    /// <summary>The game is left: there is nothing to put back.</summary>
    public void DropSpectating() {
        _atSpectate = null;
        _sinceSpectate.Clear();
    }

    public void EndSpectating() {
        if (_atSpectate is not { } taken) return;

        _atSpectate = null;
        var pd = PlayerData.instance;
        var gm = global::GameManager.instance;
        var then = SaveDataUtility.DeserializeSaveData<PlayerData>(taken.Player);
        var changed = new List<string>();
        // Field by field: the game holds on to the object itself
        foreach (var field in typeof(PlayerData).GetFields(BindingFlags.Instance | BindingFlags.Public)) {
            if (field.IsNotSerialized || field.IsInitOnly || KeptWhileSpectating.Contains(field.Name)) continue;

            var before = field.GetValue(then);
            var now = field.GetValue(pd);
            if (Equals(before, now)) continue;
            if (before != null && now != null && !field.FieldType.IsValueType && field.FieldType != typeof(string) &&
                SaveDataUtility.SerializeSaveData(before) == SaveDataUtility.SerializeSaveData(now)) continue;

            field.SetValue(pd, before);
            changed.Add(field.Name);
        }

        var sceneData = SaveDataUtility.DeserializeSaveData<SceneData>(taken.Scene);
        // What a rest brings back (dead enemies and the like) is never written with a save, so it did not survive the
        // trip: taken over as it is now
        var live = SceneData.instance;
        live.PersistentBools.Mutate(data => {
            if (data.IsSemiPersistent) sceneData.PersistentBools.SetValue(data);
        });
        live.PersistentInts.Mutate(data => {
            if (data.IsSemiPersistent) sceneData.PersistentInts.SetValue(data);
        });
        SceneData.instance = sceneData;
        gm.sceneData = sceneData;

        foreach (var change in _sinceSpectate) {
            try {
                change();
            } catch (Exception e) {
                Logger.Error($"Could not apply a change of the world again:\n{e}");
            }
        }

        TestEventLog.Log(
            "spectate_world_restored", ("changedFields", changed.Count), ("fields", changed.GetRange(
                0, System.Math.Min(changed.Count, 40)
            )), ("fromServer", _sinceSpectate.Count)
        );
        _sinceSpectate.Clear();

        CollectableItemManager.IncrementVersion();
        QuestManager.IncrementVersion();
        // What is in the data now is no change of this player
        _persistentFsmData.Clear();
        if (_lastPlayerData != null) ResetLastPlayerData();
        _jsonValues.Clear();
    }

    /// <summary>Note a change from the server while its player watches.</summary>
    private void NoteWhileSpectating(Action change) {
        if (_atSpectate != null) _sinceSpectate.Add(change);
    }

    private void NoteWhileSpectating(SaveUpdate update) {
        var index = update.SaveDataIndex;
        // Not values of the character: nothing to apply again
        if (index is SaveUpdate.HostPresenceIndex or SaveUpdate.RollOwnerIndex) return;

        var value = update.Value;
        NoteWhileSpectating(() => UpdateSaveWithData(index, value, false));
    }
}
