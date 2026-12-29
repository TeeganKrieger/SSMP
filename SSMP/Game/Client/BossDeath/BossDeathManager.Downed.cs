// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using SSMP.Game.Client.Teleport;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// Downed instead of dead (docs/design/downed.md). The choice is made before <c>HeroController.Die</c> runs, so that
/// nothing of the death happens. The player lies down and watches; the server says whether anybody of the fight is
/// left. When it is lost the game's own death runs, when it is won they get up.
/// </summary>
internal partial class BossDeathManager {
    /// <summary>No answer of the server for this long: die, rather than lie there for good.</summary>
    private const float AnswerSeconds = 5f;

    /// <summary>Seconds after the win before a downed player gets up.</summary>
    private const float GetUpSeconds = 3f;

    /// <summary>The game's slow way up from the ground: like "Prostrate Rise", but resting on the knees for longer.</summary>
    private const string RiseClip = "Prostrate Rise Slow";

    /// <summary>Safe for this long after standing again.</summary>
    private const float ProtectedSeconds = 2f;

    /// <summary>Spared from what is left of a beaten boss for this long after standing again.</summary>
    private const float SparedSeconds = 10f;

    /// <summary>A lost connection is a death only when the player is still there after this long.</summary>
    private const float OfflineSeconds = 2f;

    /// <summary>A safe place further away than this is in another part of the room.</summary>
    private const float SafeSpotReach = 40f;

    private const int HeroLayer = 9;

    private static readonly MethodInfo? DieMethod = typeof(HeroController).GetMethod(
        "Die", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );

    private static readonly MethodInfo? InvulnerableMethod = typeof(HeroController).GetMethod(
        "StartInvulnerable", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );

    /// <summary>Puts the living values back into the player data; not null while down.</summary>
    private Action? _undoDeath;

    private bool _accepted;
    private bool _refused;
    private bool _dyingForReal;
    private string _downScene = "";
    private Vector3 _safeSpot;
    private string _safeScene = "";

    /// <summary>Whether the local player is down right now.</summary>
    public bool IsDown => _undoDeath != null && IsHolding;

    private IEnumerator? OnDeathBegins(HeroController hero, bool nonLethal, HeroController.DeathTypes deathType) {
        if (_dyingForReal) return null;
        // Down already, or dead in the run: nothing may kill twice
        if (IsDown || OutOfTheRun?.Invoke() == true) return Nothing();

        if (!ShouldGoDown(nonLethal)) {
            if (!RunTakes(nonLethal)) return null;

            MonoBehaviourUtil.Instance.StartCoroutine(DieForTheRun(hero, deathType));
            return Nothing();
        }

        // Not as the hero's coroutine: it must outlive whatever a room or an ending does with those
        MonoBehaviourUtil.Instance.StartCoroutine(GoDown(hero, nonLethal, deathType));
        return Nothing();
    }

    private static IEnumerator Nothing() {
        yield break;
    }

    private bool ShouldGoDown(bool nonLethal) {
        _outsideTry = false;
        try {
            var gameManager = global::GameManager.instance;
            // A hunter of Manhunt dies the game's way and comes back by the match's rules
            if (!_netClient.IsConnected || Mode != BossDeathMode.Downed && !EverywhereOn || gameManager == null ||
                Arena.HuntFights.LocalIsHunter) return false;

            var playerData = PlayerData.instance;
            var scene = SceneUtil.GetCurrentSceneName();
            // Every death in a memory is non-lethal. Red's is one way and is left alone
            var memory = gameManager.IsMemoryScene();
            var fight = CurrentFight;
            var others = _playerData.Values.Any(p => p.IsInLocalScene && !Arena.HuntFights.IsHunter(p.Id));
            string? why = null;
            if (Mode != BossDeathMode.Downed) why = "mode";
            else if (memory ? scene == "Memory_Red" : nonLethal) why = "non_lethal";
            // Steel Soul without a world of it (a player's own save) keeps the game's death
            else if (playerData == null || playerData.permadeathMode != PermadeathModes.Off && !IsSteel) why = "steel_soul";
            else if (!others) why = "alone";
            else if (fight is { Phase: BossFightPhase.Running, Participant: true, Alive.Count: > 0 }) why = null;
            else if (!memory && Time.unscaledTime - FirstBlowAt < FirstBlowSeconds) why = null;
            // The blow that kills can be the first one of the fight: the server knows better in a moment
            else if (memory || !_teleportManager.IsInBossFight) why = "no_boss_fight";

            // Outside a fight the rules of one do not apply, and the world's own setting says
            if (why != null && GoesDownEverywhere(nonLethal)) {
                _outsideTry = true;
                return true;
            }

            if (why != null) {
                TestEventLog.Log("downed_skipped", ("scene", scene), ("reason", why));
                TellFell(nonLethal);
            }

            return why == null;
        } catch (Exception e) {
            Logger.Error($"Could not decide about going down:\n{e}");
            return false;
        }
    }

