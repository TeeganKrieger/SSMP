// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The flea festival is the world's (it can start and is started for everybody), what is won in it is each player's
/// own: the games, their scores and the closing celebration with its Pale Oil. The wish for it is shared, and on loading
/// a save the game calls a festival over whose wish is completed: a player whose wish somebody else completed would
/// never have the celebration. In a world, it is over for a player only once that player took the Pale Oil.
/// </summary>
internal static class FleaFestival {
    private const string Scene = "Aqueduct_05";

    /// <summary>The pinata's last gift, the Pale Oil.</summary>
    private const string LastGift = "Collectable Item Pickup Reward 3";

    private static Hook? _hook;

    public static void Initialize() {
        if (_hook != null) return;

        try {
            _hook = new Hook(
                typeof(global::GameManager).GetMethod(nameof(global::GameManager.FixUpSaveState)),
                (Action<Action<global::GameManager>, global::GameManager>) ((orig, self) => {
                    orig(self);
                    try {
                        KeepOpen(self);
                    } catch (Exception e) {
                        Logger.Warn($"Could not check the flea festival:\n{e}");
                    }
                })
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook the save fix-up: {e.Message}");
        }
    }

    private static void KeepOpen(global::GameManager manager) {
        var data = manager.playerData;
        // A single player game is as the game has it
        if (!MultiplayerSaveLocation.IsMultiplayerActive || !data.FleaGamesEnded) return;

        var took = Took(manager, Scene) || Took(manager, Scene + "_festival");
        if (took) return;

        data.FleaGamesEnded = false;
        TestEventLog.Log("flea_festival_open");
    }

    private static bool Took(global::GameManager manager, string scene) =>
        manager.sceneData.PersistentBools.TryGetValue(scene, LastGift, out var taken) && taken.Value;
}
