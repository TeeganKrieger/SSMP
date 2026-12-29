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
/// Keeps what the scripts of an entity changed about its objects and no other record holds: object variables that were
/// set to another of their objects (Last Judge's swing attack becomes the flame wheel), and colours of sprites (an
/// enemy that waits dark and turns white). A player who enters a running fight got neither from the replayed actions.
/// The scene host sends the whole state when it changes, the server keeps the last one for later entrants, and a
/// later change of the scene host carries it on to the original.
internal class ScriptStateComponent : EntityComponent {
    /// <summary>Seconds between checks for changes.</summary>
    private const float SampleInterval = 0.25f;

    /// <summary>Most sprites in one state.</summary>
    private const int MaxTints = 32;

    /// <summary>
    /// A variable that an FSM sets to the value of another of its variables.
    /// </summary>
    private readonly record struct Assignment(byte Fsm, string Target, string Source);

    private readonly List<PlayMakerFSM> _hostFsms;
    private readonly List<PlayMakerFSM> _clientFsms;

    /// <summary>What the FSMs can reassign.</summary>
    private readonly List<Assignment> _assignments = [];

    /// <summary>The values as they were at the start, of the original and of the copy.</summary>
    private readonly Dictionary<Assignment, GameObject?> _hostStart = new();

    private readonly Dictionary<Assignment, GameObject?> _clientStart = new();

    private readonly Dictionary<string, tk2dBaseSprite> _hostSprites = new();
    private readonly Dictionary<string, tk2dBaseSprite> _clientSprites = new();
    private readonly Dictionary<string, Color32> _hostColors = new();
    private readonly Dictionary<string, Color32> _clientColors = new();

    /// <summary>Copy: the variables that are set from the state.</summary>
    private readonly HashSet<Assignment> _applied = [];

    /// <summary>
    /// Copy: the sprites whose colour came from the state on entry. They follow it, any other gets the replayed actions
    /// itself, which a later state would cut into.
    /// </summary>
    private readonly HashSet<string> _followed = [];

    /// <summary>The last sent (scene host) or received (client) state.</summary>
    private List<Assignment> _sentAssignments = [];

    private Dictionary<string, Color32> _sentTints = new();

    private float _nextSample;

