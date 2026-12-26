// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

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
/// Shots of enemies and bosses that steer themselves at the hero. Each game spawns its own copy and each copy would
/// steer at that game's hero, so the two screens show different flights. The scene host picks a player for each shot
/// when it spawns, and every copy of the shot steers at that player. Which spawned objects are such shots is read from
/// their FSMs. Damage is not touched: each player is hit by what is on their own screen.
/// </summary>
internal static class HomingShots {
    /// <summary>
    /// Name starts of swarms, whose shots take turns over the players instead of going for the one their spawner is
    /// after: the swarm of the Blueblood Whale and its white variant.
    /// </summary>
    private static readonly string[] SwarmNames = ["BlueWhale Heatseeker New"];

    /// <summary>
    /// Actions that keep an object heading for its target.
    /// </summary>
    private static readonly HashSet<string> SteeringActions = [
        "GetAngleToTarget2D", "FireAtTarget", "ChaseObject", "ChaseObjectV2", "ChaseObjectV3", "ChaseObjectGround",
        "ChaseObjectVertical", "ChaseObjectSpread", "DistanceFly", "DistanceFlyV2", "DistanceFlySmooth",
        "SmoothFollowTarget2D", "LookAt2dGameObject"
    ];

    /// <summary>
    /// Actions that only read where the target is. A shot that steers can use them too, so they are aimed with it.
    /// </summary>
    private static readonly string[] ReadingActions = [
        "FaceObject", "FaceObjectV2", "GetPosition", "GetPosition2D", "GetDistance"
    ];

    /// <summary>
    /// The fields through which these actions name their target.
    /// </summary>
    private static readonly string[] TargetFields = ["target", "targetObject", "objectB", "gameObject"];

    /// <summary>
    /// What a spawned shot steers at. Cleared when the pool takes the object back.
    /// </summary>
    private class Shot : MonoBehaviour {
        public GameObject? Target;

        /// <summary>Who takes over if the target dies or leaves, the same on every screen.</summary>
        public GameObject? Fallback;

        /// <summary>The scene host, on a client.</summary>
        public ushort? HostId;

        private bool _bound;

        public bool Bound {
            get => _bound;
            set {
                if (_bound != value) _inFlight += value ? 1 : -1;
                _bound = value;
            }
        }

        private void OnDisable() => Bound = false;
    }

    private static readonly List<Hook> Hooks = [];

    /// <summary>How many shots have a target now. The aiming actions of every enemy pass here, mostly for none.</summary>
    private static int _inFlight;

    /// <summary>
    /// Whether objects of a name steer at the hero.
    /// </summary>
    private static readonly Dictionary<string, bool> Steers = new();

    private static int _turn;

    /// <summary>
    /// Hook the aiming actions. Does nothing for objects that were not bound, so single-player is untouched.
    /// </summary>
    public static void Install() {
        if (Hooks.Count > 0) return;

        foreach (var actionName in SteeringActions.Concat(ReadingActions)) {
            var fullName = "HutongGames.PlayMaker.Actions." + actionName;
            var type = typeof(GetHero).Assembly.GetType(fullName) ?? typeof(Walker).Assembly.GetType(fullName);
            if (type == null) continue;

            foreach (var name in new[] { "OnEnter", "OnUpdate", "OnFixedUpdate", "OnLateUpdate", "OnExit" }) {
                var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (method == null || method.DeclaringType != type) continue;

                try {
                    Hooks.Add(new Hook(method, OnAim));
                } catch (Exception e) {
                    Logger.Error($"Could not hook {actionName}.{name} for homing shots:\n{e}");
                }
            }
        }
    }

    /// <summary>
    /// Whether the object is a shot that was given a target, or part of one. The enemy targeting leaves these alone.
    /// </summary>
    public static bool IsBound(GameObject obj) => _inFlight > 0 && obj.GetComponentInParent<Shot>() is { Bound: true };

    /// <summary>
    /// On the scene host, after a spawn: pick the target of a homing shot and write it.
    /// </summary>
    /// <param name="data">The network data of the spawn.</param>
    /// <param name="spawned">The spawned object.</param>
    /// <param name="spawner">The object whose FSM spawned it.</param>
    public static void Write(EntityNetworkData data, GameObject? spawned, GameObject? spawner) {
        var hero = HeroController.instance;
        var homing = hero != null && spawned != null && !EntityRegistry.TryGetEntry(spawned, out _) &&
                     (IsSwarm(spawned) || IsSteering(spawned, hero.gameObject));
        data.Packet.Write(homing);
        if (!homing) return;

        var from = spawner != null ? spawner : spawned!;
        var players = PlayerTargetRegistry.GetTrackedPlayers()
            .Where(p => !PlayerTargetRegistry.IsPlayerDead(p))
            .OrderBy(p => (p.transform.position - from.transform.position).sqrMagnitude)
            .ToList();

        GameObject? target = null;
        if (IsSwarm(spawned!)) {
            var turns = players
                .OrderBy(p => PlayerTargetRegistry.TryGetRemotePlayerInfo(p, out var other, out _) ? other : -1)
                .ToList();
            if (turns.Count > 0) target = turns[_turn++ % turns.Count];
        } else {
            var approved = GamePatcher.ApprovedTargetOf(from);
            target = approved != null && players.Contains(approved) ? approved : players.FirstOrDefault();
        }

        target ??= hero!.gameObject;
        var fallback = players.FirstOrDefault(p => p != target) ?? hero!.gameObject;

        data.Packet.Write(IdOf(target));
        data.Packet.Write(IdOf(fallback));
        Bind(spawned!, target, fallback, null);
    }

