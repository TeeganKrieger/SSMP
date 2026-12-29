// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Game.Client.BossJoin;
using SSMP.Game.Client.Hunt;
using SSMP.Game.Server.Hunt;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// Going down outside boss fights and gauntlets (setting GoDownEverywhere, docs/design/downed.md): when it is taken,
/// who lies where, the offer to give up, the chat line and the mark on the map. The lying itself is the same as in a
/// boss fight (BossDeathManager.Downed).
/// </summary>
internal partial class BossDeathManager {
    /// <summary>Seconds the button is held to give up.</summary>
    private const float GiveUpSeconds = 1.5f;

    /// <summary>Who lies outside a fight, and in which room, as the server has said.</summary>
    private readonly Dictionary<ushort, string> _lyingOut = new();

    /// <summary>How those who lay outside a fight ended: up, or dead or gone.</summary>
    private readonly Dictionary<ushort, bool> _outFate = new();

    private readonly Dictionary<ushort, uint> _outSequences = new();

    /// <summary>The own player went down with no fight known here; the server has the last word.</summary>
    private bool _outsideTry;

    /// <summary>The server has taken the own player as lying outside a fight.</summary>
    private bool _outside;

    private bool _gaveUp;
    private float _giveUpHeld;
    private JoinPrompt? _giveUpOffer;
    private bool _giveUpOfferBroken;

    private readonly Run.CocoonMap _downedMarks = new();

    private bool IsOutsideDown => IsDown && (_outside || _outsideTry && !_accepted);

    private bool EverywhereOn => _netClient.IsConnected && _settings.GoDownEverywhere;

    private void RegisterEverywhereHooks() {
        EventHooks.GameMapPositionCompassAndCorpse += OnDownedMapShown;
        EventHooks.GameMapCloseQuickMap += OnDownedMapClosed;
    }

    private void DeregisterEverywhereHooks() {
        EventHooks.GameMapPositionCompassAndCorpse -= OnDownedMapShown;
        EventHooks.GameMapCloseQuickMap -= OnDownedMapClosed;
        foreach (var id in _lyingOut.Keys) PlayerTargetRegistry.ClearRemotePlayerDead(id);
        _lyingOut.Clear();
        _outFate.Clear();
        _outSequences.Clear();
        _downedMarks.Clear();
        HideGiveUp();
    }

    /// <summary>Another player is known to be down, in a fight or outside one.</summary>
    private bool IsKnownDown(ushort id) =>
        _lyingOut.ContainsKey(id) ||
        _fights.Values.Any(f => f.Phase == BossFightPhase.Running && f.Downed.Contains(id));

    /// <summary>A boss fight or gauntlet in this room, as far as this game knows: its rules are the ones that count.</summary>
    private bool IsFightHere() =>
        CurrentFight is { Phase: BossFightPhase.Running } || _teleportManager.IsInBossFight ||
        _arenaSync.IsHeroInRunningArena || Time.unscaledTime - FirstBlowAt < FirstBlowSeconds;

    /// <summary>
    /// Whether this death outside a fight puts the player down. A death the game scripts (non-lethal) and every death
    /// in a memory stay the game's own, and so does Steel Soul and a match.
    /// </summary>
    private bool GoesDownEverywhere(bool nonLethal) {
        var gameManager = global::GameManager.instance;
        var playerData = PlayerData.instance;
        if (!EverywhereOn || gameManager == null || playerData == null || nonLethal || gameManager.IsMemoryScene() ||
            IsSteel || playerData.permadeathMode != PermadeathModes.Off || HuntLink.Current.InMatch) return false;

        return !IsFightHere() &&
               _playerData.Keys.Any(id => !Arena.HuntFights.IsHunter(id) && !IsKnownDown(id));
    }

    /// <summary>
    /// The own death is the game's own because nobody is left up: the server hears of it, so that who lies dies too.
    /// </summary>
    private void TellFell(bool nonLethal) {
        var gameManager = global::GameManager.instance;
        if (!EverywhereOn || nonLethal || gameManager == null || gameManager.IsMemoryScene() || _lyingOut.Count == 0 ||
            _playerData.Keys.Any(id => !IsKnownDown(id))) return;

        TestEventLog.Log("downed_fell_for_good", ("scene", SceneUtil.GetCurrentSceneName()));
        _netClient.UpdateManager.AddBossDeathData(
            new BossDeathData { Kind = BossDeathKind.Everywhere, Scene = SceneUtil.GetCurrentSceneName() }
        );
    }

