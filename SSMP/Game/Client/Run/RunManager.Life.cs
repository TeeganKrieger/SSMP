// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using SSMP.Animation;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.BossJoin;
using SSMP.Game.Client.Spectate;
using SSMP.Game.Client.Hunt;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;
using AnimationClip = SSMP.Animation.AnimationClip;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Run;

/// <summary>Dying, watching while Bound or Fallen, and waking again.</summary>
internal partial class RunManager {
    private enum Phase {
        Playing,
        /// <summary>Dead, on the way to watching.</summary>
        Dying,
        Watching,
        Waking
    }

    /// <summary>A report of a death that changed nothing is sent again after this long.</summary>
    private const float ResendSeconds = 5f;

    /// <summary>The longest wait for the room of the wake place.</summary>
    private const float WakeSeconds = 30f;

    /// <summary>How long a button is held to give up or to end the run.</summary>
    private const float HoldSeconds = 3f;

    /// <summary>How long the second hold counts after the first.</summary>
    private const float ConfirmSeconds = 10f;

    private Phase _phase = Phase.Playing;

    /// <summary>Counts the changes of the phase: a wait of an earlier one does nothing.</summary>
    private int _turn;

    private RunAction? _died;
    private float _resendAt;
    private bool _blackFallback;

    /// <summary>The number of revivals whose wake place the save was loaded with, or that has been woken from.</summary>
    private int _wakeLoaded = -1;

    private int _woke = -1;
    private float _wokeResendAt;

    /// <summary>Just revived: half the masks and no silk until the hero is up from the bench.</summary>
    private bool _wounded;

    private float _giveUpHeld, _endHeld, _giveUpArmed, _endArmed;

    private void Reset() {
        _turn++;
        _phase = Phase.Playing;
        _died = null;
        _wounded = false;
        _wakeLoaded = _woke = -1;
        _giveUpHeld = _endHeld = _giveUpArmed = _endArmed = 0f;
        HidePrompts();
        ResetCocoonState();
    }

    /// <summary>The own character died, the game's death did not run.</summary>
    private void OnDied(SteelDeathPlace place, string reason) {
        if (_phase is Phase.Dying or Phase.Watching) return;

        _turn++;
        _phase = Phase.Dying;
        _wounded = false;
        var pd = PlayerData.instance;
        // What the save has from here on: a Bound character with everything but its silk
        pd.permadeathMode = ModeFor(LifeState.Bound);
        pd.silk = 0;
        pd.silkParts = 0;
        pd.health = pd.CurrentMaxHealth;
        try {
            GameCameras.instance.silkSpool.RefreshSilk();
        } catch (Exception e) {
            Logger.Warn($"Could not redraw the silk spool: {e.Message}");
        }

        Save();
        _died = new RunAction {
            Kind = RunActionKind.Died, Scene = place.Scene, X = place.X, Y = place.Y, Area = place.Area
        };
        _resendAt = Time.unscaledTime + ResendSeconds;
        if (_netClient.IsConnected) {
            // As after a death of the game: the others see it, the server hands over hosting and counts the fight. After a
            // fight they have seen them go down or die already
            if (reason == BossDeathManager.DiedAtOnce) {
                _netClient.UpdateManager.UpdatePlayerAnimation(
                    AnimationClip.Death, 0, [(byte) HeroController.DeathTypes.Normal]
                );
            }

            _netClient.UpdateManager.SetDeath();
        }

        Send(_died);
        Died?.Invoke();
        TestEventLog.Log(
            "run_died", ("reason", reason), ("scene", place.Scene), ("x", place.X), ("y", place.Y), ("area", place.Area),
            ("geo", pd.geo), ("connected", _netClient.IsConnected)
        );
        if (_netClient.IsConnected) MonoBehaviourUtil.Instance.StartCoroutine(Watch(_turn));
    }

