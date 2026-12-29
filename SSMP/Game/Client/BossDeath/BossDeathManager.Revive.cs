// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.BossJoin;
using SSMP.Game.Client.Spectate;
using SSMP.Game.Settings;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// Reviving in a boss fight: the hero's own Bind, begun next to a downed player, gets them up instead of healing
/// (with the masks of the setting ReviveMasks). The script of the Bind is left as it is, with its price, its time and
/// its breaking off; only at its heal it is told to skip that, as it does itself for a Bind that may not heal, and the
/// server is asked to get the other one up. A Bind that is refused heals after all.
/// </summary>
internal partial class BossDeathManager {
    /// <summary>Reach beside and above the body, of the Bind and of the prompt over the body alike.</summary>
    private const float ReviveBeside = 3f, ReviveAbove = 1.5f;

    /// <summary>Who binds this far beside a body, out of reach, is told to stand closer, for this long.</summary>
    private const float ReviveNearly = 5f, CloserSeconds = 3f;

    /// <summary>What a Bind that gives masks in no direct way counts as (Beast crest).</summary>
    private const int PlainBindMasks = 3;

    private const float ReviveAnswerSeconds = 5f;

    /// <summary>The script's actions stay on the hero's object, so they ask for whoever is current.</summary>
    private static BossDeathManager? _reviver;

    private static PlayMakerFSM? _hookedBind;

    private PlayMakerFSM? _bindScript;
    private Hook? _witchCap;

    /// <summary>Whom the running Bind is for, and what its heals have added up to.</summary>
    private ushort? _reviving;

    private bool _reviveDecided;
    private int _reviveMasks;

    /// <summary>A request on its way: the masks to give back should it be refused, and until when.</summary>
    private (int Masks, float Until)? _reviveAsked;

    /// <summary>The masks that the downed local player gets up with, 0 while not revived.</summary>
    private int _revivedWith;

    /// <summary>The local player was revived: they are in the fight again, not somebody to offer the way into it.</summary>
    public Action? RevivedUp;

    /// <summary>The downed player that the last Bind was just too far from, while that is said.</summary>
    private (ushort Id, string Name, Transform Body, float Until)? _closer;

    private JoinPrompt? _revivePrompt;
    private bool _revivePromptBroken;

    private bool ReviveOn => _netClient.IsConnected && (ReviveInFightOn || _settings.GoDownEverywhere) && !IsSteel &&
                             !Arena.HuntFights.LocalIsHunter;

    private bool ReviveInFightOn => _settings.ReviveInBossFights && Mode == BossDeathMode.Downed;

    /// <summary>
    /// Who can be got up by a Bind: those who lie outside fights (of this room or not, the body decides), and in a
    /// running fight its downed where the world allows that.
    /// </summary>
    private List<ushort> Revivable() {
        var found = _settings.GoDownEverywhere
            ? _lyingOut.Where(p => p.Value == SceneUtil.GetCurrentSceneName()).Select(p => p.Key).ToList()
            : [];
        if (ReviveInFightOn && CurrentFight is { Phase: BossFightPhase.Running } fight) found.AddRange(fight.Downed);
        return found;
    }

    private void RegisterReviveHooks() {
        _reviver = this;
        try {
            var method = typeof(HeroController).GetMethod(
                nameof(HeroController.GetWitchHealCap), BindingFlags.Instance | BindingFlags.Public
            );
            _witchCap = new Hook(method, (Func<Func<HeroController, int>, HeroController, int>) OnWitchCap);
        } catch (Exception e) {
            Logger.Error($"Could not hook the Witch heal for reviving:\n{e}");
        }
    }

    private void DeregisterReviveHooks() {
        _reviver = null;
        _witchCap?.Dispose();
        _witchCap = null;
        _reviving = null;
        _reviveAsked = null;
        _closer = null;
        _lifting = null;
        ReviveLookRunner.Stop();
        ReviveRaise.CancelAll();
        HideRevivePrompt();
    }

    /// <summary>The Witch crest heals by what its Bind hits: nothing of that during a Bind for somebody else.</summary>
    private int OnWitchCap(Func<HeroController, int> orig, HeroController self) =>
        _reviving != null ? 0 : orig(self);

