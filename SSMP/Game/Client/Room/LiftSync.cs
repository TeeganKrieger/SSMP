// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Every game runs its own lift and drops a command it cannot follow, e.g. while its player rides the other way. The
/// scene host therefore tells where its lift arrived, and the others go there once they may.
/// </summary>
internal class LiftSync {
    public const string PulseType = "liftat";

    /// <summary>A remembered stop waits this long after the own ride, for a newer one of the scene host.</summary>
    private const float Settle = 1.5f;

    private readonly Func<bool> _isSceneHost;
    private readonly Action<LiftControl, string> _announce;

    private readonly HashSet<LiftControl> _moving = [];
    private readonly Dictionary<LiftControl, (int Stop, float NotBefore)> _wanted = new();

    public LiftSync(Func<bool> isSceneHost, Action<LiftControl, string> announce) {
        _isSceneHost = isSceneHost;
        _announce = announce;
    }

    public void Clear() {
        _moving.Clear();
        _wanted.Clear();
    }

    /// <summary>A lift was sent to a stop, by whatever.</summary>
    public void OnMove(LiftControl lift) {
        if (!IsMoving(lift)) return;

        _moving.Add(lift);
        _wanted.Remove(lift);
    }

    public void Update() {
        if (_moving.Count > 0) {
            foreach (var lift in _moving.ToArray()) {
                if (lift && IsMoving(lift)) continue;

                _moving.Remove(lift);
                if (lift && _isSceneHost() && RoomLiveState.Get(lift, "currentStop") is int stop) {
                    _announce(lift, stop.ToString(CultureInfo.InvariantCulture));
                }
            }
        }

        if (_wanted.Count == 0) return;

        foreach (var (lift, (stop, notBefore)) in _wanted.Select(w => (w.Key, w.Value)).ToArray()) {
            if (!lift) {
                _wanted.Remove(lift);
            } else if (IsMoving(lift)) {
                _wanted[lift] = (stop, Time.unscaledTime + Settle);
            } else if (Time.unscaledTime >= notBefore) {
                _wanted.Remove(lift);
                Log(lift, stop, Go(lift, stop));
            }
        }
    }

    /// <summary>The scene host's lift arrived ("liftat|path|stop").</summary>
    public void OnPulse(string[] parts) {
        if (_isSceneHost()) return;

        var lift = RoomSync.FindByPath<LiftControl>(parts[1]);
        var stop = int.Parse(parts[2], CultureInfo.InvariantCulture);
        if (!lift || !lift!.isActiveAndEnabled || RoomLiveState.Get(lift, "isUnlocked") is not true) return;

        string how;
        if (IsMoving(lift) && IsRiding(lift)) {
            // Never turned round under the local player
            _wanted[lift] = (stop, Time.unscaledTime + Settle);
            how = "after_ride";
        } else {
            _wanted.Remove(lift);
            how = Go(lift, stop);
        }

        Log(lift, stop, how);
    }

    private static string Go(LiftControl lift, int stop) {
        if (RoomLiveState.Get(lift, "currentStop") is int current && current == stop) return "not_needed";

        RoomLiveState.RideTo(lift, stop, IsRiding(lift));
        return "played";
    }

    private static bool IsMoving(LiftControl lift) => RoomLiveState.Get(lift, "moveRoutine") != null;

    private static bool IsRiding(LiftControl lift) {
        var hero = HeroController.instance;
        return hero && hero.transform.IsChildOf(lift.transform);
    }

    private static void Log(LiftControl lift, int stop, string how) => TestEventLog.Log(
        "room_lift_follow", ("scene", SceneUtil.GetCurrentSceneName()), ("object", lift.name), ("stop", stop),
        ("how", how)
    );
}
