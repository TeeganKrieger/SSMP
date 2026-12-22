using System;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Lost Lace: with her roar the darkness goes, and the silk figure behind the arena shows and screams.
/// </summary>
internal class LostLaceRoomSync : SharedRoomOpening {
    /// <summary>From the scream to the start of the fight.</summary>
    private const float ScreamSeconds = 4f;

    private float _calmAt = -1f;

    public LostLaceRoomSync(Func<bool> othersInScene, Action<string> send) : base(othersInScene, send) {
    }

    public override string PulseType => "lostlaceroom";
    protected override string Scene => "Abyss_Cocoon";
    protected override (string Path, string Fsm) RoomFsm => ("Boss Control/Intro Control", "Control");

    protected override string[] BeforeOpen { get; } = [
        "Init", "Check Encountered", "Idle", "Scene Setup", "Take Control", "Start Silk Breath", "Taunt Start",
        "Silk Fade Up", "Silk Acknowledge", "Lace Emerge", "Encountered", "Lace Re-emerge", "Start Lace", "Start Lace 2"
    ];

    public override void Clear() {
        base.Clear();
        _calmAt = -1f;
    }

    protected override void Open(bool animate) {
        // Walking on would start the long intro, and with it hold this player in the running fight
        var range = Room!.transform.Find("Start Range");
        if (range != null) range.gameObject.SetActive(false);

        Switch("CamLocks/1 - Enter", false);
        Switch("CamLocks/2 - Battle", true);

        Run<SetDarknessLevel>("Lace Roar");
        Switch("intro_darkness", false);
        Switch("darkness_silk_cover", false);
        if (!animate) return;

        Run<AnimatorPlay>("Silk Scream");
        Run<SendEventByName>("Title Up");
        _calmAt = Time.unscaledTime + ScreamSeconds;
    }

    protected override void Tick() {
        if (_calmAt < 0f || Time.unscaledTime < _calmAt) return;

        _calmAt = -1f;
        Run<AnimatorPlay>("Begin Battle");
    }

    private void Switch(string name, bool on) {
        var part = Part(name);
        if (part != null) part.gameObject.SetActive(on);
    }
}