    /// <summary>The hero's object is made anew with every game that is loaded.</summary>
    private void UpdateReviveFsm() {
        var hero = HeroController.SilentInstance;
        if (hero == null || !ReviveOn || _bindScript != null) return;

        _bindScript = hero.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Bind");
        if (_bindScript == null || _bindScript == _hookedBind) return;

        _bindScript.InsertMethod("Bind Start", 0, () => _reviver?.OnBindStarts());
        _bindScript.InsertMethod("Heal", 0, () => _reviver?.OnBindHeals());
        _hookedBind = _bindScript;
    }

    /// <summary>
    /// The nearest downed player within reach, while the own player could get them up. One that another player is
    /// binding over already comes last.
    /// </summary>
    private (ushort Id, string Name, Transform Body)? ReviveTarget(HeroController hero, float beside = ReviveBeside) {
        if (!ReviveOn || IsDown || hero.cState.dead || hero.cState.isMaggoted || WorldSpectator.IsSpectating ||
            PlayerData.instance.IsAnyCursed) {
            return null;
        }

        var downed = Revivable();
        (ushort, string, Transform)? best = null;
        var bestTaken = true;
        var nearest = float.MaxValue;
        foreach (var id in downed) {
            if (!_playerData.TryGetValue(id, out var player) ||
                PlayerTargetRegistry.GetRemotePlayerObject(id) is not { activeInHierarchy: true } body) continue;

            var from = hero.transform.position - body.transform.position;
            if (Mathf.Abs(from.x) > beside || Mathf.Abs(from.y) > ReviveAbove) continue;

            var taken = IsBeingRevived(id, downed);
            if (best != null && (taken != bestTaken ? taken : from.sqrMagnitude >= nearest)) continue;

            bestTaken = taken;
            nearest = from.sqrMagnitude;
            best = (id, player.Username, body.transform);
        }

        return best;
    }

    /// <summary>
    /// Whether another player is binding over this body: as seen here, by their animation and by this being the body
    /// nearest to them.
    /// </summary>
    private bool IsBeingRevived(ushort bodyId, ICollection<ushort> downed) {
        foreach (var other in _playerData.Keys) {
            if (downed.Contains(other) ||
                PlayerTargetRegistry.GetRemotePlayerObject(other) is not { activeInHierarchy: true } player ||
                player.GetComponent<tk2dSpriteAnimator>() is not { Playing: true, CurrentClip.name: { } clip } ||
                !clip.StartsWith("BindCharge", StringComparison.Ordinal) &&
                !clip.StartsWith("Rage Bind", StringComparison.Ordinal)) continue;

            ushort? over = null;
            var nearest = float.MaxValue;
            foreach (var id in downed) {
                if (PlayerTargetRegistry.GetRemotePlayerObject(id) is not { activeInHierarchy: true } body) continue;

                var from = player.transform.position - body.transform.position;
                if (Mathf.Abs(from.x) > ReviveBeside || Mathf.Abs(from.y) > ReviveAbove ||
                    from.sqrMagnitude >= nearest) continue;

                nearest = from.sqrMagnitude;
                over = id;
            }

            if (over == bodyId) return true;
        }

        return false;
    }

    private void OnBindStarts() {
        try {
            _reviving = null;
            _reviveDecided = false;
            _reviveMasks = 0;
            _closer = null;
            var hero = HeroController.SilentInstance;
            if (hero == null) return;

            if (ReviveTarget(hero) is not { } target) {
                if (ReviveTarget(hero, ReviveNearly) is { } near) {
                    _closer = (near.Id, near.Name, near.Body, Time.unscaledTime + CloserSeconds);
                    TestEventLog.Log("revive_bind", ("step", "too_far"), ("player", near.Name));
                }

                return;
            }

            _reviving = target.Id;
            TestEventLog.Log("revive_bind", ("step", "start"), ("player", target.Name));
            BeginReviveShow(hero, target.Id, target.Body);
        } catch (Exception e) {
            Logger.Error($"Could not look for a player to revive:\n{e}");
        }
    }

