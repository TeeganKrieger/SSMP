// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity.Action;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client;

/// <summary>
/// The game asks its one camera whether something is on screen or far away: an enemy does not attack, is not there or
/// is removed where it is not. For what the scene host runs for everybody the question goes to every living player in
/// the scene: on screen means on anybody's, off screen means off everybody's. What a camera is asked for the eye or the
/// ear (effects, shakes, sounds, culled animations) stays with the own camera.
/// </summary>
internal partial class GamePatcher {
    /// <summary>Half of what the game's camera shows, in units.</summary>
    private const float ViewHalfWidth = 14.75f, ViewHalfHeight = 8.3f;

    /// <summary>How near its camera has to be for a <see cref="Walker"/> to start.</summary>
    private const float WalkerCameraDistance = 60f;

    private readonly List<Hook> _viewHooks = [];

    private static readonly Dictionary<string, float> ViewEvents = new();

    private static readonly FieldInfo? LostVisibilityField = typeof(RendererIsVisible).GetField(
        "lostVisibilityTimeLeft", BindingFlags.Instance | BindingFlags.NonPublic
    );

    private static readonly FieldInfo? WalkerNearField = typeof(Walker).GetField(
        "didFulfilCameraDistanceCondition", BindingFlags.Instance | BindingFlags.NonPublic
    );

    private static readonly FieldInfo? CleanupSeenField = typeof(OffscreenCleanup).GetField(
        "hasBeenOnScreen", BindingFlags.Instance | BindingFlags.NonPublic
    );

    private static readonly FieldInfo? CleanupDistanceField = typeof(OffscreenCleanup).GetField(
        "offscreenDistance", BindingFlags.Instance | BindingFlags.NonPublic
    );

    private static readonly FieldInfo? RequireNotVisibleField = typeof(DeactivateAfterDelay).GetField(
        "requireNotVisible", BindingFlags.Instance | BindingFlags.NonPublic
    );

    private static readonly FieldInfo? DelayTimerField = typeof(DeactivateAfterDelay).GetField(
        "timer", BindingFlags.Instance | BindingFlags.NonPublic
    );

    private static readonly FieldInfo? ActiveRangeField = typeof(BlackThreadState).GetField(
        "activityRangeBuffer", BindingFlags.Instance | BindingFlags.NonPublic
    );

    private void RegisterViewHooks() {
        DisposeViewHooks();

        foreach (var type in new[] { typeof(GetDistance), typeof(GetXDistance), typeof(GetYDistance) }) {
            AddViewHook(type, "OnEnter", new Action<Action<FsmStateAction>, FsmStateAction>(OnCameraDistance));
            AddViewHook(type, "OnUpdate", new Action<Action<FsmStateAction>, FsmStateAction>(OnCameraDistance));
        }

        AddViewHook(typeof(CheckOutOfCamera), "DoCheck",
            new Action<Action<CheckOutOfCamera>, CheckOutOfCamera>(OnCheckOutOfCamera));
        AddViewHook(typeof(GameObjectIsVisible), "DoIsVisible",
            new Action<Action<GameObjectIsVisible>, GameObjectIsVisible>(OnGameObjectIsVisible));
        AddViewHook(typeof(GameObjectIsVisibleToCamera), "DoIsVisible",
            new Action<Action<GameObjectIsVisibleToCamera>, GameObjectIsVisibleToCamera>(OnIsVisibleToCamera));
        AddViewHook(typeof(RendererIsVisible), "Evaluate",
            new Action<Action<RendererIsVisible>, RendererIsVisible>(OnRendererIsVisible));
        AddViewHook(typeof(GetRandomChildOffScreen), "OnEnter",
            new Action<Action<GetRandomChildOffScreen>, GetRandomChildOffScreen>(OnChildOffScreen));
        AddViewHook(typeof(OffscreenCleanup), "BatchedUpdate",
            new Action<Action<OffscreenCleanup>, OffscreenCleanup>(OnOffscreenCleanup));
        AddViewHook(typeof(Walker), "UpdateWaitingForConditions",
            new Action<Action<Walker>, Walker>(OnWalkerWaiting));
        AddViewHook(typeof(DeactivateAfterDelay), "Update",
            new Action<Action<DeactivateAfterDelay>, DeactivateAfterDelay>(OnDeactivateAfterDelay));
        AddViewHook(typeof(BlackThreadState), "get_IsInActiveRange",
            new Func<Func<BlackThreadState, bool>, BlackThreadState, bool>(OnBlackThreadRange));
    }

