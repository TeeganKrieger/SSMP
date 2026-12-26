// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Globalization;
using System.Linq;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The sea that rises under Captain Blueblood's island. Each game raises it only when its own player crosses a spot on
/// the way up, so who got past without crossing it had no water. The height is the scene host's for everybody: the
/// others follow it, without a jump where it would move them, and who crosses the spot first tells the scene host. The
/// surface and what swims in it stay each game's own. A room that is loaded anew (after a wipe) has a low sea again,
/// and so have the others as soon as the scene host has it.
/// </summary>
internal class OceanRiseSync {
    public const string PulseType = "ocean";

    private const string Scene = "Bay_Treasure_Island";
    private const string Root = "Scene States/Storm/Ocean Rise Control";

    private const float MovingSendSeconds = 0.5f;
    private const float RestingSendSeconds = 2f;
    private const float AskSeconds = 0.5f;

    /// <summary>How long a player who set off the sea waits for the scene host to have it too.</summary>
    private const float OwnSeconds = 4f;

    /// <summary>How fast the sea is made up where the hero is in the way of it, in units a second.</summary>
    private const float CatchUpSpeed = 8f;

    /// <summary>How near the surface the hero has to be for a jump of it to be felt.</summary>
    private const float NearMargin = 4f;

    /// <summary>The speed of 'Rise Fast'.</summary>
    private const float FastSpeed = 10f;

    /// <summary>Where the game puts the sea when it starts it again.</summary>
    private const float LowY = 19f;

    private enum Stage {
        None,
        Stopped,
        Rising,
        Fast,
        Top
    }

    private readonly Func<bool?> _isSceneHost;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    private Transform? _root;
    private Transform? _sea;
    private PlayMakerFSM? _seaFsm;
    private PlayMakerFSM? _startFsm;

    private bool _wasHost;
    private bool _heard;
    private Stage _hostStage;
    private float _hostY;
    private float _hostSpeed;
    private float _heardAt;

    /// <summary>Where this follower has the sea, or NaN before it has taken it over.</summary>
    private float _shown = float.NaN;

    private float _nextSend;
    private float _startedAt = -1f;
    private float _fastAt = -1f;
    private string _startState = "";
    private string _seaState = "";

