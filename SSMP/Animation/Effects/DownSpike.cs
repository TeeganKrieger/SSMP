// Part of SSMP. Modified in this fork from the original by Extremelyd1 and contributors.
// Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-20: Picks a normal down slash or a down spike from the crest config

using SSMP.Internals;
using SSMP.Networking.Packet;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// Abstract base class for the animation effect of down spikes.
/// </summary>
internal class DownSpike : SlashBase {
    /// <summary>
    /// Static instance for access by multiple animation clips in <see cref="AnimationManager"/>.
    /// </summary>
    private static DownSpike? _instance;
    /// <inheritdoc cref="_instance" />
    public static DownSpike Instance => _instance ??= new DownSpike();
    
    /// <summary>
    /// Whether the last played down attack used a normal slash instead of a down spike.
    /// </summary>
    private bool _lastUsedSlash;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo == null || effectInfo.Length < 1) {
            Logger.Error("Could not get null or empty effect info for SlashBase");
            return;
        }

        var packet = new Packet(effectInfo);
        var slashEffects = packet.ReadBitFlag<SlashEffect>();

        var toolCrest = ToolItemManager.GetCrestByName(crestType.ToInternal());
        if (toolCrest == null) {
            Logger.Error($"Could not find unknown ToolCrest with type: {crestType}, {crestType.ToInternal()}");
            return;
        }

        // Crests without a Downspike component in their config use a normal (Slash type) down slash
        var usesSlash = crestType is CrestType.Witch or CrestType.Architect || crestType.IsSeafarer();
        if (!usesSlash && AnimationUtil.GetConfigsFromCrestType(
                crestType, out var configGroup, out var overrideGroup, slashEffects.Contains(SlashEffect.BeastRageMode)
            ) && configGroup != null) {
            var hasSpike = (overrideGroup?.Downspike ?? configGroup.Downspike) != null;
            usesSlash = !hasSpike && (overrideGroup?.DownSlash ?? configGroup.DownSlash) != null;
        }

        _lastUsedSlash = usesSlash;
        if (usesSlash) {
            Play(playerObject, SlashType.Down, crestType, slashEffects);
        } else {
            Play(playerObject, SlashType.DownSpike, crestType, slashEffects);
        }
    }

    /// <inheritdoc/>
    protected override void HandleSlashSpriteAnimation(
        tk2dSpriteAnimator anim, 
        PolygonCollider2D poly, 
        MeshRenderer mesh, 
        CrestType crestType,
        GameObject slashParent, 
        string animName
    ) {
        if (crestType is CrestType.Witch or CrestType.Architect || _lastUsedSlash) {
            base.HandleSlashSpriteAnimation(anim, poly, mesh, crestType, slashParent, animName);
            return;
        }
        
        poly.enabled = true;

        // When the animation completes we are disabling the components and destroying the slash parent
        // Not sure if this is the moment this should happen
        anim.AnimationCompleted = (_, _) => {
            poly.enabled = false;
            mesh.enabled = false;
            anim.AnimationEventTriggered = null;
            
            Object.Destroy(slashParent);
        };

        anim.PlayFromFrame(animName, 0);
    }
}
