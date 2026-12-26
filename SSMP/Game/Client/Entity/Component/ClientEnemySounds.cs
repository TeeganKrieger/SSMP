// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Reflection;
using UnityEngine;

namespace SSMP.Game.Client.Entity.Component;

/// <summary>
/// Stands in on a client copy for the parts of a removed movement component that are only seen or heard: the walking
/// loop of a <see cref="Walker"/>, the crawling and idle loops of a <see cref="Crawler"/> and the dust and fade-in of
/// a <see cref="BigCentipede"/>. It follows what the synced copy shows (its animation clip or renderer).
/// </summary>
internal class ClientEnemySounds : MonoBehaviour {
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private tk2dSpriteAnimator? _animator;

    private AudioSource? _moveLoop;
    private string? _moveClip;
    private string? _turnClip;
    private AudioSource? _idleLoop;
    private string? _idleClip;

    private MeshRenderer? _renderer;
    private ParticleSystem? _entryDust;
    private ParticleSystem? _exitDust;
    private AudioSource? _burrowAudio;
    private bool _shown;

    private string? _clip;

    /// <summary>
    /// Take over what can be heard or seen from a component that is about to be removed from a client copy.
    /// </summary>
    public static void Attach(UnityEngine.Component component) {
        if (component is not (Walker or Crawler or BigCentipede)) {
            return;
        }

        var sounds = component.gameObject.AddComponent<ClientEnemySounds>();
        sounds._animator = component.GetComponent<tk2dSpriteAnimator>();

        switch (component) {
            case Walker walker:
                // The copy may not have woken up yet, so the field can still be empty
                var walkSource = Field<AudioSource>(walker, "audioSource");
                sounds._moveLoop = OwnLoop(walkSource != null ? walkSource : walker.GetComponent<AudioSource>());
                sounds._moveClip = Field<string>(walker, "walkClip");
                sounds._turnClip = Field<string>(walker, "turnClip");
                break;
            case Crawler crawler:
                sounds._moveLoop = OwnLoop(Field<AudioSource>(crawler, "loopAudioSource"));
                sounds._moveClip = crawler.crawlAnimName;
                sounds._turnClip = crawler.turnAnimName;
                sounds._idleLoop = OwnLoop(Field<AudioSource>(crawler, "ambientLoopAudioSource"));
                sounds._idleClip = Field<string>(crawler, "idleAnimName");
                break;
            case BigCentipede centipede:
                sounds._renderer = centipede.GetComponent<MeshRenderer>();
                sounds._burrowAudio = centipede.GetComponent<AudioSource>();
                sounds._entryDust = Field<ParticleSystem>(centipede, "entryDust");
                sounds._exitDust = Field<ParticleSystem>(centipede, "exitDust");
                sounds.PlaceDust(
                    sounds._entryDust, Field<Transform>(centipede, "entry"), -12f
                );
                sounds.PlaceDust(sounds._exitDust, Field<Transform>(centipede, "exit"), 6f);
                break;
        }
    }

    /// <summary>
    /// A second source with the same loop. The enemy's own source also plays the one-shot sounds of its attacks,
    /// which stopping the loop there would cut off.
    /// </summary>
    private static AudioSource? OwnLoop(AudioSource? source) {
        if (source == null || source.clip == null) {
            return null;
        }

        var loop = source.gameObject.AddComponent<AudioSource>();
        loop.playOnAwake = false;
        loop.clip = source.clip;
        loop.loop = source.loop;
        loop.volume = source.volume;
        loop.pitch = source.pitch;
        loop.priority = source.priority;
        loop.outputAudioMixerGroup = source.outputAudioMixerGroup;
        loop.spatialBlend = source.spatialBlend;
        loop.dopplerLevel = source.dopplerLevel;
        loop.minDistance = source.minDistance;
        loop.maxDistance = source.maxDistance;
        loop.rolloffMode = source.rolloffMode;
        if (source.rolloffMode == AudioRolloffMode.Custom) {
            loop.SetCustomCurve(
                AudioSourceCurveType.CustomRolloff, source.GetCustomCurve(AudioSourceCurveType.CustomRolloff)
            );
        }

        source.playOnAwake = false;
        return loop;
    }

    private static T? Field<T>(object instance, string name) where T : class {
        return instance.GetType().GetField(name, Private)?.GetValue(instance) as T;
    }

    /// <summary>
    /// The dust stays at the holes while the centipede moves, as the component does it.
    /// </summary>
    private void PlaceDust(ParticleSystem? dust, Transform? hole, float offset) {
        if (dust == null) {
            return;
        }

        var position = hole != null ? hole.position : transform.position + transform.right.normalized * offset;
        dust.transform.parent = null;
        dust.transform.position = new Vector3(position.x, position.y, dust.transform.position.z);
    }

    private void Update() {
        if (_renderer != null) {
            UpdateBurrow();
        }

        if (_animator == null) {
            return;
        }

        var clip = _animator.CurrentClip?.name;
        if (clip == _clip) {
            return;
        }

        _clip = clip;
        // A turn keeps whatever is playing
        if (clip != null && clip == _turnClip) {
            return;
        }

        SetPlaying(_moveLoop, clip != null && clip == _moveClip);
        SetPlaying(_idleLoop, clip != null && clip == _idleClip);
    }

    private void UpdateBurrow() {
        var shown = _renderer!.enabled;
        if (shown != _shown) {
            _shown = shown;
            if (shown) {
                if (_entryDust != null) {
                    _entryDust.Play();
                }

                if (_exitDust != null) {
                    _exitDust.Stop();
                }

                if (_burrowAudio != null) {
                    _burrowAudio.volume = 0f;
                }
            } else if (_exitDust != null) {
                _exitDust.Play();
            }
        }

        if (shown && _burrowAudio != null && _burrowAudio.volume < 1f) {
            _burrowAudio.volume = Mathf.Min(1f, _burrowAudio.volume + Time.deltaTime * 1.5f);
        }
    }

    private static void SetPlaying(AudioSource? source, bool playing) {
        if (source == null || !source.isActiveAndEnabled || source.isPlaying == playing) {
            return;
        }

        if (playing) {
            source.Play();
        } else {
            source.Stop();
        }
    }

    private void OnEnable() {
        // Sources stop with the object; the clip is compared again after it is shown
        _clip = null;
    }
}
