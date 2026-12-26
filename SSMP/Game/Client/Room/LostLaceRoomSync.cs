// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Entity.Action;
using SSMP.Util;
using TeamCherry.NestedFadeGroup;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Lost Lace: she rises from the ground and roars. With her roar the darkness goes, and the silk figure behind the arena shows and screams.
/// </summary>
internal class LostLaceRoomSync : SharedRoomOpening {
    /// <summary>Seconds after her roar, as in the room FSM.</summary>
    private const float ScreamAfter = 1f;
    private const float TitleAfter = 2f;
    private const float CalmAfter = 4.5f;
    private const float MissedSeconds = 3f;

    /// <summary>
    /// The darkness is switched on again when the room is only just loaded, so it is taken away for this long.
    /// </summary>
    private const float LightSeconds = 30f;
    private float _lightUntil;

    /// <summary>
    /// The way in takes the control of the player and leaves it to the intro to give it back, which a late player does
    /// not get. Within this time after the room opened, a player who has landed and stays held is let go.
    /// </summary>
    private const float LetGoSeconds = 20f;
    private const float LandedSeconds = 1f;
    private float _letGoUntil;
    private float _landedSince = -1f;

    private float _roarAt;
    private int _step = Done;
    private float _waitingSince = -1f;

    private const int Done = 3;

    /// <summary>The darkness goes within this time, as in the room FSM.</summary>
    private const float FadeSeconds = 1f;

    /// <summary>The figure that rises and roars. The boss takes its place when the fight begins.</summary>
    private const string Riser = "Lost_Lace_appear_emerge";

    /// <summary>The coverings that go with a fade, and when that began.</summary>
    private readonly Dictionary<string, float> _fading = new();

    public LostLaceRoomSync(Func<bool> othersInScene, Action<string> send, Func<float> roundTripSeconds)
        : base(othersInScene, send, roundTripSeconds) {
    }

    public override string PulseType => "lostlaceroom";
    protected override string Scene => "Abyss_Cocoon";
    protected override (string Path, string Fsm) RoomFsm => ("Boss Control/Intro Control", "Control");

    protected override string[] EntryStates { get; } = ["Check Encountered", "Idle", "Encountered"];

    protected override string[] BeforeOpen { get; } = [
        "Init", "Check Encountered", "Idle", "Scene Setup", "Take Control", "Start Silk Breath", "Taunt Start",
        "Silk Fade Up", "Silk Acknowledge", "Lace Emerge", "Encountered", "Lace Re-emerge", "Start Lace", "Start Lace 2"
    ];

    public override void Clear() {
        base.Clear();
        _step = Done;
        _waitingSince = -1f;
        _fading.Clear();
        _lightUntil = _letGoUntil = 0f;
        _landedSince = -1f;
    }

    private void LetGo() {
        if (Time.unscaledTime > _letGoUntil) return;

        var hero = HeroController.SilentInstance;
        if (hero == null || !hero.controlReqlinquished || !hero.cState.onGround || hero.cState.dead ||
            hero.cState.transitioning || RoarStun.IsHeld) {
            _landedSince = -1f;
            return;
        }

        if (_landedSince < 0f) _landedSince = Time.unscaledTime;
        if (Time.unscaledTime - _landedSince < LandedSeconds) return;

        _letGoUntil = 0f;
        IntroTalkSync.Release();
        TestEventLog.Log("room_entrant_let_go", ("scene", Scene));
    }

    protected override string? Announce() {
        if (Room!.ActiveStateName is not ("Lace Emerge" or "Lace Re-emerge")) return null;

        var riser = FindRiser();
        return riser == null
            ? null
            : riser.position.x.ToString(CultureInfo.InvariantCulture) + ";" +
              riser.localScale.x.ToString(CultureInfo.InvariantCulture);
    }