    private void UpdateLife() {
        if (_mine == null) return;

        var pd = PlayerData.instance;
        var mode = ModeFor(_mine.Life);
        if (pd.permadeathMode != mode) {
            pd.permadeathMode = mode;
            TestEventLog.Log("run_permadeath", ("mode", mode.ToString()));
            Save();
        }

        switch (_phase) {
            case Phase.Playing when _mine.Life != LifeState.Alive:
                // Down in a boss fight: the death modes report the death at its end
                if (_bossDeath.IsDown || !IsInRoom()) return;

                _turn++;
                _phase = Phase.Watching;
                TestEventLog.Log("run_watch", ("from", "state"), ("life", _mine.Life.ToString()));
                MonoBehaviourUtil.Instance.StartCoroutine(Watch(_turn));
                return;
            case Phase.Playing when _mine.Wake != null:
                if (_woke == _mine.Revivals) {
                    ResendWoke();
                } else if (_wakeLoaded == _mine.Revivals) {
                    if (IsInRoom()) Woken();
                } else if (!_mine.Wake.AtBody || IsInRoom()) {
                    // To a body the way goes from the room that the character was loaded in
                    StartWaking();
                }

                return;
            case Phase.Watching or Phase.Dying:
                if (_died != null && _mine.Life != LifeState.Alive) _died = null;
                // A wake place that was woken from already belongs to the revival before this death
                if (_mine is { Life: LifeState.Alive, Wake: not null } && _mine.Revivals != _woke) {
                    StartWaking();
                } else if (_died == null && _mine is { Life: LifeState.Alive, Wake: null }) {
                    // Brought back without a place to wake: the own bench, rather than watching for ever
                    StartWaking();
                } else if (_died != null && Time.unscaledTime >= _resendAt) {
                    _resendAt = Time.unscaledTime + ResendSeconds;
                    TestEventLog.Log("run_died_resent");
                    Send(_died);
                }

                return;
        }
    }

    /// <summary>Whether the game is in a room with a hero that has arrived there.</summary>
    private static bool IsInRoom() {
        var gameManager = global::GameManager.SilentInstance;
        var hero = HeroController.SilentInstance;
        return gameManager != null && hero != null && gameManager.GameState == GameState.PLAYING &&
               !gameManager.IsInSceneTransition && hero.isHeroInPosition &&
               !SceneUtil.IsNonGameplayScene(SceneUtil.GetCurrentSceneName()) &&
               (hero.acceptingInput || hero.cState.dead || PlayerData.instance.atBench);
    }

    /// <summary>Lay the hero away and watch the living.</summary>
    private IEnumerator Watch(int turn) {
        var gameManager = global::GameManager.instance;
        while (turn == _turn && (BossDeathManager.IsHolding || gameManager.IsInSceneTransition || gameManager.isPaused)) {
            yield return null;
        }

        var hero = HeroController.SilentInstance;
        if (turn != _turn || hero == null) yield break;

        // Picked a dead character: the hero stands (or sits) alive
        if (!hero.cState.dead) {
            PlayerData.instance.atBench = false;
            _bossDeath.LieAway(hero);
        }

        Fade(Color.black, 0.5f);
        yield return new WaitForSecondsRealtime(0.6f);
        if (turn != _turn) yield break;

        _phase = Phase.Watching;
        PlayerData.instance.disablePause = false;
        if (Spectator != null) {
            Spectator.Begin(Targets, OwnPlaces);
            // It does not start if it cannot keep the character safe
            _blackFallback = !Spectator.IsActive;
            TestEventLog.Log(
                "run_spectate", ("way", _blackFallback ? "black" : "spectator"), ("targets", Targets().Count)
            );
        } else {
            _blackFallback = true;
            TestEventLog.Log("run_spectate", ("way", "black"), ("targets", Targets().Count));
        }
    }

    /// <summary>Who may be watched: the players of the living characters.</summary>
    private IReadOnlyCollection<ushort> Targets() =>
        _status?.Characters
               .Where(c => c.Life == LifeState.Alive && c.Id != _mine?.Id && c.Player is { } id &&
                           _playerData.ContainsKey(id))
               .Select(c => c.Player!.Value)
               .ToList() ?? [];

    /// <summary>Cocoon and body count as one place if they are this close.</summary>
    private const float SamePlace = 3f;

    /// <summary>The own cocoon, while it lies, and the own body as more things to watch.</summary>
    private IReadOnlyList<WatchPlace> OwnPlaces() {
        var places = new List<WatchPlace>();
        if (_status is not { Over: false } || _mine?.Life != LifeState.Bound ||
            _status.Cocoons.FirstOrDefault(c => c.Character == _mine.Id) is not { } cocoon) return places;

        if (cocoon.Carrier == null) places.Add(new WatchPlace(cocoon.Scene, cocoon.X, cocoon.Y, "Your cocoon"));
        if (cocoon.BodyScene.Length > 0 && !places.Any(p => p.Scene == cocoon.BodyScene && Vector2.Distance(
                new Vector2(p.X, p.Y), new Vector2(cocoon.BodyX, cocoon.BodyY)
            ) < SamePlace)) {
            places.Add(new WatchPlace(cocoon.BodyScene, cocoon.BodyX, cocoon.BodyY, "Your body", 1));
        }

        return places;
    }

