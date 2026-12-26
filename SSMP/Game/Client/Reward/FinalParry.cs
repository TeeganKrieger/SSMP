// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using SSMP.Game.Client.BossDeath;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Reward;

/// <summary>
/// The parry that ends Phantom. Only the scene host runs the boss, so only they were asked for it. The others in the
/// room are asked as well and the first parry counts: a remote one is given to the boss of the scene host. The boss
/// keeps its own time limit, so nobody waits for a player who does not press.
/// </summary>
internal class FinalParry {
    private const string Scene = "Organ_01";
    private const string BossPath = "Boss Scene/Phantom";
    private const string ReadyState = "Parry Ready";

    /// <summary>Longest time the prompt stays without word from the scene host (their time runs slowed).</summary>
    private const float PromptSeconds = 8f;

    private readonly Func<bool> _isHost;
    private readonly Action<byte> _send;

    private PlayMakerFSM? _boss;
    private float _nextLookup;
    /// <summary>What the scene host last told the room, <c>null</c> before they said anything.</summary>
    private bool? _sentOpen;
    private float _openUntil;

    /// <param name="isHost">Whether this player is the scene host.</param>
    /// <param name="send">Send a <see cref="ArenaParryState"/> to the room.</param>
    public FinalParry(Func<bool> isHost, Action<byte> send) {
        _isHost = isHost;
        _send = send;
    }

    public void Clear() {
        if (_openUntil > 0f) Hide("left");

        _boss = null;
        _nextLookup = 0f;
        _sentOpen = null;
    }

    /// <summary>Called every frame.</summary>
    public void Tick() {
        if (SceneUtil.GetCurrentSceneName() != Scene) return;

        if (_isHost()) {
            var open = Boss()?.ActiveStateName == ReadyState;
            if (open == _sentOpen) return;

            // Also said once on becoming the scene host: a prompt the previous one asked for must not stay
            _sentOpen = open;
            _send((byte) (open ? ArenaParryState.Asked : ArenaParryState.Over));
            if (!open) Hide("over");
            return;
        }

        _sentOpen = null;
        if (_openUntil <= 0f) return;

        if (Time.unscaledTime > _openUntil) {
            Hide("timeout");
        } else if (!CanParry()) {
            Hide("cannot_parry");
        } else if (InputHandler.Instance.inputActions.QuickCast.WasPressed) {
            _send((byte) ArenaParryState.Parried);
            TestEventLog.Log("final_parry_pressed");
            Hide("pressed");
        }
    }

    public void OnData(ArenaParryState state) {
        if (_isHost()) {
            var boss = Boss();
            if (state != ArenaParryState.Parried || boss == null || boss.ActiveStateName != ReadyState) return;

            boss.SendEvent("PARRY");
            TestEventLog.Log("final_parry_remote", ("state", boss.ActiveStateName));
            return;
        }

        if (state != ArenaParryState.Asked || !CanParry()) {
            Hide("over");
            return;
        }

        _openUntil = Time.unscaledTime + PromptSeconds;
        // The game's own reminder, as the scene host gets it
        EventRegister.SendEvent("PARRY REMINDER");
        UiManager.InternalChatBox.AddMessage("Parry now with the Quick Cast button!");
        TestEventLog.Log("final_parry_prompt");
    }

    /// <summary>
    /// Take the reminder away with the game's own event for it. It only hides this reminder, and nothing if it is not
    /// shown.
    /// </summary>
    private void Hide(string reason) {
        if (_openUntil > 0f) TestEventLog.Log("final_parry_prompt_hidden", ("reason", reason));
        _openUntil = 0f;
        EventRegister.SendEvent("DID PARRY");
    }

    private static bool CanParry() {
        var hero = HeroController.SilentInstance;
        return hero != null && !hero.cState.dead && !BossDeathManager.IsHolding;
    }

    private PlayMakerFSM? Boss() {
        if (_boss != null && _boss.gameObject.activeInHierarchy) return _boss;
        if (Time.unscaledTime < _nextLookup) return null;

        _nextLookup = Time.unscaledTime + 1f;
        var boss = GameObject.Find(BossPath);
        _boss = boss == null ? null : PlayMakerFSM.FindFsmOnGameObject(boss, "Control");
        return _boss;
    }
}
