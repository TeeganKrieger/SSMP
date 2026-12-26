// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using TeamCherry.NestedFadeGroup;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The intro of a fight sets the room up with the room's own FSMs (camera zones, stage, darkness, walls of the organ,
/// music), which run only for who was there. What those FSMs switched, faded or played since the room was loaded is
/// noted, and the scene host says how it is now to a player who enters while a boss is alive. Everything that no FSM
/// switched keeps the state it was loaded with for both, so there is nothing to say about it. Switches of enemies are
/// their own (see <see cref="Entity.Component.SwitchStateComponent"/>).
/// </summary>
internal class RoomLooks {
    /// <summary>The first part of an answer about one thing.</summary>
    public const string Type = "O";

    /// <summary>A switch by the scene host's room while the others are already in it, laid out like an answer.</summary>
    public const string LiveType = "switch";

    /// <summary>A switch goes out live once it has held this long; camera zones at once.</summary>
    private const float HoldSeconds = 1f;

    /// <summary>What is switched off again this soon after on is a one-time effect.</summary>
    private const float EffectSeconds = 2f;

    /// <summary>
    /// Everything that was ever below a synced entity, which syncs its parts itself: by instance id, as Unity may
    /// make a new managed object for the same game object.
    /// </summary>
    private static readonly HashSet<int> EntityParts = [];

    /// <summary>Which entity each of those parts was below.</summary>
    private static readonly HashSet<(int Part, int Entity)> PartsOfEntity = [];

    /// <summary>A thing that keeps changing goes by its own clock in every game and is not passed on further.</summary>
    private const int MaxRelays = 8;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private const int MaxNoted = 256;

    /// <summary>How close to the hero a wall may appear.</summary>
    private const float WallDistance = 1.5f;

    private const string Active = "a";
    private const string Renderer = "r";
    private const string Collider = "c";
    private const string Alpha = "f";
    private const string Sound = "s";
    private const string Particles = "p";

    /// <summary>What was switched or faded, in the order in which it first was: a parent before its parts.</summary>
    private readonly List<(GameObject Target, string Kind)> _noted = [];

    /// <summary>The last music and the last sound snapshot that a room FSM asked for.</summary>
    private readonly Dictionary<Type, (FsmStateAction Action, int Index)> _sounds = new();

    private readonly List<Hook> _hooks = [];

    /// <summary>What this game's own room FSMs switched, watched so that changes can be passed on.</summary>
    private readonly Dictionary<(GameObject Target, string Kind), Watch> _watched = new();

    /// <summary>What the host's word has switched on here (or raised), with what it was before.</summary>
    private readonly Dictionary<(GameObject Target, string Kind), (float Before, float At)> _borrowed = new();

    private class Watch {
        public float Seen = float.NaN;
        public float Sent = float.NaN;
        public int Count;
        public float At;
        public float ChangedAt;
        public bool Effect;
        public bool Camera;
    }

    /// <summary>Remember an entity and what is below it, before any of it moves out.</summary>
    public static void NoteEntityParts(GameObject? entity) {
        if (entity == null) return;

        foreach (var part in entity.GetComponentsInChildren<Transform>(true)) {
            EntityParts.Add(part.gameObject.GetInstanceID());
            PartsOfEntity.Add((part.gameObject.GetInstanceID(), entity.GetInstanceID()));
        }
    }

    /// <summary>Whether the object, or one above it, was below that entity, though it may have left it since.</summary>
    public static bool WasBelow(Transform transform, GameObject entity) {
        for (var t = transform; t != null; t = t.parent) {
            if (PartsOfEntity.Contains((t.gameObject.GetInstanceID(), entity.GetInstanceID()))) return true;
        }

        return false;
    }

