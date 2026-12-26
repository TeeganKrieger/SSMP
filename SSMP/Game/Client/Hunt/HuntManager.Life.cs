// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Animation;
using SSMP.Game.Client.Spectate;
using SSMP.Game.World;
using SSMP.Hooks;
using SSMP.Util;
using UnityEngine;
using AnimationClip = SSMP.Animation.AnimationClip;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Hunt;

using EventHooksDeath = System.Func<HeroController, bool, HeroController.DeathTypes, System.Collections.IEnumerator?>;

/// <summary>
/// Holding the hero, and for hunters and runners with lives: dying, waiting, watching and spawning. Runners who play by
/// Steel Soul die by <see cref="Run.RunManager"/>.
/// </summary>
internal partial class HuntManager {
    private enum Life {
        Alive,
        /// <summary>Died; the server has not said what follows.</summary>
        Dead,
        /// <summary>Before the first spawn, or after a death: watching or black.</summary>
        Waiting,
        /// <summary>On the way into the room of the spawn.</summary>
        Arriving
    }

    private const string StartScene = "Tut_01";
    private const string StartMarker = "Death Respawn Marker Init";

    /// <summary>Every room of a Bellway station has this way in.</summary>
    private const string StationGate = "door_fastTravelExit";

    /// <summary>A runner with a life left starts again this long after a death.</summary>
    private const float LivesSeconds = 5f;

    /// <summary>A hunter who chooses no station spawns at the start after this long.</summary>
    private const float ChoiceSeconds = 30f;

    private const float ResendSeconds = 5f;
    private const float ArriveSeconds = 30f;

    /// <summary>How long after a hit of a player a death counts as theirs.</summary>
    private const float KillSeconds = 10f;

    private Life _life = Life.Alive;
    private int _turn;
    private float _since;
    private float _resendAt;
    private float _spawnSince;
    private float _nextSpawn;
    private string? _station;
    private bool _black;

    private bool _held;
    private bool _wasRelinquished;
    /// <summary>Whether the hero was put away for watching and no spawn has brought it back since.</summary>
    private bool _watched;
    private GameObject? _invincible;

    private ushort? _attacker;
    private float _attackedAt;
    private string _cause = "";

    private EventHooksDeath? _deaths;
    private EventHooksDeath? _deathsBefore;

    private void ResetLife() {
        _turn++;
        _life = Life.Alive;
        _station = _stationScene = null;
        _watched = false;
        _spawnSince = _nextSpawn = 0f;
        _attacker = null;
        _cause = "";
        Release();
        Unblacken();
    }

    private static bool InRoom() {
        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        return gameManager != null && hero != null && gameManager.GameState == GameState.PLAYING &&
               !gameManager.IsInSceneTransition && hero.isHeroInPosition &&
               !SceneUtil.IsNonGameplayScene(SceneUtil.GetCurrentSceneName());
    }

    #region Holding

    /// <summary>Loading and pauses hold everybody; a hunter who has not spawned is held as well.</summary>
    private bool ShouldHold =>
        _link.Status is { Phase: HuntPhase.Loading or HuntPhase.Paused } ||
        _life == Life.Waiting && !_spectator.IsActive;

    private void HoldEveryFrame() {
        if (_life == Life.Arriving || _spectator.IsActive || !ShouldHold) {
            if (_held) Release();
            return;
        }

        var hero = HeroController.SilentInstance;
        // Only once the hero has arrived: taking control during the way into a room would leave it without
        if (hero == null || !_held && !InRoom()) return;

        if (!_held) {
            _held = true;
            _wasRelinquished = hero.controlReqlinquished;
            _invincible = hero.gameObject;
            HeroInvincibilitySource.Add((UnityEngine.Object) _invincible);
            TestEventLog.Log("hunt_held", ("phase", _link.Status?.Phase.ToString()), ("life", _life.ToString()));
        }

        // Given back by the game while held (the end of a wake-up): it is not to be taken along when releasing
        if (!hero.controlReqlinquished) _wasRelinquished = false;
        hero.IgnoreInput();
        hero.controlReqlinquished = true;
        hero.rb2d.linearVelocity = Vector2.zero;
        // The pause menu stays usable, the hero does not move in the air either
        hero.rb2d.simulated = false;
    }

    private void Release() {
        if (!_held) return;

        _held = false;
        if (_invincible is not null) HeroInvincibilitySource.Remove((UnityEngine.Object) _invincible);
        _invincible = null;
        var hero = HeroController.SilentInstance;
        if (hero == null) return;

        hero.rb2d.simulated = true;
        hero.controlReqlinquished = _wasRelinquished;
        if (!_wasRelinquished && !hero.cState.dead) {
            // Whoever had control stands; joining again can leave the flag of the bench behind
            PlayerData.instance.atBench = false;
            hero.AcceptInput();
        }

        Protect();
        TestEventLog.Log("hunt_released");
    }

    private void Blacken() {
        // Again if something else has lifted it
        if (_black && ScreenFaderUtils.GetColour().a > 0.99f) return;

        _black = true;
        Watching.Fade(Color.black, 0.3f);
    }

