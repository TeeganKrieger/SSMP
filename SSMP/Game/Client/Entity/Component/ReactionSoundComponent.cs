// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// Sounds of an enemy that no replayed action stands for: the startle of an object that reacts to noises and songs (a
/// noise at the scene host's place never reaches the copy of another player), and the sound of turning around that the
/// facing actions play (they do not run on a copy, which gets its facing as a scale). The scene host says which random
/// clip tables it played, the others play them at their copy. The same goes for the startle of a character who is
/// talked to before the fight (Garmond): only its sounds are sent, the talk itself stays each player's own.
internal class ReactionSoundComponent : EntityComponent {
    /// <summary>Least time between two sends of the same sound: a facing action may flip in frame after frame.</summary>
    private const float RepeatTime = 0.1f;

    /// <summary>The reaction index that stands for a turn.</summary>
    private const byte NoReaction = byte.MaxValue;

    /// <summary>The state of a talk FSM that a noise puts its character in.</summary>
    private const string StartleState = "Startle";

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>The components by the original object of their entity.</summary>
    private static readonly Dictionary<GameObject, ReactionSoundComponent> ByHost = new();

    private static readonly List<Hook> Hooks = [];

    private static readonly Dictionary<string, RandomAudioClipTable> Tables = new();

    private readonly HeroPerformanceSingReaction[] _hostReactions;
    private readonly HeroPerformanceSingReaction[] _clientReactions;
    private readonly List<(HeroPerformanceSingReaction, UnityEngine.Events.UnityAction)> _listeners = [];
    private readonly Dictionary<string, float> _lastSent = new();
    private readonly PlayMakerFSM[] _clientTalks;

    /// <summary>The object, which the dictionary keeps also after Unity has destroyed it.</summary>
    private readonly GameObject _hostKey;

