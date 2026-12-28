// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SSMP.Game.World;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Server.Arena;

/// <summary>
/// Manhunt: who is inside which boss area, as the games report it, and which boss rooms that makes shut for a hunter
/// (docs/design/gamemodes-and-settings.md, 5.5). Contains no Unity or game code.
/// </summary>
internal class ServerHuntArenas {
    private readonly object _lock = new();

    /// <summary>Scene to the players inside its boss area, in the order in which they came, with the time.</summary>
    private readonly Dictionary<string, List<(ushort Id, DateTime Since)>> _inside = new();

    private readonly HashSet<string> _unknown = [];

    /// <summary>A game could not tell the area of this boss room, so it is not shut there. Logged once.</summary>
    public void NoteUnknownArea(string scene) {
        lock (_lock) {
            if (!_unknown.Add(scene)) return;
        }

        Logger.Info($"Manhunt: the boss area of {scene} cannot be worked out, hunters may pass");
        TestEventLog.Log("hunt_area_unknown", ("scene", scene));
    }

    /// <summary>Who is a hunter. Set by the server; everybody else counts as a runner.</summary>
    public Func<ushort, bool> IsHunter = _ => false;

    /// <summary>Whether a player is out of the game for now.</summary>
    public Func<ushort, bool> IsAbsent = _ => false;

    /// <summary>A player came into the boss area of a scene (true) or left it (false).</summary>
    public event Action<ushort, string, bool>? PresenceChanged;

    /// <summary>What <see cref="ClosedFor"/> says may have changed.</summary>
    public event Action? Changed;

    /// <summary>How long after a runner went in the lock opens; tells when to raise <see cref="Changed"/>.</summary>
    public Func<int> FollowDelay = () => 5;

    public void Report(ushort id, string scene, bool inside) {
        // A hunter who waits to spawn is not there; their game says it again once they are
        if (inside && IsAbsent(id)) return;

        lock (_lock) {
            if (!_inside.TryGetValue(scene, out var list)) _inside[scene] = list = [];

            var at = list.FindIndex(p => p.Id == id);
            if (inside == at >= 0) return;

            if (inside) list.Add((id, DateTime.UtcNow));
            else list.RemoveAt(at);
            if (list.Count == 0) _inside.Remove(scene);
        }

        TestEventLog.Log("hunt_boss_area", ("player", id), ("scene", scene), ("inside", inside));
        PresenceChanged?.Invoke(id, scene, inside);
        Changed?.Invoke();

        var delay = FollowDelay();
        if (inside && delay > 0 && !IsHunter(id)) {
            Task.Delay(TimeSpan.FromSeconds(delay + 0.1)).ContinueWith(_ => Changed?.Invoke());
        }
    }

    /// <summary>A player left the scene by any means.</summary>
    public void Leave(ushort id, string scene) => Report(id, scene, false);

    public void Reset() {
        lock (_lock) _inside.Clear();
    }

    /// <summary>The players inside the boss area of a scene.</summary>
    public IReadOnlyList<ushort> Inside(string scene) {
        lock (_lock) return _inside.TryGetValue(scene, out var list) ? list.Select(p => p.Id).ToList() : [];
    }

    /// <summary>Whether this hunter may be in the boss area of the scene; for refusing their hits.</summary>
    public bool MayBeIn(ushort hunter, string scene, WorldRules rules, Func<string, bool> isSet) =>
        !ClosedFor(hunter, rules, isSet).Contains(scene);

    /// <summary>
    /// The boss rooms that are shut for this hunter now, for <see cref="HuntStatus.ClosedArenas"/>.
    /// </summary>
    /// <param name="hunter">The hunter.</param>
    /// <param name="rules">The rules of the world.</param>
    /// <param name="isSet">Whether a bool of the world's PlayerData is true: the defeat flags, and
    /// <c>blackThreadWorld</c> for the third act.</param>
    /// <param name="noRunner">Gets the rooms that are shut because no runner is there, for
    /// <see cref="HuntStatus.EarlyArenas"/>.</param>
    /// <param name="enough">Gets those with enough hunters, for <see cref="HuntStatus.FullArenas"/>.</param>
    public List<string> ClosedFor(
        ushort hunter, WorldRules rules, Func<string, bool> isSet, List<string>? noRunner = null,
        List<string>? enough = null
    ) {
        var closed = new List<string>();
        var now = DateTime.UtcNow;
        var most = rules.HuntHuntersPerFight;
        lock (_lock) {
            foreach (var scene in HuntBossRooms.All.Select(r => r.Scene).Union(_inside.Keys)) {
                var room = HuntBossRooms.Find(scene);
                var flag = room?.Act3Flag != null && isSet("blackThreadWorld") ? room.Act3Flag : room?.Flag;
                if (flag != null && isSet(flag)) continue;

                var inside = _inside.TryGetValue(scene, out var list) ? list : [];
                // 0 is "Closed"; "Report" and "Open" let them in. A room without a known boss only has the limit
                var early = room != null && rules.HuntArenasBefore == 0 &&
                            !inside.Any(p => !IsHunter(p.Id) && (now - p.Since).TotalSeconds >= rules.HuntFollowDelay);
                // Below 0 is no limit; those who came first stay
                var others = inside.TakeWhile(p => p.Id != hunter).Count(p => IsHunter(p.Id));
                var full = most >= 0 && others >= most;
                if (early || full) closed.Add(scene);
                if (early) noRunner?.Add(scene);
                else if (full) enough?.Add(scene);
            }
        }

        return closed;
    }
}