    private IEnumerator GoDown(HeroController hero, bool nonLethal, HeroController.DeathTypes deathType) {
        var gameManager = global::GameManager.instance;
        var scene = SceneUtil.GetCurrentSceneName();
        var memory = gameManager.IsMemoryScene();
        // A death in a memory is the game's own, whatever the world
        var steel = !memory && IsSteel;
        _steelDown = null;
        _downScene = scene;
        _releaseRequest = null;
        _accepted = _refused = false;
        _outside = _gaveUp = false;
        _giveUpHeld = 0f;
        _revivedWith = 0;
        _raising = _lifted = false;
        _heldFrame = Time.frameCount;

        // Going down is for who can get up again: in Steel Soul only if the rule says so. A runner of a match with lives
        // is shown the game's death at once, whatever happens then
        var atOnce = !memory && (steel ? SteelGetsUp?.Invoke() != true : Arena.HuntFights.LocalIsRunner);
        var deathAt = hero.transform.position;
        _deathShown = false;

        _watchNow = _placed = false;
        _livingScene = "";
        _risenUntil = 0f;
        try {
            _watchSound.OnDie();
            _watchSound.Enter();
            Lie(hero);
            if (steel) _steelDown = CocoonPlace(hero);
            _undoDeath = steel ? DeathState.ApplyKept() : DeathState.Apply(hero, memory);
            gameManager.SaveGame(_ => { });
        } catch (Exception e) {
            Logger.Error($"Could not put the player down:\n{e}");
            _undoDeath ??= () => { };
            _refused = true;
        }

        SendDown(true);
        if (!_refused) {
            // Falls only with the slow fall: the death animation plays where the blow hit
            if (atOnce) _dropping = false;
            MonoBehaviourUtil.Instance.StartCoroutine(
                atOnce ? ShowDying(hero, scene, deathType, deathAt) : ShowGoingDown(hero, scene)
            );
        }
        TestEventLog.Log(
            "downed", ("scene", scene), ("x", hero.transform.position.x), ("y", hero.transform.position.y),
            ("memory", memory)
        );

        var start = Time.unscaledTime;
        var overAt = 0f;
        var loneAt = 0f;
        var offlineAt = 0f;
        var targetSeen = Time.unscaledTime;
        ushort? target = null;
        string? die = null;
        string? getUp = null;
        while (die == null && getUp == null) {
            _heldFrame = Time.frameCount;
            yield return null;

            // Got up already, before the way to the menu (see RiseBeforeLeaving)
            if (_undoDeath == null) break;
            // A quit keeps the death that is in the player data
            if (IsAtMenu()) break;
            if (EventHooks.IsReturningToMainMenu) {
                EndDisplay();
                continue;
            }

            try {
                _fights.TryGetValue(scene, out var fight);
                var here = SceneUtil.GetCurrentSceneName() == scene;
                if (_releaseRequest != null) die = _releaseRequest;
                else if (!_netClient.IsConnected) {
                    // Quitting disconnects first and leaves the scene a moment later: that is no death to play
                    if (offlineAt <= 0f) offlineAt = Time.unscaledTime;
                    else if (Time.unscaledTime - offlineAt > OfflineSeconds) {
                        if (IsBeaten(fight)) getUp = "disconnect_beaten";
                        else die = "disconnect";
                    }
                }
                // Lifted, she is let out of the threads first
                else if (_revivedWith > 0) getUp = _raising ? null : "revived";
                else if (_refused) die = "refused";
                else if (!_accepted) {
                    if (Mode != BossDeathMode.Downed && !_outsideTry) getUp = "mode_changed";
                    else if (Time.unscaledTime - start > AnswerSeconds) die = "no_answer";
                }
                // Outside a fight there is no win, no loss and no limit of time
                else if (_outside) {
                    if (!_settings.GoDownEverywhere) getUp = "mode_changed";
                    else if (!here) {
                        if (!SceneUtil.IsNonGameplayScene(SceneUtil.GetCurrentSceneName())) getUp = "scene_changed";
                    } else if (_gaveUp) die = "gave_up";
                }
                else if (Mode != BossDeathMode.Downed) getUp = "mode_changed";
                else if (fight?.Phase == BossFightPhase.Wiped) die = "wipe";
                // Taken elsewhere by an ending or the room's own way on: get up there
                else if (!here) {
                    if (!SceneUtil.IsNonGameplayScene(SceneUtil.GetCurrentSceneName())) getUp = "scene_changed";
                }
                else if (fight?.Phase == BossFightPhase.Running) {
                    overAt = 0f;
                    // With the boss beaten the server calls it won, whoever is left
                    if (fight.Alive.Count > 0 || fight.Beaten) loneAt = 0f;
                    else if (loneAt <= 0f) loneAt = Time.unscaledTime;
                    else if (Time.unscaledTime - loneAt > AnswerSeconds) die = "nobody_alive";
                } else if (KeepSpectating?.Invoke(scene, fight) != true) {
                    if (overAt <= 0f) overAt = Time.unscaledTime;
                    else if (Time.unscaledTime - overAt >= GetUpSeconds && !gameManager.isPaused &&
                             !gameManager.IsInSceneTransition) {
                        getUp = fight?.Phase == BossFightPhase.Won ? "fight_won" : "fight_over";
                    }
                }

                // Should the show have failed, watching starts all the same
                if (!_watchNow && Time.unscaledTime - start > (atOnce ? ShowLimit + MostDeathSeconds : ShowLimit)) {
                    EndShow();
                    _watchNow = true;
                }

                if (die == null && getUp == null && here) {
                    if (_raising && HeroController.SilentInstance is { } lifted) {
                        WatchSelf(gameManager, lifted);
                        targetSeen = Time.unscaledTime;
                    } else if (_watchNow && IsOutsideDown && UpInRoom().Count == 0 &&
                               HeroController.SilentInstance is { } own) {
                        // Nobody in the room to watch: the own body
                        WatchSelf(gameManager, own);
                        targetSeen = Time.unscaledTime;
                    } else if (_watchNow) {
                        Watch(scene, gameManager, ref target, ref targetSeen);
                    }
                }
            } catch (Exception e) {
                Logger.Error($"Lying down failed:\n{e}");
                die = "error";
            }
        }

        // The death animation is not cut off by a fight that ends during it
        while (atOnce && !_watchNow && !_refused && !IsAtMenu() && Time.unscaledTime - start < ShowLimit + MostDeathSeconds) {
            _heldFrame = Time.frameCount;
            yield return null;
        }

        // Ended another way while she hung in the threads
        if (_raising && HeroController.SilentInstance is { } held) ReviveRaise.Cancel(held.gameObject);
        SetText(null);
        EndDisplay();
        HideGiveUp();
        // Without the rule for it, a fight that ends leaves their cocoon
        var place = _steelDown;
        if (steel && getUp != null &&
            !(SteelGetsUp?.Invoke() == true && _fights.TryGetValue(scene, out var ended) && IsBeaten(ended))) {
            die = "cocoon_" + getUp;
            getUp = null;
        }

        // Up again: the camera comes back to the hero under a short black
        // Who was lifted has seen it all: no black, and no second way up
        var stands = getUp == "revived" && _lifted;
        if (!stands && getUp is "fight_won" or "fight_over" or "revived" && SceneUtil.GetCurrentSceneName() == _downScene &&
            !gameManager.IsInSceneTransition && !EventHooks.IsReturningToMainMenu) {
            _show++;
            TestEventLog.Log("downed_show", ("step", "black_before_rise"));
            Darken();
            for (var time = 0f; time < FadeSeconds; time += Time.unscaledDeltaTime) {
                _heldFrame = Time.frameCount;
                yield return null;
            }

            Place();
            // The server may have closed meanwhile and got the player up
            if (_undoDeath == null) {
                EndShow();
                yield break;
            }
        } else {
            EndShow();
        }

        _watchView.Restore();
        _watchSound.Drop();
        _heldFrame = -10;
        var undo = _undoDeath;
        _undoDeath = null;
        if (die == null && getUp == null) yield break;

        // Not while another load runs or the game is paused
        while (gameManager.IsInSceneTransition || die != null && gameManager.isPaused &&
               die != "return_command" && die != "disconnect") {
            _heldFrame = Time.frameCount;
            yield return null;
        }

        _heldFrame = -10;
        // The player quit meanwhile: the death stays in the data, and no death may run on the way to the menu
        while (EventHooks.IsReturningToMainMenu && !IsAtMenu()) yield return null;
        if (IsAtMenu()) {
            _dark = false;
            TestEventLog.Log("downed_left", ("reason", die ?? getUp));
            yield break;
        }

        _steelDown = null;
        // The dead of a run keep their lying values: nothing is put back
        if (!(steel && die != null)) undo?.Invoke();
        var body = HeroController.SilentInstance;
        if (body == null) {
            Lighten();
            yield break;
        }

        if (die != null && steel) {
            Lighten();
            TestEventLog.Log("downed_lost", ("scene", SceneUtil.GetCurrentSceneName()), ("reason", die));
            if (place != null) SteelDied?.Invoke(place, die);
        } else if (die != null) {
            Lighten();
            // Outside a fight nothing else tells the server that they lie no more: a bench can be in this room
            if (_outside) SendDown(false);
            Die(body, nonLethal, deathType, die);
        } else {
            yield return GetUp(body, getUp!, stands);
        }
    }