    private void Unblacken() {
        if (!_black) return;

        _black = false;
        Watching.Fade(new Color(0f, 0f, 0f, 0f), 0.5f);
    }

    #endregion

    #region Dying

    /// <summary>The death of a hunter, or of a runner with lives: the game's own never runs.</summary>
    private IEnumerator? OnDeath(HeroController hero, bool nonLethal, HeroController.DeathTypes type) {
        var gameManager = global::GameManager.instance;
        var own = Active && !nonLethal && !gameManager.IsMemoryScene() &&
                  (Team == HuntTeam.Hunter ||
                   Team == HuntTeam.Runner && !HuntRules.SteelRunners(_link.Rules));
        if (!own) return _deathsBefore?.Invoke(hero, nonLethal, type);

        if (_life == Life.Alive) MonoBehaviourUtil.Instance.StartCoroutine(Die(hero, type));
        return Nothing();
    }

    private static IEnumerator Nothing() {
        yield break;
    }

    private IEnumerator Die(HeroController hero, HeroController.DeathTypes type) {
        var turn = ++_turn;
        _life = Life.Dead;
        _since = Time.unscaledTime;
        _resendAt = Time.unscaledTime + ResendSeconds;
        _station = _stationScene = null;
        Release();
        // A runner's death is shown as the game shows it, unless that was done when the blow hit
        var shown = _bossDeath.TakeDeathShown();
        var animate = !shown && Team == HuntTeam.Runner;
        var deathAt = hero.transform.position;
        try {
            _bossDeath.LieAway(hero);
            if (shown) hero.GetComponent<MeshRenderer>().enabled = false;
            var pd = PlayerData.instance;
            // Nothing is lost, and whatever saves now has a living character
            pd.health = pd.CurrentMaxHealth;
            if (_netClient.IsConnected) {
                // The others have seen it already in a fight that was watched
                if (!shown) {
                    _netClient.UpdateManager.UpdatePlayerAnimation(
                        AnimationClip.Death, 0, [(byte) HeroController.DeathTypes.Normal]
                    );
                }

                _netClient.UpdateManager.SetDeath();
            }

            SendDeath();
        } catch (Exception e) {
            Logger.Error($"Could not lay down a dead player of the match:\n{e}");
        }

        if (animate) {
            var death = _bossDeath.PlayDeath(hero, type, deathAt, () => turn == _turn);
            while (death.MoveNext()) yield return death.Current;
        } else {
            yield return new WaitForSecondsRealtime(1.5f);
        }

        if (turn == _turn) Blacken();
    }

    /// <summary>Tell the server who or what it was, for the kill and the recap.</summary>
    private void SendDeath() {
        if (!Active) return;

        var by = Time.unscaledTime - _attackedAt <= KillSeconds ? _attacker : null;
        OnAction(new HuntAction {
            Kind = HuntActionKind.Died, By = by, What = by == null ? _cause : null,
            Scene = SceneUtil.GetCurrentSceneName(), Area = global::GameManager.instance.GetCurrentMapZone()
        });
        TestEventLog.Log("hunt_died", ("by", by), ("cause", _cause), ("team", Team.ToString()));
    }

    #endregion

    #region Waiting and spawning

    private IReadOnlyCollection<ushort> Targets() {
        var watched = Team;
        return _link.Status?.Players
                    .Where(p => p.Id != _link.OwnId && p.Team == watched && p.Role == HuntRole.Playing &&
                                _playerData.ContainsKey(p.Id))
                    .Select(p => p.Id)
                    .ToList() ?? [];
    }

    private void UpdateLife() {
        var status = _link.Status;
        var own = _link.Own;
        if (status == null || own == null || status.Phase == HuntPhase.Lobby) return;

        switch (_life) {
            case Life.Alive:
                // A hunter before the first spawn, or somebody who joins again while dead
                if (own.Role is HuntRole.Waiting or HuntRole.Out && InRoom()) {
                    if (Team == HuntTeam.Runner && HuntRules.SteelRunners(_link.Rules)) return;

                    _life = Life.Waiting;
                    _spawnSince = 0f;
                    TestEventLog.Log("hunt_waiting", ("spawnAt", own.SpawnAt), ("first", own.FirstSpawn));
                }

                return;
            case Life.Dead:
                if (own.Role is HuntRole.Waiting or HuntRole.Out) {
                    _life = Life.Waiting;
                    _spawnSince = 0f;
                } else if (Team == HuntTeam.Runner && own.Role == HuntRole.Playing &&
                           Time.unscaledTime - _since >= LivesSeconds) {
                    Arrive(null);
                } else if (Time.unscaledTime >= _resendAt && Team == HuntTeam.Hunter) {
                    _resendAt = Time.unscaledTime + ResendSeconds;
                    SendDeath();
                }

                return;
            case Life.Waiting:
                Wait(status, own);
                return;
        }
    }