    private void AddViewHook(Type type, string name, Delegate detour) {
        var method = type.GetMethod(name, InstancePublicFlags | InstanceNonPublicFlags);
        if (method == null || method.DeclaringType != type) return;

        try {
            _viewHooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {type.Name}.{name}: {e.Message}");
        }
    }

    private void DisposeViewHooks() {
        foreach (var hook in _viewHooks) hook.Dispose();

        _viewHooks.Clear();
        ViewEvents.Clear();
        _lockAreas = [];
        _lockAreasUntil = 0f;
        if (_viewProxy != null) Object.Destroy(_viewProxy);
    }

    /// <summary>The other living players of the scene, on the scene host.</summary>
    private static IEnumerable<GameObject> OtherViewers() {
        if (!IsAggroSceneHost()) return [];

        var hero = HeroController.SilentInstance;
        return PlayerTargetRegistry.GetTrackedPlayers().Where(
            p => p != null && p.activeInHierarchy && (hero == null || p != hero.gameObject) &&
                 !PlayerTargetRegistry.IsPlayerDead(p)
        );
    }

    private static CameraLockArea[] _lockAreas = [];
    private static float _lockAreasUntil;

    /// <summary>Stands where another player's camera is, for actions that measure to an object.</summary>
    private static GameObject? _viewProxy;

    /// <summary>
    /// Where the camera of a player at this position stands: on the player, held by the camera lock the player is in
    /// (an arena's holds it well above the floor) and by the edges of the room.
    /// </summary>
    private static Vector3 ViewOf(Vector3 player) {
        if (Time.unscaledTime >= _lockAreasUntil) {
            _lockAreasUntil = Time.unscaledTime + 0.5f;
            _lockAreas = Object.FindObjectsByType<CameraLockArea>(FindObjectsSortMode.None);
        }

        CameraLockArea? held = null;
        foreach (var area in _lockAreas) {
            if (area == null || !area.isActiveAndEnabled || held != null && area.priority < held.priority) continue;

            var collider = area.GetComponent<Collider2D>();
            if (collider != null && collider.enabled && collider.OverlapPoint(player)) held = area;
        }

        var view = player;
        // Not yet filled in by the area itself where a limit is negative
        if (held != null && held.positionSpace == Space.World) {
            if (held.cameraXMin >= 0f && held.cameraXMax >= held.cameraXMin) {
                view.x = Mathf.Clamp(view.x, held.cameraXMin, held.cameraXMax);
            }

            if (held.cameraYMin >= 0f && held.cameraYMax >= held.cameraYMin) {
                view.y = Mathf.Clamp(view.y, held.cameraYMin, held.cameraYMax);
            }
        }

        var game = GameCameras.instance;
        if (game == null) return view;

        var room = game.cameraController;
        if (room != null) {
            if (room.xLimit.End >= room.xLimit.Start) view.x = Mathf.Clamp(view.x, room.xLimit.Start, room.xLimit.End);
            if (room.yLimit.End >= room.yLimit.Start) view.y = Mathf.Clamp(view.y, room.yLimit.Start, room.yLimit.End);
        }

        // The camera's own depth, which distances in space include
        if (game.mainCamera != null) view.z = game.mainCamera.transform.position.z;
        return view;
    }

    private static bool OthersSee(Vector3 position, float marginX = 0f, float marginY = 0f) => OtherViewers()
        .Select(p => ViewOf(p.transform.position))
        .Any(
            view => Mathf.Abs(position.x - view.x) <= ViewHalfWidth + marginX &&
                    Mathf.Abs(position.y - view.y) <= ViewHalfHeight + marginY
        );

