// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using HutongGames.PlayMaker.Actions;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects.Movement;

/// <summary>
/// The effects and sounds of the Silk Soar, following the clips of the hero.
/// </summary>
internal class SilkSoar : AnimationEffect {
    /// <summary>
    /// The part of the Silk Soar that a clip belongs to.
    /// </summary>
    public enum Stage {
        Charge,
        Charged,
        Throw,
        JumpAntic,
        Fly,
        HitRoof,
        AnticCancel,
        Cancel
    }

    private const string FsmName = "Superjump";
    private const string SoundName = "SSMP Soar Sound";

    /// <summary>
    /// Longest time the looping parts are shown if the clip that ends them never arrives.
    /// </summary>
    private const float MaxSeconds = 15f;

    /// <summary>
    /// Where above the hero the thrown needle starts, and how fast it flies, as the FSM sets them.
    /// </summary>
    private const float ThrowStartHeight = 5.37f;

    private const float ThrowSpeed = 150f;

    private static readonly string[] Objects = [
        "Antic Effect L", "Antic Effect R", "Extra Ground Effect", "Extra Throw Effect", "Charged Effect",
        "Throw Needle", "Thread", "Thread Loop"
    ];

    private readonly Stage _stage;

    public SilkSoar(Stage stage) {
        _stage = stage;
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        var effects = GetPlayerEffects(playerObject);
        var fsm = HeroObjects.Fsm(FsmName);
        if (!fsm) {
            return;
        }

        if (_stage != Stage.Charged) {
            Cleanup(effects);
        }

        switch (_stage) {
            case Stage.Charge:
                ShowAntic(effects, "Antic Effect L");
                ShowAntic(effects, "Antic Effect R");
                HeroObjects.Show(effects, FsmName, "Extra Ground Effect", MaxSeconds);
                Sound(effects, fsm!, "Ground Charge");
                break;
            case Stage.Charged:
                HeroObjects.Show(effects, FsmName, "Charged Effect", MaxSeconds);
                Sound(effects, fsm!, "Ground Charged");
                break;
            case Stage.Throw:
                HeroObjects.Show(effects, FsmName, "Extra Throw Effect", 2f);
                ThrowNeedle(effects);
                HeroObjects.Show(effects, FsmName, "Thread", 2f);
                Sound(effects, fsm!, "Throw Needle");
                var voice = fsm!.GetFirstAction<PlayRandomAudioClipTable>("Throw Needle")?.Table.Value
                    as RandomAudioClipTable;
                if (voice) {
                    RemoteSound.Play(effects, voice!.SelectClip(true), SoundName);
                }

                break;
            case Stage.JumpAntic:
                HeroObjects.Show(effects, FsmName, "Thread", 2f);
                Sound(effects, fsm!, "Jump Antic");
                break;
            case Stage.Fly:
                HeroObjects.Show(effects, FsmName, "Thread Loop", MaxSeconds);
                Sound(effects, fsm!, "Dash Start");
                // The rush of the flight, stopped by whatever clip comes next
                var loop = HeroController.instance.transform.Find("Sounds/Superjump Loop");
                var source = loop ? loop.GetComponent<AudioSource>() : null;
                if (source) {
                    RemoteSound.Play(effects, source!.clip, SoundName, loop: true, maxSeconds: MaxSeconds);
                }

                break;
            case Stage.HitRoof:
                Sound(effects, fsm!, "Hit Roof Hard");
                break;
            case Stage.Cancel:
                HeroObjects.Show(effects, FsmName, "Grab Effect", 0.5f);
                Sound(effects, fsm!, "Fall Needle Cancel");
                break;
        }
    }

    /// <summary>
    /// The needle that is thrown upwards. The FSM starts and moves it, so the copy gets the same start and speed.
    /// </summary>
    private static void ThrowNeedle(GameObject effects) {
        // Not for long: it has no FSM that stops it at the roof
        var needle = HeroObjects.Show(effects, FsmName, "Throw Needle", 0.3f);
        if (!needle) {
            return;
        }

        var position = needle!.transform.localPosition;
        needle.transform.localPosition = new Vector3(position.x, ThrowStartHeight, position.z);

        if (needle.TryGetComponent<Rigidbody2D>(out var body)) {
            body.gravityScale = 0f;
            body.linearVelocity = new Vector2(0f, ThrowSpeed);
        }
    }

    private static void ShowAntic(GameObject effects, string variable) {
        var antic = HeroObjects.Show(effects, FsmName, variable, MaxSeconds);
        var animator = antic ? antic!.GetComponent<tk2dSpriteAnimator>() : null;
        if (animator) {
            animator!.Play("Super Jump Antic Effect");
        }
    }

    /// <summary>
    /// Play the sound of a state of the Silk Soar FSM.
    /// </summary>
    private static void Sound(GameObject effects, PlayMakerFSM fsm, string state) {
        var action = fsm.GetFirstAction<PlayAudioEvent>(state);
        RemoteSound.Play(effects, action?.audioClip.Value as AudioClip, SoundName);
    }

    private static void Cleanup(GameObject effects) {
        foreach (var variable in Objects) {
            HeroObjects.Hide(effects, variable);
        }

        // The charge sound is long and has to end with the charge
        var sound = effects.FindGameObjectInChildren(SoundName);
        while (sound) {
            sound!.name = "Removed";
            Object.Destroy(sound);
            sound = effects.FindGameObjectInChildren(SoundName);
        }
    }
}
