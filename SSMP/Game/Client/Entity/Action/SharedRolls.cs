// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Logging;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Makes the random attacks of objects that are not synced themselves (pin patterns, floor blasts, strands, coil
/// charges, the hands of a boss) the same for every player. These run their own FSMs on every machine. When the scene
/// host's boss sends an event to such an object, it picks a seed, and the seed travels with the replayed event. From
/// then on every random action of that object takes its value from the seed, the action and the number of times the
/// action ran since, so all machines roll the same without any further traffic. Where the object aims at "the hero",
/// clients aim at the scene host's hero, like the host does. An object that the boss switches on instead of sending
/// it an event (the heavy vomit of the Summoned Saviour) is seeded the same way, if it rolls at all.
/// </summary>
internal static class SharedRolls {
    /// <summary>
    /// The FSM actions that choose something at random when entered.
    /// </summary>
    private static readonly HashSet<string> RollActions = [
        "ArrayGetRandom", "ArrayShuffle", "FloatAddRandom", "GetRandomChild", "GetRandomFromChildList", "RandomBool",
        "RandomBoolPercent", "RandomEvent", "RandomFloat", "RandomFloatV2", "RandomVector2", "RandomlyFlipInt",
        "SelectRandomFloat", "SelectRandomGameObjectFair", "SelectRandomGameObjectV2", "SelectRandomVector2",
        "SelectRandomVector3", "SendRandomEventFair", "SendRandomEventFairConditional", "SetBoolValueAtRandomTime",
        "SpawnRandomObjects", "SpawnRandomObjectsRadial", "SpawnRandomObjectsV2", "Vector2RandomValue",
        "RandomFloatEither", "RandomInt", "RandomlyFlipFloat", "RandomlyFlipScale", "RandomlyFlipYScale",
        "RandomVector3", "RandomWait", "SelectRandomGameObject", "SelectRandomInt", "SelectRandomString",
        "SendRandomEvent", "SendRandomEventV2", "SendRandomEventV3", "SendRandomEventV3ActiveBool",
        "SendRandomEventV4", "SetRandomRotation", "TimeLimitRandomBool", "TimeLimitSetRandom", "TranslateRandom",
        "WaitRandom",
        // What they spawn may roll while it comes on, like the rocks that wait a random time before they fall
        "SpawnObjectFromGlobalPool", "SpawnObjectFromGlobalPoolV2", "CreateObject"
    ];

    /// <summary>
    /// The seed of one triggered object and how often each of its roll actions ran since it was set.
    /// </summary>
    private class Scope {
        public int Seed;
        public ushort? HostId;
        public readonly Dictionary<string, int> Visits = new();

        /// <summary>
        /// Objects picked out of a pool: they roll under the name of the pick, not their own.
        /// </summary>
        public readonly Dictionary<GameObject, string> Slots = new();
    }

    /// <summary>
    /// What the scene host sends along with an event.
    /// </summary>
    private class Trigger {
        public int Seed;
        public string Path = "";
        public string Event = "";
    }

    /// <summary>
    /// Whether the given object is the original of an entity that this player controls as scene host.
    /// </summary>
    public static Func<GameObject, bool>? IsHostEntity;

    private static readonly ConditionalWeakTable<FsmStateAction, Trigger> Triggers = new();
    private static readonly ConditionalWeakTable<HutongGames.PlayMaker.Fsm, StrongBox<bool>> Hitboxes = new();
    private static readonly Dictionary<GameObject, Scope> Roots = new();
    private static readonly Dictionary<GameObject, (Scope Scope, string Path)> Objects = new();

    /// <summary>
    /// Objects that a seeded roll flips: their scale without the flip, and as the last roll left it. The flip actions
    /// mirror what is there, so a player who missed earlier rolls would stay mirrored.
    /// </summary>
    private static readonly Dictionary<GameObject, (Vector3 Unflipped, Vector3 Left)> Flips = new();
    private static readonly List<Hook> Hooks = [];
    private static readonly RateLimitedEventLog RollLog = new("shared_roll", 10);
    private static readonly System.Random SeedSource = new();

