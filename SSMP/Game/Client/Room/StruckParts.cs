// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HutongGames.PlayMaker;
using SSMP.Util;
using PmFsm = HutongGames.PlayMaker.Fsm;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Two things a room script does for one game only, found by their build. A fused wall or rock (its own child detects
/// the hit and sends STRIKE to it) burns and bursts on every screen when one player hits it (#492). The rocks that a
/// spawner drops from its pool by chance are the scene host's picks for everybody (#491).
/// </summary>
internal class StruckParts {
    public const string StrikeType = "strike";

    /// <summary>An answer about one that was struck before the entrant came.</summary>
    public const string StruckType = "struck";

    public const string RockType = "rockdrop";

    private const string PoolName = "Rock Pool";

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Whether this game plays what the scene host does, null while that is not known.</summary>
    private readonly Func<bool?> _isSceneHost;

    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    private readonly List<Transform> _struck = [];
    private bool _applying;
    private GameObject? _lastRock;
    private int _lastRockFrame;

    public StruckParts(Func<bool?> isSceneHost, Func<bool> othersInScene, Action<string> send) {
        _isSceneHost = isSceneHost;
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Clear() => _struck.Clear();

    /// <summary>Look at an event on its way to an FSM. False if it must not arrive.</summary>
    public bool OnEvent(PmFsm fsm, FsmEvent? fsmEvent, PmFsm? sender) {
        if (_applying || fsmEvent == null || sender == null || sender == fsm) return true;

        var name = fsmEvent.Name;
        if (name != "DROP" && name != "STRIKE") return true;

        var target = fsm.GameObject;
        var from = sender.GameObject;
        if (!target || !from) return true;

        if (name == "STRIKE") {
            if (sender.Name == "Detect Hit" && from.transform.parent == target.transform && Waits(fsm, name)) {
                _struck.Add(target.transform);
                if (_othersInScene()) {
                    _send($"{StrikeType}|{RoomSync.PathOf(target.transform)}|");
                    TestEventLog.Log("room_device_sent", ("type", StrikeType), ("object", target.name));
                }
            }

            return true;
        }

        var pool = target.transform.parent;
        if (!pool || pool.name != PoolName || pool.parent != from.transform) return true;

        switch (_isSceneHost()) {
            case false when _othersInScene():
                // The scene host's pick comes over the net instead
                return false;
            case true when _othersInScene() && (_lastRock != target || _lastRockFrame != Time.frameCount):
                _lastRock = target;
                _lastRockFrame = Time.frameCount;
                var at = target.transform.position;
                _send(string.Format(
                    Invariant, "{0}|{1}|{2};{3:F2};{4:F2}", RockType, RoomSync.PathOf(from.transform), target.name,
                    at.x, at.y
                ));
                break;
        }

        return true;
    }

    private static bool Waits(PmFsm fsm, string eventName) =>
        fsm.ActiveState?.Transitions.Any(t => t.EventName == eventName) == true;

    /// <summary>Another player struck it.</summary>
    public string Strike(string path) {
        var owner = RoomSync.FindByPath<Transform>(path);
        var wall = owner
            ? owner!.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.isActiveAndEnabled && Waits(f.Fsm, "STRIKE"))
            : null;
        if (!wall) return "not_needed";

        _struck.Add(owner!);
        Send(wall!, "STRIKE");
        return "played";
    }

    /// <summary>The scene host's spawner dropped a rock.</summary>
    public string Drop(string spawnerPath, string argument) {
        var parts = argument.Split(';');
        var spawner = RoomSync.FindByPath<Transform>(spawnerPath);
        var rock = spawner && parts.Length == 3 ? spawner!.Find(PoolName + "/" + parts[0]) : null;
        // Not in the pool: it still falls here
        if (!rock || !rock!.gameObject.activeInHierarchy) return "not_needed";

        rock.position = new Vector3(
            float.Parse(parts[1], Invariant), float.Parse(parts[2], Invariant), rock.position.z
        );
        foreach (var fsm in rock.GetComponents<PlayMakerFSM>()) Send(fsm, "DROP");
        return "played";
    }

    private void Send(PlayMakerFSM fsm, string eventName) {
        _applying = true;
        try {
            fsm.SendEvent(eventName);
        } finally {
            _applying = false;
        }
    }

    /// <summary>Scene host: the answers for what was struck.</summary>
    public IEnumerable<string> Answers() =>
        _struck.Where(t => t).Select(t => $"{StruckType}|{RoomSync.PathOf(t)}|").Distinct().ToArray();

    /// <summary>It burst before this player came: it is gone, without the fuse.</summary>
    public string Remove(string path) {
        var owner = RoomSync.FindByPath<Transform>(path);
        var wall = owner
            ? owner!.GetComponents<PlayMakerFSM>().FirstOrDefault(f =>
                f.isActiveAndEnabled && Waits(f.Fsm, "STRIKE") && f.FsmStates.Any(s => s.Name == "Activated"))
            : null;
        if (!wall) return "not_needed";

        _struck.Add(owner!);
        wall!.SetState("Activated");
        return "applied";
    }
}