    private bool IsBeaten(BossDeathData? fight) =>
        _accepted && !_outside && fight != null && (fight.Beaten || fight.Phase == BossFightPhase.Won);

    /// <summary>
    /// The session is about to end by no doing of this player (the server closed, the connection is gone). With the
    /// boss beaten they are up: the living values go back into the player data before anything saves it on the way out.
    /// </summary>
    public void RiseBeforeLeaving() {
        // Somebody who is quitting already left by their own doing
        if (!IsDown || EventHooks.IsReturningToMainMenu || !_fights.TryGetValue(_downScene, out var fight) || !IsBeaten(fight)) return;
        if (_steelDown != null && SteelGetsUp?.Invoke() != true) return;

        try {
            ReviveRaise.CancelAll();
            EndShow();
            EndDisplay();
            var undo = _undoDeath;
            _undoDeath = null;
            undo?.Invoke();
            var hero = HeroController.SilentInstance;
            if (hero == null) return;

            Stand(hero);
            PlayerData.instance.health = 0;
            hero.AddHealth(1);
            hero.StartAnimationControl();
            hero.RegainControl();
            global::GameManager.instance.SaveGame(_ => { });
            TestEventLog.Log("got_up", ("scene", SceneUtil.GetCurrentSceneName()), ("reason", "server_lost_beaten"));
        } catch (Exception e) {
            Logger.Error($"Could not get up before leaving:\n{e}");
        }
    }