    private void Wait(HuntStatus status, HuntPlayer own) {
        if (own.Role == HuntRole.Playing) {
            Arrive(Team == HuntTeam.Hunter ? _station : null);
            return;
        }

        // Before the first spawn there is nothing to see but the other hunters
        var early = Team == HuntTeam.Hunter && own is { Role: HuntRole.Waiting, FirstSpawn: true };
        if (_spectator.IsActive) {
            _black = false;
        } else if (!early || Targets().Count > 0) {
            TestEventLog.Log("hunt_watching", ("targets", Targets().Count));
            _watched = true;
            _spectator.Begin(Targets, blackWhenAlone: early);
            if (!_spectator.IsActive) Blacken();
        } else {
            Blacken();
        }

        // The countdown and the choice of a station are the menus' to show
        if (own.Role != HuntRole.Waiting || status.Phase != HuntPhase.Running || _link.Clock < own.SpawnAt) {
            _spawnSince = 0f;
            return;
        }

        if (_spawnSince <= 0f) _spawnSince = Time.unscaledTime;
        // The first spawn is at the start; later ones wait for a choice if there is one
        var choose = !own.FirstSpawn && status.Stations is { Count: > 0 } &&
                     Time.unscaledTime - _spawnSince < ChoiceSeconds;
        if (choose || Time.unscaledTime < _nextSpawn) return;

        _nextSpawn = Time.unscaledTime + 3f;
        Send(HuntActionKind.Spawn, _station);
    }

    /// <summary>A spawn that was asked for, by the menu or by this part.</summary>
    private void NoteSpawn(string? station) {
        _station = station;
        _stationScene = _link.Status?.Stations?.FirstOrDefault(s => s.Id == station)?.Scene;
        _nextSpawn = Time.unscaledTime + 3f;
    }

    /// <summary>Into the game again: at the chosen station, at the start, or for a runner at their bench.</summary>
    private void Arrive(string? station) {
        _life = Life.Arriving;
        var turn = ++_turn;
        // Kept since the choice: the server may have stopped listing the stations by now
        var scene = station != null ? _stationScene : null;
        if (_spectator.IsActive) {
            _spectator.End(() => {
                if (turn == _turn) MonoBehaviourUtil.Instance.StartCoroutine(Arrival(turn, scene));
            });
        } else {
            MonoBehaviourUtil.Instance.StartCoroutine(Arrival(turn, scene));
        }
    }

    private string? _stationScene;

    private IEnumerator Arrival(int turn, string? stationScene) {
        var gameManager = global::GameManager.instance;
        var hero = HeroController.SilentInstance;
        var runner = Team == HuntTeam.Runner;
        // A hunter who is at the start already, never having left it, only has to open their eyes
        if (!runner && !_watched && stationScene == null && hero != null && !hero.cState.dead &&
            SceneUtil.GetCurrentSceneName() == StartScene) {
            _life = Life.Alive;
            Release();
            Unblacken();
            Protect();
            TestEventLog.Log("hunt_spawned", ("way", "there"));
            yield break;
        }

        Blacken();
        yield return new WaitForSecondsRealtime(0.4f);
        while (turn == _turn && (gameManager.IsInSceneTransition || gameManager.isPaused)) yield return null;
        hero = HeroController.SilentInstance;
        if (turn != _turn || hero == null) {
            if (turn == _turn) _life = Life.Waiting;
            yield break;
        }

        Release();
        var pd = PlayerData.instance;
        _bossDeath.RiseForRespawn(hero);
        hero.rb2d.simulated = true;
        hero.RegainControl();
        hero.StartAnimationControl();
        if (stationScene != null) {
            hero.cState.dead = false;
            pd.health = pd.CurrentMaxHealth;
            gameManager.BeginSceneTransition(new global::GameManager.SceneLoadInfo {
                SceneName = stationScene,
                EntryGateName = StationGate,
                HeroLeaveDirection = GatePosition.unknown,
                PreventCameraFadeOut = false,
                WaitForSceneTransitionCameraFade = true,
                Visualization = global::GameManager.SceneLoadVisualizations.Default,
                AlwaysUnloadUnusedAssets = true
            });
        } else {
            if (!runner) {
                pd.ResetTempRespawn();
                pd.respawnScene = StartScene;
                pd.respawnMarkerName = StartMarker;
                pd.respawnType = 0;
            }

            // Still flagged as dead: the game's respawn heals and draws masks and HUD anew
            gameManager.ReadyForRespawn(false);
        }

        var until = Time.unscaledTime + ArriveSeconds;
        yield return new WaitForSecondsRealtime(0.5f);
        while (turn == _turn && Time.unscaledTime < until && (hero.cState.dead || !InRoom())) yield return null;
        if (turn != _turn) yield break;

        _life = Life.Alive;
        _watched = false;
        _black = true;
        Unblacken();
        GameCameras.instance.HUDIn();
        Run.HealthDisplay.RefreshWhenBack();
        Protect();
        TestEventLog.Log(
            "hunt_spawned", ("way", stationScene != null ? "station" : runner ? "bench" : "start"),
            ("scene", SceneUtil.GetCurrentSceneName()), ("inTime", Time.unscaledTime < until)
        );
    }

    #endregion
}
