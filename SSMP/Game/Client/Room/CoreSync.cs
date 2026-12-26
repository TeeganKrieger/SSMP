// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The black thread cores are no entities: each game counts the hits on its own one, so two players who hit the same
/// core each had to break it alone. Every player now sends how much damage was dealt to a core, by whom, and every game
/// takes all of it from its own. Totals by player and not single hits: they can arrive twice or in any order, a late
/// player gets all of them from whoever is there, and no scene host is needed. That a core is destroyed is shared by its
/// saved value (<see cref="RoomLiveState"/>), this only breaks one that all the damage together has used up.
/// </summary>
internal class CoreSync {
    public const string PulseType = "core";

    private const float ScanSeconds = 1f;
    private const float ResendSeconds = 2f;

    private class Core {
        public HealthManager Health = null!;
        /// <summary>Its HP without any damage.</summary>
        public int Max;
        /// <summary>The HP it should have with the damage known so far.</summary>
        public int Expected;
    }

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    /// <summary>Tells this player's damage apart from the others'.</summary>
    private readonly string _self = Guid.NewGuid().ToString("N").Substring(0, 8);

    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    private readonly Dictionary<string, Core> _cores = new();

    /// <summary>The damage on each core by player, also on cores that are not found here yet.</summary>
    private readonly Dictionary<string, Dictionary<string, int>> _damage = new();

    private float _nextScan;
    private float _nextSend;

    public CoreSync(Func<bool> othersInScene, Action<string> send) {
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Clear() {
        _cores.Clear();
        _damage.Clear();
        _nextScan = 0f;
    }

    /// <summary>"core|path|player:damage,player:damage".</summary>
    public void OnPulse(string[] parts) {
        if (parts.Length < 3) return;

        var known = DamageOn(parts[1]);
        foreach (var entry in parts[2].Split(',')) {
            var pair = entry.Split(':');
            if (pair.Length != 2 || !int.TryParse(pair[1], NumberStyles.Integer, Invariant, out var total)) continue;

            if (!known.TryGetValue(pair[0], out var had) || total > had) known[pair[0]] = total;
        }
    }

    public void Update() {
        if (Time.unscaledTime >= _nextScan) {
            _nextScan = Time.unscaledTime + ScanSeconds;
            Scan();
        }

        var resend = Time.unscaledTime >= _nextSend;
        if (resend) _nextSend = Time.unscaledTime + ResendSeconds;

        foreach (var pair in _cores) {
            var path = pair.Key;
            var core = pair.Value;
            var health = core.Health;
            if (health == null || !health.gameObject.activeInHierarchy) continue;

            var hit = core.Expected - health.hp;
            if (hit > 0) {
                // Only this player's hits lower it: the replica of another player's attack gives the HP back at once
                var known = DamageOn(path);
                known.TryGetValue(_self, out var own);
                known[_self] = own + hit;
                core.Expected = health.hp;
                TestEventLog.Log("core_hit", ("core", path), ("damage", hit), ("hp", health.hp));
                Send(path);
            } else if (hit < 0) {
                core.Max -= hit;
                core.Expected = health.hp;
            } else if (resend) {
                Send(path);
            }

            Apply(path, core);
        }
    }

    private void Apply(string path, Core core) {
        var health = core.Health;
        if (health.GetIsDead() || !_damage.TryGetValue(path, out var known)) return;

        var target = core.Max - known.Values.Sum();
        if (target >= core.Expected) return;

        core.Expected = target;
        health.hp = System.Math.Max(target, 0);
        TestEventLog.Log("core_hp_applied", ("core", path), ("hp", health.hp));
        if (target > 0) return;

        core.Expected = 0;
        try {
            health.Die(null, AttackTypes.Generic, true);
        } catch (Exception e) {
            Logger.Warn($"Could not break '{health.name}':\n{e}");
        }
    }

    private void Send(string path) {
        if (!_othersInScene() || !_damage.TryGetValue(path, out var known) || known.Count == 0) return;

        _send($"{PulseType}|{path}|" +
              string.Join(",", known.Select(p => p.Key + ":" + p.Value.ToString(Invariant))));
    }

    private Dictionary<string, int> DamageOn(string path) {
        if (!_damage.TryGetValue(path, out var known)) _damage[path] = known = new Dictionary<string, int>();

        return known;
    }

    private void Scan() {
        foreach (var found in Object.FindObjectsByType<BlackThreadCore>(FindObjectsSortMode.None)) {
            var health = found.GetComponent<HealthManager>();
            if (health == null || health.GetIsDead()) continue;

            var path = found.name;
            for (var parent = found.transform.parent; parent != null; parent = parent.parent) {
                path = parent.name + "/" + path;
            }

            if (_cores.TryGetValue(path, out var core) && core.Health == health) continue;

            _cores[path] = new Core { Health = health, Max = health.hp, Expected = health.hp };
        }
    }
}