    /// <summary>
    /// Whether the script belongs to an enemy or a boss: something with health, or something the scene host runs.
    /// </summary>
    private static bool IsEnemyScript(FsmStateAction action) =>
        action.Fsm?.GameObject is { } owner && owner != null &&
        (owner.GetComponentInParent<HealthManager>(true) != null || SharedRolls.IsHostEntity?.Invoke(owner) == true);

    private static void NoteView(string what, Object? on) {
        if (ViewEvents.TryGetValue(what, out var next) && Time.unscaledTime < next) return;

        ViewEvents[what] = Time.unscaledTime + 10f;
        TestEventLog.Log("view_answered", ("what", what), ("object", on != null ? on.name : null));
    }

    /// <summary>
    /// A distance to the camera is one to the nearest camera: the own one, or that of another player who is nearer.
    /// So "near enough" holds for anybody and "too far" only for all.
    /// </summary>
    private static void OnCameraDistance(Action<FsmStateAction> orig, FsmStateAction self) {
        var (from, targetField) = self switch {
            GetDistance d => (d.gameObject, d.target),
            GetXDistance d => (d.gameObject, d.target),
            GetYDistance d => (d.gameObject, d.target),
            _ => (null, null)
        };
        var camera = targetField?.Value;
        if (from == null || camera == null || camera.GetComponent<Camera>() == null || !IsEnemyScript(self)) {
            orig(self);
            return;
        }

        var measured = self.Fsm.GetOwnerDefaultTarget(from);
        if (measured == null) {
            orig(self);
            return;
        }

        var position = measured.transform.position;
        float Far(Vector3 view) => self switch {
            GetXDistance => Mathf.Abs(view.x - position.x),
            GetYDistance => Mathf.Abs(view.y - position.y),
            _ => Vector3.Distance(view, position)
        };

        Vector3? nearest = null;
        var best = Far(camera.transform.position);
        foreach (var player in OtherViewers()) {
            var view = ViewOf(player.transform.position);
            var far = Far(view);
            if (far >= best) continue;

            best = far;
            nearest = view;
        }

        if (nearest == null) {
            orig(self);
            return;
        }

        if (_viewProxy == null) {
            _viewProxy = new GameObject("SSMP Remote View");
            Object.DontDestroyOnLoad(_viewProxy);
        }

        _viewProxy.transform.position = nearest.Value;
        var field = self.GetType().GetField("target")!;
        var original = field.GetValue(self);
        field.SetValue(self, new FsmGameObject { Value = _viewProxy });
        NoteView("camera_distance", measured);
        try {
            orig(self);
        } finally {
            field.SetValue(self, original);
        }
    }

    private static void OnCheckOutOfCamera(Action<CheckOutOfCamera> orig, CheckOutOfCamera self) {
        var target = self.Fsm.GetOwnerDefaultTarget(self.gameObject);
        // The own hero's blades and the like are this camera's business
        if (target == null || target.name.StartsWith("Hornet") ||
            !OthersSee(target.transform.position, self.margin.Value, self.margin.Value)) {
            orig(self);
            return;
        }

        NoteView("out_of_camera", target);
        if (self.insideEvent != null) self.Fsm.Event(self.insideEvent);
        self.outsideBool.Value = false;
        self.insideBool.Value = true;
    }

    /// <summary>Whether another player sees the renderer's object, of an enemy that this camera does not.</summary>
    private static bool OnlyOthersSee(FsmStateAction action, GameObject? target) {
        if (target == null || !IsEnemyScript(action)) return false;

        var renderer = target.GetComponent<Renderer>();
        if (renderer == null || renderer.isVisible) return false;

        var bounds = renderer.bounds;
        if (!OthersSee(bounds.center, bounds.extents.x, bounds.extents.y)) return false;

        NoteView("visible", target);
        return true;
    }

    private static void OnGameObjectIsVisible(Action<GameObjectIsVisible> orig, GameObjectIsVisible self) {
        if (!OnlyOthersSee(self, self.Fsm.GetOwnerDefaultTarget(self.gameObject))) {
            orig(self);
            return;
        }

        self.storeResult.Value = true;
        self.Fsm.Event(self.trueEvent);
    }

