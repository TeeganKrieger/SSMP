// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using GlobalEnums;
using SSMP.Game.Client.Hunt;
using SSMP.Game.World;
using SSMP.Ui.World;
using SSMP.Util;
using UnityEngine;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using T = SSMP.Ui.Hunt.HuntUiTexts;
using W = SSMP.Ui.World.WorldWidgets;

namespace SSMP.Ui.Hunt;

/// <summary>
/// The show of a Manhunt match over everything else: the black screen of the start with the own team and the countdown,
/// the black and the countdown of a hunter's spawn, and the end with its slow motion. It runs on real time.
/// </summary>
internal class HuntShow {
    /// <summary>Over the lobby, the cover of a way back and the game's loading screens.</summary>
    private const int Order = 30001;

    private const float SlowScale = 0.25f;
    private const float SlowIn = 0.3f;
    private const float SlowSeconds = 2.5f;
    private const float ResultAt = 1f;
    private const float FadeAt = 4f;
    private const float FadeSeconds = 1f;

    /// <summary>Whatever goes wrong, the screen does not stay black for longer than this.</summary>
    private const float LimitSeconds = 120f;

    private const float EndLimitSeconds = 40f;
    private const float QuietLineSeconds = 3f;

    private GameObject? _root;
    private Canvas? _canvas;
    private bool _under;
    private Image? _black;
    private Text? _top;
    private Text? _sub;
    private Text? _number;
    private Text? _bottom;

    private float _alpha;
    private float _target;
    private float _seconds = 0.5f;
    private float _blackSince;

    /// <summary>No state of the session has been seen yet: one that says a match runs is a late join.</summary>
    private bool _fresh = true;

    private bool _start;
    private bool _counted;
    private bool _late;
    private float _lateLiftAt;
    private bool _spawn;
    private int _spawnsShown;
    /// <summary>When the countdown of the own spawn ends, in this game's own time.</summary>
    private float _spawnAt;

    private int _lastNumber = -1;
    private HuntPhase _phase;
    private bool _inMatch;

    private float _endAt = -1f;
    private int _endMatch = -1;
    private bool _quiet;
    private bool _sounded;
    private HuntDecision? _decision;
    private HuntTeam _endTeam;
    private int _goal;
    private global::TimeManager.TimeControlInstance? _slow;

    /// <summary>What is on show, for tools.</summary>
    public string State => _root == null || !_root.activeSelf
        ? "nothing"
        : string.Join("|", _top!.text, _sub!.text, _number!.text, _bottom!.text, _alpha.ToString("0.#"));

    /// <summary>Whether the show is black: the menus under it need not be hidden by anything else.</summary>
    public bool IsBlack => _alpha >= 0.99f;

    /// <summary>The session is over. The end of a match goes on only while it leads through a join of its own.</summary>
    /// <param name="rejoining">The match's own way back is up; anything else ended the session.</param>
    public void OnDisconnected(bool rejoining) {
        if (!rejoining && _endAt >= 0f) {
            _endAt = -1f;
            TestEventLog.Log("hunt_show", ("what", "end_dropped"));
        }

        _fresh = true;
        _inMatch = false;
        _start = _late = _spawn = false;
        StopSlow();
        if (_endAt < 0f) Drop();
    }

    /// <param name="coverUp">The screen of the way back is up, which has things to say and to ask.</param>
    /// <param name="coverAsks">It asks something, or says why the way ended.</param>
    /// <param name="lobbyOpen">The lobby or recap is on show.</param>
    public void Update(HuntLink? link, bool coverUp, bool coverAsks, bool lobbyOpen) {
        try {
            var top = "";
            var sub = "";
            var number = "";
            var bottom = "";
            var topColor = W.Gold;
            _target = 0f;
            var status = link?.Status;
            var game = global::GameManager.SilentInstance;
            var hero = HeroController.SilentInstance;
            var ready = game != null && hero != null && game.GameState == GameState.PLAYING &&
                        !game.IsInSceneTransition && hero.isHeroInPosition &&
                        !SceneUtil.IsNonGameplayScene(SceneUtil.GetCurrentSceneName());
            var team = link?.OwnTeam ?? HuntTeam.None;

            if (status != null) {
                Follow(link!, status, team, ref top, ref sub, ref number, ref bottom, ref topColor, ready, coverUp);
            }

            if (_endAt >= 0f) {
                top = sub = number = bottom = "";
                End(ref top, ref sub, ref bottom, ref topColor, coverAsks, lobbyOpen);
            }

            if (_target > 0f && _alpha <= 0f) _blackSince = Time.unscaledTime;
            // The end of this has its own limit
            if (_endAt < 0f && _target > 0f && Time.unscaledTime - _blackSince > LimitSeconds) {
                _start = _late = _spawn = false;
                _target = 0f;
            }

            _alpha = Mathf.MoveTowards(_alpha, _target, Time.unscaledDeltaTime / _seconds);
            // Under the game's own pause menu the black stays, without the words
            var menu = game != null && game.GameState == GameState.PAUSED;
            Draw(menu, top, sub, number, bottom, topColor);
        } catch (Exception e) {
            Logger.Error($"The show of the match failed:\n{e}");
            _endAt = -1f;
            _start = _late = _spawn = false;
            StopSlow();
            Drop();
        }
    }