    /// <summary>
    /// Hook the actions. Does nothing until a seed is set, so single-player is untouched.
    /// </summary>
    public static void Install() {
        if (Hooks.Count > 0) return;

        var hooked = new HashSet<RuntimeMethodHandle>();
        foreach (var type in typeof(RandomFloat).Assembly.GetTypes()) {
            if (RollActions.Contains(type.Name) && type.IsSubclassOf(typeof(FsmStateAction))) {
                HookOnEnter(type, OnRoll, hooked);
            }
        }

        HookOnEnter(typeof(SendEventByName), OnSend, hooked);
        HookOnEnter(typeof(SendEventByNameV2), OnSend, hooked);
        HookOnEnter(typeof(ActivateGameObject), OnSend, hooked);
        HookOnEnter(typeof(GetPosition), OnHeroRead, hooked);
        HookOnEnter(typeof(GetPosition2D), OnHeroRead, hooked);
        HookOnEnter(typeof(GetPosition2d), OnHeroRead, hooked);
        HookOnEnter(typeof(CheckXPosition), OnHeroRead, hooked);

        SSMP.Util.SceneEvents.ActiveSceneChanged += (_, _) => {
            Roots.Clear();
            Objects.Clear();
            Flips.Clear();
        };
    }

    private static void HookOnEnter(
        Type type,
        System.Action<System.Action<FsmStateAction>, FsmStateAction> callback,
        HashSet<RuntimeMethodHandle> hooked
    ) {
        var method = type.GetMethod("OnEnter", BindingFlags.Public | BindingFlags.Instance);
        // Inherited methods are hooked once
        if (method == null || method.IsAbstract || !hooked.Add(method.MethodHandle)) return;

        try {
            Hooks.Add(new Hook(method, callback));
        } catch (Exception e) {
            Logger.Error($"Could not hook {type.Name}.OnEnter for shared rolls:\n{e}");
        }
    }

    private static void OnRoll(System.Action<FsmStateAction> orig, FsmStateAction self) {
        if (!TryGetScope(self, out var scope, out var path)) {
            orig(self);
            return;
        }

        // A pooled pin or bell may be another one of the same kind in another game, the pick that chose it is not
        if (scope.Slots.TryGetValue(self.Fsm.GameObject, out var slot)) path = slot;

        var action = $"{path}|{self.Fsm.Name}|{self.State?.Name}|{Array.IndexOf(self.State?.Actions ?? [], self)}";
        scope.Visits.TryGetValue(action, out var visit);
        scope.Visits[action] = visit + 1;

        var key = $"{action}|{visit}";
        var seed = scope.Seed ^ StableHash(key);
        // A roll can send an event that leads to further rolls inside orig, each of which seeds for itself
        var previous = UnityEngine.Random.state;
        UnityEngine.Random.InitState(seed);
        try {
            RollLog.Log(("key", key), ("seed", seed), ("action", self.GetType().Name));
            var picked = self switch {
                GetRandomChild pick => PickChild(pick, scope, key, seed),
                GetRandomFromChildList pick => PickFromList(pick, scope, key, seed),
                _ => false
            };
            var flipped = FlipTarget(self);
            if (flipped != null) Unflip(flipped);

            if (!picked) orig(self);

            if (flipped != null) Flips[flipped] = (Flips[flipped].Unflipped, flipped.transform.localScale);
        } finally {
            UnityEngine.Random.state = previous;
        }
    }

    private static GameObject? FlipTarget(FsmStateAction action) {
        var owner = action switch {
            HutongGames.PlayMaker.Actions.RandomlyFlipScale flip => flip.gameObject,
            HutongGames.PlayMaker.Actions.RandomlyFlipYScale flipY => flipY.gameObject,
            _ => null
        };
        return owner == null ? null : action.Fsm.GetOwnerDefaultTarget(owner);
    }

