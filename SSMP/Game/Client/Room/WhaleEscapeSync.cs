using System;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Entity;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Blueblood Whale: once it is dead its room FSM ends the fight and starts the escape (shaking, falling rocks, gates).
/// Who comes in after the kill never gets that: their room FSM still runs the fight and its music goes on. They end
/// their room the same way, and stop the music as the dying boss does.
/// </summary>
internal class WhaleEscapeSync : SharedRoomOpening {
    private const string Head = "Blue Whale Boss/Sorting Group/Head";

    public WhaleEscapeSync(Func<bool> othersInScene, Action<string> send, Func<float> roundTripSeconds)
        : base(othersInScene, send, roundTripSeconds) {
    }

    public override string PulseType => "whaleescape";
    protected override string Scene => "Bay_Island_Basement";
    protected override (string Path, string Fsm) RoomFsm => ("Boss Scene", "Control");
    protected override string[] BeforeOpen { get; } = ["Init", "Idle", "Setup", "Battle Start"];
    protected override bool IsUntouched => BeforeOpen.Contains(Room!.ActiveStateName);

    protected override void Open(float seconds) {
        // The gates and the camera lock. Its start of the escape is switched off in the game: the dying boss sends that
        Room!.SetState("End");
        // Shaking and falling rocks. Nothing happens in a room where the escape already runs
        RegisterRelay.Deliver("START ESCAPE");
        StopMusic();
    }

    /// <summary>Only ever the silent cue: this can not start music.</summary>
    private void StopMusic() {
        var head = Room!.transform.Find(Head);
        var fsm = head == null
            ? null
            : head.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        if (fsm == null) {
            Logger.Warn("Could not find the whale's FSM to stop its music");
            return;
        }

        EntityInitializer.CheckPreProcessFsm(fsm);
        var actions = fsm.FsmStates.FirstOrDefault(s => s.Name == "Death Explode")?.Actions;
        foreach (var action in actions?.OfType<ApplyMusicCue>() ?? []) {
            action.OnEnter();
        }
    }
}
