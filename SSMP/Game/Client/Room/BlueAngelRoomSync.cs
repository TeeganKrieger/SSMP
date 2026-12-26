// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Globalization;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Blue Angel (Bay_Cave_10): who hooks her breaks the cliff and turns the cave into the arena. The room FSM does this in
/// one game only, so everybody else runs it too, without the parts that move their hero. It also has to run at the scene
/// host, because its last state is what lets the boss appear.
/// </summary>
internal class BlueAngelRoomSync : SharedRoomOpening {
    /// <summary>Who hears of the opening later than this gets the finished arena, without the break.</summary>
    private const float FullSeconds = 4f;

    /// <summary>The fisher is put left of here, clear of the rocks that fall into the way out.</summary>
    private const float InsideX = 50.3f;

    /// <summary>Right of here a player is outside the arena.</summary>
    private const float OutsideX = 57f;

    /// <summary>The band of heights of the arena.</summary>
    private const float LowY = 3f, HighY = 30f;

    /// <summary>How long after the win the room waits for the signal of the corpse before it ends the fight itself.</summary>
    private const float WinSeconds = 8f;

    private const string Hooked = "Hooked Antic";
    private const string Rumble = "Start Rumble";
    private const string Fade = "Blue Arena Fades In";
    private const string Break = "Cliff Breaks";
    private const string Fight = "Boss Entry";
    private const string CaveScene = "Bay_Cave_10";
    private const string IntroObject = "Boss Scene";
    private const string IntroFsm = "Intro Sequence";

    /// <summary>The battle gate of the cave: whoever fights is left of it.</summary>
    private const float GateX = 52.5f;

    private static PlayMakerFSM? _intro;
    private const string Lure = "Lure X";
    private const string Defeated = "BOSS DEFEATED";

    /// <summary>Another player's room is shown, and the way out is still open for this player.</summary>
    private bool _wayOpen;
    private float _wonSince = -1f;

    public BlueAngelRoomSync(Func<bool> othersInScene, Action<string> send, Func<float> roundTripSeconds)
        : base(othersInScene, send, roundTripSeconds) {
    }

    public override string PulseType => "blueangel";
    protected override string Scene => CaveScene;
    protected override (string Path, string Fsm) RoomFsm => (IntroObject, IntroFsm);

    // Also the states after the win: nobody is told to open the arena then
    protected override string[] BeforeOpen { get; } = [
        "Init", "Unencountered", "Encountered", "Encounter Capture", "Encounter Lock", "Defeated", "Fade Arena Out"
    ];

    // The first meeting waits to be hooked, a rematch for somebody to come close
    protected override bool IsUntouched => Room!.ActiveStateName is "Unencountered" or "Encountered";

    private static bool IsWon => PlayerData.instance != null && PlayerData.instance.GetBool("defeatedBlueAngel");

    /// <summary>
    /// Whether the hero is in the boss's cave while her fight runs in this game, null otherwise. The battle gate is
    /// left off for who did not go in, so without this everybody in the room would count as part of the fight.
    /// </summary>
    public static bool? IsHeroInCave() {
        var hero = HeroController.SilentInstance;
        if (hero == null || SceneUtil.GetCurrentSceneName() != CaveScene || IsWon) return null;

        if (_intro == null) {
            var found = GameObject.Find(IntroObject);
            _intro = found == null ? null : found.LocateMyFSM(IntroFsm);
        }

        if (_intro == null || _intro.ActiveStateName != Fight) return null;

        return hero.transform.position.x <= GateX;
    }

    public override void Clear() {
        base.Clear();
        _wayOpen = false;
        _wonSince = -1f;
    }

    /// <summary>Where the line hit the water, for the splash.</summary>
    protected override string? Announce() =>
        Room!.ActiveStateName is Hooked or Rumble
            ? Room.FsmVariables.GetFsmFloat(Lure).Value.ToString("0.##", CultureInfo.InvariantCulture)
            : null;

    protected override void OnAnnounced(string message) {
        if (float.TryParse(message, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)) {
            Room!.FsmVariables.GetFsmFloat(Lure).Value = x;
        }
    }

    protected override void Open(float seconds) {
        if (IsWon) return;

        var hero = HeroController.instance;
        var position = hero.transform.position;
        var inBand = position.y is > LowY and < HighY;
        _wayOpen = !(inBand && position.x <= OutsideX);
        // Only who could be under the falling rocks is moved, as the game moves the fisher
        if (inBand && position.x > InsideX && position.x <= OutsideX) {
            position.x = InsideX;
            hero.transform.position = position;
        }

        SetWay(!_wayOpen);
        LeaveHeroAlone();
        if (seconds < FullSeconds) {
            Room!.SetState(Hooked);
            return;
        }

        SetActive("Room States/Standard", false);
        SetActive("Room States/Angel", true);
        SetActive("CamLock Battle", true);
        Run<FadeNestedFadeGroupV3>(Break);
        // The salt water is safe during the fight
        EventRegister.SendEvent("SALT WATER STOP");
        var water = Room!.transform.Find("Surface Water Region Control");
        if (water != null) {
            foreach (var fsm in water.GetComponents<PlayMakerFSM>()) fsm.SendEvent("STOP CONTROL");
        }

        Room.SetState(Fight);
    }

    /// <summary>Switch off the actions of the intro that turn, move or release the hero who did not hook her.</summary>
    private void LeaveHeroAlone() {
        foreach (var state in Room!.FsmStates.Where(s => s.Name is Hooked or Rumble or Fade or Break)) {
            foreach (var action in state.Actions) {
                if (action is ClampPosition ||
                    action is CallMethodProper call && call.behaviour.Value == nameof(HeroController) ||
                    action is SendEventByName send && send.sendEvent.Value == "ROAR EXIT") {
                    action.Enabled = false;
                }
            }
        }
    }

    private void SetActive(string path, bool active) {
        var part = Room!.transform.Find(path);
        if (part != null) part.gameObject.SetActive(active);
    }

    /// <summary>The rocks that close the way out, with the arena.</summary>
    private void SetWay(bool closed) => SetActive("Room States/Angel/battle_gate", closed);

    protected override void Tick() {
        var active = Room!.ActiveStateName;
        var hero = HeroController.instance;
        // The way closes behind a player who was outside, so nobody is shut out or stands under the rocks
        if (_wayOpen && !IsWon && hero != null && hero.transform.position.x <= InsideX &&
            hero.transform.position.y is > LowY and < HighY) {
            _wayOpen = false;
            SetWay(true);
            TestEventLog.Log("shared_room_gate", ("scene", Scene));
        }

        if (active != Fight || !IsWon) {
            _wonSince = -1f;
            return;
        }

        if (_wonSince < 0f) _wonSince = Time.unscaledTime;
        if (Time.unscaledTime - _wonSince < WinSeconds) return;

        // The corpse's signal did not arrive here: give it to the listeners of this room
        foreach (var register in Room.GetComponentsInChildren<EventRegister>(false)) {
            if (register.SubscribedEvent == Defeated) register.ReceiveEvent();
        }

        _wonSince = -1f;
        TestEventLog.Log("shared_room_won", ("scene", Scene));
    }
}