    private void StopWatching() {
        _blackFallback = false;
        if (Spectator is { IsActive: true }) Spectator.End(() => { });
    }

    /// <summary>Revived: wake at the wake place, a bench or where the body lay.</summary>
    private void StartWaking() {
        _turn++;
        _phase = Phase.Waking;
        _died = null;
        var turn = _turn;
        TestEventLog.Log(
            "run_wake", ("step", "start"), ("scene", _mine?.Wake?.Scene), ("marker", _mine?.Wake?.Marker),
            ("body", _mine?.Wake?.AtBody)
        );
        if (Spectator is not { IsActive: true }) {
            MonoBehaviourUtil.Instance.StartCoroutine(Wake(turn, false, Color.black));
        } else if (_mine?.Wake is { AtBody: true } body && SceneUtil.GetCurrentSceneName() == body.Scene) {
            MonoBehaviourUtil.Instance.StartCoroutine(WakeBehindWhite(turn));
        } else {
            EndWatching(turn, Color.black);
        }
    }

    private void EndWatching(int turn, Color veil) {
        void Then() {
            if (turn == _turn) MonoBehaviourUtil.Instance.StartCoroutine(Wake(turn, true, veil));
        }

        if (veil == Color.black) Spectator!.End(Then);
        else Spectator!.EndBehind(veil, Then);
    }

    /// <summary>The carrier's messages may come a moment after the word of the server.</summary>
    private const float SeenGrace = 0.4f;

    /// <summary>
    /// The body's room is watched: the server revives as the carrier starts the last bind. The watching goes on to see
    /// it, and the screen goes white with theirs; the waking is done behind that. Without a carrier who is seen to bind
    /// there is nothing to wait for.
    /// </summary>
    private IEnumerator WakeBehindWhite(int turn) {
        var asked = Time.unscaledTime;
        var white = asked + BindShow.WhiteAfterSendSeconds;
        bool Binding() => Time.unscaledTime - BindLook.LastSeenAt < SeenGrace || Time.unscaledTime < asked + SeenGrace;
        while (turn == _turn && Time.unscaledTime < white && Binding()) yield return null;
        if (turn != _turn) yield break;

        var seen = Time.unscaledTime >= white;
        TestEventLog.Log("run_wake", ("step", "white"), ("carrier_seen", seen), ("waited", Time.unscaledTime - asked));
        // Theirs stays for this long before it fades
        _showFrom = seen ? white + BindShow.WhiteSeconds : 0f;
        if (Spectator is { IsActive: true }) EndWatching(turn, Color.white);
        else MonoBehaviourUtil.Instance.StartCoroutine(Wake(turn, true, Color.black));
    }

    /// <summary>Not before this unscaled time is the screen cleared for who wakes behind white.</summary>
    private float _showFrom;

    private IEnumerator Wake(int turn, bool watched, Color veil) {
        _blackFallback = false;
        var black = veil == Color.black;
        Fade(veil, black ? 0.3f : 0f);
        var gameManager = global::GameManager.instance;
        if (black) yield return new WaitForSecondsRealtime(0.4f);
        while (turn == _turn && (gameManager.IsInSceneTransition || gameManager.isPaused)) yield return null;
        var hero = HeroController.SilentInstance;
        if (turn != _turn || hero == null || _mine == null) {
            // Whatever took the hero away, the next look at the state tries again
            if (turn == _turn) _phase = Phase.Watching;
            yield break;
        }

        var pd = PlayerData.instance;
        pd.permadeathMode = ModeFor(LifeState.Alive);
        if (_mine.Wake is { AtBody: true } body) {
            var lay = false;
            yield return _bossDeath.WakeAtBody(
                body.Scene, new Vector2(body.X!.Value, body.Y!.Value), watched, veil, veil == Color.white ? _showFrom : 0f, WakeSeconds, () => turn == _turn,
                () => {
                    lay = true;
                    GameCameras.instance.HUDIn();
                    // Saved all the same, but without the game's sign for it: she is being looked at
                    Woken(true);
                }
            );
            if (turn != _turn) yield break;

            if (lay) {
                _phase = Phase.Playing;
                TestEventLog.Log("run_wake", ("step", "arrived"), ("scene", SceneUtil.GetCurrentSceneName()));
                yield break;
            }

            // The room cannot be had: the own bench, rather than watching for ever
            TestEventLog.Log("run_wake", ("step", "body_failed"), ("scene", body.Scene));
            Fade(Color.black, 0.3f);
            while (turn == _turn && (gameManager.IsInSceneTransition || gameManager.isPaused)) yield return null;
            hero = HeroController.SilentInstance;
            if (turn != _turn || hero == null) yield break;
        }

        if (_mine.Wake is { AtBody: false } wake) ApplyWakePlace(pd, wake);
        // The hero stays flagged as dead: the game's respawn then draws masks and HUD anew, as after a death
        _bossDeath.RiseForRespawn(hero);
        hero.RegainControl();
        hero.StartAnimationControl();
        gameManager.ReadyForRespawn(false);

        var until = Time.unscaledTime + WakeSeconds;
        yield return new WaitForSecondsRealtime(0.5f);
        while (turn == _turn && Time.unscaledTime < until && (hero.cState.dead || !IsInRoom())) yield return null;
        if (turn != _turn) yield break;

        _phase = Phase.Playing;
        Fade(new Color(0f, 0f, 0f, 0f), 0.5f);
        GameCameras.instance.HUDIn();
        TestEventLog.Log(
            "run_wake", ("step", "arrived"), ("scene", SceneUtil.GetCurrentSceneName()), ("inTime", Time.unscaledTime < until)
        );
        Woken();
    }