    /// <summary>Whether the game is in the menu or on its way through the scene between.</summary>
    private static bool IsAtMenu() => SceneUtil.GetCurrentSceneName() is "Menu_Title" or "Quit_To_Menu";

    /// <summary>The hero as the game leaves one that can do nothing, but seen and lying.</summary>
    private void Lie(HeroController hero) {
        hero.RelinquishControl();
        hero.StopAnimationControl();
        hero.CancelAttack();
        EventRegister.SendEvent(EventRegisterEvents.FsmCancel);
        hero.SetHeroParent(null);
        hero.cState.dead = true;
        hero.cState.recoiling = false;
        hero.cState.falling = false;
        hero.AffectedByGravity(false);
        var body = hero.GetComponent<Rigidbody2D>();
        body.linearVelocity = Vector2.zero;
        body.isKinematic = true;
        HeroBox.Inactive = true;
        hero.gameObject.layer = 2;
        PlayerData.instance.disablePause = false;
        _fightArea = Arena.ArenaSync.FightArea() ?? _arenaSync.ShutInArea();
        // Where to lie is decided now, the hero gets there with the show
        var below = GroundBelow(hero);
        _dropping = below != null;
        _lyingSpot = below ?? LyingSpot(hero);
        _lyingFloor = LastingGround.Floor(_lyingSpot, StandsWithin);
        _floorGoneSince = null;
        hero.GetComponent<MeshRenderer>().enabled = true;
    }

