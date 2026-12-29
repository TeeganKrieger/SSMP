// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SSMP.Game.Settings;
using SSMP.Networking.Packet.Data;
using SSMP.Util;

namespace SSMP.Game.Server.BossDeath;

/// <summary>
/// Who may lie down instead of dying. Asked one after the other under the lock: of two who fall at the same moment
/// the second finds nobody left and both die, never do two lie there for good.
/// </summary>
internal partial class ServerBossDeathManager {
    /// <summary>The hit that starts a fight can arrive after the fall it caused.</summary>
    private const double FightWaitSeconds = 1.2;

    /// <summary>A player lies down now.</summary>
    public event Action<ushort>? WentDown;

    /// <summary>A downed player is up again.</summary>
    public event Action<ushort>? GotUp;

    private void GoDown(ushort id, string scene, bool mayWait) {
        var accepted = false;
        var lost = false;
        // Who is inside shut doors is told by where they stand now, not only by their last report
        Evaluate(scene);
        lock (_lock) {
            var player = _getPlayers().FirstOrDefault(p => p.Id == id);
            if (player == null || player.CurrentScene != scene || _isDead(id)) return;

            var fight = _fights.TryGetValue(scene, out var found) && found.Phase == BossFightPhase.Running
                ? found
                : null;
            if ((Mode == BossDeathMode.Downed || _settings.GoDownEverywhere) && fight == null && mayWait) {
                Task.Delay(TimeSpan.FromSeconds(FightWaitSeconds)).ContinueWith(_ => GoDown(id, scene, false));
                return;
            }

            if (fight == null && _settings.GoDownEverywhere && !_fightSource.IsRunning(scene)) {
                accepted = GoDownOutside(player, scene);
            } else if (Mode != BossDeathMode.Downed || fight == null) {
                TestEventLog.Log("downed_refused", ("scene", scene), ("player", player.Username), ("reason", "no_fight"));
                Refuse(id, scene);
                return;
            } else {
                if (!fight.Members.TryGetValue(id, out var member)) {
                    fight.Members[id] = member = new Member();
                    fight.Names[id] = player.Username;
                }

                accepted = fight.Members.Any(p => p.Key != id && p.Value.Alive && !_fightSource.IsShutOut(scene, p.Key));
                Die(fight, id, member);
                member.DeathPending = true;
                if (accepted) {
                    fight.Downed.Add(id);
                    TestEventLog.Log("downed_accepted", ("scene", scene), ("player", player.Username));
                    Broadcast(scene, fight);
                    // Down after the win, to what was still flying
                    ArmBeatenLimit(scene, fight);
                    ArmQuietLimit(scene, fight);
                    Watch(id, scene);
                } else {
                    lost = true;
                    TestEventLog.Log(
                        "downed_refused", ("scene", scene), ("player", player.Username), ("reason", "nobody_left")
                    );
                    Refuse(id, scene);
                    // The last one up fell: nobody is left for who lies outside either
                    WipeOutside();
                }
            }
        }

        // Outside the lock: both call into the fight tracker
        if (accepted) WentDown?.Invoke(id);
        if (lost) Evaluate(scene);
    }

    private void GetUp(ushort id) {
        lock (_lock) {
            var player = _getPlayers().FirstOrDefault(p => p.Id == id);
            if (player == null) return;

            _lying.Remove(id);
            if (_out.Remove(id, out var outScene)) TellOutside(id, outScene, false, true);
            foreach (var pair in _fights) {
                if (!pair.Value.Downed.Remove(id)) continue;

                if (pair.Value.Members.TryGetValue(id, out var member)) {
                    member.Died = false;
                    member.DeathPending = false;
                }

                ArmQuietLimit(pair.Key, pair.Value);
                Broadcast(pair.Key, pair.Value);
            }

            TestEventLog.Log("downed_got_up", ("player", player.Username));
        }

        GotUp?.Invoke(id);
    }

    /// <summary>
    /// The last resort: who lies down and has had nobody for a while who could be fighting for them dies after all,
    /// whatever kept the fight from ending.
    /// </summary>
    internal static double HopelessSeconds = 60;