    /// <summary>The wake place becomes the respawn point.</summary>
    private static void ApplyWakePlace(PlayerData pd, WakePlace wake) {
        pd.ResetTempRespawn();
        pd.respawnScene = wake.Scene;
        pd.respawnMarkerName = wake.Marker;
        pd.respawnType = wake.Type;
        pd.mapZone = (MapZone) wake.MapZone;
    }

    /// <summary>At the wake place: tell the server, and take the half of the masks.</summary>
    private void Woken(bool quietly = false) {
        _woke = _mine!.Revivals;
        _wounded = true;
        _quietWound = quietly;
        ApplyMasks();
        Wound();
        HealthDisplay.RefreshWhenBack();
        Send(new RunAction { Kind = RunActionKind.Woke });
        _wokeResendAt = Time.unscaledTime + ResendSeconds;
        TestEventLog.Log("run_woke", ("health", PlayerData.instance.health), ("max", PlayerData.instance.maxHealth));
        Save(quietly);
    }

    private void ResendWoke() {
        if (Time.unscaledTime < _wokeResendAt) return;

        _wokeResendAt = Time.unscaledTime + ResendSeconds;
        Send(new RunAction { Kind = RunActionKind.Woke });
    }

    /// <summary>
    /// The bench heals who sits down on it, and the respawn sits the hero down: the wound is taken again until they
    /// are up.
    /// </summary>
    private void UpdateWound() {
        if (!_wounded || _phase != Phase.Playing) return;

        Wound();
        var hero = HeroController.SilentInstance;
        if (PlayerData.instance.atBench || hero == null || !hero.acceptingInput) return;

        _wounded = false;
        TestEventLog.Log("run_wound", ("health", PlayerData.instance.health));
        Save(_quietWound);
    }

    private static void Wound() {
        var pd = PlayerData.instance;
        var half = RunRules.HalfMasks(pd.CurrentMaxHealth);
        if (pd.health <= half && pd.silk == 0 && pd.silkParts == 0) return;

        pd.health = System.Math.Min(pd.health, half);
        pd.silk = 0;
        pd.silkParts = 0;
        GameCameras.instance.silkSpool.RefreshSilk();
        EventRegister.SendEvent(EventRegisterEvents.HealthUpdate);
    }

    /// <summary>The game's count of the saves that show its sign: it only appears for the first.</summary>
    private static readonly System.Reflection.FieldInfo? SaveSignCount = typeof(global::GameManager).GetField(
        "saveIconShowCounter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
    );

    private bool _quietWound;

    private static void Save(bool quietly = false) {
        try {
            var gameManager = global::GameManager.instance;
            if (!quietly || SaveSignCount?.GetValue(gameManager) is not int count) {
                gameManager.SaveGame(_ => { });
                return;
            }

            // One more that is said to show it already, until the save is done
            SaveSignCount.SetValue(gameManager, count + 1);
            gameManager.SaveGame(
                _ => SaveSignCount.SetValue(gameManager, (int) SaveSignCount.GetValue(gameManager) - 1)
            );
        } catch (Exception e) {
            Logger.Warn($"Could not save during the run: {e.Message}");
        }
    }

