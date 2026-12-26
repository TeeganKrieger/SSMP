// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using SSMP.Game.Server.BossJoin;
using SSMP.Game.Server.Arena;
using SSMP.Game.Settings;
using SSMP.Networking.Packet.Data;

namespace SSMP.Game.Server.BossDeath;

/// <summary>
/// The normal death mode keeps no record of a fight: a room resets when it empties. Where players can stand outside
/// the arena of a running fight (Blue Angel's cave, behind the door of Father of the Flame), everybody in it can die while the room stays occupied. Then the
/// room is reset like after a wipe in the other modes.
/// </summary>
internal partial class ServerBossDeathManager {
    /// <summary>Scenes whose arena is told by the players' positions, without an end of its own when all inside die.</summary>
    private static readonly string[] LeftRoomScenes = ["Bay_Cave_10", "Belltown_08"];

    /// <summary>Time for a player who is on the way in to report it.</summary>
    private const double LeftRoomSeconds = 5;

    private readonly HashSet<string> _leftPending = [];

    /// <summary>Called inside the lock.</summary>
    private void CheckLeftRoom(string scene) {
        if (!IsLeftBehind(scene) || !_leftPending.Add(scene)) return;

        Task.Delay(TimeSpan.FromSeconds(LeftRoomSeconds)).ContinueWith(_ => {
            lock (_lock) {
                _leftPending.Remove(scene);
                if (Mode != BossDeathMode.Normal || !IsLeftBehind(scene)) return;

                _resets.Add((scene, _getPlayers().Where(p => p.CurrentScene == scene).ToList()));
            }

            FlushResets();
        });
    }

    /// <summary>
    /// Somebody died, the dead are gone from the scene, and who is still in it stands outside the arena.
    /// </summary>
    private bool IsLeftBehind(string scene) {
        if (!LeftRoomScenes.Contains(scene) || !_fightSource.IsRunning(scene) || !_fightSource.HasAnyDied(scene) ||
            _fightSource.IsBossDefeated(scene) || _getPlayers().All(p => p.CurrentScene != scene)) {
            return false;
        }

        return _fightSource.GetMembership(scene).All(m => m.State == ArenaMemberState.Outside);
    }
}
