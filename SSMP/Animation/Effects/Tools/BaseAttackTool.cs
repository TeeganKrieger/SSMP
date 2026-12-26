// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Work dated 2026-12-16 or earlier comes from the original project's entity-sync branch.
// Changes:
// 2026-11-19: Moved shared poison, deflection and prefab setup of pin tools here
// 2026-12-20: Added thrown and FSM-driven tools to the tool clip map and fixed reading of the on-wall flag
// 2026-12-23: Send and apply the throw facing; only a wall slide counts as on wall
// 2026-12-23: Cached tool copies keep their own scale and recycler and use the thrower's poison state

using System.Collections.Generic;
using GlobalSettings;
using UnityEngine;
using UnityEngine.Events;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// Base class for animation effects of attack tools.
/// </summary>
internal abstract class BaseAttackTool : DamageAnimationEffect {
    /// <summary>
    /// Map of attack tool names to their corresponding enum value.
    /// </summary>
    public static readonly Dictionary<string, AnimationClip> ToolNameMap = new() {
        { "Straight Pin", AnimationClip.ToolStraightPin },
        { "Tri Pin", AnimationClip.ToolThreefoldPin } ,
        { "Sting Shard", AnimationClip.ToolStingShard } ,
        { "Tack", AnimationClip.ToolTacks } ,
        { "Harpoon", AnimationClip.ToolLongpin } ,
        { "Curve Claws", AnimationClip.ToolCurveclaw } ,
        { "Curve Claws Upgraded", AnimationClip.ToolCurvesickle } ,
        { "Shakra Ring", AnimationClip.ToolThrowingRing } ,
        { "Pimpilo", AnimationClip.ToolPimpillo } ,
        { "Conch Drill", AnimationClip.ToolConchcutter } ,
        { "Cogwork Saw", AnimationClip.ToolCogworkWheel } ,
        { "Cogwork Flier", AnimationClip.ToolCogfly } ,

        // These are run by the hero's tool FSM, the remote replica follows that FSM (see FsmToolReplica)
        { "WebShot Weaver", AnimationClip.ToolSilkshotOriginal } ,
        { "WebShot Architect", AnimationClip.ToolSilkshotArchitect } ,
        { "WebShot Forge", AnimationClip.ToolSilkshotForge } ,
        { "Screw Attack", AnimationClip.ToolDelversDrill } ,
        { "Rosary Cannon", AnimationClip.ToolRosaryCannon } ,
        { "Lightning Rod", AnimationClip.ToolVoltvesselSpear } ,
        { "Flintstone", AnimationClip.ToolFlintslate } ,
        { "Silk Snare", AnimationClip.ToolSnareSetter } ,
        { "Lifeblood Syringe", AnimationClip.ToolPlasmiumPhial } ,
        { "Extractor", AnimationClip.ToolNeedlePhial } ,
        { "Dustpilo", AnimationClip.ToolDustpilo }
    };

    /// <summary>
    /// Look up the animation clip of an attack tool by its name.
    /// </summary>
    /// <param name="toolName">The name of the tool.</param>
    /// <param name="clip">The clip of the tool.</param>
    /// <returns>True if the tool has a clip.</returns>
    public static bool TryGetToolClip(string toolName, out AnimationClip clip) {
        if (ToolNameMap.TryGetValue(toolName, out clip)) return true;

        // The exact name of Dustpilo is not known, so match it loosely
        if (toolName.Replace(" ", "").Replace("_", "").ToLowerInvariant().Contains("dustpilo")) {
            clip = AnimationClip.ToolDustpilo;
            return true;
        }

        return false;
    }

    /// <summary>
    /// Gets important tool information, such as poison status and the tool being used.
    /// </summary>
    /// <returns>The tool info.</returns>
    public static byte[] GetToolInfo() {
        var hero = HeroController.instance;
        return [
            (byte) (HasPoison() ? 1 : 0),
            // Only a wall slide turns a throw around in the game, not clinging or scrambling
            (byte) (hero.cState.wallSliding ? 1 : 0),
            (byte) (hero.cState.facingRight ? 1 : 0)
        ];
    }