    public ScriptStateComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        List<PlayMakerFSM> hostFsms,
        List<PlayMakerFSM> clientFsms,
        Dictionary<string, GameObject> clientParts
    ) : base(netClient, entityId, gameObject) {
        _hostFsms = hostFsms;
        _clientFsms = clientFsms;

        for (var i = 0; i < hostFsms.Count && i < clientFsms.Count && i <= byte.MaxValue; i++) {
            foreach (var state in hostFsms[i].FsmStates) {
                foreach (var action in state.Actions) {
                    if (!IsAssignment(action, out var target, out var source)) continue;

                    var assignment = new Assignment((byte) i, target, source);
                    if (_assignments.Contains(assignment)) continue;

                    _assignments.Add(assignment);
                    _hostStart[assignment] = Value(hostFsms, assignment.Fsm, target);
                    _clientStart[assignment] = Value(clientFsms, assignment.Fsm, target);
                }
            }
        }

        AddSprite("", gameObject.Host, _hostSprites, _hostColors);
        foreach (var (path, part) in SwitchStateComponent.PartsOf(gameObject.Host.transform)) {
            AddSprite(path, part, _hostSprites, _hostColors);
        }

        // The parts of the copy as it was made: its FSMs take some off
        AddSprite("", gameObject.Client, _clientSprites, _clientColors);
        foreach (var (path, part) in clientParts) {
            AddSprite(path, part, _clientSprites, _clientColors);
        }
    }

    /// <summary>Whether there is anything of this kind on the entity.</summary>
    public static bool IsNeeded(List<PlayMakerFSM> hostFsms, GameObject host) {
        if (host.GetComponentInChildren<tk2dBaseSprite>(true) != null) return true;

        foreach (var fsm in hostFsms) {
            foreach (var state in fsm.FsmStates) {
                foreach (var action in state.Actions) {
                    if (IsAssignment(action, out _, out _)) return true;
                }
            }
        }

        return false;
    }

    private static bool IsAssignment(FsmStateAction action, out string target, out string source) {
        if (action is SetGameObject {
                variable: { IsNone: false } variable, gameObject: { UseVariable: true, IsNone: false } value
            }) {
            target = variable.Name;
            source = value.Name;
            return true;
        }

        target = source = "";
        return false;
    }

    private static GameObject? Value(List<PlayMakerFSM> fsms, int index, string name) =>
        index < fsms.Count && fsms[index] != null ? fsms[index].FsmVariables.FindFsmGameObject(name)?.Value : null;

    private static void AddSprite(
        string path, GameObject part, Dictionary<string, tk2dBaseSprite> sprites, Dictionary<string, Color32> colors
    ) {
        if (part == null || !part.TryGetComponent<tk2dBaseSprite>(out var sprite)) return;

        sprites[path] = sprite;
        colors[path] = sprite.color;
    }

    private static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a;

    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled || GameObject.Host == null || Time.unscaledTime < _nextSample) return;

        // Objects that are torn down with the scene are no state to report
        if (SSMP.Game.Client.Teleport.TeleportRecovery.IsTransitionState()) return;

        _nextSample = Time.unscaledTime + SampleInterval;

        var assignments = new List<Assignment>();
        foreach (var assignment in _assignments) {
            var value = Value(_hostFsms, assignment.Fsm, assignment.Target);
            if (value != null && value != _hostStart[assignment] &&
                value == Value(_hostFsms, assignment.Fsm, assignment.Source) &&
                !assignments.Exists(a => a.Fsm == assignment.Fsm && a.Target == assignment.Target) &&
                assignments.Count < byte.MaxValue) {
                assignments.Add(assignment);
            }
        }

        var tints = new Dictionary<string, Color32>();
        foreach (var (path, sprite) in _hostSprites) {
            if (sprite == null || tints.Count >= MaxTints) continue;

            Color32 color = sprite.color;
            // Once told, a colour stays in the state: a copy starts with its own, which the initialisation of its FSMs
            // may have made black (Craw Lake), and would take that one back when the original returns to its start
            if (!Same(color, _hostColors[path]) || _sentTints.ContainsKey(path)) tints[path] = color;
        }

        if (Unchanged(assignments, tints)) return;

        _sentAssignments = assignments;
        _sentTints = tints;
        Send();
    }

    private bool Unchanged(List<Assignment> assignments, Dictionary<string, Color32> tints) {
        if (assignments.Count != _sentAssignments.Count || tints.Count != _sentTints.Count) return false;

        foreach (var assignment in assignments) {
            if (!_sentAssignments.Contains(assignment)) return false;
        }

        foreach (var (path, color) in tints) {
            if (!_sentTints.TryGetValue(path, out var sent) || !Same(sent, color)) return false;
        }

        return true;
    }

    private void Send() {
        var data = new EntityNetworkData {
            Type = EntityComponentType.ScriptState
        };
        data.Packet.Write((byte) _sentAssignments.Count);
        foreach (var assignment in _sentAssignments) {
            data.Packet.Write(assignment.Fsm);
            data.Packet.Write(assignment.Target);
            data.Packet.Write(assignment.Source);
        }

        data.Packet.Write((byte) _sentTints.Count);
        foreach (var (path, color) in _sentTints) {
            data.Packet.Write(path);
            data.Packet.Write(color.r);
            data.Packet.Write(color.g);
            data.Packet.Write(color.b);
            data.Packet.Write(color.a);
        }

        SendData(data);
        TestEventLog.Log(
            "entity_script_state_sent",
            ("ssmpId", EntityId), ("object", GameObject.Host != null ? GameObject.Host.name : null),
            ("variables", _sentAssignments.ConvertAll(a => a.Target + "=" + a.Source)), ("tints", _sentTints.Count)
        );
    }

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        // The scene host is the source of these values
        if (!IsControlled) return;

        var assignments = new List<Assignment>();
        var count = data.Packet.ReadByte();
        for (var i = 0; i < count; i++) {
            var fsm = data.Packet.ReadByte();
            var target = data.Packet.ReadString();
            assignments.Add(new Assignment(fsm, target, data.Packet.ReadString()));
        }

        var tints = new Dictionary<string, Color32>();
        var tintCount = data.Packet.ReadByte();
        for (var i = 0; i < tintCount; i++) {
            var path = data.Packet.ReadString();
            var r = data.Packet.ReadByte();
            var g = data.Packet.ReadByte();
            var b = data.Packet.ReadByte();
            tints[path] = new Color32(r, g, b, data.Packet.ReadByte());
        }

        _sentAssignments = assignments;
        _sentTints = tints;

        var set = new List<string>();
        var missing = new List<string>();
        foreach (var assignment in assignments) {
            var variable = assignment.Fsm < _clientFsms.Count
                ? _clientFsms[assignment.Fsm].FsmVariables.FindFsmGameObject(assignment.Target)
                : null;
            var source = Value(_clientFsms, assignment.Fsm, assignment.Source);
            if (variable == null || source == null) {
                missing.Add(assignment.Target);
                continue;
            }

            _applied.Add(assignment);
            if (variable.Value == source) continue;

            variable.Value = source;
            set.Add(assignment.Target + "=" + source.name);
        }

        // What the state no longer has is back to what it was, unless a replayed action set something else meanwhile
        _applied.RemoveWhere(assignment => {
            if (assignments.Contains(assignment)) return false;

            var variable = _clientFsms[assignment.Fsm].FsmVariables.FindFsmGameObject(assignment.Target);
            if (variable != null && variable.Value == Value(_clientFsms, assignment.Fsm, assignment.Source) &&
                _clientStart.TryGetValue(assignment, out var start)) {
                variable.Value = start;
            }

            return true;
        });

        if (alreadyInSceneUpdate) _followed.UnionWith(tints.Keys);

        var tinted = 0;
        foreach (var path in _followed) {
            if (!_clientSprites.TryGetValue(path, out var sprite) || sprite == null ||
                !tints.TryGetValue(path, out var color) && !_clientColors.TryGetValue(path, out color) ||
                Same(sprite.color, color)) {
                continue;
            }

            sprite.color = color;
            tinted++;
        }

        if (set.Count > 0 || missing.Count > 0 || tinted > 0) {
            TestEventLog.Log(
                "entity_script_state_applied",
                ("ssmpId", EntityId), ("object", GameObject.Client != null ? GameObject.Client.name : null),
                ("onEntry", alreadyInSceneUpdate), ("variables", set), ("sprites", tinted), ("missing", missing)
            );
        }
    }

    /// <inheritdoc />
    public override void Destroy() {
    }
}
