// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.World;
using SSMP.Ui;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>The animation window (F8, <c>/debug animations</c>), there while connected.</summary>
internal partial class RunManager {
    private AnimationPanel? _animations;

    private void RegisterAnimations() {
        var holder = new GameObject("SSMP Animation Panel");
        Object.DontDestroyOnLoad(holder);
        _animations = holder.AddComponent<AnimationPanel>();
        _animations.Player = new AnimationPlayer(_netClient, _bossDeath, WhyNoAnimation);
    }

    private void DeregisterAnimations() {
        if (_animations == null) return;

        _animations.Player.Release("session");
        Object.Destroy(_animations.gameObject);
        _animations = null;
    }

    /// <summary>What the run or match has against holding her now, null for nothing.</summary>
    private string? WhyNoAnimation() {
        if (_takeShow is { Running: true }) return "Not while a cocoon is taken.";
        return Active && _phase != Phase.Playing ? "Not while dead." : null;
    }

    public void DebugAnimations(string[] arguments) {
        if (_animations == null) Reply("Join a world first.");
        else if (arguments.Length == 0) _animations.Toggle();
        else _animations.Command(arguments, Reply);
    }
}
