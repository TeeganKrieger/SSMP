// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Sound beds of a room that are turned down or up by FSMs which run only for the scene host, so that the others keep
/// hearing what the room was loaded with: the town crowd that falls silent when the Skull Tyrant attacks Bone Bottom.
/// The scene host says how loud each listed source is whenever that changes, and again when somebody asks how the room
/// is. Only the volume of the source is set, nothing of the room's state or of any save.
/// </summary>
internal class RoomVolumes {
    /// <summary>The first part of the message about one source.</summary>
    public const string PulseType = "volume";

    private const float Interval = 0.5f;

    /// <summary>Smaller changes are not worth a message.</summary>
    private const float Step = 0.02f;

    private static readonly (string Scene, string Path)[] Sources = [
        ("Bonetown", "Black Thread States/Normal World/Bonetown Crowd calm audio"),
        ("Bonetown",
            "Black Thread States/Normal World/Bonetown Crowd invasion audio/Bonetown Crowd invasion audio loop")
    ];

    private readonly Func<bool?> _isSceneHost;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    /// <summary>Scene host: what was last said about each source.</summary>
    private readonly Dictionary<int, float> _sent = new();

    private float _next;

    public RoomVolumes(Func<bool?> isSceneHost, Func<bool> othersInScene, Action<string> send) {
        _isSceneHost = isSceneHost;
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Clear() => _sent.Clear();

    /// <summary>Somebody asked how the room is: everything is said again.</summary>
    public void Resend() => _sent.Clear();

    public void Update() {
        if (Time.unscaledTime < _next) return;

        _next = Time.unscaledTime + Interval;
        if (_isSceneHost() != true) {
            // Who hosts again later has to say it anew
            _sent.Clear();
            return;
        }

        if (!_othersInScene()) return;

        var scene = SceneUtil.GetCurrentSceneName();
        for (var i = 0; i < Sources.Length; i++) {
            if (Sources[i].Scene != scene || Find(Sources[i].Path) is not { } source) continue;

            // Stopped, muted and turned down sound the same
            var level = source.isPlaying && !source.mute ? source.volume : 0f;
            if (_sent.TryGetValue(i, out var last) && Mathf.Abs(last - level) < Step) continue;

            _sent[i] = level;
            _send($"{PulseType}|{i.ToString(CultureInfo.InvariantCulture)}|" +
                  level.ToString("0.###", CultureInfo.InvariantCulture));
            TestEventLog.Log(
                "room_volume_sent", ("object", source.name), ("level", level), ("playing", source.isPlaying),
                ("muted", source.mute), ("volume", source.volume)
            );
        }
    }

    public void OnPulse(string[] parts) {
        if (_isSceneHost() != false || parts.Length < 3 ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var index) ||
            index < 0 || index >= Sources.Length ||
            !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var level) ||
            Find(Sources[index].Path) is not { } source) return;

        level = Mathf.Clamp01(level);
        var was = source.volume;
        if (Mathf.Abs(was - level) < Step) return;

        source.volume = level;
        TestEventLog.Log("room_volume_followed", ("object", source.name), ("level", level), ("was", was));
    }

    private static AudioSource? Find(string path) {
        var target = GameObject.Find("/" + path);
        return target != null && target.TryGetComponent<AudioSource>(out var source) ? source : null;
    }
}
