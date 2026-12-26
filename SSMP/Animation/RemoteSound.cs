// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using GlobalSettings;
using UnityEngine;

namespace SSMP.Animation;

/// <summary>
/// A sound of a remote player that gets quieter with the distance to the local hero and that ends for certain: when it
/// has played, after a maximum time, or with the player object it belongs to.
/// </summary>
internal class RemoteSound : MonoBehaviour {
    /// <summary>
    /// Up to this distance a sound has its full volume.
    /// </summary>
    private const float FullDistance = 6f;

    /// <summary>
    /// From this distance on a sound is not heard.
    /// </summary>
    public const float MaxDistance = 30f;

    private AudioSource _source = null!;
    private float _volume;
    private float _endTime;

    /// <summary>
    /// The volume factor for a sound at the given position.
    /// </summary>
    public static float Falloff(Vector3 position) {
        var hero = HeroController.SilentInstance;
        if (hero == null) {
            return 0f;
        }

        var distance = Vector2.Distance(position, hero.transform.position);
        return 1f - Mathf.Clamp01((distance - FullDistance) / (MaxDistance - FullDistance));
    }

    /// <summary>
    /// Play a clip that follows the given object. Destroying the returned object stops it.
    /// </summary>
    /// <param name="parent">The object the sound belongs to.</param>
    /// <param name="clip">The audio clip.</param>
    /// <param name="name">The name of the sound object, to find it again.</param>
    /// <param name="volume">The volume at close range.</param>
    /// <param name="loop">Whether the clip loops.</param>
    /// <param name="maxSeconds">The longest time it exists. Zero for the length of the clip.</param>
    /// <param name="pitch">The pitch it plays at.</param>
    public static GameObject? Play(
        GameObject parent,
        AudioClip? clip,
        string name = "SSMP Sound",
        float volume = 1f,
        bool loop = false,
        float maxSeconds = 0f,
        float pitch = 1f
    ) {
        // A hidden (spectating) player is not heard
        if (!clip || !parent.activeInHierarchy || (!loop && Falloff(parent.transform.position) <= 0f)) {
            return null;
        }

        var obj = new GameObject(name);
        obj.transform.SetParent(parent.transform, false);

        var sound = obj.AddComponent<RemoteSound>();
        sound._source = AddSource(obj);

        sound._volume = volume;
        sound._endTime = Time.time + (maxSeconds > 0f ? maxSeconds : clip!.length / Mathf.Max(0.1f, pitch) + 0.1f);
        sound._source.clip = clip;
        sound._source.loop = loop;
        sound._source.pitch = pitch;
        sound._source.volume = volume * Falloff(obj.transform.position);
        sound._source.Play();

        return obj;
    }

    /// <summary>
    /// Add an audio source in the mixer group of the game's sounds, so that the volume settings apply.
    /// </summary>
    public static AudioSource AddSource(GameObject obj) {
        var source = obj.AddComponent<AudioSource>();
        var prefab = Audio.DefaultAudioSourcePrefab;
        if (prefab) {
            source.outputAudioMixerGroup = prefab.outputAudioMixerGroup;
        }

        source.playOnAwake = false;
        source.spatialBlend = 0f;
        return source;
    }

    private void Update() {
        if (Time.time >= _endTime) {
            Destroy(gameObject);
            return;
        }

        _source.volume = _volume * Falloff(transform.position);
    }
}