    /// <summary>
    /// Undo the flip of the last roll, so that this roll gives the same facing to everyone. A scale that something
    /// else has set since then is taken as the new unflipped one.
    /// </summary>
    private static void Unflip(GameObject target) {
        var scale = target.transform.localScale;
        if (Flips.TryGetValue(target, out var flip) && flip.Left == scale) {
            target.transform.localScale = flip.Unflipped;
        } else {
            Flips[target] = (scale, scale);
        }
    }

    /// <summary>
    /// The objects that rolls have flipped in this room, for a player who enters it.
    /// </summary>
    public static IEnumerable<GameObject> Flipped => Flips.Keys.Where(o => o != null);

    /// <summary>
    /// Face an object as it is in the scene host's game.
    /// </summary>
    /// <param name="target">The flipped object.</param>
    /// <param name="x">The host's x scale, for its sign.</param>
    /// <param name="y">The host's y scale, for its sign.</param>
    public static void SetFacing(GameObject target, float x, float y) {
        var scale = target.transform.localScale;
        var unflipped = Flips.TryGetValue(target, out var flip) && flip.Left == scale ? flip.Unflipped : scale;
        var wanted = new Vector3(
            System.Math.Abs(scale.x) * System.Math.Sign(x), System.Math.Abs(scale.y) * System.Math.Sign(y), scale.z
        );
        target.transform.localScale = wanted;
        Flips[target] = (unflipped, wanted);
    }

    /// <summary>
    /// Pick a child by its name instead of its index: a pool hands its objects back in the order they finish, which
    /// differs between games, and one of them may still be flying in one of them.
    /// </summary>
    private static bool PickChild(GetRandomChild pick, Scope scope, string key, int seed) {
        var parent = pick.Fsm.GetOwnerDefaultTarget(pick.gameObject);
        if (parent == null || parent.transform.childCount == 0) return false;

        var best = Best(Enumerable.Range(0, parent.transform.childCount).Select(i => parent.transform.GetChild(i)), seed);
        pick.storeResult.Value = best!.gameObject;
        scope.Slots[best.gameObject] = key;
        pick.Finish();
        return true;
    }

    /// <summary>
    /// The same for a list whose picks are away until they are given back (the vines of the Blueblood Whale). They come
    /// back in another order in each game.
    /// </summary>
    private static bool PickFromList(GetRandomFromChildList pick, Scope scope, string key, int seed) {
        var parent = pick.Fsm.GetOwnerDefaultTarget(pick.Target);
        if (parent == null) return false;

        if (!parent.TryGetComponent<ChildList>(out var list)) {
            list = parent.AddComponent<ChildList>();
            list.FindChildren();
        }

        if (ListChildren?.GetValue(list) is not List<Transform> free ||
            ListSpawned?.GetValue(list) is not HashSet<Transform> away) return false;

        var best = Best(free.Where(c => c != null), seed);
        if (best == null) return false;

        free.Remove(best);
        away.Add(best);
        pick.StoreResult.Value = best.gameObject;
        scope.Slots[best.gameObject] = key;
        pick.Finish();
        return true;
    }

    private const BindingFlags ListMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly FieldInfo? ListChildren = typeof(ChildList).GetField("children", ListMembers);
    private static readonly FieldInfo? ListSpawned = typeof(ChildList).GetField("spawnedChildren", ListMembers);