    private static void OnIsVisibleToCamera(
        Action<GameObjectIsVisibleToCamera> orig, GameObjectIsVisibleToCamera self
    ) {
        if (!OnlyOthersSee(self, self.Fsm.GetOwnerDefaultTarget(self.gameObject))) {
            orig(self);
            return;
        }

        self.storeResult.Value = true;
        self.Fsm.Event(self.trueEvent);
    }

    private static void OnRendererIsVisible(Action<RendererIsVisible> orig, RendererIsVisible self) {
        if (!OnlyOthersSee(self, self.Target.GetSafe(self))) {
            orig(self);
            return;
        }

        self.Fsm.Event(self.VisibleEvent);
        LostVisibilityField?.SetValue(self, self.LostVisibilityTime.Value);
    }

    /// <summary>A child that nobody sees, not one that only this camera does not.</summary>
    private static void OnChildOffScreen(Action<GetRandomChildOffScreen> orig, GetRandomChildOffScreen self) {
        var parent = self.Target.GetSafe(self);
        var camera = Camera.main;
        if (parent == null || camera == null || !OtherViewers().Any()) {
            orig(self);
            return;
        }

        var padding = self.ViewportPadding.Value;
        var hidden = new List<GameObject>();
        foreach (Transform child in parent.transform) {
            var view = camera.WorldToViewportPoint(child.position);
            var own = view.x > -padding.x && view.x < 1f + padding.x && view.y > -padding.y &&
                      view.y < 1f + padding.y;
            if (!own && !OthersSee(
                    child.position, padding.x * ViewHalfWidth * 2f, padding.y * ViewHalfHeight * 2f
                )) {
                hidden.Add(child.gameObject);
            }
        }

        self.StoreObject.Value = hidden.Count > 0 ? hidden[UnityEngine.Random.Range(0, hidden.Count)] : null;
        NoteView("child_off_screen", parent);
        self.Finish();
    }

    /// <summary>Not removed while anybody sees it, or is as near as the own player would have to be.</summary>
    private static void OnOffscreenCleanup(Action<OffscreenCleanup> orig, OffscreenCleanup self) {
        var distance = CleanupDistanceField?.GetValue(self) as Vector2? ?? Vector2.zero;
        var position = self.transform.position;
        var seenBefore = CleanupSeenField?.GetValue(self) as bool? == true;
        var margin = seenBefore
            ? new Vector2(distance.x * ViewHalfWidth * 2f, distance.y * ViewHalfHeight * 2f)
            : Vector2.zero;
        if (!OthersSee(position, margin.x, margin.y)) {
            orig(self);
            return;
        }

        CleanupSeenField?.SetValue(self, true);
    }

    /// <summary>One that waits for being out of sight waits for that of everybody.</summary>
    private static void OnDeactivateAfterDelay(Action<DeactivateAfterDelay> orig, DeactivateAfterDelay self) {
        if (RequireNotVisibleField?.GetValue(self) is true && DelayTimerField?.GetValue(self) is <= 0f &&
            OthersSee(self.transform.position, 1f, 1f)) {
            return;
        }

        orig(self);
    }

    /// <summary>The attacks of a void threaded enemy wait for it to be near a view.</summary>
    private static bool OnBlackThreadRange(Func<BlackThreadState, bool> orig, BlackThreadState self) {
        var own = orig(self);
        if (own || ActiveRangeField?.GetValue(self) is not Vector2 buffer ||
            !OthersSee(self.transform.position, buffer.x, buffer.y)) {
            return own;
        }

        NoteView("void_range", self);
        return true;
    }

    private static void OnWalkerWaiting(Action<Walker> orig, Walker self) {
        if (WalkerNearField?.GetValue(self) is false && OtherViewers().Any(
                p => Vector3.Distance(ViewOf(p.transform.position), self.transform.position) < WalkerCameraDistance
            )) {
            WalkerNearField.SetValue(self, true);
            NoteView("walker_start", self);
        }

        orig(self);
    }
}