    private static void Stand(HeroController hero) {
        hero.cState.dead = false;
        // Hidden after the death animation
        hero.GetComponent<MeshRenderer>().enabled = true;
        hero.gameObject.layer = HeroLayer;
        HeroBox.Inactive = false;
        hero.GetComponent<Rigidbody2D>().isKinematic = false;
        hero.AffectedByGravity(true);
    }

    /// <summary>
    /// Put the camera where it belongs while the screen is still black. On the layer of a lying hero the arena's camera
    /// zone lost her, and it only notices her again with the next steps of the physics: placed before that, the camera
    /// would slide into the zone while the screen lights up.
    /// </summary>
    private static IEnumerator PlaceCamera(CameraController camera) {
        var end = Time.time + CameraSeconds;
        while (Time.time < end) {
            yield return new WaitForFixedUpdate();
            // Not "direct": that ignores the zone
            if (camera != null) camera.PositionToHeroInstant(false);
        }

        TestEventLog.Log(
            "downed_camera", ("zone", camera != null && camera.CurrentLockArea != null ? camera.CurrentLockArea.name : null),
            ("y", camera != null ? camera.transform.position.y : 0f)
        );
    }

    /// <summary>
    /// Begin the slow get-up of a hero who lies, for everything that lets one get up this way; the animation control is
    /// to be stopped.
    /// </summary>
    /// <returns>The seconds that it takes.</returns>
    internal static float StartRise(HeroController hero) {
        var animation = hero.GetComponent<HeroAnimationController>();
        animation.PlayClipForced(RiseClip);
        return Mathf.Max(0f, animation.GetClipDuration(RiseClip));
    }

    /// <summary>The game's own moment of not being hurt, with its blinking.</summary>
    internal static void Blink(HeroController hero, float seconds) => InvulnerableMethod?.Invoke(hero, [seconds]);

