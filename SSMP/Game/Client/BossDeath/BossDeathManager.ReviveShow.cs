// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Game.Client.Spectate;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using AnimationClip = SSMP.Animation.AnimationClip;

namespace SSMP.Game.Client.BossDeath;

/// <summary>What is seen of a revive by a Bind, in the look of <see cref="ReviveLooks"/>.</summary>
internal partial class BossDeathManager {
    /// <summary>The body that the running own Bind lifts, until the server's answer or its breaking off.</summary>
    private (ushort Id, GameObject Body, float Since, bool Asked)? _lifting;

    /// <summary>The downed own hero hangs in somebody's threads, and whether she came out of them standing.</summary>
    private bool _raising, _lifted;

    private void BeginReviveShow(HeroController hero, ushort targetId, Transform body) {
        BreakReviveShow();
        ReviveLookRunner.Begin(hero, _bindScript!, body);
        if (ReviveLooks.InUse != ReviveLook.Lift) return;

        _lifting = (targetId, body.gameObject, Time.time, false);
        ReviveRaise.Begin(body.gameObject, hero.gameObject, () => FateOf(targetId), null);
        SendRaise(ReviveRaise.Start, targetId);
    }

    /// <summary>Whether a player who was down is up again, as the server has said; null while they lie.</summary>
    private bool? FateOf(ushort id) {
        // Somebody who lies or lay outside a fight has nothing to do with one
        if (_lyingOut.ContainsKey(id)) return null;
        if (_outFate.TryGetValue(id, out var up) && CurrentFight?.Downed.Contains(id) != true) return up;

        // Nothing heard of a fight here: no word either way
        if (CurrentFight is not { } fight) return null;
        if (fight.Phase is BossFightPhase.Wiped or BossFightPhase.None) return false;
        if (!fight.Downed.Contains(id)) return true;

        // Beaten before the Bind was through: they get up the usual way
        return fight.Phase == BossFightPhase.Running ? null : false;
    }

    /// <summary>The own Bind has broken off or was refused.</summary>
    private void BreakReviveShow() {
        if (_lifting is not { } lifting) return;

        _lifting = null;
        var hero = HeroController.SilentInstance;
        if (hero != null && lifting.Body != null) ReviveRaise.Break(lifting.Body, hero.gameObject);
        SendRaise(ReviveRaise.Abort, lifting.Id);
    }

    /// <summary>Every frame: a hit or anything else ends the Bind before its heal.</summary>
    private void UpdateReviveShow() {
        if (_lifting is not { Asked: false } lifting || _bindScript == null) return;

        var t = Time.time - lifting.Since;
        if (t > 6f || t > 0.2f && _bindScript.ActiveStateName == "Idle") BreakReviveShow();
    }

    private void SendRaise(byte step, ushort target) {
        if (!_netClient.IsConnected) return;

        _netClient.UpdateManager.UpdatePlayerAnimation(
            AnimationClip.DownedFall, 0, [ReviveRaise.Code, step, (byte) target, (byte) (target >> 8)]
        );
    }

    /// <summary>A step of the lift of another player's Bind.</summary>
    internal static void OnRaise(GameObject sender, byte[] info) {
        if (info.Length < 4 || _reviver is not { } self) return;

        try {
            var target = (ushort) (info[2] | info[3] << 8);
            var hero = HeroController.SilentInstance;
            // Not one of the others: the own player
            var own = !self._playerData.ContainsKey(target);
            var body = !own
                ? PlayerTargetRegistry.GetRemotePlayerObject(target)
                : hero != null && self.IsDown && SceneUtil.GetCurrentSceneName() == self._downScene
                    ? hero.gameObject
                    : null;
            if (body == null) return;

            if (info[1] != ReviveRaise.Start) ReviveRaise.Break(body, sender);
            else if (!own) ReviveRaise.Begin(body, sender, () => self.FateOf(target), null);
            else self.BeginOwnRaise(hero!, sender);
        } catch (Exception e) {
            Logger.Warn($"Could not show a revive: {e}");
        }
    }

    /// <summary>The downed own hero is lifted: seen from where she is, not from whom she watched.</summary>
    private void BeginOwnRaise(HeroController hero, GameObject reviver) {
        if (_raising) {
            ReviveRaise.Begin(hero.gameObject, reviver, OwnFate, null);
            return;
        }

        // The show of going down is over, and she lies where she is to lie
        EndShow();
        _lifted = false;
        _raising = ReviveRaise.Begin(hero.gameObject, reviver, OwnFate, up => {
            _raising = false;
            _lifted = up;
            if (!up && hero != null && IsDown) hero.GetComponent<HeroAnimationController>().PlayClipForced("Prostrate");
        });
        if (_raising) _watchNow = true;
    }

    private bool? OwnFate() {
        if (_revivedWith > 0) return true;

        return IsOutsideDown || CurrentFight is { Phase: BossFightPhase.Running } ? null : false;
    }

    /// <summary>The camera while the own hero is lifted.</summary>
    private void WatchSelf(global::GameManager gameManager, HeroController hero) {
        if (gameManager.isPaused) return;

        EndDisplay();
        SetText(null);
        var snap = false;
        Watching.Aim(gameManager.cameraCtrl, _watchView, hero.transform.position, ref snap);
    }
}