    public void RegisterHooks() {
        Add<ActivateGameObject>(a => {
            var target = Note(a, a.gameObject, Active);
            if (a.recursive.Value) NoteChildren(a, target);
        });
        Add<ActivateGameObjectDelay>(a => Note(a, a.gameObject, Active));
        Add<HutongGames.PlayMaker.Actions.ActivateAllChildren>(a => NoteChildren(a, a.gameObject.Value));
        Add<ActivateAllChildrenV2>(a => NoteChildren(a, a.gameObject.Value));
        Add<SetMeshRenderer>(a => Note(a, a.gameObject, Renderer));
        Add<SetSpriteRenderer>(a => Note(a, a.gameObject, Renderer));
        Add<SetCollider>(a => Note(a, a.gameObject, Collider));
        Add<SetCircleCollider>(a => Note(a, a.gameObject, Collider));
        Add<SetPolygonCollider>(a => Note(a, a.gameObject, Collider));
        Add<FadeNestedFadeGroup>(a => Note(a, a.Target, Alpha));
        Add<ApplyMusicCue>(NoteSound);
        Add<TransitionToAudioSnapshot>(NoteSound);
    }

    public void DeregisterHooks() {
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
    }

    public void Clear() {
        _noted.Clear();
        _sounds.Clear();
        _watched.Clear();
        _borrowed.Clear();
    }

    /// <summary>
    /// A fight is over: what was switched on for it on the host's word goes back, as far as the own room has not
    /// taken it over. The host's script gives it back where it still runs, but after a takeover nobody does.
    /// </summary>
    /// <param name="all">
    /// This player is the scene host now: walls and looks too. Else only camera zones: the host's room still says
    /// whether a wall or a floor is there.
    /// </param>
    /// <param name="since">The earliest switch that belongs to the fight; older ones are how the room is.</param>
    /// <param name="until">Switches after this belong to the ending (a platform to leave by) and stay.</param>
    public void GiveBack(bool all, float since, float until) {
        foreach (var pair in _borrowed.ToArray()) {
            var (target, kind) = pair.Key;
            var (before, at) = pair.Value;
            if (target == null || at < since || at > until || target.GetComponentInChildren<CollectableItemPickup>(true)) continue;

            var solid = target.GetComponentsInChildren<Collider2D>(true).Any(IsSolid);
            // Never a wall made invisible that stays
            if (solid && kind is Renderer or Alpha) continue;

            var camera = kind is Active or Collider && target.GetComponentInChildren<CameraLockArea>(true);
            if (solid && !all) continue;

            var holds = camera || (kind == Collider
                ? IsSolid(target.GetComponent<Collider2D>())
                : kind == Active && solid);
            // Looks: never with the boss or a script of the room in it
            if (!holds && (!all || IsEntityPart(target.transform) ||
                           target.GetComponentInChildren<HealthManager>(true) ||
                           target.GetComponentInChildren<PlayMakerFSM>(true))) continue;

            _borrowed.Remove(pair.Key);
            if (Read(target, kind) is not { } now || now <= before) continue;

            Set(target, kind, before);
            TestEventLog.Log(
                "room_switch_given_back", ("object", RoomSync.PathOf(target.transform)), ("kind", kind),
                ("sceneHost", all)
            );
        }
    }

    private static void Set(GameObject target, string kind, float value) {
        var on = value > 0.5f;
        switch (kind) {
            case Active:
                target.SetActive(on);
                break;
            case Renderer:
                target.GetComponent<Renderer>().enabled = on;
                break;
            case Collider:
                target.GetComponent<Collider2D>().enabled = on;
                break;
            case Alpha:
                target.GetComponent<NestedFadeGroupBase>().AlphaSelf = value;
                break;
        }
    }

    /// <summary>Whether there is anything whose changes could be passed on.</summary>
    public bool HasWatched => _watched.Count > 0;

    /// <summary>Not the scene host: what the own room switched is not for the others.</summary>
    public void ForgetWatched() => _watched.Clear();

