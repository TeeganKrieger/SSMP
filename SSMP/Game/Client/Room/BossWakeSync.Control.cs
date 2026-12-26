// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Entity.Action;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Some rooms take the control of the player who starts the fight (the Challenge prompts of Grand Mother Silk and
/// Karmelita) and leave it to the boss to give it back when its intro is over. The boss only does that on the scene
/// host, so a starting player who is not would be held for good.
/// </summary>
internal partial class BossWakeSync {
    /// <summary>The longest a starting player is held, in case the fight never begins.</summary>
    private const float MaxHoldSeconds = 30f;

    /// <summary>When this player, held by the room, asked the scene host to wake a boss, or -1.</summary>
    private float _heldSince = -1f;

    /// <summary>The roar of the boss is over, which ends its intro.</summary>
    private bool _introOver;

    private void OnRoarEnded() {
        if (_heldSince >= 0f) _introOver = true;
    }

    private void ClearHold() {
        _heldSince = -1f;
        _introOver = false;
    }

    /// <summary>This player set off a boss of the scene host.</summary>
    private void NoteHold() {
        var hero = HeroController.SilentInstance;
        if (_heldSince >= 0f || hero == null || !hero.controlReqlinquished || RoarStun.IsHeld) return;

        _heldSince = Time.unscaledTime;
        _introOver = false;
    }

    private void UpdateHold() {
        if (_heldSince < 0f) return;

        var hero = HeroController.SilentInstance;
        // The room gave it back itself, or something else has the player now
        if (hero == null || !hero.controlReqlinquished || hero.cState.dead || hero.cState.transitioning) {
            ClearHold();
            return;
        }

        var tooLong = Time.unscaledTime - _heldSince > MaxHoldSeconds;
        if (!_introOver && !tooLong || RoarStun.IsHeld) return;

        IntroTalkSync.Release();
        TestEventLog.Log(
            "boss_wake_released", ("scene", CurrentScene), ("reason", _introOver ? "roar_over" : "timeout"),
            ("seconds", Time.unscaledTime - _heldSince)
        );
        ClearHold();
    }
}
