using System.Collections;
using System.Collections.Generic;
using System.Text;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using GlobalSettings;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// Visual-only replica for tools that the hero runs through its tool FSM instead of a throw prefab (silkshots,
/// Delver's Drill, Rosary Cannon, traps, ...). The FSM state that the tool's FSM event leads to is followed along
/// its transitions without running it. Spawn actions found on the way are replayed relative to the remote player.
/// </summary>
internal class FsmToolReplica : BaseAttackTool {
    /// <summary>
    /// Maximum number of states that are followed from the start state.
    /// </summary>
    private const int MaxSteps = 16;

    /// <summary>
    /// States that all tools end in. The states after them belong to no particular tool.
    /// </summary>
    private static readonly HashSet<string> EndStates = [
        "Return Control", "Return Control Canceled", "Cancel?", "Cooldown", "Idle", "Take Control", "Tool Choice"
    ];

    /// <summary>
    /// Cached copies of spawned prefabs without limiter components, by original prefab instance id.
    /// </summary>
    private static readonly Dictionary<int, GameObject?> Prefabs = [];

    /// <summary>
    /// Tool names that already had their FSM path logged.
    /// </summary>
    private static readonly HashSet<string> Logged = [];

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        // Not used directly, see ThrownTool which dispatches here
    }

    /// <summary>
    /// Replay the spawn actions of the FSM path of the given tool at the remote player.
    /// </summary>
    /// <param name="tool">The tool that was used.</param>
    /// <param name="playerObject">The remote player object.</param>
    /// <param name="onWall">Whether the remote player was on a wall.</param>
    /// <param name="poison">Whether the remote player had the Poison Pouch equipped.</param>
    public static void Play(ToolItem tool, GameObject playerObject, bool onWall, bool poison) {
        var hero = HeroController.instance;
        var fsm = hero ? hero.toolsFSM : null;
        if (!fsm) return;

        var eventName = tool.Usage.FsmEventName;
        if (string.IsNullOrEmpty(eventName)) return;

        var state = FindStartState(fsm!, eventName);
        if (state == null) {
            if (Logged.Add(tool.name)) {
                Logger.Warn($"Tool '{tool.name}': no tool FSM state for event '{eventName}'");
            }

            return;
        }

        var log = Logged.Add(tool.name) ? new StringBuilder($"Tool '{tool.name}' FSM path ({eventName}):") : null;
        var visited = new HashSet<FsmState>();
        var spawned = 0;
        // What the states on the path put into variables. The own variables of the tool FSM hold what the last tool
        // of the watcher left there, so they can't be read for these
        var variables = new Dictionary<string, GameObject?>();
        for (var step = 0;
             state != null && step < MaxSteps && !EndStates.Contains(state.Name) && visited.Add(state);
             step++) {
            log?.Append(' ').Append(state.Name);

            var poisonOnly = false;
            foreach (var action in state.Actions) {
                // The actions after a check for the Poison Pouch are only run with it equipped
                if (action is CheckIfToolEquipped { falseEvent: { Name: "FINISHED" } } check &&
                    check.Tool.Value == Gameplay.PoisonPouchTool) {
                    poisonOnly = true;
                }

                if (poisonOnly && !poison) break;

                var replicated = action switch {
                    SpawnProjectileV2 projectile => SpawnProjectile(projectile, hero!, playerObject, onWall),
                    SpawnObjectFromGlobalPool pool => SpawnFromPool(pool, hero!, playerObject, variables, poison),
                    SetGameObject set => Remember(variables, set.variable, set.gameObject.Value),
                    BoolTestToGameObject test => Remember(variables, test.StoreResult,
                        Choose(test, playerObject, poison)),
                    _ => false
                };

                if (replicated) {
                    spawned++;
                    log?.Append("[spawn ").Append(action.GetType().Name).Append(']');
                }
            }

            state = NextState(state);
        }

        if (log != null) {
            Logger.Debug(log.Append($" => {spawned} spawn(s)").ToString());
        }

        TestEventLog.Log("remote_tool_fsm", ("tool", tool.name), ("spawns", spawned));
    }

    /// <summary>
    /// Keep the value that the path gives to a variable.
    /// </summary>
    /// <returns>False, nothing was spawned.</returns>
    private static bool Remember(Dictionary<string, GameObject?> variables, FsmGameObject variable,
        GameObject? value) {
        variables[variable.Name] = value;
        return false;
    }

    /// <summary>
    /// Make the choice of a <see cref="BoolTestToGameObject"/> action for the remote player.
    /// </summary>
    private static GameObject? Choose(BoolTestToGameObject action, GameObject playerObject, bool poison) {
        var value = action.Test.Name switch {
            "Is Poison" => poison,
            "Wall Ahead" => Physics2D.Raycast(
                playerObject.transform.position,
                playerObject.transform.localScale.x < 0 ? Vector2.right : Vector2.left,
                1.5f,
                1 << (int) GlobalEnums.PhysLayers.TERRAIN
            ).collider != null,
            _ => false
        };

        return value == action.ExpectedValue.Value ? action.TrueGameObject.Value : action.FalseGameObject.Value;
    }

    /// <summary>
    /// Set down the copy of a snare where the other player's game has put the real one. The spawn is behind the
    /// ground checks of the tool FSM, so the position is taken from that game instead of being worked out here.
    /// </summary>
    /// <param name="playerObject">The remote player object.</param>
    /// <param name="name">Name of the snare prefab, there are variants.</param>
    /// <param name="position">Where the snare is.</param>
    /// <returns>True if a copy was set down.</returns>
    public static bool PlaceSnare(GameObject playerObject, string name, Vector3 position) {
        var hero = HeroController.instance;
        var fsm = hero ? hero.toolsFSM : null;
        var tool = ToolItemManager.GetToolByName("Silk Snare");
        if (!fsm || tool == null) return false;

        var state = FindStartState(fsm!, tool.Usage.FsmEventName);
        if (state == null) return false;

        var prefabValue = FindSnare(state, name);
        if (!prefabValue) return false;

        var prefab = GetPrefab(prefabValue!, playerObject);
        if (!prefab) return false;

        position.z = prefab!.transform.position.z;
        var spawned = prefab.Spawn(position);
        if (!spawned) return false;

        FixRemoteAttack(spawned);

        var snare = spawned.GetComponent<SilkSnare>();
        // A new snare ends those next to it, one frame after it appears. A copy must not end the own snare
        if (snare.appearRoutine != null) {
            snare.StopCoroutine(snare.appearRoutine);
            snare.appearRoutine = null;
        }

        SilkSnare._activeSnares.Remove(snare);
        return true;
    }

    /// <summary>
    /// Search the given state and all that can follow it for a reference to a snare prefab, preferably the one with
    /// the given name.
    /// </summary>
    private static GameObject? FindSnare(FsmState start, string name) {
        var queue = new Queue<FsmState>();
        var visited = new HashSet<FsmState> { start };
        queue.Enqueue(start);
        GameObject? first = null;

        while (queue.Count > 0) {
            var state = queue.Dequeue();
            foreach (var action in state.Actions) {
                foreach (var field in action.GetType().GetFields()) {
                    var value = field.GetValue(action) switch {
                        FsmGameObject variable => variable.Value,
                        GameObject obj => obj,
                        _ => null
                    };

                    if (!value || !value!.GetComponent<SilkSnare>()) continue;
                    if (value.name == name) return value;
                    if (!first) first = value;
                }
            }

            foreach (var transition in state.Transitions) {
                var next = transition.ToFsmState;
                if (next != null && visited.Add(next)) queue.Enqueue(next);
            }
        }

        return first;
    }

    /// <summary>
    /// Find the state that the given event leads to.
    /// </summary>
    private static FsmState? FindStartState(PlayMakerFSM fsm, string eventName) {
        foreach (var transition in fsm.Fsm.GlobalTransitions) {
            if (transition.EventName == eventName) return transition.ToFsmState;
        }

        foreach (var state in fsm.FsmStates) {
            foreach (var transition in state.Transitions) {
                if (transition.EventName == eventName) return transition.ToFsmState;
            }
        }

        return null;
    }

    /// <summary>
    /// Pick the next state on the path: the FINISHED transition if there is one, otherwise the first transition.
    /// </summary>
    private static FsmState? NextState(FsmState state) {
        FsmState? first = null;
        foreach (var transition in state.Transitions) {
            if (transition.ToFsmState == null) continue;
            if (transition.EventName == "FINISHED") return transition.ToFsmState;
            first ??= transition.ToFsmState;
        }

        return first;
    }

    /// <summary>
    /// Get a visual-only copy of the given prefab that can be spawned for remote players.
    /// </summary>
    private static GameObject? GetPrefab(GameObject original, GameObject playerObject) {
        var id = original.GetInstanceID();
        if (Prefabs.TryGetValue(id, out var cached) && cached) return cached;

        var copy = PreparePrefab(
            EffectUtils.SpawnGlobalPoolObject(original, playerObject.transform, 0),
            original,
            "REMOTE " + original.name.ToUpperInvariant()
        );
        if (!copy) return null;

        // The limiter counts spawned objects globally per tool and would break the local hero's own projectiles
        foreach (var limiter in copy!.GetComponentsInChildren<ToolItemLimiter>(true)) {
            Object.DestroyImmediate(limiter);
        }

        Prefabs[id] = copy;
        return copy;
    }

    /// <summary>
    /// Transform a world position relative to the local hero into the same position relative to the remote player.
    /// </summary>
    private static Vector3 ToRemote(Transform hero, GameObject playerObject, Vector3 worldPosition) =>
        playerObject.transform.TransformPoint(hero.InverseTransformPoint(worldPosition));

    /// <summary>
    /// Whether the given object is the hero or one of its children.
    /// </summary>
    private static bool IsHeroPart(Transform hero, GameObject? obj) => obj && obj!.transform.IsChildOf(hero);

    private static bool SpawnProjectile(SpawnProjectileV2 action, HeroController hero, GameObject playerObject,
        bool onWall) {
        var prefabValue = action.Prefab.Value;
        if (!prefabValue) return false;

        var prefab = GetPrefab(prefabValue, playerObject);
        if (!prefab) return false;

        var spawnPoint = action.SpawnPoint.GetSafe(action);
        var position = action.Position.IsNone ? Vector3.zero : action.Position.Value;
        var rotation = action.Rotation.IsNone ? Quaternion.identity : action.Rotation.Value;

        var baseTransform = IsHeroPart(hero.transform, spawnPoint) ? spawnPoint!.transform : hero.transform;
        Vector3 worldPosition;
        if (spawnPoint) {
            var world = baseTransform.TransformPoint(position);
            worldPosition = ToRemote(hero.transform, playerObject, world);
        } else {
            worldPosition = playerObject.transform.position + position;
        }

        var projectile = prefab!.Spawn(worldPosition, rotation);
        if (!projectile) return false;

        projectile.transform.localScale = prefabValue.transform.localScale;

        if (projectile.TryGetComponent<Rigidbody2D>(out var body)) {
            var speed = action.Speed.Value;
            var angle = Random.Range(action.MinAngle.Value, action.MaxAngle.Value);
            var velocity = new Vector2(
                speed * Mathf.Cos(angle * Mathf.Deg2Rad),
                speed * Mathf.Sin(angle * Mathf.Deg2Rad)
            );

            if ((int) action.Space == 1 && spawnPoint) {
                velocity = playerObject.transform.TransformVector(
                    hero.transform.InverseTransformVector(baseTransform.TransformVector(velocity))
                );
            }

            if (onWall) {
                velocity.x *= -1f;
            }

            if (velocity.x < 0f && action.FlipScaleFireLeft.Value) {
                var scale = projectile.transform.localScale;
                scale.x = -scale.x;
                projectile.transform.localScale = scale;
            }

            body.linearVelocity = velocity;
        }

        // Only a visual replica: the attacker's own client applies the real damage to enemies
        FixRemoteAttack(projectile);
        return true;
    }

    private static bool SpawnFromPool(SpawnObjectFromGlobalPool action, HeroController hero,
        GameObject playerObject, Dictionary<string, GameObject?> variables, bool poison) {
        var prefabValue = action.gameObject.Value;
        if (action.gameObject.UseVariable && !variables.TryGetValue(action.gameObject.Name, out prefabValue)) {
            return false;
        }

        if (!prefabValue) return false;

        var prefab = GetPrefab(prefabValue, playerObject);
        if (!prefab) return false;

        var spawnPoint = action.spawnPoint.Value;
        if (action.spawnPoint.UseVariable && variables.TryGetValue(action.spawnPoint.Name, out var chosen)) {
            spawnPoint = chosen;
        }
        var offset = action.position.IsNone ? Vector3.zero : action.position.Value;
        var rotation = action.rotation.IsNone ? Vector3.zero : action.rotation.Value;

        Vector3 position;
        if (spawnPoint) {
            position = ToRemote(hero.transform, playerObject, spawnPoint.transform.position + offset);
            if (action.rotation.IsNone) {
                rotation = spawnPoint.transform.eulerAngles;
            }
        } else {
            position = playerObject.transform.position + offset;
        }

        var spawned = prefab!.Spawn(position);
        if (!spawned) return false;

        spawned.transform.eulerAngles = rotation;
        FixRemoteAttack(spawned);
        if (spawned.TryGetComponent<FlintUseEffects>(out var flint)) {
            MonoBehaviourUtil.Instance.StartCoroutine(PlayFlint(flint, playerObject, poison));
        }

        return true;
    }

    /// <summary>
    /// Run the copy of the Flintslate effect. The tool FSM does this with methods that follow the local hero and
    /// take its frost away, so the parts of the effect are switched here.
    /// </summary>
    private static IEnumerator PlayFlint(FlintUseEffects flint, GameObject playerObject, bool poison) {
        var group = flint.effectGroups[(int) (poison ? NailElements.Poison : NailElements.Fire)];
        flint.enabled = false;

        var transform = flint.transform;
        var scale = transform.localScale;
        scale.x = Mathf.Abs(scale.x) * Mathf.Sign(playerObject.transform.localScale.x);
        transform.localScale = scale;

        if (group.Parent) group.Parent.SetActive(true);
        foreach (var renderer in flint.tintSpriteRenderers) renderer.color = group.EffectTintColor;
        foreach (var sprite in flint.tintTK2DSprites) sprite.color = group.EffectTintColor;
        group.StartPt1();

        // The time between the two strikes in the tool FSM
        yield return new WaitForSeconds(0.35f);
        if (!flint) yield break;
        group.StopPt1();
        group.StartPt2();

        yield return new WaitForSeconds(2f);
        if (!flint) yield break;
        group.Reset();
        flint.enabled = true;
        flint.gameObject.Recycle();
    }
}