    /// <summary>The object that the seed ranks highest, by its name.</summary>
    private static Transform? Best(IEnumerable<Transform> children, int seed) {
        var seen = new Dictionary<string, int>();
        Transform? best = null;
        var bestRank = 0;
        foreach (var child in children) {
            seen.TryGetValue(child.name, out var twin);
            seen[child.name] = twin + 1;

            var rank = seed ^ StableHash($"{child.name}|{twin}");
            // Spread the bits, or names that differ in one digit would rank alike for every seed
            rank = unchecked((int) ((uint) (rank ^ (rank >>> 16)) * 0x45d9f3bu));
            if (best == null || rank > bestRank) {
                best = child;
                bestRank = rank;
            }
        }

        return best;
    }

    /// <summary>
    /// Before the scene host's boss sends an event: seed the receiver, whose rolls may happen inside the send.
    /// </summary>
    private static void OnSend(System.Action<FsmStateAction> orig, FsmStateAction self) {
        try {
            Prepare(self);
        } catch (Exception e) {
            Logger.Error($"Could not prepare a shared roll:\n{e}");
        }

        orig(self);
    }

    private static void Prepare(FsmStateAction self) {
        if (IsHostEntity == null) return;

        if (self is ActivateGameObject activate) {
            PrepareActivation(activate);
            return;
        }

        var (eventTarget, sendEvent) = self switch {
            SendEventByName send => (send.eventTarget, send.sendEvent),
            SendEventByNameV2 send => (send.eventTarget, send.sendEvent),
            _ => (null, null)
        };
        var sender = self.Fsm?.GameObject;
        var target = Receiver(self.Fsm, eventTarget);
        if (sender == null || target == null || target == sender || !IsHostEntity(sender)) return;

        // Camera, hero and managers live outside the scene; those are no attacks. Neither is an order to the boss's own
        // room as a whole or to another entity, which is replayed from the host anyway
        if (target.scene != sender.scene || sender.transform.IsChildOf(target.transform) || IsHostEntity(target) ||
            target.GetComponentInChildren<PlayMakerFSM>(true) == null) {
            return;
        }

        var trigger = new Trigger {
            Seed = SeedSource.Next(),
            // A child of the boss is found through the variable of the client copy instead
            Path = target.transform.IsChildOf(sender.transform) ? "" : PathOf(target.transform),
            Event = sendEvent?.Value ?? ""
        };
        Triggers.Remove(self);
        Triggers.Add(self, trigger);
        Begin(sender, target, trigger.Seed, null);
        TestEventLog.Log("shared_roll_started", ("target", target.name), ("event", trigger.Event), ("seed", trigger.Seed));
    }

    /// <summary>
    /// Before the scene host's boss switches on an object that rolls on its own: seed it, its FSMs start in the switch.
    /// </summary>
    private static void PrepareActivation(ActivateGameObject self) {
        var sender = self.Fsm?.GameObject;
        if (sender == null || !self.activate.Value || !IsHostEntity!(sender)) return;

        var target = self.Fsm!.GetOwnerDefaultTarget(self.gameObject);
        if (target == null || target == sender || target.activeSelf || target.scene != sender.scene ||
            sender.transform.IsChildOf(target.transform) || IsHostEntity(target) || !Rolls(target)) {
            return;
        }

        var trigger = new Trigger { Seed = SeedSource.Next() };
        Triggers.Remove(self);
        Triggers.Add(self, trigger);
        Begin(target, target, trigger.Seed, null);
        TestEventLog.Log("shared_roll_started", ("target", target.name), ("event", "activate"), ("seed", trigger.Seed));
    }

    /// <summary>
    /// Whether an FSM of the object or its children chooses something at random. Read from the saved action names:
    /// the actions of an object that was never on are not loaded.
    /// </summary>
    private static bool Rolls(GameObject target) =>
        target.GetComponentsInChildren<PlayMakerFSM>(true).Any(fsm =>
            (fsm.FsmTemplate != null ? fsm.FsmTemplate.fsm : fsm.Fsm).States.Any(state =>
                ActionNames?.GetValue(state.ActionData) is List<string> names && names.Any(action => {
                        var name = action.Substring(action.LastIndexOf('.') + 1);
                        // What only spawns is in the list for what it spawns, which is not seeded from here
                        return RollActions.Contains(name) && !name.StartsWith("Spawn", StringComparison.Ordinal) &&
                               name != "CreateObject";
                    }
                )
            )
        );