    private void Follow(
        HuntLink link, HuntStatus status, HuntTeam team, ref string top, ref string sub, ref string number,
        ref string bottom, ref Color topColor, bool ready, bool coverUp
    ) {
        var phase = status.Phase;
        var before = _phase;
        var was = _inMatch;
        _phase = phase;
        _inMatch = phase != HuntPhase.Lobby;
        if (link.Own == null) return;

        var fresh = _fresh;
        _fresh = false;
        if (status.Decided is { } decision && _endMatch != status.Match) BeginEnd(status, decision, team);
        else if (was && phase == HuntPhase.Lobby && _endMatch != status.Match) BeginEnd(status, null, team);
        if (_endAt >= 0f) {
            // The next match takes over from an end that still stands
            if (phase != HuntPhase.Loading) return;

            _endAt = -1f;
            StopSlow();
        }

        if (phase == HuntPhase.Lobby) {
            _start = _late = _spawn = false;
            _endMatch = -1;
            return;
        }

        // Found in the background while the match runs, also for who only watches
        HuntStings.Prepare();
        if (team == HuntTeam.None) return;

        HuntTicks.Prepare();
        if (phase == HuntPhase.Loading) {
            if (!_start) {
                _start = true;
                _counted = false;
                _lastNumber = -1;
                TestEventLog.Log("hunt_show", ("what", "curtain"));
            }

            _late = false;
            Black(0.6f);
            if (link.StartLeft is { } left) {
                TeamText(status, team, ref top, ref sub, ref topColor);
                if (left <= 5.0 && left > 0.0) {
                    var n = (int) System.Math.Ceiling(left);
                    number = n.ToString();
                    _counted = true;
                    Tick(n);
                } else if (left <= 0.0) {
                    Gone();
                }
            } else if (Time.unscaledTime - _blackSince >= QuietLineSeconds) {
                bottom = ready ? T.WaitingOthers : T.LoadingLine;
            }

            return;
        }

        if (phase == HuntPhase.Paused) {
            _start = _late = false;
            if (status.ResumeIn != null && link.ResumeLeft is { } resume && resume <= 5.0 && resume > 0.0) {
                Tick((int) System.Math.Ceiling(resume));
            }

            return;
        }

        // Running
        if (before == HuntPhase.Paused && _lastNumber > 0) Gone();
        if (_start) {
            if (_counted) Gone();
            if (team == HuntTeam.Hunter || ready && _counted) {
                // A hunter stays black by the game's own fader until their spawn
                _start = false;
                _seconds = 0.5f;
                TestEventLog.Log("hunt_show", ("what", "start"), ("team", team.ToString()));
            } else if (ready) {
                _start = false;
                _late = true;
                _lateLiftAt = 0f;
            } else {
                Black(0.5f);
                bottom = T.LoadingLine;
                return;
            }
        }

        if (fresh && !_late) {
            _late = true;
            _lateLiftAt = 0f;
            TestEventLog.Log("hunt_show", ("what", "late"), ("team", team.ToString()));
        }

        if (_late && !coverUp) {
            if (ready && _lateLiftAt <= 0f) _lateLiftAt = Time.unscaledTime + 0.5f;
            if (_lateLiftAt <= 0f || Time.unscaledTime < _lateLiftAt) {
                // At once: the game's own fader is black here anyway
                Black(0.05f);
                TeamText(status, team, ref top, ref sub, ref topColor);
            } else {
                _seconds = 1.5f;
                if (_alpha > 0f) TeamText(status, team, ref top, ref sub, ref topColor);
                else _late = false;
            }
        }

        if (link.SpawnVeil) {
            _spawn = true;
            Black(0.5f);
            if (link.SpawnCountdown is { } time && time > 0.0 && time <= 5.0 && IsBlack) {
                // Counted by this game's own time: a new word of the match's clock does not hurry or drop a number
                var at = Time.unscaledTime + (float) time;
                if (_spawnAt <= 0f) {
                    // The room still loading may make the first number late: it stays its whole second anyway
                    var whole = (float) System.Math.Ceiling(time);
                    _spawnAt = whole - time < 0.5f ? Time.unscaledTime + whole : at;
                } else if (Mathf.Abs(at - _spawnAt) > 1f) {
                    _spawnAt = at;
                }

                var n = (int) System.Math.Ceiling(_spawnAt - Time.unscaledTime);
                if (n > 0) {
                    number = n.ToString();
                    Tick(n);
                }
            }
        } else if (_spawn) {
            _spawn = false;
            _spawnAt = 0f;
            _seconds = 0.5f;
            _lastNumber = -1;
        }

        if (link.SpawnsShown != _spawnsShown) {
            _spawnsShown = link.SpawnsShown;
            HuntTicks.Go();
        }
    }

