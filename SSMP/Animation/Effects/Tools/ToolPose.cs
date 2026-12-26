// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Text;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// Poses of attack tools. The tool FSM hides the hero and plays clips on children of the hero with their own sprite
/// animators, so these are sent by name and played on the figure of the player.
/// </summary>
internal class ToolPose : AnimationEffect {
    /// <summary>
    /// Path of the hero child that stands in for the hero during a tool.
    /// </summary>
    private const string BodyPath = "Tool Effects/Tool Hornet";

    /// <summary>
    /// Path of the hero child with the Silkshot, drawn over the body.
    /// </summary>
    private const string GunPath = "Tool Effects/WebShot Effects/Gun Sprite";

    /// <summary>
    /// Path of the hero child with the beam of the Weaver Silkshot.
    /// </summary>
    private const string BeamPath = "Tool Effects/WebShot Effects/SnipeShot Impact";

    private const string GunCopyName = "SSMP Tool Gun";

    private const byte BodyKind = 0;
    private const byte GunKind = 1;
    private const byte BurstKind = 2;
    private const byte FlierKind = 3;
    private const byte FsmSoundKind = 4;

    /// <summary>
    /// The bursts and flashes of Silkshot and Delver's Drill: children of the hero that the tool FSM switches on, by the
    /// variable it keeps them in, and how long a copy is shown.
    /// </summary>
    private static readonly Dictionary<string, float> Bursts = new() {
        { "Screw Activation Flash", 1f },
        { "Screw Start Burst", 1f },
        { "Screw Burst", 1f },
        { "Screw Impact", 0.6f },
        { "WebShot Spit Effect S", 1f },
        { "WebShot Flash S", 1f }
    };

    private static Hook? _burstHook;

    /// <summary>The effect info that says how many fliers the own hero has left.</summary>
    public static byte[] FliersLeft(byte count) => [FlierKind, count];

    /// <summary>The effect info for a sound that an FSM of the own hero played.</summary>
    public static byte[] FsmSound(string state) => [FsmSoundKind, ..Encoding.UTF8.GetBytes(state)];

    /// <summary>Tell the others when the tool FSM of the own hero switches one of the bursts on.</summary>
    public static void Register(Action<byte[]> send) {
        var method = typeof(ActivateGameObject).GetMethod(nameof(ActivateGameObject.OnEnter));
        _burstHook = new Hook(method!, (Action<Action<ActivateGameObject>, ActivateGameObject>) ((orig, self) => {
            orig(self);

            var hero = HeroController.SilentInstance;
            var variable = self.gameObject?.GameObject?.Name;
            if (!hero || variable == null || !Bursts.ContainsKey(variable) || !self.activate.Value ||
                self.Fsm != hero!.toolsFSM.Fsm) {
                return;
            }

            var name = Encoding.UTF8.GetBytes(variable);
            var info = new byte[name.Length + 1];
            info[0] = BurstKind;
            name.CopyTo(info, 1);
            send(info);
            SentLog.Log(("clip", variable), ("side", "sent"));
        }));
    }

    public static void Deregister() {
        _burstHook?.Dispose();
        _burstHook = null;
    }

    /// <summary>
    /// Whether a pose of the own hero was sent and the hero has not been seen again since.
    /// </summary>
    private static bool _posing;

    private static string? _lastSent;

    private static readonly RateLimitedEventLog SentLog = new("tool_pose", 50);

    private static Transform? FindChild(string path) {
        var hero = HeroController.SilentInstance;
        return hero ? hero!.transform.Find(path) : null;
    }

    /// <summary>
    /// Get what to send for a clip played by a sprite animator, if it is a pose of the own hero.
    /// </summary>
    public static bool TryGetInfo(tk2dSpriteAnimator animator, tk2dSpriteAnimationClip clip, out byte[] info) {
        info = [];

        var hero = HeroController.SilentInstance;
        if (!hero || !animator.transform.IsChildOf(hero!.transform)) return false;

        byte kind;
        if (animator.transform == FindChild(BodyPath)) {
            kind = BodyKind;
        } else if (animator.transform == FindChild(GunPath)) {
            kind = GunKind;
        } else {
            return false;
        }

        // Only the start of a clip, and of a looping clip only once
        if ((int) animator.clipTime % clip.frames.Length != 0) return false;

        var key = kind + clip.name;
        if (key == _lastSent && clip.wrapMode != tk2dSpriteAnimationClip.WrapMode.Once) return false;
        _lastSent = key;
        _posing = true;

        var name = Encoding.UTF8.GetBytes(clip.name);
        info = new byte[name.Length + 1];
        info[0] = kind;
        name.CopyTo(info, 1);

        SentLog.Log(("clip", clip.name), ("side", "sent"));
        return true;
    }

    /// <summary>
    /// Whether a tool that posed the own hero has ended since the last call that returned true.
    /// </summary>
    public static bool TakeEnded(HeroController hero) {
        if (!_posing) return false;

        var body = hero.transform.Find(BodyPath);
        if (body && body.gameObject.activeInHierarchy) return false;
        if (!hero.TryGetComponent<MeshRenderer>(out var renderer) || !renderer.enabled) return false;

        _posing = false;
        _lastSent = null;
        return true;
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo is not { Length: > 1 }) return;

