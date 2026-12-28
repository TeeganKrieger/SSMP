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

    /// <summary>A spawn whose place is known this long before is loaded ahead, with a countdown.</summary>
    private const double CountdownSeconds = 5;

    /// <summary>Seconds before the first number in which the way to the spawn starts: asking, then going black.</summary>
    private const double LeadSeconds = 2.5;

    /// <summary>A request to load ahead that the server has not agreed to within this long counts as refused.</summary>
    private const float AgreeSeconds = 2f;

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
    /// <summary>Keeps the hero unhurt from the decision of the match on.</summary>
    private GameObject? _shield;

    /// <summary>The player has said where to start, or that it does not matter.</summary>
    private bool _chosen;
    /// <summary>The server is asked to agree to a spawn, since when.</summary>
    private float _askedAt;
    /// <summary>On the way into the room of a spawn that is still to come, or there.</summary>
    private bool _preparing;
    private bool _ready;
    /// <summary>Whether that way started in time for the whole countdown.</summary>
    private bool _counting;

    private ushort? _attacker;
    private float _attackedAt;
    private string _cause = "";

    private EventHooksDeath? _deaths;
    private EventHooksDeath? _deathsBefore;

    private void ResetLife() {
        _turn++;
        _life = Life.Alive;
        Unshield();
        ResetSpawn();
        _watched = false;
        _spawnSince = _nextSpawn = 0f;
        _attacker = null;
        _cause = "";
        Release();
        Unblacken();
    }

    private void ResetSpawn() {
        _station = _stationScene = null;
        _chosen = _preparing = _ready = _counting = false;
        _askedAt = 0f;
        _link.SpawnVeil = false;
        _link.SpawnCountdown = null;
    }

    /// <summary>The match is decided: nothing happens to the hero any more.</summary>
    private void OnDecided() {
        if (!Active) return;

        var hero = HeroController.SilentInstance;
        if (hero != null && _shield == null) {
            _shield = hero.gameObject;
            HeroInvincibilitySource.Add((UnityEngine.Object) _shield);
        }

        _link.SpawnCountdown = null;
        TestEventLog.Log("hunt_decided", ("winner", _link.Status?.Decided?.Winner.ToString()));
    }

    private void Unshield() {
        if (_shield is not null) HeroInvincibilitySource.Remove((UnityEngine.Object) _shield);
        _shield = null;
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
        // A blow that was on its way when the match was decided
        if (Active && _link.IsDecided) {
            PlayerData.instance.health = PlayerData.instance.CurrentMaxHealth;
            return Nothing();
        }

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
        ResetSpawn();
        _link.ChosenFor = null;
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
            case Life.Arriving:
                if (_preparing && !_ready) Ahead(status, own);
                return;
        }
    }

    private void Wait(HuntStatus status, HuntPlayer own) {
        if (own.Role == HuntRole.Playing) {
            if (_ready) Reveal();
            else if (!_preparing) Arrive(Team == HuntTeam.Hunter ? _station : null);
            return;
        }

        if (status.Decided != null) return;
        if (Team == HuntTeam.Hunter && own.Role == HuntRole.Waiting && Ahead(status, own)) return;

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
        var choose = !own.FirstSpawn && !_chosen && status.Stations is { Count: > 0 } &&
                     Time.unscaledTime - _spawnSince < ChoiceSeconds;
        if (choose || Time.unscaledTime < _nextSpawn) return;

        _nextSpawn = Time.unscaledTime + 3f;
        Send(HuntActionKind.Spawn, _station);
    }

    /// <summary>
    /// A spawn whose place is known shortly before its time: the screen goes black, the room is loaded and the hero
    /// waits there, unseen by the others, for the countdown to end. True while that is under way.
    /// </summary>
    private bool Ahead(HuntStatus status, HuntPlayer own) {
        var left = own.SpawnAt - _link.Clock;
        if (_preparing || _ready) {
            _link.SpawnCountdown = _counting && left > 0 && status.Phase == HuntPhase.Running ? left : null;
            if (_ready) {
                Blacken();
                if (status.Phase == HuntPhase.Running && left <= 0 && Time.unscaledTime >= _nextSpawn) {
                    _nextSpawn = Time.unscaledTime + 3f;
                    Send(HuntActionKind.Spawn, _station);
                }
            }

            return true;
        }

        var known = own.FirstSpawn || _chosen || status.Stations is not { Count: > 0 };
        if (status.Phase != HuntPhase.Running || !known || left > CountdownSeconds + LeadSeconds ||
            left <= 0.5) return false;

        if (status.Prepared == (_station ?? "")) {
            Prepare(left);
            return true;
        }

        if (_askedAt <= 0f) {
            _askedAt = Time.unscaledTime;
            Send(HuntActionKind.Prepare, _station);
        } else if (_chosen && Time.unscaledTime - _askedAt > AgreeSeconds) {
            // The station has closed to hunters meanwhile: the choice is open again
            TestEventLog.Log("hunt_station_refused", ("station", _station));
            _station = _stationScene = null;
            _chosen = false;
            _link.ChosenFor = null;
            _askedAt = 0f;
        }

        return false;
    }

    private void Prepare(double left) {
        _preparing = true;
        // Not held on the way there
        _life = Life.Arriving;
        // A second of loading or a little more may pass before the first number: not less than that
        _counting = left > CountdownSeconds - 1.5;
        _link.SpawnVeil = true;
        var turn = ++_turn;
        var scene = _station != null ? _stationScene : null;
        TestEventLog.Log("hunt_preparing", ("station", _station), ("left", System.Math.Round(left, 1)));
        if (_spectator.IsActive) {
            _spectator.End(() => {
                if (turn == _turn) MonoBehaviourUtil.Instance.StartCoroutine(Arrival(turn, scene, true));
            });
        } else {
            MonoBehaviourUtil.Instance.StartCoroutine(Arrival(turn, scene, true));
        }
    }

    /// <summary>The server has let the hunter spawn who was waiting in their room.</summary>
    private void Reveal() {
        var counted = _counting;
        _life = Life.Alive;
        _watched = false;
        ResetSpawn();
        Release();
        if (counted) _link.SpawnsShown++;
        _black = true;
        Unblacken();
        GameCameras.instance.HUDIn();
        Run.HealthDisplay.RefreshWhenBack();
        Protect();
        TestEventLog.Log("hunt_spawned", ("way", "prepared"), ("scene", SceneUtil.GetCurrentSceneName()));
    }

    /// <summary>A spawn that was asked for, by the menu or by this part. False if its time has not come.</summary>
    private bool NoteSpawn(string? station) {
        _station = station;
        _stationScene = _link.Status?.Stations?.FirstOrDefault(s => s.Id == station)?.Scene;
        if (_link.Own is { } own && _link.Clock < own.SpawnAt - 0.5) {
            _chosen = true;
            _askedAt = 0f;
            return false;
        }

        _nextSpawn = Time.unscaledTime + 3f;
        return true;
    }

    /// <summary>Into the game again: at the chosen station, at the start, or for a runner at their bench.</summary>
    private void Arrive(string? station) {
        _life = Life.Arriving;
        _link.SpawnVeil = Team == HuntTeam.Hunter;
        var turn = ++_turn;
        // Kept since the choice: the server may have stopped listing the stations by now
        var scene = station != null ? _stationScene : null;
        if (_spectator.IsActive) {
            _spectator.End(() => {
                if (turn == _turn) MonoBehaviourUtil.Instance.StartCoroutine(Arrival(turn, scene, false));
            });
        } else {
            MonoBehaviourUtil.Instance.StartCoroutine(Arrival(turn, scene, false));
        }
    }

    private string? _stationScene;

    /// <param name="ahead">The time of the spawn is still to come: wait there, held and black.</param>
    private IEnumerator Arrival(int turn, string? stationScene, bool ahead) {
        var gameManager = global::GameManager.instance;
        var hero = HeroController.SilentInstance;
        var runner = Team == HuntTeam.Runner;
        // A hunter who is at the start already, never having left it, only has to open their eyes
        if (!runner && !_watched && stationScene == null && hero != null && !hero.cState.dead &&
            SceneUtil.GetCurrentSceneName() == StartScene) {
            if (ahead) {
                Arrived();
                yield break;
            }

            _life = Life.Alive;
            _link.SpawnVeil = false;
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
            if (turn == _turn) {
                _life = Life.Waiting;
                ResetSpawn();
            }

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

        if (ahead) {
            Arrived();
            yield break;
        }

        _life = Life.Alive;
        _link.SpawnVeil = false;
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

    /// <summary>In the room of a spawn that is still to come: held again until the server says so.</summary>
    private void Arrived() {
        _life = Life.Waiting;
        _ready = true;
        _watched = false;
        _black = false;
        Blacken();
        TestEventLog.Log("hunt_ready", ("scene", SceneUtil.GetCurrentSceneName()));
    }

    #endregion
}
