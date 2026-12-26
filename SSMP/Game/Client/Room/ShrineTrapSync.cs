// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The nectar shrine of Hunter's March: who inspects it springs a trap (the floor crashes, the offering table is
/// smashed, a trapdoor shuts) and a battle starts. The inspection is that player's own; what happens to the room
/// happens for everybody in it. The room FSM of the others stays where it is, so their hero is not touched and their
/// prompt is taken away. The trapdoor shuts only over who is below it, and opens for them once their battle is over,
/// as the FSM that opens it in the unmodded game waits for the pickup of who inspected.
/// </summary>
internal class ShrineTrapSync : SharedRoomOpening {
    private const string Idle = "Idle";
    private const string Crash = "Crash";
    private const string Sprung = "Wave 1 Start";
    private const string Released = "Enable Exit";
    private const string ExitPart = "exit";
    private const string WallFsm = "Wall Chunk Break";

    /// <summary>Later than this after the other player's crash, the room is only shown as it is now.</summary>
    private const float NoiseSeconds = 2f;

    /// <summary>A player this far below the trapdoor is under it.</summary>
    private const float BelowTrapdoor = 2f;

    private const float ExitRepeatSeconds = 2f;

    private static readonly FieldInfo? CompletedField =
        typeof(BattleScene).GetField("completed", BindingFlags.Instance | BindingFlags.NonPublic);

    private bool _released;
    private float _nextExit;

    public ShrineTrapSync(Func<bool> othersInScene, Action<string> send, Func<float> roundTripSeconds)
        : base(othersInScene, send, roundTripSeconds) {
    }

    public override string PulseType => "shrinetrap";
    protected override string Scene => "Ant_08";
    protected override (string Path, string Fsm) RoomFsm => ("Battle Scene/BattleStart Inspect Region", "Control");
    protected override string[] BeforeOpen => ["", "Init", Idle, "Hornet Reach"];
    protected override bool IsUntouched => Room!.ActiveStateName == Idle;

    public override void Clear() {
        base.Clear();
        _released = false;
        _nextExit = 0f;
    }

    protected override void Open(float seconds) {
        // Not the state itself: it also animates the hero of who inspected
        Room!.enabled = false;
        TakePrompt();

        Set("regular", false);
        Set("smashed", true);

        foreach (var wall in Room.transform.parent.GetComponentsInChildren<PlayMakerFSM>()) {
            if (wall.FsmName == WallFsm) wall.SendEvent("BREAK");
        }

        if (seconds < NoiseSeconds) {
            Run<PlayRandomAudioClipTable>(Crash);
            Run<PlayAudioEvent>(Crash);
            Run<DoCameraShake>(Sprung);
        }

        Tick();
    }

    protected override void OnPart(string part) {
        if (part == ExitPart) Release();
    }

    protected override void Tick() {
        if (!Opened) {
            if (Room!.ActiveStateName != Released || Time.unscaledTime < _nextExit) return;

            _nextExit = Time.unscaledTime + ExitRepeatSeconds;
            SendPart(ExitPart);
            return;
        }

        TakePrompt();
        if (_released) return;

        var battle = Room!.transform.parent.GetComponent<BattleScene>();
        // With nobody else here, nobody is left to open it
        if (battle != null && CompletedField?.GetValue(battle) is true || !OthersInScene) {
            Release();
            return;
        }

        var trapdoor = Get("Trapdoor");
        var hero = HeroController.SilentInstance;
        if (trapdoor == null || trapdoor.activeSelf || hero == null) return;

        if (hero.transform.position.y < trapdoor.transform.position.y - BelowTrapdoor) trapdoor.SetActive(true);
    }

    private void Release() {
        _released = true;
        Set("Trapdoor", false);
    }

    /// <summary>The prompt to inspect what somebody else already set off.</summary>
    private void TakePrompt() {
        var prompt = Room!.GetComponent<PlayMakerNPC>();
        if (prompt != null && !prompt.IsDisabled) prompt.Deactivate(false);
    }

    private GameObject? Get(string variable) => Room!.FsmVariables.FindFsmGameObject(variable)?.Value;

    private void Set(string variable, bool active) {
        var target = Get(variable);
        if (target != null) target.SetActive(active);
    }
}