    private static readonly FieldInfo? ActionNames = typeof(ActionData).GetField("actionNames", ListMembers);

    private static GameObject? Receiver(HutongGames.PlayMaker.Fsm? fsm, FsmEventTarget? eventTarget) {
        if (fsm == null || eventTarget == null || eventTarget.target is not (
                FsmEventTarget.EventTarget.GameObject or FsmEventTarget.EventTarget.GameObjectFSM)) {
            return null;
        }

        var target = fsm.GetOwnerDefaultTarget(eventTarget.gameObject);
        return target == null ? null : target;
    }

    /// <summary>
    /// Write what the clients need to repeat the send of this action.
    /// </summary>
    public static void Write(EntityNetworkData data, FsmStateAction action) {
        var found = Triggers.TryGetValue(action, out var trigger);
        data.Packet.Write(found);
        if (!found) return;

        Triggers.Remove(action);
        data.Packet.Write(trigger.Seed);
        data.Packet.Write(trigger.Path);
        data.Packet.Write(trigger.Event);
    }

    /// <summary>
    /// On a client: take over the seed, the event name and, where the copy does not know it, the receiver.
    /// </summary>
    public static void Read(
        EntityNetworkData? data,
        FsmStateAction action,
        FsmEventTarget eventTarget,
        FsmString sendEvent
    ) {
        if (data == null || !data.Packet.ReadBool()) return;

        var seed = data.Packet.ReadInt();
        var path = data.Packet.ReadString();
        var eventName = data.Packet.ReadString();

        // The host chose the event from its own variables, for example a single or a double pattern
        if (eventName.Length > 0) sendEvent.Value = eventName;

        var target = Receiver(action.Fsm, eventTarget);
        // The variable of the copy may be empty or hold the previous choice (the strand pattern of this volley)
        if (path.Length > 0 && (target == null || PathOf(target.transform) != path) &&
            eventTarget.gameObject is { OwnerOption: OwnerDefaultOption.SpecifyGameObject }) {
            var found = Find(path, action.Fsm.GameObject.scene);
            if (found != null) {
                eventTarget.gameObject.GameObject.Value = target = found;
                TestEventLog.Log("shared_roll_target_found", ("path", path), ("scene", found.scene.name));
            }
        }

        if (target == null) {
            TestEventLog.Log("shared_roll_no_target", ("path", path), ("event", eventName));
            return;
        }

        Begin(action.Fsm.GameObject, target, seed, data.SenderId);
        TestEventLog.Log("shared_roll_received", ("target", target.name), ("event", eventName), ("seed", seed));
    }

    /// <summary>
    /// On a client, before the copy switches the object on: take over the seed, if the scene host sent one.
    /// </summary>
    public static void ReadActivation(EntityNetworkData? data, FsmStateAction action, GameObject target) {
        if (data == null || data.Packet.Remaining < 1 || !data.Packet.ReadBool()) return;

        var seed = data.Packet.ReadInt();
        data.Packet.ReadString();
        data.Packet.ReadString();

        Begin(target, target, seed, data.SenderId);
        TestEventLog.Log("shared_roll_received", ("target", target.name), ("event", "activate"), ("seed", seed));
    }