    /// <summary>
    /// The safety net: who still lies this long in a room in which no fight runs any more gets up, whatever was lost
    /// or forgotten on the way there.
    /// </summary>
    internal static double NoFightSeconds = 10;

    private sealed class Lying {
        public string Scene = "";
        public DateTime? Since;
        /// <summary>Since when no fight runs that they lie in, null while one does.</summary>
        public DateTime? NoFightSince;
    }

    private readonly Dictionary<ushort, Lying> _lying = new();

    /// <summary>Called inside the lock.</summary>
    private void Watch(ushort id, string scene) {
        var lying = _lying[id] = new Lying { Scene = scene };
        Check();

        void Check() => Task.Delay(
            TimeSpan.FromSeconds(System.Math.Min(HopelessSeconds / 6, NoFightSeconds / 4))
        ).ContinueWith(_ => {
            lock (_lock) {
                if (!_lying.TryGetValue(id, out var current) || current != lying) return;

                if (GetUpWithoutFight(id, lying)) return;

                // A living player of the room who is neither down nor dead nor behind shut doors can help, however far
                var helped = _fights.TryGetValue(scene, out var fight) && (fight.Beaten || fight.Phase == BossFightPhase.Won) ||
                             _getPlayers().Any(p => p.Id != id && p.CurrentScene == scene && !_lying.ContainsKey(p.Id) &&
                                                    !_isDead(p.Id) &&
                                                    !_fightSource.IsFallen(scene, p.Id) &&
                                                    !_fightSource.IsShutOut(scene, p.Id));
                lying.Since = helped ? null : lying.Since ?? DateTime.UtcNow;
                if (lying.Since is not { } since || (DateTime.UtcNow - since).TotalSeconds < HopelessSeconds * 0.99) {
                    Check();
                    return;
                }

                _lying.Remove(id);
                fight?.Downed.Remove(id);
                TestEventLog.Log("downed_hopeless", ("scene", scene), ("player", id));
                Refuse(id, scene);
            }
        });
    }

    /// <summary>
    /// Get a downed player up in whose room no fight runs any more. Never after a wipe: that is a death. Called inside
    /// the lock.
    /// </summary>
    /// <returns>Whether they were told to get up.</returns>
    private bool GetUpWithoutFight(ushort id, Lying lying) {
        var scene = lying.Scene;
        _fights.TryGetValue(scene, out var fight);
        var over = fight == null || fight.Phase != BossFightPhase.Wiped && (
            fight.Phase != BossFightPhase.Running || !fight.Downed.Contains(id) ||
            // Between two chambers of the climb no arena runs
            scene != ClimbScene && !_fightSource.IsRunning(scene)
        );
        lying.NoFightSince = over ? lying.NoFightSince ?? DateTime.UtcNow : null;
        if (lying.NoFightSince is not { } since || (DateTime.UtcNow - since).TotalSeconds < NoFightSeconds) {
            return false;
        }

        var player = _getPlayers().FirstOrDefault(p => p.Id == id && p.CurrentScene == scene);
        if (player == null) return false;

        var won = fight != null && (fight.Beaten || fight.Phase == BossFightPhase.Won);
        _lying.Remove(id);
        TestEventLog.Log("downed_safety_up", ("scene", scene), ("player", player.Username), ("won", won));

        // A record that still says running is over too
        if (fight is { Phase: BossFightPhase.Running } && fight.Downed.Contains(id)) {
            fight.Phase = won ? BossFightPhase.Won : BossFightPhase.Ended;
            TestEventLog.Log("boss_fight_over", ("scene", scene), ("result", fight.Phase.ToString()));
            Broadcast(scene, fight);
            NoteOver(scene, fight);
            return true;
        }

        fight?.Downed.Remove(id);
        // Their game gets up on hearing that the fight is over
        Send(player, scene, new Fight { Phase = won ? BossFightPhase.Won : BossFightPhase.Ended });
        return true;
    }

    private void Refuse(ushort id, string scene) {
        _netServer.GetUpdateManagerForClient(id)?.AddBossDeathData(
            new BossDeathData { Kind = BossDeathKind.Refused, Scene = scene, Sequence = ++_sequence }
        );
    }
}