    /// <summary>
    /// Scene host: what the own room has switched and was not passed on yet. A value counts once it has held (a fade
    /// has ended, an effect has not switched itself off again), a camera zone at once. Only what is switched for a fight goes out: the rest of a room follows where the host
    /// walks, which is nothing to the others. After the fight what was passed on still follows (the camera and the
    /// walls are given back).
    /// </summary>
    /// <param name="fight">Whether a fight runs.</param>
    /// <param name="since">The earliest switch that belongs to the running fight.</param>
    public IEnumerable<string> Changes(bool fight, float since) {
        foreach (var pair in _watched.ToArray()) {
            var (target, kind) = pair.Key;
            var watch = pair.Value;
            if (target == null || Read(target, kind) is not { } value) continue;

            var now = Time.unscaledTime;
            // The first look: NaN equals nothing
            if (!(Mathf.Abs(value - watch.Seen) < 0.01f)) {
                if (value < 0.5f && watch.Seen >= 0.5f && now - watch.ChangedAt < EffectSeconds) watch.Effect = true;
                watch.Seen = value;
                watch.ChangedAt = now;
                watch.Camera = target.GetComponentInChildren<CameraLockArea>(true);
            }

            // An effect is left alone, only an "on" that did go out is still taken back
            if (!watch.Camera && (now - watch.ChangedAt < HoldSeconds ||
                                  watch.Effect && (watch.Count == 0 || value >= 0.5f))) continue;

            if (Mathf.Abs(value - watch.Sent) < 0.01f || watch.Count >= MaxRelays ||
                watch.Count == 0 && (!fight || watch.At < since) || !MayRelay(target, kind)) continue;

            watch.Sent = value;
            watch.Count++;
            var path = RoomSync.PathOf(target.transform);
            TestEventLog.Log("room_switch_sent", ("object", path), ("kind", kind), ("value", value));
            yield return $"{LiveType}|{path}|{kind}|{value.ToString("0.###", CultureInfo.InvariantCulture)}";
        }
    }

    /// <summary>
    /// While playing, never the covers of hidden places (they open for who walks in), a part of a synced entity, nor what has a region of its own
    /// that reacts to the local hero. Camera zones go through: they lock only who is inside. Otherwise only what does
    /// nothing by itself once switched on: scripts and one-time sounds that start with it run for the others by their
    /// own game or are sent on their own.
    /// </summary>
    private static bool MayRelay(GameObject target, string kind) {
        if (kind == Particles || IsCover(target)) return false;
        if (target.GetComponentInChildren<CameraLockArea>(true)) return true;
        if (IsEntityPart(target.transform)) return false;
        if (target.GetComponentsInChildren<Collider2D>(true).Any(c => c.isTrigger) ||
            target.GetComponentInChildren<TrackTriggerObjects>(true)) return false;
        if (kind != Active) return true;

        return !target.GetComponentInChildren<PlayMakerFSM>(true) &&
               !target.GetComponentsInChildren<AudioSource>(true).Any(a => a.playOnAwake && !a.loop);
    }

    private void Add<T>(System.Action<T> note) where T : FsmStateAction {
        try {
            _hooks.Add(new Hook(
                typeof(T).GetMethod("OnEnter", Members), (System.Action<System.Action<T>, T>) ((orig, self) => {
                    orig(self);
                    try {
                        if (IsRoomFsm(self)) note(self);
                    } catch (Exception e) {
                        Logger.Debug($"Could not note what {typeof(T).Name} changed: {e.Message}");
                    }
                })
            ));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {typeof(T).Name} for the looks of rooms: {e.Message}");
        }
    }

    private static bool IsRoomFsm(FsmStateAction action) {
        var owner = action.Fsm?.GameObject;
        return owner != null && owner.scene.name != "DontDestroyOnLoad" && !IsOfEnemy(owner.transform) &&
               !ClientHeroGuard.IsLocalHero(owner) && !IsOfDoor(owner.transform);
    }

    /// <summary>
    /// A door of the room, or a part of one. What a door switches is the arrival or departure of the player who goes
    /// through it (the lift, its camera zone, the stand-in for the hidden hero): switched off for one who is on the way
    /// in, the sequence never ends and their hero stays hidden.
    /// </summary>
    private static bool IsOfDoor(Transform transform) => transform.GetComponentInParent<TransitionPoint>(true) != null;

    private static bool IsOfEnemy(Transform transform) {
        for (var t = transform; t != null; t = t.parent) {
            if (RegisterRelay.IsSyncedEntity?.Invoke(t.gameObject) == true) return true;
        }

        return false;
    }