    /// <summary>
    /// Turn the remote player the way the thrower faced when the tool was used. The tool effects read the direction
    /// from the player object, whose scale is sent separately and can still be from before a turn.
    /// </summary>
    /// <param name="playerObject">The remote player object.</param>
    /// <param name="effectInfo">The effect info sent over the network.</param>
    public static void ApplyFacing(GameObject playerObject, byte[]? effectInfo) {
        if (effectInfo is not { Length: > 2 }) return;

        var scale = playerObject.transform.localScale;
        // A negative scale faces right
        scale.x = effectInfo[2] == 1 ? -Mathf.Abs(scale.x) : Mathf.Abs(scale.x);
        playerObject.transform.localScale = scale;
    }

    /// <inheritdoc/>
    public override byte[] GetEffectInfo() {
        return GetToolInfo();
    }

    /// <summary>
    /// Finishes a freshly spawned global pool copy so it can be used as a cached prefab.
    /// </summary>
    /// <param name="spawned">The spawned copy, or null if spawning failed.</param>
    /// <param name="name">The name to give the prefab.</param>
    /// <returns>The deactivated, renamed prefab, or null if spawning failed.</returns>
    protected static GameObject? PreparePrefab(GameObject? spawned, GameObject original, string name) {
        if (!spawned) return null;

        // The copy was spawned on the remote player, so it took over the mirroring of the way that player faced at
        // that moment. Left like that every later throw from this cached copy flies the wrong way
        spawned!.transform.localScale = original.transform.localScale;

        spawned.SetActive(false);
        spawned.name = name;
        RestoreRecycler(spawned, original);
        return spawned;
    }

    /// <summary>
    /// Give the cached prefab the recycler of the original again, which was taken off the instance it was made from.
    /// Without it what is spawned from it for a throw, like the burst of the Plasmium Phial, never goes away.
    /// </summary>
    private static void RestoreRecycler(GameObject prefab, GameObject original) {
        if (!original.TryGetComponent<AutoRecycleSelf>(out var source)) return;

        // The one that was removed is only gone at the end of the frame, and the first spawn is before that
        foreach (var removed in prefab.GetComponents<AutoRecycleSelf>()) {
            Object.DestroyImmediate(removed);
        }

        var recycler = prefab.AddComponent<AutoRecycleSelf>();
        recycler.afterEvent = source.afterEvent;
        recycler.timeToWait = source.timeToWait;
        recycler.unscaledTime = source.unscaledTime;
        recycler.OnBeforeRecycle = new UnityEvent();
    }

    /// <summary>
    /// Applies the poison and deflection settings to a spawned pin-based tool.
    /// </summary>
    /// <param name="pin">The spawned pin.</param>
    /// <param name="poisoned">Whether the pin is poisoned.</param>
    /// <returns>The pin's controller, or null if it has none.</returns>
    protected ToolPin? ApplyPinState(GameObject pin, bool poisoned) {
        if (!pin.TryGetComponent<ToolPin>(out var controller)) return null;

        ThrowerState.Mark(pin, poisoned);

        StraightPin.SetPinPoison(controller, poisoned);

        // Allows deflecting pins, but causes some side effects that make it look a bit worse (disappears
        // immediately after hitting walls)
        controller.tinked = ServerSettings.IsPvpEnabled && ShouldDoDamage;
        return controller;
    }

    /// <summary>
    /// Determines whether the local player's tools have the Pollip Pouch poison effect.
    /// </summary>
    /// <returns>True if the player has the Pollip Pouch equipped, otherwise false.</returns>
    protected static bool HasPoison() {
        return Gameplay.PoisonPouchTool.IsEquipped;
    }

    /// <summary>
    /// Determines if an effect should have the poison properties.
    /// </summary>
    /// <param name="effectInfo">The effect info sent over the network.</param>
    /// <returns>True if the effect should use poison, false otherwise.</returns>
    protected static bool EffectIsPoisoned(byte[]? effectInfo) {
        return effectInfo is { Length: > 0 } && effectInfo[0] == 1;
    }

    /// <summary>
    /// Determines if the remote player is on a wall.
    /// </summary>
    /// <param name="effectInfo">The effect info sent over the network.</param>
    /// <returns>True if the player is on a wall, false otherwise.</returns>
    protected static bool EffectIsOnWall(byte[]? effectInfo) {
        return effectInfo is { Length: > 1 } && effectInfo[1] == 1;
    }
}
