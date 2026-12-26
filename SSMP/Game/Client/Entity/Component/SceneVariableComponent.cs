// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// Keeps the switches and counters that a boss sets on the FSMs of its room (which guard is dead). The replayed action
/// only reaches the players who are in the scene at that moment; a later entrant who then took over as scene host had
/// a room that never learned of the first death, and the fight could not end. The scene host sends the whole record,
/// the server keeps the last one for later entrants.
internal class SceneVariableComponent : EntityComponent {
    /// <summary>
    /// A variable of an FSM of a room object.
    /// </summary>
    private readonly record struct Key(string Path, string Fsm, string Variable, bool IsBool);

    /// <summary>
    /// Most variables per entity.
    /// </summary>
    private const int MaxVariables = 32;

    private readonly Dictionary<Key, int> _values = new();

    public SceneVariableComponent(NetClient netClient, ushort entityId, HostClientPair<GameObject> gameObject) : base(
        netClient, entityId, gameObject
    ) {
    }

    /// <summary>
    /// Whether the given action can set a variable that this component records.
    /// </summary>
    public static bool IsVariableAction(FsmStateAction action) => action is SetFsmBool or SetFsmInt;

    /// <summary>
    /// Scene host: record an action that was just entered.
    /// </summary>
    public void Note(FsmStateAction action) {
        var host = GameObject.Host;
        if (IsControlled || host == null || action.Fsm == null) {
            return;
        }

        var (owner, fsmName, variable, value, isBool) = action switch {
            SetFsmBool set => (set.gameObject, set.fsmName?.Value, set.variableName?.Value,
                set.setValue?.Value == true ? 1 : 0, true),
            SetFsmInt set => (set.gameObject, set.fsmName?.Value, set.variableName?.Value,
                set.setValue?.Value ?? 0, false),
            _ => (null, null, null, 0, false)
        };
        if (owner == null || string.IsNullOrEmpty(variable)) {
            return;
        }

        // Only room objects: the boss itself and other entities have their own sync
        var target = action.Fsm.GetOwnerDefaultTarget(owner);
        if (target == null || target.scene != host.scene || target.transform.IsChildOf(host.transform) ||
            EntityRegistry.TryGetEntry(target, out _)) {
            return;
        }

        var path = target.name;
        for (var parent = target.transform.parent; parent != null; parent = parent.parent) {
            path = parent.name + "/" + path;
        }

        var key = new Key(path, fsmName ?? "", variable, isBool);
        if (_values.TryGetValue(key, out var last) && last == value ||
            _values.Count >= MaxVariables && !_values.ContainsKey(key)) {
            return;
        }

        _values[key] = value;
        Send();
    }

    private void Send() {
        var data = new EntityNetworkData {
            Type = EntityComponentType.SceneVariables
        };
        data.Packet.Write((byte) _values.Count);
        foreach (var (key, value) in _values) {
            data.Packet.Write(key.Path);
            data.Packet.Write(key.Fsm);
            data.Packet.Write(key.Variable);
            data.Packet.Write(key.IsBool);
            data.Packet.Write(value);
        }

        SendData(data);
        TestEventLog.Log("entity_scene_variables_sent", ("ssmpId", EntityId), ("count", _values.Count));
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        // The scene host is the source of these values
        if (!IsControlled) {
            return;
        }

        var count = data.Packet.ReadByte();
        for (var i = 0; i < count; i++) {
            var key = new Key(
                data.Packet.ReadString(), data.Packet.ReadString(), data.Packet.ReadString(), data.Packet.ReadBool()
            );
            var value = data.Packet.ReadInt();
            // Kept to continue the record after taking over as scene host
            _values[key] = value;

            // Players who were present got the action itself; setting a value again could repeat an order that the
            // room's FSM has already answered
            if (alreadyInSceneUpdate) {
                Apply(key, value);
            }
        }
    }

    private void Apply(Key key, int value) {
        var target = Find(key.Path);
        var fsm = target == null ? null : ActionHelpers.GetGameObjectFsm(target, key.Fsm);
        var applied = false;
        if (fsm != null) {
            if (key.IsBool) {
                var variable = fsm.FsmVariables.FindFsmBool(key.Variable);
                if (variable != null) {
                    variable.Value = value != 0;
                    applied = true;
                }
            } else {
                var variable = fsm.FsmVariables.FindFsmInt(key.Variable);
                if (variable != null) {
                    variable.Value = value;
                    applied = true;
                }
            }
        }

        TestEventLog.Log(
            "entity_scene_variable_applied",
            ("ssmpId", EntityId), ("object", key.Path), ("variable", key.Variable), ("value", value),
            ("applied", applied)
        );
    }

    private GameObject? Find(string path) {
        if (GameObject.Client == null) {
            return null;
        }

        var split = path.IndexOf('/');
        var rootName = split < 0 ? path : path.Substring(0, split);
        foreach (var root in GameObject.Client.scene.GetRootGameObjects()) {
            if (root.name != rootName) continue;

            var found = split < 0 ? root.transform : root.transform.Find(path.Substring(split + 1));
            if (found != null) return found.gameObject;
        }

        return null;
    }

    /// <inheritdoc />
    public override void Destroy() {
    }
}