    /// <summary>
    /// Once for every part of the Bind (Multibinder and some crests heal in several). The last one asks the server, so
    /// that a Bind that is broken off before gives nothing.
    /// </summary>
    private void OnBindHeals() {
        if (_reviving is not { } target || _bindScript == null) return;

        try {
            var variables = _bindScript.FsmVariables;
            if (!_reviveDecided) {
                // Somebody else got them up, or the fight is over: an ordinary Bind then
                if (!Revivable().Contains(target)) {
                    _reviving = null;
                    _lifting = null;
                    TestEventLog.Log("revive_bind", ("step", "normal"), ("reason", "not_downed"));
                    return;
                }

                _reviveDecided = true;
            }

            var skip = variables.FindFsmBool("Skip Heal");
            if (!skip.Value) _reviveMasks += variables.FindFsmInt("Heal Amount").Value;
            skip.Value = true;
            if (variables.FindFsmInt("Bind Amount").Value > 1) return;

            var masks = _reviveMasks > 0 ? _reviveMasks : PlainBindMasks;
            ReviveLookRunner.Heal();
            // Asked: what comes now is the server's word, not the Bind's
            if (_lifting is { } lifting) _lifting = lifting with { Asked = true };
            _reviving = null;
            _reviveAsked = (_reviveMasks, Time.unscaledTime + ReviveAnswerSeconds);
            _netClient.UpdateManager.AddBossDeathData(
                new BossDeathData {
                    Kind = BossDeathKind.Revive, Scene = SceneUtil.GetCurrentSceneName(), Target = target,
                    Health = (byte) Mathf.Clamp(masks, 1, 20)
                }
            );
            TestEventLog.Log("revive_bind", ("step", "asked"), ("masks", masks));
        } catch (Exception e) {
            _reviving = null;
            Logger.Error($"Could not revive with a Bind:\n{e}");
        }
    }

    private void OnReviveData(BossDeathData data) {
        if (data.Kind == BossDeathKind.Revive) {
            if (IsDown && data.Scene == _downScene) _revivedWith = data.Health;
            return;
        }

        if (_reviveAsked is not { } asked) return;

        _reviveAsked = null;
        TestEventLog.Log("revive_bind", ("step", data.Spectating ? "taken" : "refused"));
        if (data.Spectating) _lifting = null;
        else BreakReviveShow();
        var hero = HeroController.SilentInstance;
        if (data.Spectating || Time.unscaledTime > asked.Until || hero == null || hero.cState.dead || IsDown) return;

        // The heal that was held back, with what the crest makes of a Bind
        if (asked.Masks > 0) hero.AddHealth(asked.Masks);
        hero.BindCompleted();
    }

    /// <summary>
    /// "Revive NAME" with the button over the body, while there is silk for a Bind; after a Bind that was just too far
    /// away, that one has to stand closer.
    /// </summary>
    private void UpdateRevivePrompt() {
        try {
            UpdateReviveShow();
            var hero = HeroController.SilentInstance;
            var gameManager = global::GameManager.SilentInstance;
            if (hero == null || gameManager == null || gameManager.isPaused || _bindScript == null) {
                HideRevivePrompt();
                return;
            }

            // A Bind that is over or was broken off
            if (_bindScript.ActiveStateName == "Idle") _reviving = null;

            // No longer to be said once it is over, or they are up
            if (_closer is { } old && (Time.unscaledTime > old.Until || old.Body == null ||
                                       !Revivable().Contains(old.Id))) {
                _closer = null;
            }

            var target = _reviving != null || hero.cState.focusing ||
                         PlayerData.instance.silk < (_bindScript.FsmVariables.FindFsmInt("Silk Cost")?.Value ?? 9)
                ? null
                : ReviveTarget(hero);
            if (target == null && _closer == null) {
                HideRevivePrompt();
                return;
            }

            if (_revivePrompt == null && !_revivePromptBroken) {
                _revivePrompt = JoinPrompt.Create();
                _revivePromptBroken = _revivePrompt == null;
            }

            if (_revivePrompt == null) return;

            if (target is { } body) {
                _closer = null;
                _revivePrompt.Over = body.Body;
                _revivePrompt.Show("", Texts.Get("downed.revive", ("player", body.Name)), true, true, HeroActionButton.CAST);
            } else if (_closer is { } far) {
                _revivePrompt.Over = far.Body;
                _revivePrompt.Show("", Texts.Get("downed.stand_closer", ("player", far.Name)), false, true);
            }
        } catch (Exception e) {
            _revivePromptBroken = true;
            HideRevivePrompt();
            Logger.Error($"Could not show the revive prompt:\n{e}");
        }
    }

    private void HideRevivePrompt() {
        if (_revivePrompt != null) _revivePrompt.Hide(false);
    }
}