    public OceanRiseSync(Func<bool?> isSceneHost, Func<bool> othersInScene, Action<string> send) {
        _isSceneHost = isSceneHost;
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Clear() {
        _root = _sea = null;
        _seaFsm = _startFsm = null;
        _wasHost = false;
        Forget();
        _startState = _seaState = "";
    }

    private void Forget() {
        _heard = false;
        _shown = float.NaN;
        _startedAt = _fastAt = -1f;
        _nextSend = 0f;
    }

    public void Update() {
        if (SceneUtil.GetCurrentSceneName() != Scene || !Find()) return;

        // Seen also while alone: a player may come in just after this one crossed the spot
        NoteOwn();

        if (_isSceneHost() is not { } isHost) return;

        if (isHost != _wasHost) {
            if (isHost) TakeOver();
            _wasHost = isHost;
            Forget();
        }

        // Nothing is forgotten: the scene host can be gone a moment before this player hears that they are it now
        if (!_othersInScene()) return;

        if (isHost) {
            if (Time.unscaledTime >= _nextSend) SendState();
        } else {
            Follow();
        }
    }

    /// <summary>"ocean|ask", "ocean|start", "ocean|fast" to the scene host, "ocean|state|stage|y|speed" from it.</summary>
    public void OnPulse(string[] parts) {
        if (parts.Length < 2 || SceneUtil.GetCurrentSceneName() != Scene || !Find() ||
            _isSceneHost() is not { } isHost) return;

        if (parts[1] == "state") {
            if (isHost || parts.Length < 5 || !Enum.TryParse(parts[2], out Stage stage) ||
                !float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
                !float.TryParse(parts[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var speed)) return;

            _heard = true;
            _hostStage = stage;
            _hostY = y;
            _hostSpeed = speed;
            _heardAt = Time.unscaledTime;
            return;
        }

        if (!isHost) return;

        switch (parts[1]) {
            case "start" when !_sea!.gameObject.activeSelf:
                Raise(LowY);
                Log("raised_for_other");
                break;
            case "fast" when OwnStage() == Stage.Rising:
                _seaFsm!.SetState("Rise Fast");
                _seaState = "Rise Fast";
                Log("fast_for_other");
                break;
        }

        SendState();
    }

    private bool Find() {
        if (_root != null) return true;

        if (_sea is not null) Clear();
        var found = GameObject.Find(Root);
        if (found == null) return false;

        var sea = found.transform.Find("Ocean Parent Hazard");
        var start = found.transform.Find("Start Range");
        if (sea == null || start == null) return false;

        _seaFsm = Fsm(sea);
        _startFsm = Fsm(start);
        if (_seaFsm == null || _startFsm == null) return false;

        _root = found.transform;
        _sea = sea;
        return true;
    }

    private static PlayMakerFSM? Fsm(Transform owner) =>
        owner.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");

    /// <summary>Note what this player's own game has set off, as opposed to what was taken over.</summary>
    private void NoteOwn() {
        var start = _startFsm!.ActiveStateName;
        if (start == "Rumble Start" && _startState != start) _startedAt = Time.unscaledTime;
        _startState = start;

        var sea = _sea!.gameObject.activeInHierarchy ? _seaFsm!.ActiveStateName : "";
        if (sea == "Rise Fast" && _seaState != sea) _fastAt = Time.unscaledTime;
        _seaState = sea;
    }

    private Stage OwnStage() {
        if (!_sea!.gameObject.activeInHierarchy) return Stage.None;

        return _seaFsm!.ActiveStateName switch {
            "End" or "Hazard Stop End" => Stage.Top,
            "Rise Fast" => Stage.Fast,
            "Hazard Stop" or "Reset Pos" or "Check Respawn" => Stage.Stopped,
            _ => Stage.Rising
        };
    }

    private void SendState() {
        var stage = OwnStage();
        var speed = stage switch {
            Stage.Fast => FastSpeed,
            Stage.Rising => _seaFsm!.ActiveStateName == "Rise"
                ? _seaFsm.FsmVariables.FindFsmFloat("Rise Speed")?.Value ?? 0f
                : 0f,
            _ => 0f
        };
        _nextSend = Time.unscaledTime +
                    (stage is Stage.Rising or Stage.Fast ? MovingSendSeconds : RestingSendSeconds);
        _send(string.Join("|",
            PulseType, "state", stage.ToString(),
            _sea!.position.y.ToString("0.###", CultureInfo.InvariantCulture),
            speed.ToString("0.###", CultureInfo.InvariantCulture)
        ));
    }

    private void Follow() {
        var now = Time.unscaledTime;
        var started = _startedAt >= 0f && now - _startedAt < OwnSeconds && (!_heard || _hostStage == Stage.None);
        var fast = _fastAt >= 0f && now - _fastAt < OwnSeconds && (!_heard || _hostStage < Stage.Fast);
        if (now >= _nextSend && (started || fast || !_heard)) {
            _nextSend = now + AskSeconds;
            _send(PulseType + "|" + (started ? "start" : fast ? "fast" : "ask"));
        }

        // Not before the scene host has had the time to hear of it
        if (!_heard || started) return;

        if (_hostStage == Stage.None) {
            if (_sea!.gameObject.activeSelf) Lower();
            return;
        }

        if (!_sea!.gameObject.activeSelf) {
            Raise(LowY);
            _shown = float.NaN;
            Log("taken_over");
        }

        // Its room is not switched on here
        if (!_sea.gameObject.activeInHierarchy) return;

        // Switched on by the room's own catch-up for a late player, not by this player crossing the spot
        if (_startFsm!.ActiveStateName == "Idle") {
            Raise(_sea.position.y);
            Log("taken_over");
        }

        var top = _seaFsm!.FsmVariables.FindFsmFloat("Top Y")?.Value ?? _hostY;
        var target = Mathf.Min(_hostY + _hostSpeed * (now - _heardAt), Mathf.Max(top, _hostY));
        if (float.IsNaN(_shown)) _shown = _sea.position.y;
        _shown = IsNearHero(_shown, target)
            ? Mathf.MoveTowards(_shown, target, CatchUpSpeed * Time.deltaTime)
            : target;

        var state = _seaFsm.ActiveStateName;
        // Not while it is only starting, the start would undo the state
        if (state is "" or "Init") {
        } else if (_hostStage == Stage.Top) {
            // The game's own end: the sound of the rising stops
            if (OwnStage() != Stage.Top && Mathf.Abs(_shown - top) < 0.1f) SetSea("End");
        } else if (OwnStage() == Stage.Top && _shown < top - 0.5f) {
            SetSea("Rise");
        } else if (_hostStage == Stage.Fast && state == "Rise" && !fast) {
            SetSea("Rise Fast");
        }

        var position = _sea.position;
        position.y = _shown;
        _sea.position = position;
    }

    private void SetSea(string state) {
        _seaFsm!.SetState(state);
        // Not this player's own doing
        _seaState = state;
    }

    /// <summary>Whether a jump of the sea between the two heights would be felt: the surface would pass the hero.</summary>
    private bool IsNearHero(float from, float to) {
        var hero = HeroController.SilentInstance;
        if (hero == null || hero.cState.dead) return false;

        var water = _sea!.Find("Surface Water Region");
        var collider = water == null ? null : water.GetComponent<Collider2D>();
        var surface = collider != null && collider.enabled ? collider.bounds.max.y - _sea.position.y : 0f;
        var height = hero.transform.position.y - surface;
        return height > Mathf.Min(from, to) - NearMargin && height < Mathf.Max(from, to) + NearMargin;
    }

    /// <summary>
    /// Switch the sea on as the start of the rising does, without what that does to the hero who crossed the spot.
    /// </summary>
    private void Raise(float y) {
        // The camera that goes along with the climb: it would stay loose for who is not on the climb
        var camera = _sea!.Find("Cam Controller");
        if (camera != null) {
            foreach (var fsm in camera.GetComponents<PlayMakerFSM>()) {
                if (fsm.isActiveAndEnabled && fsm.ActiveStateName == "Cam Follow") fsm.SendEvent("END FREE CAM");
            }

            camera.gameObject.SetActive(false);
        }

        var colliders = _root!.Find("Lower Hazard Colliders");
        if (colliders != null) colliders.gameObject.SetActive(true);

        var position = _sea.position;
        position.y = y;
        _sea.position = position;
        _sea.gameObject.SetActive(true);
        _startFsm!.SetState("End");
        _startState = "End";
    }

    private void Lower() {
        _sea!.gameObject.SetActive(false);
        var colliders = _root!.Find("Lower Hazard Colliders");
        if (colliders != null) colliders.gameObject.SetActive(false);

        var camera = _sea.Find("Cam Controller");
        if (camera != null) camera.gameObject.SetActive(true);

        _startFsm!.SetState("Idle");
        _startState = "Idle";
        _shown = float.NaN;
        _startedAt = _fastAt = -1f;
        Log("lowered");
    }

    /// <summary>This player is the scene host now: their sea goes on from where the last host's was.</summary>
    private void TakeOver() {
        if (!_heard || !_sea!.gameObject.activeInHierarchy) return;

        var own = OwnStage();
        if (_hostStage == Stage.Top && own != Stage.Top) SetSea("End");
        else if (_hostStage is Stage.Rising or Stage.Fast && own == Stage.Stopped) SetSea("Rise");
    }

    private void Log(string what) => TestEventLog.Log(
        "ocean_rise", ("what", what), ("y", System.Math.Round(_sea!.position.y, 2)), ("stage", OwnStage().ToString())
    );
}