    /// <summary>
    /// Seed the receiver of an event, or all children of the boss if the receiver is one of them: the hands of a boss
    /// pass their orders on to each other.
    /// </summary>
    private static void Begin(GameObject sender, GameObject target, int seed, ushort? hostId) {
        var isChild = target.transform.IsChildOf(sender.transform);
        var root = isChild ? sender : target;

        if (!Roots.TryGetValue(root, out var scope)) {
            Roots[root] = scope = new Scope();
        }

        scope.Seed = seed;
        scope.HostId = hostId;
        scope.Visits.Clear();
        scope.Slots.Clear();

        // Remember the objects now: several of them leave the parent before they roll (pins, bells)
        foreach (var fsm in root.GetComponentsInChildren<PlayMakerFSM>(true)) {
            var obj = fsm.gameObject;
            // The root FSMs of the boss itself are replayed from the host
            if (isChild && obj == sender && sender != target) continue;

            if (!Objects.TryGetValue(obj, out var entry) || entry.Scope != scope) {
                Objects[obj] = (scope, RelativePath(obj.transform, root.transform));
            }
        }
    }

    /// <summary>
    /// The random actions that decide how a spawned projectile flies.
    /// </summary>
    private static readonly HashSet<string> FlightRolls = [
        "FloatAddRandom", "RandomFloat", "RandomFloatEither", "RandomFloatV2", "RandomInt", "RandomlyFlipFloat",
        "RandomVector2", "RandomVector3", "RandomWait", "SelectRandomFloat", "SetRandomRotation", "Vector2RandomValue",
        "WaitRandom"
    ];

    private static readonly Dictionary<string, bool> Wanderers = new();
    private static readonly RateLimitedEventLog SpawnLog = new("shared_roll_spawn", 2);

    /// <summary>
    /// On the scene host, after a pool spawn: seed a projectile that rolls on its way (the wavering pollen shots of
    /// Nyleth) and write the seed. Each game flies its own copy, which hits its own hero.
    /// </summary>
    public static void WriteSpawn(EntityNetworkData data, GameObject? spawned) {
        var wanders = spawned != null && Wanders(spawned);
        data.Packet.Write(wanders);
        if (!wanders) return;

        var seed = SeedSource.Next();
        data.Packet.Write(seed);
        SeedSpawn(spawned!, seed);
    }

    /// <summary>
    /// The seed that <see cref="WriteSpawn"/> wrote, if any.
    /// </summary>
    public static int? ReadSpawn(EntityNetworkData data) =>
        data.Packet.ReadBool() ? data.Packet.ReadInt() : null;

    /// <summary>
    /// Seed a spawned projectile. It takes no other player's hero as its own: only its rolls are shared.
    /// </summary>
    public static void SeedSpawn(GameObject spawned, int? seed) {
        if (seed is not { } value) return;

        Begin(spawned, spawned, value, null);
        SpawnLog.Log(("object", spawned.name), ("seed", value));
    }

    /// <summary>
    /// Whether the object is a moving body whose FSMs roll. Looked up once per name.
    /// </summary>
    private static bool Wanders(GameObject spawned) {
        if (Wanderers.TryGetValue(spawned.name, out var known)) return known;

        var wanders = spawned.GetComponent<Rigidbody2D>() != null &&
                      spawned.GetComponentsInChildren<PlayMakerFSM>(true).Any(fsm => fsm.Fsm.States.Any(state =>
                          state.Actions.Any(action => FlightRolls.Contains(action.GetType().Name))
                      ));
        Wanderers[spawned.name] = wanders;
        return wanders;
    }

    /// <summary>
    /// Seed a room object that no entity sends to (the conductor of a fight does), the same on every machine.
    /// </summary>
    /// <param name="target">The object.</param>
    /// <param name="seed">The seed.</param>
    /// <param name="aimAt">The player whose hero the object aims at where it reads "the hero", if not this one.</param>
    public static void SeedRoom(GameObject target, int seed, ushort? aimAt = null) => Begin(target, target, seed, aimAt);

    /// <summary>
    /// This player runs the scene now: the previous host's hero is no target any more.
    /// </summary>
    public static void OnBecomeHost() {
        foreach (var scope in Roots.Values) {
            scope.HostId = null;
        }
    }

