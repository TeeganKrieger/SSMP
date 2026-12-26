// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Things of a room that a timer switches on by chance (the cannonballs that hit the bay in the background): every
/// game picks its own. The scene host's picks are shown to everybody else, whose own timers wait as long as the scene
/// host's are heard of.
/// </summary>
internal class RandomPartsSync {
    public const string PulseType = "randompart";

    private const float FindSeconds = 2f;
    private const float AliveSeconds = 2f;

    /// <summary>The own timer goes on when the scene host's was not heard of for this long.</summary>
    private const float SilentSeconds = 6f;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly FieldInfo? RoutineField =
        typeof(ActivateRandomChildrenTimer).GetField("routine", Members);
    private static readonly FieldInfo? EnabledField =
        typeof(ActivateRandomChildrenTimer).GetField("isEnabled", Members);
    private static readonly FieldInfo? RadiusField =
        typeof(ActivateRandomChildrenTimer).GetField("heroRadius", Members);
    private static readonly FieldInfo? TriggerField =
        typeof(ActivateRandomChildrenTimer).GetField("heroTrigger", Members);

    private readonly EntityManager _entityManager;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    private readonly Dictionary<string, Timer> _timers = new();
    private float _nextFind;

    private class Timer {
        public ActivateRandomChildrenTimer Component = null!;
        public bool[] Active = [];
        public float NextAlive;
        public float HeardAt = float.NegativeInfinity;

        /// <summary>The own routine that was stopped. It stays set in the timer, so the game starts no other.</summary>
        public Coroutine? Stopped;
    }

    public RandomPartsSync(EntityManager entityManager, Func<bool> othersInScene, Action<string> send) {
        _entityManager = entityManager;
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Clear() {
        foreach (var timer in _timers.Values) Resume(timer);
        _timers.Clear();
        _nextFind = 0f;
    }

    public void Update() {
        if (Time.unscaledTime >= _nextFind) {
            _nextFind = Time.unscaledTime + FindSeconds;
            Find();
        }

        var host = _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost;
        var others = _othersInScene();
        foreach (var (path, timer) in _timers) {
            if (!timer.Component) continue;

            if (host || !others || Time.unscaledTime - timer.HeardAt > SilentSeconds) {
                Resume(timer);
            } else {
                Hold(timer);
            }

            if (host && others) Tell(path, timer);
            else timer.Active = [];
        }
    }

    /// <summary>"randompart|path|" while the scene host's timer runs, with the number of a part when it comes on.</summary>
    public void OnPulse(string[] parts) {
        if (parts.Length < 3 || !_entityManager.IsSceneRoleDetermined || _entityManager.IsSceneHost) return;

        if (!_timers.TryGetValue(parts[1], out var timer) || !timer.Component) return;

        timer.HeardAt = Time.unscaledTime;
        if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ||
            index < 0 || index >= timer.Component.transform.childCount || !IsRunning(timer.Component)) return;

        Hold(timer);
        var part = timer.Component.transform.GetChild(index).gameObject;
        part.SetActive(true);
        TestEventLog.Log("random_part_shown", ("part", part.name), ("index", index));
    }

    private void Find() {
        foreach (var path in _timers.Where(t => !t.Value.Component).Select(t => t.Key).ToArray()) _timers.Remove(path);

        // Also the inactive ones: a timer that only comes on for a short time (the threads of the needle throw at the
        // end of Lost Lace) is then known before its first pick
        foreach (var component in Object.FindObjectsByType<ActivateRandomChildrenTimer>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            // One that asks where the hero is belongs to that player, like those of the hero and the screen
            if (component.gameObject.scene.name == "DontDestroyOnLoad" ||
                RadiusField?.GetValue(component) is not float radius || radius > Mathf.Epsilon ||
                TriggerField?.GetValue(component) is Object trigger && trigger ||
                component.GetComponentInParent<HeroController>(true) ||
                component.GetComponentInParent<HealthManager>(true) ||
                _timers.Values.Any(t => t.Component == component)) continue;

            // The first one of a path stays, so that a second one does not take its place every time
            _timers.TryAdd(RoomSync.PathOf(component.transform), new Timer { Component = component });
        }
    }

    private static bool IsRunning(ActivateRandomChildrenTimer component) =>
        component.isActiveAndEnabled && EnabledField?.GetValue(component) is true;

    private void Tell(string path, Timer timer) {
        var root = timer.Component.transform;
        if (timer.Active.Length != root.childCount) {
            timer.Active = new bool[root.childCount];
            for (var i = 0; i < timer.Active.Length; i++) timer.Active[i] = root.GetChild(i).gameObject.activeSelf;
        }

        if (!IsRunning(timer.Component)) return;

        for (var i = 0; i < timer.Active.Length; i++) {
            var active = root.GetChild(i).gameObject.activeSelf;
            if (active == timer.Active[i]) continue;

            timer.Active[i] = active;
            if (!active) continue;

            timer.NextAlive = Time.unscaledTime + AliveSeconds;
            _send($"{PulseType}|{path}|{i.ToString(CultureInfo.InvariantCulture)}");
            TestEventLog.Log("random_part_sent", ("part", root.GetChild(i).name), ("index", i));
        }

        if (Time.unscaledTime < timer.NextAlive) return;

        timer.NextAlive = Time.unscaledTime + AliveSeconds;
        _send($"{PulseType}|{path}|");
    }

    private static void Hold(Timer timer) {
        // A timer that was switched off and on again has a new routine
        if (RoutineField?.GetValue(timer.Component) is not Coroutine routine || routine == timer.Stopped) return;

        timer.Component.StopCoroutine(routine);
        timer.Stopped = routine;
    }

    private static void Resume(Timer timer) {
        if (timer.Stopped == null) return;

        var stopped = timer.Stopped;
        timer.Stopped = null;
        // Not when the game itself ended or restarted it in the meantime
        if (!timer.Component || !ReferenceEquals(RoutineField?.GetValue(timer.Component), stopped)) return;

        RoutineField!.SetValue(timer.Component, null);
        if (IsRunning(timer.Component)) timer.Component.Enable();
    }
}