    private void Black(float seconds) {
        _target = 1f;
        _seconds = seconds;
    }

    private void Tick(int number) {
        if (number == _lastNumber) return;

        _lastNumber = number;
        HuntTicks.Number(number);
        TestEventLog.Log("hunt_show", ("what", "number"), ("number", number));
    }

    /// <summary>The sound of the end of the countdown that was heard, once.</summary>
    private void Gone() {
        if (_lastNumber <= 0) return;

        _lastNumber = -1;
        HuntTicks.Go();
    }

    private static void TeamText(HuntStatus status, HuntTeam team, ref string top, ref string sub, ref Color color) {
        top = team == HuntTeam.Runner ? T.RunnerTeam : T.HunterTeam;
        sub = team == HuntTeam.Runner ? HuntTexts.Goal(status.Rules) : T.HunterGoal;
        color = HuntUi.ColorOf(team);
    }

    #region End

    private void BeginEnd(HuntStatus status, HuntDecision? decision, HuntTeam team) {
        _endMatch = status.Match;
        _endAt = Time.unscaledTime;
        _quiet = decision == null || decision.End is HuntEnd.Aborted or HuntEnd.TeamGone;
        _decision = decision;
        _sounded = false;
        _endTeam = team;
        _goal = status.Rules.HuntGoal;
        _start = _late = _spawn = false;
        _lastNumber = -1;
        TestEventLog.Log("hunt_show", ("what", "end"), ("quiet", _quiet), ("team", team.ToString()));
    }

    private void End(
        ref string top, ref string sub, ref string bottom, ref Color topColor, bool coverAsks, bool lobbyOpen
    ) {
        var time = Time.unscaledTime - _endAt;
        var fadeAt = _quiet ? 0f : FadeAt;
        Slow(time);
        if (coverAsks || time > EndLimitSeconds) {
            _endAt = -1f;
            StopSlow();
            _alpha = _target = 0f;
            return;
        }

        // The recap is there: it fades in
        if (lobbyOpen && time >= fadeAt + FadeSeconds) {
            _endAt = -1f;
            StopSlow();
            _seconds = 0.6f;
            TestEventLog.Log("hunt_show", ("what", "recap"));
            return;
        }

        if (time >= fadeAt) Black(_quiet ? 0.5f : FadeSeconds);
        else _target = _alpha;

        // The way to the recap takes a while: a match ended early says so on the black that something goes on
        if (_quiet && IsBlack && time >= QuietLineSeconds) bottom = T.LoadingLine;
        // The result stays on the black until the recap is there
        if (_quiet || _decision == null || time < ResultAt) return;

        var won = _decision.Winner == _endTeam;
        top = _endTeam == HuntTeam.None
            ? _decision.Winner == HuntTeam.Runner ? T.RunnersWin : T.HuntersWin
            : won ? T.Victory : T.Defeat;
        sub = T.Reason(_decision, _goal);
        topColor = _endTeam == HuntTeam.None ? HuntUi.ColorOf(_decision.Winner) : won ? W.Gold : W.Plain;
        if (_sounded) return;

        // With the large text; who watches without a side hears the sound of the winners
        _sounded = true;
        HuntStings.Play(_endTeam == HuntTeam.None || won);
    }