    /// <summary>
    /// Whether the FSM tests a collision or a trigger. Such a hitbox reads the hero it touched (for the side of the
    /// knockback), which is this player's own.
    /// </summary>
    private static bool IsHitbox(HutongGames.PlayMaker.Fsm fsm) {
        if (Hitboxes.TryGetValue(fsm, out var known)) return known.Value;

        var hitbox = fsm.States.Any(state => state.Actions.Any(action => {
                    var name = action.GetType().Name;
                    return name.StartsWith("Trigger", StringComparison.Ordinal) ||
                           name.StartsWith("Collision", StringComparison.Ordinal);
                }
            )
        );
        Hitboxes.Add(fsm, new StrongBox<bool>(hitbox));
        return hitbox;
    }

    private static bool TryGetScope(FsmStateAction action, out Scope scope, out string path) {
        scope = null!;
        path = null!;
        if (Objects.Count == 0) return false;

        var obj = action?.Fsm?.GameObject;
        if (obj == null || !Objects.TryGetValue(obj, out var entry)) return false;

        (scope, path) = entry;
        return true;
    }

    /// <summary>
    /// On a client, read the scene host's hero where a seeded object looks for the hero. Positions of the own hero
    /// would place the same attack differently.
    /// </summary>
    private static void OnHeroRead(System.Action<FsmStateAction> orig, FsmStateAction self) {
        if (!TryGetScope(self, out var scope, out _) || scope.HostId is not { } hostId || IsHitbox(self.Fsm)) {
            orig(self);
            return;
        }

        var ownerDefault = self switch {
            GetPosition read => read.gameObject,
            GetPosition2D read => read.gameObject,
            GetPosition2d read => read.gameObject,
            CheckXPosition check => check.gameObject,
            _ => null
        };
        var variable = ownerDefault is { OwnerOption: OwnerDefaultOption.SpecifyGameObject }
            ? ownerDefault.GameObject
            : null;
        var hero = HeroController.instance;
        var hostHero = PlayerTargetRegistry.GetRemotePlayerObject(hostId);
        if (variable == null || hero == null || hostHero == null || !hostHero.activeInHierarchy ||
            variable.Value != hero.gameObject) {
            orig(self);
            return;
        }

        var own = variable.Value;
        variable.Value = hostHero;
        try {
            orig(self);
        } finally {
            variable.Value = own;
        }
    }

    private static string RelativePath(Transform obj, Transform root) {
        var path = "";
        for (var t = obj; t != null && t != root; t = t.parent) {
            path = $"{t.name}/{path}";
        }

        return path;
    }

    private static string PathOf(Transform obj) {
        var path = obj.name;
        for (var t = obj.parent; t != null; t = t.parent) {
            path = $"{t.name}/{path}";
        }

        return path;
    }

    /// <summary>
    /// The object at the path, first in the sender's scene. A boss arena can be an extra scene that is loaded on top of
    /// the room (the Savage Beastfly's floors), which is not the active one.
    /// </summary>
    private static GameObject? Find(string path, Scene sender) {
        var split = path.IndexOf('/');
        var rootName = split < 0 ? path : path.Substring(0, split);
        var scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(SceneManager.GetSceneAt)
                               .Where(scene => scene != sender);
        foreach (var scene in new[] { sender }.Concat(scenes)) {
            if (!scene.IsValid() || !scene.isLoaded) continue;

            foreach (var root in scene.GetRootGameObjects()) {
                if (root.name != rootName) continue;

                var found = split < 0 ? root.transform : root.transform.Find(path.Substring(split + 1));
                if (found != null) return found.gameObject;
            }
        }

        return null;
    }

    /// <summary>
    /// A hash that is the same on every machine (FNV-1a).
    /// </summary>
    private static int StableHash(string text) {
        unchecked {
            var hash = 2166136261u;
            foreach (var c in text) {
                hash = (hash ^ c) * 16777619u;
            }

            return (int) hash;
        }
    }
}
