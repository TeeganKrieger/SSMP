// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using SSMP.Game.Client.Entity;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The loose hair of Grand Mother Silk is no part of her: it follows points on her original, which stands still for
/// everybody but the scene host. There it follows the same points on her copy.
/// </summary>
internal class SilkHairSync {
    private const string Scene = "Cradle_03";
    private const string Boss = "Silk Boss";
    private const float Interval = 0.5f;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly string[] HairRoots = ["Silk_Hair", "Silk Boss Hair"];

    private readonly EntityManager _entityManager;
    private float _nextTick;

    public SilkHairSync(EntityManager entityManager) {
        _entityManager = entityManager;
    }

    public void Update() {
        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + Interval;
        if (SceneUtil.GetCurrentSceneName() != Scene || !_entityManager.IsSceneRoleDetermined) return;

        var boss = _entityManager.ActiveEntities.FirstOrDefault(
            e => e.Object.Host != null && e.Object.Client != null && e.Object.Host.name == Boss
        );
        var room = boss?.Object.Host.transform.parent;
        if (room == null) return;

        // Also back again, for a player who becomes the scene host
        var from = (_entityManager.IsSceneHost ? boss!.Object.Client : boss!.Object.Host).transform;
        var to = (_entityManager.IsSceneHost ? boss.Object.Host : boss.Object.Client).transform;

        var moved = new List<string>();
        foreach (var name in HairRoots) {
            var hair = room.Find(name);
            if (hair == null) continue;

            foreach (var component in hair.GetComponentsInChildren<MonoBehaviour>(true)) {
                if (component == null) continue;

                if (component is PlayMakerFSM fsm) {
                    foreach (var variable in fsm.FsmVariables.GameObjectVariables) Move(variable, from, to, moved);
                } else {
                    Move(component, from, to, moved);
                }
            }
        }

        if (moved.Count > 0) {
            TestEventLog.Log(
                "silk_hair_follows", ("scene", Scene), ("target", to.name), ("count", moved.Count),
                ("fields", string.Join(",", moved.Distinct().Take(8)))
            );
        }
    }

    private static void Move(FsmGameObject variable, Transform from, Transform to, List<string> moved) {
        if (variable.Value == null || Counterpart(variable.Value.transform, from, to) is not { } target) return;

        variable.Value = target.gameObject;
        moved.Add("fsm:" + variable.Name);
    }

    /// <summary>The components that follow are known only in the running game, so every reference is looked at.</summary>
    private static void Move(MonoBehaviour component, Transform from, Transform to, List<string> moved) {
        for (var type = component.GetType(); type != null && type != typeof(MonoBehaviour); type = type.BaseType) {
            foreach (var field in type.GetFields(Members | BindingFlags.DeclaredOnly)) {
                var isTransform = field.FieldType == typeof(Transform);
                if (!isTransform && field.FieldType != typeof(GameObject)) continue;

                var value = field.GetValue(component) as Object;
                if (value == null) continue;

                var current = isTransform ? (Transform) value : ((GameObject) value).transform;
                if (Counterpart(current, from, to) is not { } target) continue;

                field.SetValue(component, isTransform ? target : target.gameObject);
                moved.Add($"{component.GetType().Name}.{field.Name}");
            }
        }
    }

    /// <summary>The same part of the other of the two, or null if the part does not belong to the first.</summary>
    private static Transform? Counterpart(Transform part, Transform from, Transform to) {
        if (part == from) return to;
        if (!part.IsChildOf(from)) return null;

        var path = part.name;
        for (var t = part.parent; t != from; t = t.parent) path = t.name + "/" + path;

        return to.Find(path);
    }
}
