using System;
using System.Linq;
using MonoMod.RuntimeDetour;
using SSMP.Util;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The three Silk Hearts. Each comes from one boss, but a player only has their number. So nobody needs a list of who
/// got which: a player has as many as heart bosses are beaten, in the world (if the fight goes into their own save) or
/// in their own save. Fewer means that
/// somebody else took the heart, more would mean that a boss gave it twice.
/// </summary>
internal sealed class SilkHearts {
    /// <summary>The reward id in the table.</summary>
    public const string RewardId = "pdint:silkRegenMax";

    /// <summary>Defeat flag, room of the boss and room of the memory that gives the heart.</summary>
    private static readonly (string Flag, string Scene, string Memory)[] Bosses = [
        ("defeatedBellBeast", "Bone_05", "Memory_Silk_Heart_BellBeast"),
        ("defeatedLaceTower", "Song_Tower_01", "Memory_Silk_Heart_LaceTower"),
        ("wardBossDefeated", "Ward_02", "Memory_Silk_Heart_WardBoss")
    ];

    /// <summary>The defeat flag of the heart boss of a room, null for any other scene.</summary>
    public static string? FlagOfRoom(string scene) {
        foreach (var boss in Bosses) {
            if (boss.Scene == scene) return boss.Flag;
        }

        return null;
    }

    /// <summary>The room of the boss and the defeat flag for a heart memory, null for any other scene.</summary>
    public static (string Scene, string Flag)? OfMemory(string memory) {
        foreach (var boss in Bosses) {
            if (boss.Memory == memory) return (boss.Scene, boss.Flag);
        }

        return null;
    }

    /// <summary>Whether the player's own save had a flag before the host's world was laid over it.</summary>
    private readonly Func<string, bool> _wasOwn;

    /// <summary>Whether the fight of a flag goes into the own save.</summary>
    private readonly Func<string, bool> _counts;

    /// <summary>Whether the heart of a flag is still to come from a memory of the own save.</summary>
    private readonly Func<string, bool> _waits;

    private Hook? _hook;
    private bool _granting;

    public SilkHearts(Func<string, bool> wasOwn, Func<string, bool> counts, Func<string, bool> waits) {
        _waits = waits;
        _wasOwn = wasOwn;
        _counts = counts;
    }

    public void RegisterHooks() {
        _hook?.Dispose();
        try {
            _hook = new Hook(
                typeof(HeroController).GetMethod(nameof(HeroController.AddToMaxSilkRegen), [typeof(int)]), OnAdd
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook HeroController.AddToMaxSilkRegen: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        _hook?.Dispose();
        _hook = null;
    }

    /// <summary>Whether the player has a heart for every heart boss that is beaten.</summary>
    public bool HasAll(PlayerData pd) => pd.silkRegenMax >= Count(pd, null);

    /// <summary>
    /// Whether the player may still get the heart from the game itself: in the room of the boss or in a memory. Bell
    /// Beast leaves a heart for every player; for the others only the scene host's appears, the rest get theirs when
    /// they leave the room.
    /// </summary>
    public static bool MayStillTake() {
        var hero = HeroController.SilentInstance;
        var scene = SceneManager.GetActiveScene().name;
        return hero == null || hero.controlReqlinquished ||
               Bosses.Any(boss => scene == boss.Scene || scene == boss.Memory);
    }

    public bool Grant() {
        // Without the hook a heart of the game could come on top
        if (_hook == null) return false;

        _granting = true;
        try {
            HeroController.instance.AddToMaxSilkRegen(1);
            return true;
        } finally {
            _granting = false;
        }
    }

    private int Count(PlayerData pd, string? also) =>
        Bosses.Count(boss => boss.Flag == also ||
                             !_waits(boss.Flag) && (pd.GetBool(boss.Flag) && _counts(boss.Flag) || _wasOwn(boss.Flag)));

    private void OnAdd(Action<HeroController, int> orig, HeroController self, int amount) {
        var scene = SceneManager.GetActiveScene().name;
        var here = Bosses.FirstOrDefault(boss => scene == boss.Scene || scene == boss.Memory).Flag;
        var pd = PlayerData.instance;
        if (!_granting && here != null && pd.silkRegenMax + amount > Count(pd, here)) {
            TestEventLog.Log(
                "silk_heart_already_owned", ("flag", here), ("scene", scene), ("hearts", pd.silkRegenMax)
            );
            return;
        }

        orig(self, amount);
        TestEventLog.Log(
            "silk_heart_added", ("scene", scene), ("hearts", pd.silkRegenMax), ("shared", _granting)
        );
    }
}
