// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// Generic visual replica of an attack tool that the hero throws by spawning the <c>ThrowPrefab</c> of its usage
/// options (mirrors the throw branch of <c>HeroController.ThrowTool</c>). Tools without a throw prefab (those that
/// are driven by the tool FSM) are skipped.
/// </summary>
internal class ThrownTool : BaseAttackTool {
    /// <summary>
    /// Cached modified prefabs by tool name. Entries for tools without a throw prefab are null.
    /// </summary>
    private static readonly Dictionary<string, GameObject?> Prefabs = [];

    /// <summary>
    /// The name of the tool this effect replicates.
    /// </summary>
    private readonly string _toolName;

    /// <summary>
    /// Construct the effect for the tool with the given name.
    /// </summary>
    /// <param name="toolName">The name of the tool in the tool item manager.</param>
    public ThrownTool(string toolName) {
        _toolName = toolName;
    }

    /// <summary>
    /// Find a tool by name. Falls back to a case and whitespace insensitive search through all tools.
    /// </summary>
    /// <param name="name">The name of the tool.</param>
    /// <returns>The tool, or null if no tool matches.</returns>
    private static ToolItem? FindTool(string name) {
        var tool = ToolItemManager.GetToolByName(name);
        if (tool) return tool;

        var wanted = Normalize(name);
        foreach (var candidate in ToolItemManager.GetAllTools()) {
            if (candidate && Normalize(candidate.name) == wanted) return candidate;
        }

        return null;
    }

    private static string Normalize(string name) =>
        name.Replace(" ", "").Replace("_", "").Replace("-", "").ToLowerInvariant();

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var poisoned = EffectIsPoisoned(effectInfo);
        // The copy's parts ask for the Poison Pouch as they come on: the thrower's counts, not the own
        using var thrower = ThrowerState.As(poisoned);

        var tool = FindTool(_toolName);
        if (tool == null) {
            if (Prefabs.TryAdd(_toolName, null)) {
                Logger.Warn($"Tool '{_toolName}' was not found, no remote replica is spawned");
            }

            return;
        }

        var usage = tool.Usage;
        if (!usage.ThrowPrefab) {
            // Tools without a throw prefab are driven by the hero's tool FSM
            FsmToolReplica.Play(tool, playerObject, EffectIsOnWall(effectInfo), poisoned);
            return;
        }

        if (!Prefabs.TryGetValue(_toolName, out var prefab) || !prefab) {
            prefab = PreparePrefab(
                EffectUtils.SpawnGlobalPoolObject(usage.ThrowPrefab, playerObject.transform, 0),
                usage.ThrowPrefab,
                "REMOTE " + _toolName.ToUpperInvariant()
            );
            if (!prefab) return;

            // The limiter counts spawned objects globally per tool and would break the local hero's own projectiles
            foreach (var limiter in prefab.GetComponentsInChildren<ToolItemLimiter>(true)) {
                Object.DestroyImmediate(limiter);
            }

            Prefabs[_toolName] = prefab;
        }

        // The sprite faces right if the object scale is negative. Being on a wall inverts the throw direction
        var throwRight = playerObject.transform.localScale.x < 0;
        var onWall = EffectIsOnWall(effectInfo);
        if (onWall) {
            throwRight = !throwRight;
        }

        var sign = throwRight ? 1f : -1f;

        var position = SpawnPosition(playerObject, usage.ThrowOffset, onWall);
        var projectile = prefab!.Spawn(position);
        if (!projectile) return;

        ThrowerState.Mark(projectile, poisoned);

        if (usage.ScaleToHero) {
            var scale = projectile.transform.localScale;
            scale.x = -sign * prefab.transform.localScale.x;
            if (usage.FlipScale) {
                scale.x = -scale.x;
            }

            projectile.transform.localScale = scale;

            if (usage.SetDamageDirection && projectile.TryGetComponent<DamageEnemies>(out var damager)) {
                damager.SetDirection(throwRight ? 0 : 180);
            }
        }

        var velocity = usage.ThrowVelocity;
        if (velocity.magnitude > Mathf.Epsilon && projectile.TryGetComponent<Rigidbody2D>(out var body)) {
            velocity.x *= sign;
            if (Mathf.Abs(velocity.y) > Mathf.Epsilon) {
                var magnitude = velocity.magnitude;
                var angle = Mathf.Atan2(velocity.y, velocity.x) * Mathf.Rad2Deg + Random.Range(-2f, 2f);
                velocity = new Vector2(Mathf.Cos(angle * Mathf.Deg2Rad), Mathf.Sin(angle * Mathf.Deg2Rad)) * magnitude;
            }

            body.linearVelocity = velocity;
        }

        // Only a visual replica: the attacker's own client applies the real damage to enemies
        FixRemoteAttack(projectile);
        if (projectile.TryGetComponent<ClockworkHatchling>(out _)) {
            RemoteFlier.Attach(projectile, playerObject);
        }

        TestEventLog.Log(
            "remote_tool_throw", ("tool", _toolName), ("right", throwRight), ("wall", onWall), ("poison", poisoned),
            ("x", position.x), ("y", position.y));
    }

    /// <summary>
    /// Where the game throws from: an offset on the throw point of the hero, which is mirrored with the hero. The
    /// same point is taken relative to the remote player and the way that player faces.
    /// </summary>
    private static Vector3 SpawnPosition(GameObject playerObject, Vector2 offset, bool onWall) {
        var hero = HeroController.instance;
        var point = onWall ? hero.toolThrowWallPoint : hero.toolThrowPoint;
        if (onWall) {
            offset.x *= -1f;
        }

        var local = hero.transform.InverseTransformPoint(point.TransformPoint(offset));
        return playerObject.transform.TransformPoint(local);
    }
}