    private IEnumerator GetUp(HeroController hero, string reason, bool stands) {
        var gameManager = global::GameManager.instance;
        var camera = gameManager.cameraCtrl;
        var moved = SceneUtil.GetCurrentSceneName() != _downScene;
        var from = "";
        if (!moved) {
            var spot = StandingSpot(hero);
            hero.transform.position = spot.At;
            from = spot.From;
            // Or a hazard would put them back to where they were before they went down
            hero.SetHazardRespawn(RespawnAt(spot.At, "got_up"), hero.cState.facingRight);
        }

        Stand(hero);
        _deathShown = false;
        PlayerData.instance.health = 0;
        hero.AddHealth(reason == "revived" ? _revivedWith : 1);
        if (reason == "revived") RevivedUp?.Invoke();
        var animation = hero.GetComponent<HeroAnimationController>();
        var rising = moved || stands ? 0f : Mathf.Max(0f, animation.GetClipDuration(RiseClip));
        if (reason == "fight_won") {
            _sparedScene = SceneUtil.GetCurrentSceneName();
            _sparedUntil = Time.time + rising + SparedSeconds;
        }
        _risenScene = SceneUtil.GetCurrentSceneName();
        _risenUntil = Time.time + rising + SparedSeconds;
        InvulnerableMethod?.Invoke(hero, [rising + ProtectedSeconds + (_dark ? CameraSeconds : 0f)]);
        camera.StopFreeze(true);
        if (camera.CurrentLockArea != null) camera.SetMode(CameraController.CameraMode.LOCKED);
        gameManager.SaveGame(_ => { });
        SendDown(false);
        TestEventLog.Log(
            "got_up", ("scene", SceneUtil.GetCurrentSceneName()), ("reason", reason), ("spot", from), ("living_away", _livingAway),
            ("x", System.Math.Round(hero.transform.position.x, 1)), ("y", System.Math.Round(hero.transform.position.y, 1))
        );

        // A scene that was entered meanwhile has its own way in
        if (!moved) {
            if (_dark || stands) yield return PlaceCamera(camera);
            if (!stands) StartRise(hero);
            Lighten(rising * 0.5f);
            yield return new WaitForSeconds(rising);
        }

        Lighten();

        hero.StartAnimationControl();
        hero.RegainControl();
        hero.AcceptInput();
    }

    /// <summary>
    /// A boss's farewell show can still hit (Trobbio's last flash). Who got up after a win is not hurt by enemies and
    /// explosions in that room for a moment; spikes, acid and the like do, and so does a new fight there.
    /// </summary>
    private void OnTakeDamage(
        Action<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool> orig,
        HeroController self, GameObject go, CollisionSide side, int amount, HazardType hazard,
        DamagePropertyFlags flags, bool playWoundAudio
    ) {
        if (amount > 0 && (IsHuntSafe || Time.time < _unhurtUntil)) return;

        if (Time.time < _sparedUntil && amount > 0 && hazard is HazardType.ENEMY or HazardType.EXPLOSION &&
            SceneUtil.GetCurrentSceneName() == _sparedScene && CurrentFight is not { Phase: BossFightPhase.Running }) {
            // Contact asks every physics step: say it once a second
            if (Time.time >= _sparedSaid) {
                _sparedSaid = Time.time + 1f;
                TestEventLog.Log(
                    "after_win_spared", ("scene", _sparedScene), ("source", go == null ? "" : go.name),
                    ("hazard", hazard.ToString())
                );
            }

            return;
        }

        if (SparesRisen(self, go, amount, hazard)) return;

        orig(self, go!, side, amount, hazard, flags, playWoundAudio);
    }

    /// <summary>The fight is lost: the game's own death, with everything it costs.</summary>
    private void Die(HeroController hero, bool nonLethal, HeroController.DeathTypes deathType, string reason) {
        TestEventLog.Log("downed_lost", ("scene", SceneUtil.GetCurrentSceneName()), ("reason", reason));
        Stand(hero);
        PlayerData.instance.health = 0;
        _dyingForReal = true;
        try {
            hero.StartCoroutine((IEnumerator) DieMethod!.Invoke(hero, [nonLethal, deathType]));
        } catch (Exception e) {
            Logger.Error($"Could not run the death of a downed player:\n{e}");
        } finally {
            _dyingForReal = false;
        }
    }