    protected override void OnAnnounced(string message) {
        var riser = FindRiser();
        var values = message.Split(';');
        if (riser == null || values.Length < 2 ||
            !float.TryParse(values[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !float.TryParse(values[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var scale)) return;

        riser.position = new Vector3(x, riser.position.y, riser.position.z);
        riser.localScale = new Vector3(scale, riser.localScale.y, riser.localScale.z);
        riser.gameObject.SetActive(true);
        Run<DoCameraShake>("Lace Emerge");
    }

    /// <summary>
    /// The room FSM of a player who met her before is told once that the player has landed. That may have been while it
    /// waited for the others.
    /// </summary>
    private void StartMissed() {
        var hero = HeroController.instance;
        if (Opened || Room!.ActiveStateName != "Encountered" || hero == null || !hero.acceptingInput) {
            _waitingSince = -1f;
            return;
        }

        if (_waitingSince < 0f) _waitingSince = Time.unscaledTime;
        if (Time.unscaledTime - _waitingSince < MissedSeconds) return;

        _waitingSince = -1f;
        Room.SendEvent("HORNET ENTERED");
    }

    private Transform? FindRiser() {
        var riser = Room!.FsmVariables.FindFsmGameObject(Riser)?.Value;
        return riser != null ? riser.transform : Part(Riser);
    }

    protected override void Open(float seconds) {
        // Walking on would start the long intro, and with it hold this player in the running fight
        var range = Room!.transform.Find("Start Range");
        if (range != null) range.gameObject.SetActive(false);

        Switch("CamLocks/1 - Enter", false);
        Switch("CamLocks/2 - Battle", true);

        Run<SetDarknessLevel>("Lace Roar");
        _lightUntil = Time.unscaledTime + LightSeconds;
        _letGoUntil = Time.unscaledTime + LetGoSeconds;
        if (seconds >= CalmAfter) {
            // The silk figure has screamed already
            Run<AnimatorPlay>("Begin Battle");
            Light();
            return;
        }

        // The fade actions of the FSM only fade while their state runs
        _fading["intro_darkness"] = Time.unscaledTime - seconds;
        Run<StartRoarEmitter>("Lace Roar");
        Run<PlayRandomAudioClipTable>("Lace Roar");
        _roarAt = Time.unscaledTime - seconds;
        _step = 0;
    }

    protected override void Tick() {
        StartMissed();
        LetGo();

        var since = Time.unscaledTime - _roarAt;
        switch (_step) {
            case 0 when since >= ScreamAfter:
                Run<AnimatorPlay>("Silk Scream");
                _fading["darkness_silk_cover"] = Time.unscaledTime;
                Run<PlayAudioEvent>("Silk Scream");
                break;
            case 1 when since >= TitleAfter:
                // Also starts the music of the fight
                Run<SendEventByName>("Title Up");
                break;
            case 2 when since >= CalmAfter:
                Run<AnimatorPlay>("Begin Battle");
                Run<StopRoarEmitter>("Begin Battle");
                var riser = FindRiser();
                if (riser != null) riser.gameObject.SetActive(false);
                Light();
                break;
            default:
                if (_step == Done && Time.unscaledTime < _lightUntil) Light();
                return;
        }

        _step++;
    }

    protected override void Frame() {
        if (_fading.Count == 0 || Room == null) return;

        foreach (var (name, began) in _fading.ToArray()) {
            var part = Part(name);
            var alpha = 1f - (Time.unscaledTime - began) / FadeSeconds;
            var group = part == null ? null : part.GetComponent<NestedFadeGroupBase>();
            if (group != null && alpha > 0f) {
                group.AlphaSelf = alpha;
            } else if (alpha <= 0f) {
                Uncover(name);
                _fading.Remove(name);
            }
        }
    }

    private void Light() {
        Uncover("intro_darkness");
        Uncover("darkness_silk_cover");
    }

    /// <summary>Like the game, which only fades it out: something switches it on again later in the fight.</summary>
    private void Uncover(string name) {
        var part = Part(name);
        var group = part == null ? null : part.GetComponent<NestedFadeGroupBase>();
        if (group == null) {
            Switch(name, false);
        } else if (group.AlphaSelf > 0f) {
            TestEventLog.Log("room_uncovered", ("scene", Scene), ("part", name), ("alpha", group.AlphaSelf));
            group.AlphaSelf = 0f;
        }
    }

    private void Switch(string name, bool on) {
        var part = Part(name);
        if (part != null) part.gameObject.SetActive(on);
    }
}