    /// <summary>
    /// Whether the object may follow the host: not an enemy, the hero, or what follows the player's own save. What
    /// only holds a pickup (the whole scene of a fight, with the spot for its reward) may; the pickup decides for
    /// itself.
    /// </summary>
    internal static bool MayFollow(GameObject target) =>
        target.scene.name != "DontDestroyOnLoad" && !IsOfEnemy(target.transform) && !IsOfDoor(target.transform) &&
        !CentipedeRoom.IsBlocker(target) &&
        target.GetComponentInParent<HeroController>(true) == null && !target.GetComponent<HealthManager>() &&
        !target.GetComponent<PersistentBoolItem>() && !target.GetComponent<CollectableItemPickup>();

    private GameObject? Note(FsmStateAction action, FsmOwnerDefault owner, string kind) {
        var target = action.Fsm.GetOwnerDefaultTarget(owner);
        Note(target, kind);
        WatchNoted(target, kind);
        return target;
    }

    private void NoteChildren(FsmStateAction action, GameObject? parent) {
        if (parent == null) return;

        foreach (Transform child in parent.transform) {
            Note(child.gameObject, Active);
            WatchNoted(child.gameObject, Active);
        }
    }

    /// <summary>Only from the hooks: what was applied from the host is noted too, but not watched.</summary>
    private void WatchNoted(GameObject? target, string kind) {
        if (target == null || !_noted.Contains((target, kind))) return;

        // The own room has switched it: it is its business from now on
        _borrowed.Remove((target, kind));
        if (!_watched.TryGetValue((target, kind), out var watch)) _watched[(target, kind)] = watch = new Watch();
        watch.At = Time.unscaledTime;
    }

    private void Note(GameObject? target, string kind) {
        if (target == null || _noted.Contains((target, kind))) return;

        if (_noted.Count >= MaxNoted) _noted.RemoveAll(n => n.Target == null);
        // Not what was made while playing: the other player does not find it
        if (_noted.Count >= MaxNoted || target.transform.root.name.EndsWith("(Clone)", StringComparison.Ordinal) ||
            !MayFollow(target)) return;

        _noted.Add((target, kind));
    }

    private void NoteSound(FsmStateAction action) {
        var index = Array.IndexOf(action.State.Actions, action);
        if (index >= 0) _sounds[action.GetType()] = (action, index);
    }

