// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Text;
using SSMP.Internals;
using UnityEngine;

namespace SSMP.Animation.Effects;

/// <summary>
/// The song of a playing player, reported by their game because rooms and characters change it.
/// </summary>
internal class NeedolinSong : AnimationEffect {
    /// <summary>
    /// The objects under the hero's Sounds object that needolin music comes from.
    /// </summary>
    private static readonly string[] SourceNames = ["Needolin", "Needolin Teleport", "Needolin Memory"];

    private static AudioSource?[]? _sources;

    /// <summary>
    /// Put before the name of the song of a player who has the Musician Charm equipped.
    /// </summary>
    public const char CharmMark = '+';

    /// <summary>
    /// The name of the song that the local hero is heard playing, or null if nothing is heard.
    /// </summary>
    public static string? GetLocal(HeroController hero) {
        if (_sources == null || !_sources[0]) {
            _sources = new AudioSource?[SourceNames.Length];
            for (var i = 0; i < SourceNames.Length; i++) {
                var obj = hero.transform.Find("Sounds/" + SourceNames[i]);
                _sources[i] = obj ? obj!.GetComponent<AudioSource>() : null;
            }
        }

        AudioSource? loudest = null;
        foreach (var source in _sources) {
            if (source && source!.isPlaying && source.clip && source.volume > (loudest ? loudest!.volume : 0.05f)) {
                loudest = source;
            }
        }

        if (!loudest) {
            return null;
        }

        var charm = GlobalSettings.Gameplay.MusicianCharmTool.IsEquipped;
        return charm ? CharmMark + loudest!.clip.name : loudest!.clip.name;
    }

    public static byte[] Encode(string clipName) {
        var bytes = Encoding.UTF8.GetBytes(clipName);
        return bytes.Length > 200 ? [] : bytes;
    }

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (playerObject.TryGetComponent<RemoteNeedolin>(out var needolin)) {
            needolin.Report(effectInfo == null ? "" : Encoding.UTF8.GetString(effectInfo));
        }
    }
}