    private void Slow(float time) {
        if (_quiet || time >= SlowSeconds) {
            StopSlow();
            return;
        }

        _slow ??= new global::TimeManager.TimeControlInstance(
            1f, global::TimeManager.TimeControlInstance.Type.Multiplicative
        );
        var part = time < SlowIn ? time / SlowIn : Mathf.Min(1f, (SlowSeconds - time) / 0.2f);
        _slow.TimeScale = Mathf.Lerp(1f, SlowScale, part);
    }

    private void StopSlow() {
        if (_slow == null) return;

        _slow.Release();
        _slow = null;
        TestEventLog.Log("hunt_show", ("what", "speed_back"), ("timeScale", Time.timeScale));
    }

    #endregion

    #region Drawing

    private void Draw(bool menu, string top, string sub, string number, string bottom, Color topColor) {
        if (menu) top = sub = number = bottom = "";
        if (_alpha <= 0f && top.Length + sub.Length + number.Length + bottom.Length == 0) {
            if (_root != null) _root.SetActive(false);
            return;
        }

        if (_root == null) Build();
        if (_root == null) return;

        _root.SetActive(true);
        Under(menu);
        _black!.color = new Color(0f, 0f, 0f, _alpha);
        // The end's words stand, over the game and over the black; the other words of the black fade with it
        var words = _endAt >= 0f || _target > 0f ? 1f : _alpha;
        _top!.text = top;
        _top.color = new Color(topColor.r, topColor.g, topColor.b, words);
        _sub!.text = sub;
        _sub.color = new Color(W.Plain.r, W.Plain.g, W.Plain.b, words);
        _number!.text = number;
        _bottom!.text = bottom;
    }

    /// <summary>
    /// The game's menus are drawn by a camera, which an overlay always covers. For its pause menu the show is drawn
    /// by that camera too, just below it.
    /// </summary>
    private void Under(bool menu) {
        if (menu == _under) return;

        var theirs = menu ? global::UIManager.instance?.UICanvas : null;
        if (menu && (theirs == null || theirs.worldCamera == null)) return;

        _under = menu;
        if (theirs != null) {
            // Their camera draws only what is on the menus' layer
            foreach (var part in _root!.GetComponentsInChildren<Transform>(true)) {
                part.gameObject.layer = theirs.gameObject.layer;
            }

            _canvas!.renderMode = RenderMode.ScreenSpaceCamera;
            _canvas.worldCamera = theirs.worldCamera;
            _canvas.planeDistance = theirs.planeDistance;
            _canvas.sortingLayerID = theirs.sortingLayerID;
            _canvas.sortingOrder = theirs.sortingOrder - 1;
        } else {
            _canvas!.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = Order;
        }

        TestEventLog.Log("hunt_show", ("what", "under_menu"), ("under", menu), ("alpha", _alpha));
    }

    private void Build() {
        _root = new GameObject("SSMP_HuntShow");
        Object.DontDestroyOnLoad(_root);
        _canvas = _root.AddComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = Order;
        _under = false;
        var scaler = _root.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;

        var black = new GameObject("Black").AddComponent<RectTransform>();
        black.SetParent(_root.transform, false);
        black.anchorMin = Vector2.zero;
        black.anchorMax = Vector2.one;
        black.offsetMin = black.offsetMax = Vector2.zero;
        _black = black.gameObject.AddComponent<Image>();
        _black.raycastTarget = false;

        _top = Line(350f, 120f, 92, W.Gold);
        _sub = Line(260f, 60f, 34, W.Plain);
        _number = Line(0f, 240f, 180, W.Plain);
        _bottom = Line(-495f, 40f, 24, W.Faint);
    }

    private Text Line(float y, float height, int size, Color color) {
        var text = W.Paragraph(_root!.transform, "", 0f, y, 1500f, height, size, color);
        text.raycastTarget = false;
        var shadow = text.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.9f);
        shadow.effectDistance = new Vector2(3f, -3f);
        return text;
    }

    private void Drop() {
        _alpha = _target = 0f;
        if (_root != null) Object.Destroy(_root);
        _root = null;
    }

    #endregion
}