    /// <summary>The player leaves: whoever is down dies, which the server cannot know otherwise.</summary>
    public void OnLeaving() {
        if (!Active || !_netClient.IsConnected || _bossDeath.PendingSteelDeath is not { } place) return;

        Send(new RunAction {
            Kind = RunActionKind.Died, Scene = place.Scene, X = place.X, Y = place.Y, Area = place.Area
        });
        TestEventLog.Log("run_died", ("reason", "quit_while_down"), ("scene", place.Scene));
    }

    public bool CanGiveUp => Active && _mine?.Life == LifeState.Bound && _status is { Over: false };

    // A match is ended from its own menu
    public bool CanEndRun => !Match && Active && _saveManager.IsHostingServer &&
                             _status is { Over: false, WaitingFor.Count: > 0 };

    public void GiveUp() {
        if (!CanGiveUp) return;

        TestEventLog.Log("run_give_up", ("step", "confirmed"));
        if (Match) HuntLink.Current.Send?.Invoke(new HuntAction { Kind = HuntActionKind.GiveUp });
        else Send(new RunAction { Kind = RunActionKind.GiveUp });
    }

    public void EndRun() {
        if (!CanEndRun) return;

        TestEventLog.Log("run_end_run", ("step", "confirmed"));
        Send(new RunAction { Kind = RunActionKind.EndRun });
    }

    /// <summary>
    /// While watching, holding a button gives up the own character, or ends a run that waits; twice, to be sure. Both are
    /// offered in the look of the game's button prompts.
    /// </summary>
    private void UpdateWatchInput() {
        var input = InputHandler.Instance == null ? null : InputHandler.Instance.inputActions;
        var gameManager = global::GameManager.SilentInstance;
        if (!Active || _phase != Phase.Watching || input == null || gameManager == null || gameManager.isPaused ||
            _status == null || _status.Over) {
            _giveUpHeld = _endHeld = 0f;
            HidePrompts();
            return;
        }

        // A black screen that something else lifted, without a spectator to show anything
        if (_blackFallback) {
            var hero = HeroController.SilentInstance;
            if (hero != null && hero.acceptingInput) hero.RelinquishControl();
            if (ScreenFaderUtils.GetColour().a < 0.99f) Fade(Color.black, 0.2f);
        }

        if (CanGiveUp && Held(input.DreamNail.IsPressed, ref _giveUpHeld, ref _giveUpArmed, "give_up")) GiveUp();
        if (CanEndRun && Held(input.Jump.IsPressed, ref _endHeld, ref _endArmed, "end_run")) EndRun();

        // The one below the other
        Offer(
            ref _giveUpPrompt, CanGiveUp, HeroActionButton.DREAM_NAIL,
            Time.unscaledTime <= _giveUpArmed ? "Hold again to give up for good" : "Give up", CanEndRun ? PromptStep : 0f
        );
        Offer(
            ref _endPrompt, CanEndRun, HeroActionButton.JUMP,
            Time.unscaledTime <= _endArmed ? "Hold again to end the run" : "End the run", 0f
        );
    }

    /// <summary>How far one prompt stands above the other, as part of the screen's height.</summary>
    private const float PromptStep = 0.09f;

    private JoinPrompt? _giveUpPrompt, _endPrompt;

    private static void Offer(ref JoinPrompt? prompt, bool wanted, HeroActionButton button, string text, float lift) {
        if (!wanted) {
            if (prompt != null) prompt.Hide(false);
            return;
        }

        if (prompt == null) prompt = JoinPrompt.Create();
        if (prompt == null) return;

        prompt.Lift = lift;
        prompt.WithoutHud = true;
        prompt.Show("Hold", text, true, true, button);
    }

    private void HidePrompts() {
        if (_giveUpPrompt != null) _giveUpPrompt.Hide(true);
        if (_endPrompt != null) _endPrompt.Hide(true);
    }

    /// <summary>Whether the second long press has just been done. A held button counts once.</summary>
    private static bool Held(bool pressed, ref float held, ref float armed, string what) {
        if (!pressed) {
            held = 0f;
            return false;
        }

        if (held < 0f) return false;

        held += Time.unscaledDeltaTime;
        if (held < HoldSeconds) return false;

        held = -1f;
        if (Time.unscaledTime > armed) {
            armed = Time.unscaledTime + ConfirmSeconds;
            TestEventLog.Log("run_" + what, ("step", "asked"));
            return false;
        }

        armed = 0f;
        return true;
    }

    private static void Fade(Color color, float seconds) {
        try {
            ScreenFaderUtils.Fade(ScreenFaderUtils.GetColour(), color, seconds);
        } catch (Exception e) {
            Logger.Warn($"Could not fade the screen: {e.Message}");
        }
    }
}