    /// <summary>
    /// The ground straight below a hero in the air, null if she stands or if there is nothing to land on safely: no
    /// ground, or water, spikes and the like on the way.
    /// </summary>
    private static Vector3? GroundBelow(HeroController hero) {
        if (hero.cState.onGround || hero.cState.swimming || hero.cState.hazardDeath) return null;

        var at = hero.transform.position;
        var ground = hero.FindGroundPoint(at, true);
        if (at.y - ground.y < 0.1f) return null;
        // Falling in a way out of the room: lie beside it
        if (AtExit(hero, new Vector3(ground.x, ground.y, at.z))) return null;

        var middle = new Vector2(at.x, (at.y + ground.y) / 2f);
        // Down to a little below the feet: spikes can be level with the ground
        var size = new Vector2(1f, at.y - ground.y + 3f);
        foreach (var collider in Physics2D.OverlapBoxAll(middle, size, 0f)) {
            if (collider.GetComponentInParent<SurfaceWaterRegion>() != null) return null;
            if (collider.GetComponent<DamageHero>() is { } damage && damage != null &&
                damage.hazardType is not (HazardType.NON_HAZARD or HazardType.ENEMY or HazardType.EXPLOSION)) return null;
        }

        return new Vector3(at.x, ground.y, at.z);
    }

    /// <summary>Remember where the hero stood safely.</summary>
    private void NoteSafeSpot() {
        var hero = HeroController.SilentInstance;
        if (hero == null || !hero.cState.onGround || hero.cState.dead || hero.cState.hazardDeath ||
            hero.cState.hazardRespawning || hero.cState.recoiling || hero.cState.swimming ||
            hero.cState.transitioning || hero.transform.parent != null) {
            return;
        }

        _safeSpot = hero.transform.position;
        _safeScene = SceneUtil.GetCurrentSceneName();
    }

    private float _nextWaveReport;

    /// <summary>
    /// While somebody lies down, tell the server whether a wave enemy still lives: a dead boss alone does not say that
    /// nothing fights. The server takes it from the scene host only.
    /// </summary>
    private void ReportWave(BossDeathData fight) {
        if (fight.Downed.Count == 0 || Time.unscaledTime < _nextWaveReport) return;

        _nextWaveReport = Time.unscaledTime + 1f;
        _netClient.UpdateManager.AddBossDeathData(
            new BossDeathData {
                Kind = BossDeathKind.Wave, Scene = SceneUtil.GetCurrentSceneName(),
                Spectating = _arenaSync.HasLivingWaveEnemy
            }
        );
    }

    /// <summary>The game's object for its button prompts ("Bind"), and its size while they are hidden.</summary>
    private ControlReminder? _reminder;
    private Vector3? _reminderScale;

    /// <summary>
    /// Somebody who lies there can press none of the buttons the game reminds of. The reminder is only shrunk away, so
    /// that what the game shows or removes meanwhile stays its own business. The bind of a shared ending is shown.
    /// Prompts over things in the room go by themselves: the hero has no control.
    /// </summary>
    private void UpdatePrompts() {
        if (!IsDown && OutOfTheRun?.Invoke() != true) {
            ShowPrompts();
            return;
        }

        if (_reminder == null) {
            _reminder = Resources.FindObjectsOfTypeAll<ControlReminder>()
                                 .FirstOrDefault(r => r.gameObject.scene.IsValid());
            _reminderScale = null;
            if (_reminder == null) return;
        }

        var bossBind = ReminderList?.GetValue(_reminder) is IEnumerable shown &&
                       shown.OfType<ControlReminder.ConfigBase>()
                            .Any(c => c.AppearEvent?.StartsWith("BOSS BIND", StringComparison.Ordinal) == true);
        if (bossBind) {
            ShowPrompts();
        } else if (_reminderScale == null) {
            _reminderScale = _reminder.transform.localScale;
            _reminder.transform.localScale = Vector3.zero;
            TestEventLog.Log("downed_prompts", ("hidden", true));
        }
    }

    private void ShowPrompts() {
        if (_reminderScale is not { } scale) return;

        _reminderScale = null;
        if (_reminder == null) return;

        _reminder.transform.localScale = scale;
        TestEventLog.Log("downed_prompts", ("hidden", false));
    }

    private static readonly FieldInfo? ReminderList = typeof(ControlReminder).GetField(
        "currentReminders", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public
    );

    private void SendDown(bool down) {
        if (!_netClient.IsConnected) return;

        _netClient.UpdateManager.AddBossDeathData(
            new BossDeathData { Kind = BossDeathKind.Down, Scene = SceneUtil.GetCurrentSceneName(), Spectating = down }
        );
    }
}