    /// <summary>Scene host: the answers for how the noted things are now.</summary>
    public IEnumerable<string> Answers() {
        foreach (var (target, kind) in _noted) {
            if (target == null || Read(target, kind) is not { } value) continue;

            yield return $"{Type}|{RoomSync.PathOf(target.transform)}|{kind}|" +
                         value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        foreach (var (action, index) in _sounds.Values) {
            var owner = action.Fsm?.GameObject;
            if (owner == null) continue;

            yield return $"{Type}|{RoomSync.PathOf(owner.transform)}|{Sound}|{action.Fsm!.Name}|" +
                         $"{action.State.Name}|{index.ToString(CultureInfo.InvariantCulture)}";
        }
    }

    /// <summary>What the host said about one thing.</summary>
    /// <returns>What was done, empty if it already was so.</returns>
    public string Apply(string[] parts) {
        var kind = parts[2];
        var owner = RoomSync.FindByPath<Transform>(parts[1]);
        if (owner == null) return "missing";

        if (kind == Sound) return parts.Length >= 6 ? Play(owner!.gameObject, parts) : "";

        var target = owner!.gameObject;
        var value = float.Parse(parts[3], CultureInfo.InvariantCulture);
        if (!MayFollow(target)) return "";

        // Noted too: who becomes scene host has to say it
        Note(target, kind);
        if (Read(target, kind) is not { } own || Mathf.Abs(own - value) < 0.01f) return "";

        var on = value > 0.5f;
        // The doors and camera locks of a beaten boss's room are not switched on again for anybody
        if (on && kind is Active or Collider && Arena.ArenaSync.IsBeatenRoom() && IsOfFight(target)) return "beaten";

        var before = own;
        switch (kind) {
            case Active:
                // Never a pickup of this player's taken out of reach
                if (!on && target.GetComponentInChildren<CollectableItemPickup>(true)) return "kept";

                // Never a wall that shuts this player out of the fight, or one on top of them
                if (on && (IsSolid(target.GetComponent<Collider2D>()) || IsWallAtHero(target))) return "solid";

                target.SetActive(on);
                break;
            case Renderer:
                target.GetComponent<Renderer>().enabled = on;
                break;
            case Collider:
                var collider = target.GetComponent<Collider2D>();
                if (on && IsSolid(collider)) return "solid";

                collider.enabled = on;
                break;
            case Alpha:
                target.GetComponent<NestedFadeGroupBase>().AlphaSelf = value;
                break;
            case Particles:
                if (!on || !target.activeInHierarchy) return "";

                target.GetComponent<ParticleSystem>().Play(false);
                break;
        }

        if (kind != Particles) {
            var key = (target, kind);
            if (value > before) _borrowed.TryAdd(key, (before, Time.unscaledTime));
            else if (_borrowed.TryGetValue(key, out var first) && value <= first.Before) _borrowed.Remove(key);
        }

        return on ? "on" : kind == Alpha ? "faded" : "off";
    }

    private static bool IsOfFight(GameObject target) =>
        target.GetComponentInChildren<CameraLockArea>(true) ||
        target.GetComponentsInChildren<PlayMakerFSM>(true).Any(f => f.FsmName == "BG Control") ||
        target.GetComponentsInParent<PlayMakerFSM>(true).Any(f => f.FsmName == "BG Control");

    private static float? Read(GameObject target, string kind) {
        switch (kind) {
            case Active:
                return target.activeSelf ? 1f : 0f;
            case Renderer:
                return target.TryGetComponent<UnityEngine.Renderer>(out var renderer)
                    ? renderer.enabled ? 1f : 0f
                    : null;
            case Collider:
                return target.TryGetComponent<Collider2D>(out var collider) ? collider.enabled ? 1f : 0f : null;
            case Alpha:
                return target.TryGetComponent<NestedFadeGroupBase>(out var group) ? group.AlphaSelf : null;
            case Particles:
                return target.TryGetComponent<ParticleSystem>(out var particles) ? particles.isEmitting ? 1f : 0f : null;
            default:
                return null;
        }
    }

    private static bool IsEntityPart(Transform transform) {
        for (var t = transform; t != null; t = t.parent) {
            if (EntityParts.Contains(t.gameObject.GetInstanceID())) return true;
        }

        return IsOfEnemy(transform);
    }

    private static bool IsCover(GameObject target) =>
        target.GetComponentInParent<MaskerBase>(true) || target.GetComponentInChildren<MaskerBase>(true) ||
        target.GetComponentInParent<MaskerBlackout>(true) || target.GetComponentInChildren<MaskerBlackout>(true) ||
        target.name.IndexOf("Mask", StringComparison.OrdinalIgnoreCase) >= 0;

    private static bool IsSolid(Collider2D? collider) =>
        collider != null && !collider.isTrigger && collider.gameObject.layer == (int) GlobalEnums.PhysLayers.TERRAIN;

    internal static bool IsWallAtHero(GameObject target) {
        var hero = HeroController.SilentInstance;
        if (hero == null) return false;

        var position = (Vector2) hero.transform.position;
        return target.GetComponentsInChildren<Collider2D>(true).Where(c => IsSolid(c) && WouldBeOn(c, target)).Any(c =>
            ArenaBounds.Footprint(c) is { } area && position.x > area.xMin - WallDistance &&
            position.x < area.xMax + WallDistance && position.y > area.yMin - WallDistance &&
            position.y < area.yMax + WallDistance
        );
    }

    /// <summary>Whether the collider is there once the object is switched on.</summary>
    private static bool WouldBeOn(Collider2D collider, GameObject target) {
        if (!collider.enabled) return false;

        for (var t = collider.transform; t != null && t.gameObject != target; t = t.parent) {
            if (!t.gameObject.activeSelf) return false;
        }

        return true;
    }

    private static string Play(GameObject owner, string[] parts) {
        var fsm = owner.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == parts[3]);
        if (fsm == null) return "missing";

        EntityInitializer.CheckPreProcessFsm(fsm);
        var actions = fsm.FsmStates.FirstOrDefault(s => s.Name == parts[4])?.Actions;
        var index = int.Parse(parts[5], CultureInfo.InvariantCulture);
        if (actions == null || index < 0 || index >= actions.Length ||
            actions[index] is not (ApplyMusicCue or TransitionToAudioSnapshot)) return "missing";

        actions[index].OnEnter();
        return "played";
    }
}
