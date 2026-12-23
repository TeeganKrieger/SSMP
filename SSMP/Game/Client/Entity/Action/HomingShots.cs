using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Pooled projectiles of a boss that steer themselves at the hero. Each game spawns its own copy and each copy would
/// steer at that game's hero, so the swarm splits. The scene host picks a player for each shot when it spawns, and
/// every copy of the shot steers at that player.
/// </summary>
internal static class HomingShots {
    /// <summary>
    /// Name starts of the projectiles: the swarm of the Blueblood Whale and its white variant.
    /// </summary>
    private static readonly string[] Names = ["BlueWhale Heatseeker New"];

    /// <summary>
    /// What a spawned shot steers at. Cleared when the pool takes the object back.
    /// </summary>
    private class Shot : MonoBehaviour {
        public GameObject? Target;

        /// <summary>The scene host, on a client.</summary>
        public ushort? HostId;

        public bool Bound;

        private void OnDisable() => Bound = false;
    }

    private static readonly List<Hook> Hooks = [];
    private static int _turn;

    /// <summary>
    /// Hook the aiming action. Does nothing for objects that were not bound, so single-player is untouched.
    /// </summary>
    public static void Install() {
        if (Hooks.Count > 0) return;

        foreach (var name in new[] { "OnEnter", "OnUpdate", "OnExit" }) {
            var method = typeof(GetAngleToTarget2D).GetMethod(name, BindingFlags.Public | BindingFlags.Instance);
            if (method == null) continue;

            try {
                Hooks.Add(new Hook(method, OnAim));
            } catch (Exception e) {
                Logger.Error($"Could not hook GetAngleToTarget2D.{name} for homing shots:\n{e}");
            }
        }
    }

    /// <summary>
    /// On the scene host, after a spawn: pick the target of a homing shot and write it. Shots take turns over the
    /// living players of the room.
    /// </summary>
    public static void Write(EntityNetworkData data, GameObject? spawned) {
        var hero = HeroController.instance;
        var homing = hero != null && spawned != null &&
                     Names.Any(n => spawned.name.StartsWith(n, StringComparison.Ordinal));
        data.Packet.Write(homing);
        if (!homing) return;

        var players = PlayerTargetRegistry.GetTrackedPlayers()
            .Where(p => !PlayerTargetRegistry.IsPlayerDead(p))
            .OrderBy(p => PlayerTargetRegistry.TryGetRemotePlayerInfo(p, out var other, out _) ? other : -1)
            .ToList();
        var target = players.Count == 0 ? hero!.gameObject : players[_turn++ % players.Count];

        // The maximum stands for the scene host
        var id = PlayerTargetRegistry.TryGetRemotePlayerInfo(target, out var playerId, out _)
            ? playerId
            : ushort.MaxValue;
        data.Packet.Write(id);
        Bind(spawned!, target, null);
    }

    /// <summary>
    /// On a client, after the replayed spawn: take over the target that the scene host picked.
    /// </summary>
    public static void Read(EntityNetworkData data, GameObject? spawned) {
        if (!data.Packet.ReadBool()) return;

        var id = data.Packet.ReadUShort();
        if (spawned == null || HeroController.instance == null) return;

        // A player this game has no puppet of is this player
        var target = PlayerTargetRegistry.GetRemotePlayerObject(id == ushort.MaxValue ? data.SenderId : id);
        Bind(spawned, target != null ? target : HeroController.instance.gameObject, data.SenderId);
    }

    private static void Bind(GameObject spawned, GameObject target, ushort? hostId) {
        if (!spawned.TryGetComponent<Shot>(out var shot)) shot = spawned.AddComponent<Shot>();

        shot.Target = target;
        shot.HostId = hostId;
        shot.Bound = true;
        var remote = PlayerTargetRegistry.TryGetRemotePlayerInfo(target, out var id, out _);
        TestEventLog.Log(
            "homing_shot_target", ("object", spawned.name), ("player", remote ? id.ToString() : "local")
        );
    }

    /// <summary>
    /// The player a shot steers at now. A target that died or left gives way to the scene host.
    /// </summary>
    private static GameObject? Current(Shot shot) {
        var target = shot.Target;
        if (target != null && target.activeInHierarchy && !PlayerTargetRegistry.IsPlayerDead(target)) return target;

        return shot.HostId is { } hostId ? PlayerTargetRegistry.GetRemotePlayerObject(hostId) : null;
    }

    private static void OnAim(System.Action<FsmStateAction> orig, FsmStateAction self) {
        var aim = (GetAngleToTarget2D) self;
        var obj = self.Fsm?.GameObject;
        var hero = HeroController.instance;
        if (obj == null || hero == null || aim.target == null || aim.target.Value != hero.gameObject ||
            !obj.TryGetComponent<Shot>(out var shot) || !shot.Bound ||
            Current(shot) is not { } target || target == hero.gameObject) {
            orig(self);
            return;
        }

        // The action holds the shared hero variable: put another one in its place for this call only
        var own = aim.target;
        aim.target = new FsmGameObject { Value = target };
        try {
            orig(self);
        } finally {
            aim.target = own;
        }
    }
}