    public ReactionSoundComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject
    ) : base(netClient, entityId, gameObject) {
        _hostKey = gameObject.Host;
        ByHost[_hostKey] = this;

        _hostReactions = gameObject.Host.GetComponentsInChildren<HeroPerformanceSingReaction>(true);
        _clientReactions = gameObject.Client.GetComponentsInChildren<HeroPerformanceSingReaction>(true);
        for (var i = 0; i < _hostReactions.Length && i < NoReaction; i++) {
            var reaction = _hostReactions[i];
            // Other entities below this one have their own sync
            if (IsOfOtherEntity(reaction.transform, gameObject.Host.transform)) continue;

            var index = (byte) i;
            UnityEngine.Events.UnityAction listener = () => OnStartle(index);
            reaction.OnStartleStarted.AddListener(listener);
            _listeners.Add((reaction, listener));
        }

        var talks = TalksOf(gameObject.Host);
        _clientTalks = TalksOf(gameObject.Client);
        for (var i = 0; i < talks.Length && _hostReactions.Length + i < NoReaction; i++) {
            var talk = talks[i];
            if (IsOfOtherEntity(talk.transform, gameObject.Host.transform)) continue;

            EntityInitializer.CheckPreProcessFsm(talk);
            var state = talk.FsmStates.FirstOrDefault(s => s.Name == StartleState);
            if (state == null) continue;

            var names = state.Actions.Select(a => a switch {
                PlayRandomAudioClipTable play => play.Table.Value as RandomAudioClipTable,
                AudioPlayRandomVoiceFromTable voice => voice.audioClipTable,
                _ => null
            }).Where(t => t != null).Select(t => t!.name).ToArray();
            if (names.Length == 0) continue;

            var index = (byte) (_hostReactions.Length + i);
            // The state outlives this component, so the method must not act once that is replaced
            talk.InsertMethod(StartleState, 0, () => {
                if (ByHost.TryGetValue(_hostKey, out var current) && current == this) Send("startle", index, names);
            });
        }
    }

    /// <summary>The talk FSMs of characters below the object.</summary>
    private static PlayMakerFSM[] TalksOf(GameObject root) => root.GetComponentsInChildren<PlayMakerFSM>(true)
        .Where(f => f.FsmName == "Dialogue" && f.gameObject != root)
        .ToArray();

    public static void RegisterHooks() {
        HookTurn<FaceObjectV4>(a => a.ObjectA, a => [a.turnAudioClipTable]);
        HookTurn<FaceObjectV5>(a => a.ObjectA, a => a.turnAudioClipTables);
        HookTurn<FaceObjectTk2dSpriteScale>(a => a.ObjectA, a => [a.turnAudioClipTable]);
    }

    public static void DeregisterHooks() {
        foreach (var hook in Hooks) hook.Dispose();
        Hooks.Clear();
    }

    private static void HookTurn<T>(
        Func<T, FsmOwnerDefault> target,
        Func<T, RandomAudioClipTable?[]?> tables
    ) where T : FsmStateAction {
        try {
            Hooks.Add(new Hook(
                typeof(T).GetMethod("UpdateAnimation", Private), (Action<Action<T>, T>) ((orig, self) => {
                    orig(self);
                    try {
                        OnTurn(self.Fsm.GetOwnerDefaultTarget(target(self)), tables(self));
                    } catch (Exception e) {
                        Logger.Debug($"Could not note a turn sound of {typeof(T).Name}: {e.Message}");
                    }
                })
            ));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {typeof(T).Name} for the sounds of turns: {e.Message}");
        }
    }

    private static void OnTurn(GameObject? turned, RandomAudioClipTable?[]? tables) {
        if (turned == null || tables == null) return;

        var names = tables.Where(t => t != null).Select(t => t!.name).ToArray();
        if (names.Length == 0) return;

        for (var t = turned.transform; t != null; t = t.parent) {
            if (!ByHost.TryGetValue(t.gameObject, out var component)) continue;

            component.Send("turn", NoReaction, names);
            return;
        }
    }

    private void OnStartle(byte index) {
        var reaction = _hostReactions[index];
        var names = new[] { TableOf(reaction, "movementAudioClipTable"), TableOf(reaction, "startleAudioClipTable") }
            .Where(t => t != null).Select(t => t!.name).ToArray();
        if (names.Length > 0) Send("startle", index, names);
    }

    private static RandomAudioClipTable? TableOf(HeroPerformanceSingReaction reaction, string field) =>
        typeof(HeroPerformanceSingReaction).GetField(field, Private)?.GetValue(reaction) as RandomAudioClipTable;

    private void Send(string kind, byte index, string[] names) {
        var host = GameObject.Host;
        if (IsControlled || host == null) return;

        var key = index + " " + string.Join(",", names);
        if (_lastSent.TryGetValue(key, out var last) && Time.unscaledTime - last < RepeatTime) return;

        _lastSent[key] = Time.unscaledTime;

        var data = new EntityNetworkData {
            Type = EntityComponentType.ReactionSound
        };
        data.Packet.Write(index);
        data.Packet.Write((byte) names.Length);
        foreach (var name in names) data.Packet.Write(name);
        SendData(data);

        TestEventLog.Log(
            "entity_sound_sent",
            ("ssmpId", EntityId), ("object", host.name), ("kind", kind), ("tables", string.Join(",", names))
        );
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        var copy = GameObject.Client;
        // A sound of before this player came is over
        if (!IsControlled || alreadyInSceneUpdate || copy == null || !copy.activeInHierarchy) return;

        var index = data.Packet.ReadByte();
        var count = data.Packet.ReadByte();
        var names = new string[count];
        for (var i = 0; i < count; i++) names[i] = data.Packet.ReadString();

        var position = copy.transform.position;
        if (index < _clientReactions.Length && _clientReactions[index] is { } reaction && reaction != null) {
            // The copy heard a noise of this player's own and has played it
            if (reaction.IsStartled) return;

            position = reaction.transform.position;
        } else if (index != NoReaction && index - _clientReactions.Length is var talkIndex &&
                   talkIndex >= 0 && talkIndex < _clientTalks.Length && _clientTalks[talkIndex] is var talk &&
                   talk != null) {
            // This player's own noise has startled the copy, which has played it
            if (talk.gameObject.activeInHierarchy && talk.ActiveStateName == StartleState) return;

            position = talk.transform.position;
        }

        var played = new List<string>();
        foreach (var name in names) {
            var table = FindTable(name);
            if (table == null) continue;

            table.SpawnAndPlayOneShot(position);
            played.Add(name);
        }

        TestEventLog.Log(
            "entity_sound_played",
            ("ssmpId", EntityId), ("object", copy.name), ("kind", index == NoReaction ? "turn" : "startle"),
            ("tables", string.Join(",", played)), ("missing", count - played.Count)
        );
    }

    /// <summary>A loaded table by name: the copy's own actions and components refer to it.</summary>
    private static RandomAudioClipTable? FindTable(string name) {
        if (Tables.TryGetValue(name, out var known) && known != null) return known;

        foreach (var table in Resources.FindObjectsOfTypeAll<RandomAudioClipTable>()) {
            if (table.name != name) continue;

            Tables[name] = table;
            return table;
        }

        return null;
    }

    private static bool IsOfOtherEntity(Transform transform, Transform root) {
        for (var t = transform; t != null && t != root; t = t.parent) {
            if (EntityRegistry.TryGetEntry(t.gameObject, out _)) return true;
        }

        return false;
    }

    /// <inheritdoc />
    public override void Destroy() {
        foreach (var (reaction, listener) in _listeners) {
            if (reaction != null) reaction.OnStartleStarted.RemoveListener(listener);
        }

        _listeners.Clear();
        if (ByHost.TryGetValue(_hostKey, out var component) && component == this) ByHost.Remove(_hostKey);
    }
}
