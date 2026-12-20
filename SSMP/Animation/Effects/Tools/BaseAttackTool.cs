using System.Collections.Generic;
using GlobalSettings;
using UnityEngine;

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
        return [
            (byte) (HasPoison() ? 1 : 0),
            (byte) (HeroController.instance.IsOnWall() ? 1 : 0)
        ];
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
    protected static GameObject? PreparePrefab(GameObject? spawned, string name) {
        if (!spawned) return null;

        spawned.SetActive(false);
        spawned.name = name;
        return spawned;
    }

    /// <summary>
    /// Applies the poison and deflection settings to a spawned pin-based tool.
    /// </summary>
    /// <param name="pin">The spawned pin.</param>
    /// <param name="poisoned">Whether the pin is poisoned.</param>
    /// <returns>The pin's controller, or null if it has none.</returns>
    protected ToolPin? ApplyPinState(GameObject pin, bool poisoned) {
        if (!pin.TryGetComponent<ToolPin>(out var controller)) return null;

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
