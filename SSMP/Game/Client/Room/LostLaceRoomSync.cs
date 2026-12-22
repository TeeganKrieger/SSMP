using System;
using HutongGames.PlayMaker.Actions;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Lost Lace: with her roar the darkness goes, and the silk figure behind the arena shows and screams.
/// </summary>
internal class LostLaceRoomSync : SharedRoomOpening {
    /// <summary>Seconds after her roar, as in the room FSM.</summary>
    private const float ScreamAfter = 1f;
    private const float TitleAfter = 2f;
    private const float CalmAfter = 4.5f;

    private float _roarAt;
    private int _step = Done;

    private const int Done = 3;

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
        _step = Done;
    }

    protected override void Open(bool animate) {
        // Walking on would start the long intro, and with it hold this player in the running fight
        var range = Room!.transform.Find("Start Range");
        if (range != null) range.gameObject.SetActive(false);

        Switch("CamLocks/1 - Enter", false);
        Switch("CamLocks/2 - Battle", true);

        Run<SetDarknessLevel>("Lace Roar");
        if (!animate) {
            Light();
            return;
        }

        Run<FadeNestedFadeGroupV2>("Lace Roar");
        Run<PlayRandomAudioClipTable>("Lace Roar");
        _roarAt = Time.unscaledTime;
        _step = 0;
    }

    protected override void Tick() {
        var since = Time.unscaledTime - _roarAt;
        switch (_step) {
            case 0 when since >= ScreamAfter:
                Run<AnimatorPlay>("Silk Scream");
                Run<FadeNestedFadeGroup>("Silk Scream");
                Run<PlayAudioEvent>("Silk Scream");
                break;
            case 1 when since >= TitleAfter:
                // Also starts the music of the fight
                Run<SendEventByName>("Title Up");
                break;
            case 2 when since >= CalmAfter:
                Run<AnimatorPlay>("Begin Battle");
                Light();
                break;
            default:
                return;
        }

        _step++;
    }

    private void Light() {
        Switch("intro_darkness", false);
        Switch("darkness_silk_cover", false);
    }

    private void Switch(string name, bool on) {
        var part = Part(name);
        if (part != null) part.gameObject.SetActive(on);
    }
}
