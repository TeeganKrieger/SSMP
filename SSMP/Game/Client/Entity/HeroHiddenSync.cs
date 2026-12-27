// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// A grab, a boss bind or a cutscene hides the hero of the player it happens to, and only that game knows which one
/// that is and when it is over. So every game says when its own Hornet is hidden, and the others hide that player's
/// avatar for as long as they hear it (#486, #497).
/// </summary>
internal class HeroHiddenSync {
    public const string PulseType = "hidden";

    /// <summary>A shorter blink of the renderer is not told.</summary>
    private const float MinSeconds = 0.1f;

    private const float RepeatSeconds = 1f;

    /// <summary>The last net: an avatar is shown again when nothing was heard of it for this long.</summary>
    private const float SilentSeconds = 3f;

    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    /// <summary>The own user name and the avatar of a player by name, both set by the client.</summary>
    public Func<string?>? OwnName;

    public Func<string, GameObject?>? AvatarOf;

    private float _hiddenSince = -1f;
    private float _nextSend;
    private bool _told;

    private class Hidden {
        public float Until;
        public MeshRenderer? Disabled;
    }

    private readonly Dictionary<string, Hidden> _hidden = new();

    public HeroHiddenSync(Func<bool> othersInScene, Action<string> send) {
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Clear() {
        foreach (var name in _hidden.Keys.ToArray()) Show(name, "room_changed");
        _hiddenSince = -1f;
        _told = false;
    }

    public void Update() {
        TellOwn();

        if (_hidden.Count == 0) return;

        foreach (var pair in _hidden.ToArray()) {
            var avatar = AvatarOf?.Invoke(pair.Key);
            if (!avatar || !avatar!.activeInHierarchy) {
                Show(pair.Key, "avatar_gone");
            } else if (Time.unscaledTime > pair.Value.Until) {
                Show(pair.Key, "silent");
            } else if (avatar.TryGetComponent<Run.ShrinePlace>(out _) || Run.BindLook.Draws(avatar)) {
                // Binding at a crest shrine or over a body: the copy is drawn here, and hides itself for a stand-in
                if (pair.Value.Disabled) pair.Value.Disabled!.enabled = true;
                pair.Value.Disabled = null;
            } else if (avatar.TryGetComponent<MeshRenderer>(out var renderer) && renderer.enabled) {
                renderer.enabled = false;
                pair.Value.Disabled = renderer;
            }
        }
    }

    private void TellOwn() {
        var hero = HeroController.SilentInstance;
        var renderer = hero == null ? null : hero.GetComponent<MeshRenderer>();
        // Deaths show themselves to the others
        var hidden = renderer != null && (!renderer.enabled || !hero!.gameObject.activeInHierarchy) &&
                     !hero!.cState.dead && !hero.cState.hazardDeath;
        if (!hidden) {
            _hiddenSince = -1f;
            if (!_told) return;

            _told = false;
            Tell(false);
            return;
        }

        if (_hiddenSince < 0f) _hiddenSince = Time.unscaledTime;
        if (Time.unscaledTime - _hiddenSince < MinSeconds || Time.unscaledTime < _nextSend ||
            !_othersInScene()) return;

        if (!_told) TestEventLog.Log("hero_hidden_sent", ("scene", SceneUtil.GetCurrentSceneName()));
        _told = true;
        Tell(true);
    }

    private void Tell(bool hidden) {
        _nextSend = hidden ? Time.unscaledTime + RepeatSeconds : 0f;
        if (OwnName?.Invoke() is { } name && _othersInScene()) _send($"{PulseType}|{(hidden ? '1' : '0')}|{name}");
    }

    /// <summary>"hidden|0 or 1|name" from another player of the room.</summary>
    public void OnTold(string[] parts) {
        if (parts.Length < 3) return;

        var name = string.Join("|", parts.Skip(2));
        if (parts[1] != "1") {
            Show(name, "told");
            return;
        }

        if (!_hidden.TryGetValue(name, out var hidden)) {
            _hidden[name] = hidden = new Hidden();
            TestEventLog.Log("avatar_hidden", ("player", name), ("scene", SceneUtil.GetCurrentSceneName()));
        }

        hidden.Until = Time.unscaledTime + SilentSeconds;
    }

    private void Show(string name, string reason) {
        if (!_hidden.TryGetValue(name, out var hidden)) return;

        _hidden.Remove(name);
        if (hidden.Disabled) hidden.Disabled!.enabled = true;
        TestEventLog.Log("avatar_shown", ("player", name), ("reason", reason));
    }
}
