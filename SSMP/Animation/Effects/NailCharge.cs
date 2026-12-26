// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The glow and sounds of a player holding the attack button to charge a Needle Art, which has no clip of its own.
/// </summary>
internal class NailCharge : AnimationEffect {
    /// <summary>
    /// The stage of the charge that an instance shows.
    /// </summary>
    public enum Stage {
        None,
        Charging,
        Charged
    }

    /// <summary>
    /// Names of the effect objects on a player object.
    /// </summary>
    private const string ChargingName = "SSMP Nail Charging";

    private const string ChargedName = "SSMP Nail Charged";

    /// <summary>
    /// The stage that this instance shows.
    /// </summary>
    private readonly Stage _stage;

    public NailCharge(Stage stage) {
        _stage = stage;
    }

    /// <summary>
    /// The stage the local hero is in, read from the effect objects that the game switches.
    /// </summary>
    public static Stage GetLocalStage(HeroController hero) {
        if (hero.artChargedEffect && hero.artChargedEffect.activeSelf) {
            return Stage.Charged;
        }

        return hero.artChargeEffect && hero.artChargeEffect.activeSelf ? Stage.Charging : Stage.None;
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var effects = GetPlayerEffects(playerObject);
        Remove(effects, ChargingName);
        Remove(effects, ChargedName);

        TestEventLog.Log(
            "remote_nail_charge", ("player", playerObject.transform.parent?.name), ("stage", _stage.ToString()));

        if (_stage == Stage.None) {
            return;
        }

        var hero = HeroController.instance;
        var charged = _stage == Stage.Charged;
        var source = charged ? hero.artChargedEffect : hero.artChargeEffect;
        if (!source) {
            return;
        }

        var effect = RemoteCopy.Create(source, effects.transform);
        effect.name = charged ? ChargedName : ChargingName;
        effect.transform.localPosition = hero.transform.InverseTransformPoint(source.transform.position);
        effect.transform.localScale = source.transform.localScale;

        var charging = hero.audioCtrl ? hero.audioCtrl.nailArtCharge : null;
        var audio = charged ? hero.nailArtChargeComplete : charging ? charging!.clip : null;
        if (audio) {
            AudioUtil.PlayAudio(audio!, playerObject);
        }
    }

    private static void Remove(GameObject effects, string name) {
        var existing = effects.FindGameObjectInChildren(name);
        if (existing) {
            // Destroy is deferred: rename so that nothing finds it again in this frame
            existing!.name = "Removed";
            Object.Destroy(existing);
        }
    }
}