    private void OnEverywhereData(BossDeathData data) {
        var id = data.Target;
        if (_outSequences.TryGetValue(id, out var known) && known > data.Sequence) return;

        _outSequences[id] = data.Sequence;
        // About the own player. Being taken out again needs no word here: a revive, a refusal or the setting say it
        if (data.Down) {
            if (data.Spectating && data.Scene == _downScene) _accepted = _outside = true;
            return;
        }

        if (!data.Spectating) {
            if (_lyingOut.Remove(id)) {
                _outFate[id] = data.Health > 0;
                PlayerTargetRegistry.ClearRemotePlayerDead(id);
            }

            return;
        }

        _outFate.Remove(id);
        var news = !_lyingOut.ContainsKey(id);
        _lyingOut[id] = data.Scene;
        PlayerTargetRegistry.MarkRemotePlayerDead(id);
        if (news) SayDown(id, data.Scene);
    }

    /// <summary>One line in the chat, so that somebody can come.</summary>
    private void SayDown(ushort id, string scene) {
        if (!_playerData.TryGetValue(id, out var player)) return;

        var area = "";
        try {
            var gameManager = global::GameManager.SilentInstance;
            if (gameManager != null && gameManager.gameMap != null) {
                area = HuntPlaces.ZoneName(gameManager.gameMap.GetMapZoneFromSceneName(scene).ToString());
            }
        } catch (Exception e) {
            Logger.Debug($"No area for {scene}: {e.Message}");
        }

        var line = area.Length > 0 ? Texts.Get("downed.player_down_in", ("player", player.Username), ("area", area)) : Texts.Get("downed.player_down", ("player", player.Username));
        UiManager.InternalChatBox.AddMessage(line);
        TestEventLog.Log("downed_told", ("text", line), ("scene", scene));
    }

    /// <summary>Who stands in this room, to be watched while lying outside a fight.</summary>
    private List<ushort> UpInRoom() => _playerData
        .Where(p => p.Value.IsInLocalScene && !Arena.HuntFights.IsHunter(p.Key) && !IsKnownDown(p.Key) &&
                    PlayerTargetRegistry.GetRemotePlayerObject(p.Key) is { activeInHierarchy: true })
        .Select(p => p.Key).OrderBy(id => id).ToList();

    /// <summary>A few times a second: those who lie are no target, and the own body stays on ground.</summary>
    private void UpdateOutside() {
        foreach (var id in _lyingOut.Keys.ToList()) {
            if (_playerData.ContainsKey(id)) PlayerTargetRegistry.MarkRemotePlayerDead(id);
            else _lyingOut.Remove(id);
        }

        if (IsDown && IsOutsideDown) KeepLyingOnGround();
    }

    /// <summary>"Hold [button] Give up", while lying outside a fight. Giving up is the game's own death.</summary>
    private void UpdateGiveUp() {
        try {
            var input = InputHandler.Instance == null ? null : InputHandler.Instance.inputActions;
            var gameManager = global::GameManager.SilentInstance;
            if (!IsDown || !_outside || _raising || _revivedWith > 0 || input == null || gameManager == null ||
                gameManager.isPaused || UiManager.InternalChatBox.IsOpen) {
                _giveUpHeld = 0f;
                HideGiveUp();
                return;
            }

            // Only a press that began while lying counts, not a button held as the blow hit
            if (input.DreamNail.WasPressed) _giveUpHeld = Time.unscaledDeltaTime;
            else if (!input.DreamNail.IsPressed) _giveUpHeld = 0f;
            else if (_giveUpHeld > 0f) _giveUpHeld += Time.unscaledDeltaTime;

            if (_giveUpHeld >= GiveUpSeconds && !_gaveUp) {
                _gaveUp = true;
                TestEventLog.Log("downed_give_up", ("scene", SceneUtil.GetCurrentSceneName()));
            }

            if (_giveUpOffer == null && !_giveUpOfferBroken) {
                _giveUpOffer = JoinPrompt.Create();
                _giveUpOfferBroken = _giveUpOffer == null;
            }

            if (_giveUpOffer == null) return;

            _giveUpOffer.WithoutHud = true;
            _giveUpOffer.Show(Texts.Get("downed.hold"), Texts.Get("downed.give_up"), true, true, HeroActionButton.DREAM_NAIL);
        } catch (Exception e) {
            _giveUpOfferBroken = true;
            HideGiveUp();
            Logger.Error($"Could not offer to give up:\n{e}");
        }
    }

    private void HideGiveUp() {
        if (_giveUpOffer != null) _giveUpOffer.Hide(false);
    }

    /// <summary>The mark of who lies: at their place in this room, else in the middle of theirs.</summary>
    private void OnDownedMapShown(GameMap map) {
        if (_lyingOut.Count == 0 || map.compassIcon == null) {
            _downedMarks.Clear();
            return;
        }

        var places = _lyingOut.Select(p => {
            var body = PlayerTargetRegistry.GetRemotePlayerObject(p.Key);
            var at = body == null ? Vector3.zero : body.transform.position;
            return (p.Value, at.x, at.y);
        }).ToList();
        _downedMarks.Clear();
        _downedMarks.Add(map, places, map.compassIcon.gameObject, new Color(1f, 0.55f, 0.55f));
    }

    private void OnDownedMapClosed(GameMap map) => _downedMarks.Clear();
}