    /// <summary>
    /// On a client, after the replayed spawn: take over the targets that the scene host picked.
    /// </summary>
    public static void Read(EntityNetworkData data, GameObject? spawned) {
        if (!data.Packet.ReadBool()) return;

        var id = data.Packet.ReadUShort();
        var fallbackId = data.Packet.ReadUShort();
        if (spawned == null || HeroController.instance == null) return;

        Bind(spawned, PlayerOf(id, data.SenderId), PlayerOf(fallbackId, data.SenderId), data.SenderId);
    }

    /// <summary>The id that stands for a player in the data. The maximum stands for the scene host.</summary>
    private static ushort IdOf(GameObject player) =>
        PlayerTargetRegistry.TryGetRemotePlayerInfo(player, out var id, out _) ? id : ushort.MaxValue;

    /// <summary>A player this game has no puppet of is this player.</summary>
    private static GameObject PlayerOf(ushort id, ushort hostId) {
        var player = PlayerTargetRegistry.GetRemotePlayerObject(id == ushort.MaxValue ? hostId : id);
        return player != null ? player : HeroController.instance.gameObject;
    }

    private static bool IsSwarm(GameObject obj) =>
        SwarmNames.Any(n => obj.name.StartsWith(n, StringComparison.Ordinal));

    /// <summary>
    /// Whether one of the FSMs of the object steers at the hero.
    /// </summary>
    private static bool IsSteering(GameObject obj, GameObject hero) {
        if (Steers.TryGetValue(obj.name, out var steers)) return steers;

        // Things with health are enemies, not shots. Their targeting is left to the enemy sync
        try {
            steers = obj.GetComponentInChildren<HealthManager>(true) == null &&
                     obj.GetComponentsInChildren<PlayMakerFSM>(true)
                         .SelectMany(fsm => fsm.FsmStates)
                         .SelectMany(state => state.Actions)
                         .Any(action => SteeringActions.Contains(action.GetType().Name) &&
                                        TargetFields.Any(field =>
                                            action.GetType().GetField(field)?.GetValue(action) is FsmGameObject value &&
                                            (value.Name == "Hero" || value.Value == hero)));
        } catch (Exception e) {
            Logger.Warn($"Could not read the FSMs of '{obj.name}' for homing shots:\n{e}");
            steers = false;
        }

        Steers[obj.name] = steers;
        return steers;
    }

    private static void Bind(GameObject spawned, GameObject target, GameObject fallback, ushort? hostId) {
        if (!spawned.TryGetComponent<Shot>(out var shot)) shot = spawned.AddComponent<Shot>();

        shot.Target = target;
        shot.Fallback = fallback;
        shot.HostId = hostId;
        shot.Bound = true;
        var remote = PlayerTargetRegistry.TryGetRemotePlayerInfo(target, out var id, out _);
        SpawnLog.Log(("object", spawned.name), ("player", remote ? id.ToString() : "local"));
    }

    private static readonly RateLimitedEventLog SpawnLog = new("homing_shot_target", 50);

    private static bool IsAlive(GameObject? player) =>
        player != null && player.activeInHierarchy && !PlayerTargetRegistry.IsPlayerDead(player);

    /// <summary>
    /// The player a shot steers at now. A target that died or left gives way to the fallback, then the scene host.
    /// </summary>
    private static GameObject? Current(Shot shot) {
        if (IsAlive(shot.Target)) return shot.Target;
        if (IsAlive(shot.Fallback)) return shot.Fallback;

        return shot.HostId is { } hostId ? PlayerTargetRegistry.GetRemotePlayerObject(hostId) : null;
    }

    private static void OnAim(System.Action<FsmStateAction> orig, FsmStateAction self) {
        var obj = self.Fsm?.GameObject;
        var hero = HeroController.instance;
        var shot = _inFlight > 0 && obj != null ? obj.GetComponentInParent<Shot>() : null;
        if (hero == null || shot == null || !shot.Bound || Current(shot) is not { } target ||
            target == hero.gameObject) {
            orig(self);
            return;
        }

        // The action holds the shared hero variable: put another one in its place for this call only
        foreach (var name in TargetFields) {
            var field = self.GetType().GetField(name);
            var value = field?.GetValue(self);
            if (value is FsmGameObject own && own.Value == hero.gameObject) {
                field!.SetValue(self, new FsmGameObject { Value = target });
                try {
                    orig(self);
                } finally {
                    field.SetValue(self, own);
                }

                return;
            }

            if (value is FsmOwnerDefault { OwnerOption: OwnerDefaultOption.SpecifyGameObject } owner &&
                owner.gameObject != null && owner.gameObject.Value == hero.gameObject) {
                var original = owner.gameObject;
                owner.gameObject = new FsmGameObject { Value = target };
                try {
                    orig(self);
                } finally {
                    owner.gameObject = original;
                }

                return;
            }
        }

        orig(self);
    }
}