        var kind = effectInfo[0];
        if (kind == FlierKind) {
            RemoteFlier.Keep(playerObject, effectInfo[1]);
            return;
        }
        var name = Encoding.UTF8.GetString(effectInfo, 1, effectInfo.Length - 1);

        if (kind == FsmSoundKind) {
            if (playerObject.TryGetComponent<RemoteMovement>(out var movement)) {
                movement.PlayFsmSound(name);
            }

            return;
        }

        if (kind == BurstKind) {
            var hero = HeroController.instance;
            if (Bursts.TryGetValue(name, out var lifetime) &&
                HeroObjects.Show(playerObject, hero.toolsFSM.FsmName, name, lifetime)) {
                TestEventLog.Log("remote_tool_pose", ("clip", name));
            }

            return;
        }

        // The clips are those of the watcher's own hero child, which has the same libraries
        var source = FindChild(kind == GunKind ? GunPath : BodyPath);
        if (!source || !source!.TryGetComponent<tk2dSpriteAnimator>(out var sourceAnimator)) return;

        var clip = sourceAnimator.GetClipByName(name);
        if (clip == null) return;

        var animator = kind == GunKind
            ? GetGun(playerObject, source)
            : playerObject.GetComponent<tk2dSpriteAnimator>();
        if (!animator) return;

        animator!.PlayFromFrame(clip, 0);

        if (name == "WebShot Fire Weaver") {
            ShowBeam(playerObject);
        }

        TestEventLog.Log("remote_tool_pose", ("clip", name));
    }

    /// <summary>
    /// Get the copy of the Silkshot sprite on the figure of a player, making it if needed.
    /// </summary>
    private static tk2dSpriteAnimator? GetGun(GameObject playerObject, Transform source) {
        var existing = playerObject.transform.Find(GunCopyName);
        if (existing) return existing.GetComponent<tk2dSpriteAnimator>();

        var gun = Object.Instantiate(source.gameObject, playerObject.transform);
        gun.name = GunCopyName;
        gun.SetActive(false);
        // Tints the sprite by the poison of the local hero
        foreach (var tint in gun.GetComponents<PoisonTintTk2dSprite>()) {
            Object.DestroyImmediate(tint);
        }

        var hero = HeroController.instance.transform;
        gun.transform.localPosition = hero.InverseTransformPoint(source.position);
        gun.transform.localScale = source.localScale;
        gun.AddComponent<RemoteToolGun>();
        gun.SetActive(true);
        return gun.GetComponent<tk2dSpriteAnimator>();
    }

    /// <summary>
    /// Show the beam of the Weaver Silkshot from the figure of a player to the next wall.
    /// </summary>
    private void ShowBeam(GameObject playerObject) {
        var template = FindChild(BeamPath);
        if (!template) return;

        // The sprite faces right if the scale is negative
        var facing = Mathf.Sign(playerObject.transform.localScale.x);
        var direction = facing < 0 ? Vector2.right : Vector2.left;
        var origin = (Vector2) playerObject.transform.position;

        // The tool reaches to the edge of the screen, and at least this far
        const float range = 25f;
        var hit = Physics2D.Raycast(origin, direction, range, 1 << (int) GlobalEnums.PhysLayers.TERRAIN);
        var distance = hit.collider != null ? hit.distance : range;
        var end = origin + direction * distance;

        var beam = Object.Instantiate(template!.gameObject);
        beam.name = "REMOTE SNIPESHOT";
        foreach (var keep in beam.GetComponentsInChildren<KeepWorldPosition>(true)) {
            Object.DestroyImmediate(keep);
        }

        beam.transform.position = new Vector3(end.x, end.y, template.position.z);
        var scale = beam.transform.localScale;
        scale.x = Mathf.Abs(scale.x) * facing;
        beam.transform.localScale = scale;

        var trail = beam.transform.Find("SnipeShot Trail");
        if (trail) {
            var trailScale = trail.localScale;
            trailScale.x = distance;
            trail.localScale = trailScale;
            trail.gameObject.SetActive(true);
        }

        // Only a visual replica: the attacker's own client applies the real damage to enemies
        DamageAnimationEffect.FixRemoteAttack(beam);
        beam.SetActive(true);
        Object.Destroy(beam, 1f);
    }
}

/// <summary>
/// Takes the copy of the Silkshot sprite away once the figure of the player stops the Silkshot poses.
/// </summary>
internal class RemoteToolGun : MonoBehaviour {
    private tk2dSpriteAnimator? _figure;
    private bool _seen;
    private float _age;

    private void OnEnable() {
        _figure = transform.parent ? transform.parent.GetComponent<tk2dSpriteAnimator>() : null;
    }

    private void Update() {
        _age += Time.deltaTime;

        var clip = _figure ? _figure!.CurrentClip : null;
        var shooting = clip != null && clip.name.StartsWith("WebShot");
        _seen |= shooting;

        if (_seen && !shooting || _age > 2f) {
            Destroy(gameObject);
        }
    }
}
