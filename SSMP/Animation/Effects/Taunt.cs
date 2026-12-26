// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using HutongGames.PlayMaker.Actions;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The sounds, thread and rings of a taunt.
/// </summary>
internal class Taunt : AnimationEffect {
    private const string FsmName = "Silk Specials";

    /// <summary>
    /// Whether this is the taunt with the rings.
    /// </summary>
    private readonly bool _rings;

    public Taunt(bool rings) {
        _rings = rings;
    }

    /// <inheritdoc/>
    public override byte[] GetEffectInfo() {
        // The thread is only there when the taunt costs silk
        var thread = HeroObjects.Get(FsmName, "Taunt Thread");
        return [(byte) (thread && thread!.activeInHierarchy ? 1 : 0)];
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var effects = GetPlayerEffects(playerObject);
        var fsm = HeroObjects.Fsm(FsmName);
        if (!fsm) {
            return;
        }

        if (_rings) {
            var shing = fsm!.GetFirstAction<PlayAudioEvent>("Taunt Rings");
            RemoteSound.Play(effects, shing?.audioClip.Value as AudioClip);
            HeroObjects.Show(effects, FsmName, "Taunt Rings Flash", 1.5f);
            return;
        }

        var antic = fsm!.GetFirstAction<AudioPlayerOneShotSingle>("Taunt Antic");
        RemoteSound.Play(effects, antic?.audioClip.Value as AudioClip);
        if (effectInfo is [1]) {
            var silk = fsm!.GetFirstAction<AudioPlayerOneShotSingle>("Silk Taunt");
            RemoteSound.Play(effects, silk?.audioClip.Value as AudioClip);
            HeroObjects.Show(effects, FsmName, "Taunt Thread", 1.5f);
        }
    }
}
