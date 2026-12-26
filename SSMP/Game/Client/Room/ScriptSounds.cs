// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Entity.Action;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Random = UnityEngine.Random;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Sounds that a script of the room plays at an enemy (the Conchflies' screams come from the "Boss AI" of the room,
/// which orders their attacks). That script only runs on for the scene host: another player's waits for a start that
/// their copies of the enemies never give. So the scene host says where it played one, and it is played there.
/// </summary>
internal class ScriptSounds {
    public const string PulseType = "sfx";

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly Func<bool?> _isSceneHost;
    private readonly Action<string> _send;
    private readonly List<Hook> _hooks = [];

    /// <summary>The actions that this player's own scripts have run in this room: those are heard already.</summary>
    private readonly HashSet<string> _own = [];

    public ScriptSounds(Func<bool?> isSceneHost, Action<string> send) {
        _isSceneHost = isSceneHost;
        _send = send;
    }

    public void RegisterHooks() {
        // The method that plays, not OnEnter: a delayed one plays later, where the enemy is by then
        Add<AudioPlayerOneShot>(a => a.spawnPoint);
        Add<AudioPlayerOneShotSingle>(a => a.spawnPoint);
        Add<AudioPlayerOneShotSingleV2>(a => a.spawnPoint);
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
    }

    public void Clear() => _own.Clear();

    private void Add<T>(Func<T, FsmGameObject?> spawnPoint) where T : FsmStateAction {
        try {
            _hooks.Add(new Hook(
                typeof(T).GetMethod("DoPlayRandomClip", Private), (Action<Action<T>, T>) ((orig, self) => {
                    orig(self);
                    try {
                        Note(self, spawnPoint(self));
                    } catch (Exception e) {
                        Logger.Debug($"Could not note a sound of {typeof(T).Name}: {e.Message}");
                    }
                })
            ));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {typeof(T).Name} for the sounds of room scripts: {e.Message}");
        }
    }

    private void Note(FsmStateAction action, FsmGameObject? spawnPoint) {
        var owner = action.Fsm?.GameObject;
        var point = spawnPoint?.Value;
        // An enemy's own sounds are replayed with its actions; a sound elsewhere in the room is the room's own matter
        if (owner == null || point == null || IsOfEnemy(owner.transform) || !IsOfEnemy(point.transform)) return;

        var index = Array.IndexOf(action.State.Actions, action);
        if (index < 0 || _isSceneHost() is not { } host) return;

        var key = $"{RoomSync.PathOf(owner.transform)}|{action.Fsm!.Name}|{action.State.Name}|" +
                  index.ToString(Invariant);
        if (!host) {
            _own.Add(key);
            return;
        }

        var at = point.transform.position;
        _send(string.Format(Invariant, "{0}|{1}|{2:0.##}|{3:0.##}|{4:0.##}", PulseType, key, at.x, at.y, at.z));
    }

    private static bool IsOfEnemy(Transform transform) {
        for (var t = transform; t != null; t = t.parent) {
            if (RegisterRelay.IsSyncedEntity?.Invoke(t.gameObject) == true) return true;
        }

        return false;
    }

    /// <summary>Play what the script of the scene host played.</summary>
    public void OnMessage(string[] parts) {
        if (parts.Length < 8 || _isSceneHost() != false) return;

        var key = string.Join("|", parts, 1, 4);
        if (_own.Contains(key)) return;

        var owner = RoomSync.FindByPath<Transform>(parts[1]);
        var fsm = owner == null
            ? null
            : owner.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == parts[2]);
        if (fsm == null) return;

        EntityInitializer.CheckPreProcessFsm(fsm);
        var actions = fsm.FsmStates.FirstOrDefault(s => s.Name == parts[3])?.Actions;
        var index = int.Parse(parts[4], Invariant);
        if (actions == null || index < 0 || index >= actions.Length) return;

        var position = new Vector3(
            float.Parse(parts[5], Invariant), float.Parse(parts[6], Invariant), float.Parse(parts[7], Invariant)
        );
        var clip = actions[index] switch {
            AudioPlayerOneShot many => Play(
                many.audioPlayer, position, Choose(many), many.pitchMin, many.pitchMax, many.volume
            ),
            AudioPlayerOneShotSingle one => Play(
                one.audioPlayer, position, one.audioClip.Value as AudioClip, one.pitchMin, one.pitchMax, one.volume
            ),
            AudioPlayerOneShotSingleV2 one => Play(
                one.audioPlayer, position, one.audioClip.Value as AudioClip, one.pitchMin, one.pitchMax, one.volume
            ),
            _ => null
        };
        if (clip == null) return;

        TestEventLog.Log(
            "script_sound_played", ("object", fsm.gameObject.name), ("fsm", parts[2]), ("state", parts[3]),
            ("clip", clip)
        );
    }

    private static AudioClip? Choose(AudioPlayerOneShot action) {
        var index = ActionHelpers.GetRandomWeightedIndex(action.weights);
        return index >= 0 && index < action.audioClips.Length ? action.audioClips[index] : null;
    }

    private static string? Play(
        FsmGameObject player, Vector3 position, AudioClip? clip, FsmFloat pitchMin, FsmFloat pitchMax, FsmFloat volume
    ) {
        var prefab = player.Value;
        if (prefab == null || clip == null) return null;

        var source = prefab.Spawn(position, Quaternion.Euler(Vector3.up)).GetComponent<AudioSource>();
        if (source == null) return null;

        source.pitch = Random.Range(pitchMin.Value, pitchMax.Value);
        source.volume = volume.Value;
        source.PlayOneShot(clip);
        return clip.name;
    }
}
