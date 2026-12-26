// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Room objects that follow an enemy (hair, lights, effects) follow its original, which is switched off and stands
/// still for everybody but the scene host. There they follow the same part of the copy, and the original again for a
/// player who becomes the scene host.
/// </summary>
internal class FollowSync {
    private const float Interval = 2f;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // The fields and not the property, which would measure the offset anew
    private static readonly FieldInfo? Target = typeof(FollowTransform).GetField("target", Members);
    private static readonly FieldInfo? Fallbacks = typeof(FollowTransform).GetField("fallbackTargets", Members);

    private readonly EntityManager _entityManager;
    private readonly Dictionary<Transform, Transform> _counterparts = new();
    private float _nextTick;

    public FollowSync(EntityManager entityManager) {
        _entityManager = entityManager;
    }

    public void Update() {
        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + Interval;
        if (!_entityManager.IsSceneRoleDetermined) return;

        _counterparts.Clear();
        foreach (var entity in _entityManager.ActiveEntities) {
            if (entity.Object.Host == null || entity.Object.Client == null) continue;

            var host = entity.Object.Host.transform;
            var client = entity.Object.Client.transform;
            _counterparts[_entityManager.IsSceneHost ? client : host] = _entityManager.IsSceneHost ? host : client;
        }

        if (_counterparts.Count == 0) return;

        foreach (var follower in Object.FindObjectsByType<FollowTransform>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            // Not the parts of the enemies themselves
            if (Owner(follower.transform) != null) continue;

            if (Target?.GetValue(follower) is Transform target && Counterpart(target) is { } other) {
                Target.SetValue(follower, other);
                Report(follower, other);
            }

            if (Fallbacks?.GetValue(follower) is not Transform[] fallbacks) continue;

            for (var i = 0; i < fallbacks.Length; i++) {
                if (fallbacks[i] == null || Counterpart(fallbacks[i]) is not { } fallback) continue;

                fallbacks[i] = fallback;
                Report(follower, fallback);
            }
        }
    }

    private static void Report(FollowTransform follower, Transform target) {
        TestEventLog.Log(
            "room_follow_moved", ("scene", SceneUtil.GetCurrentSceneName()), ("object", follower.name),
            ("target", $"{target.root.name}/{target.name}")
        );
    }

    /// <summary>The enemy that is not in use here and holds the given part.</summary>
    private Transform? Owner(Transform part) {
        for (var t = part; t != null; t = t.parent) {
            if (_counterparts.ContainsKey(t)) return t;
        }

        return null;
    }

    private Transform? Counterpart(Transform part) {
        if (part == null || Owner(part) is not { } owner) return null;
        if (part == owner) return _counterparts[owner];

        var path = part.name;
        for (var t = part.parent; t != owner; t = t.parent) path = t.name + "/" + path;

        return _counterparts[owner].Find(path);
    }
}
