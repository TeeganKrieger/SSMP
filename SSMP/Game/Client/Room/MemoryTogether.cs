// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using SSMP.Game.Client.Reward;
using SSMP.Game.Client.Teleport;
using SSMP.Util;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace SSMP.Game.Client.Room;

/// <summary>
/// A bind that leads into a memory (Widow and the First Sinner). The game takes only the player who binds. Everybody
/// who is in the room when she starts goes into the memory with her, and the cutscene at the end of the memory starts
/// for all of them when one of them reaches it, so they also come out together. Who comes later or is elsewhere gets the
/// reward the way the boss reward sharing gives it. Who has her own bind prompt open then, binds along. Who has the
/// reward already stays.
/// </summary>
internal class MemoryTogether {
    public const string PulseType = "together";

    /// <summary>The thing at the end of a memory that is used to finish it.</summary>
    private const string Orb = "Memory Control/memory_orb_inspect";

    /// <summary>Where the hero stands who uses the thing, from its middle.</summary>
    private const float OrbBeside = 1f;
    private const float OrbAbove = 1.3f;

    private const float Interval = 0.2f;
    private const float RepeatSeconds = 2f;

    /// <summary>Longest wait for a player who can not be moved yet, for example one who reads a message.</summary>
    private const float FollowSeconds = 90f;

    /// <summary>
    /// <c>Reward</c> is what the memory gives. <c>Prompt</c> is the state in which the own FSM waits for the bind of a
    /// player who does not run the boss's death herself, or null where only the binder is asked.
    /// </summary>
    private record Bind(
        string Scene, string Path, string Fsm, string[] Started, string Leaving, string Memory, string Reward,
        string? Prompt = null
    );

    private static readonly Bind[] Binds = [
        new(
            "Belltown_Shrine", "Black Thread States Thread Only Variant/Normal World/Boss Scene/Spinner Boss",
            "Control", ["Bind", "Bind Burst", "Rebind Ready", "Final Bind Burst"], "To Memory Scene", "Memory_Needolin",
            "hasNeedolin"
        ),
        new(
            "Slab_10b", "Boss Scene/Shrine First Weaver NPC", "Inspection",
            ["Bind Start", "Rune Bomb FX", "Blow Start", "Bind", "Bind Burst", "Fade Pause", "Fade To Black"],
            "To First Sinner Memory", "Memory_First_Sinner", "hasSilkBomb", "Bind Prompt"
        )
    ];

    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;

    private float _nextTick;
    private float _nextSend;

    /// <summary>The bind that the own FSM runs, and whether the others were told.</summary>
    private bool _toldStart;

    /// <summary>Another player's bind that this player was there for.</summary>
    private Bind? _held;

    /// <summary>The memory to go to now, and until when to try.</summary>
    private Bind? _due;
    private float _dueUntil;

    /// <summary>The memory that players are in together, and whether this player arrived in it.</summary>
    private string? _party;
    private bool _arrived;
    private float _partyUntil;

    private bool _ownOrb;
    private bool _otherOrb;

    public MemoryTogether(Func<bool> othersInScene, Action<string> send) {
        _othersInScene = othersInScene;
        _send = send;
    }

    public void Reset() {
        _toldStart = false;
        _held = _due = null;
        _party = null;
        _arrived = _ownOrb = _otherOrb = false;
    }

    public void Update() {
        if (Time.unscaledTime < _nextTick) return;

        _nextTick = Time.unscaledTime + Interval;
        var scene = SceneManager.GetActiveScene().name;

        // Leaving the room of the bind without going along ends it
        if (_held != null && _due == null && scene != _held.Scene) _held = null;

        TellOwnBind(scene);
        Follow(scene);
        Memory(scene);
    }

    private void TellOwnBind(string scene) {
        var bind = Binds.FirstOrDefault(b => b.Scene == scene);
        var state = bind == null ? null : State(bind.Path, bind.Fsm);
        var leaving = state != null && state == bind!.Leaving;
        if (state == null || !leaving && !bind!.Started.Contains(state)) {
            // Between these states others come too (the fade, the message): the same bind. It is over, or not begun,
            // when there is nothing to bind or it waits
            if (state == null || state.StartsWith("Idle", StringComparison.Ordinal)) _toldStart = false;

            return;
        }

        // Once, when she starts: who comes in later is not part of it
        if (!_toldStart) {
            _toldStart = true;
            _send($"{PulseType}|start|{bind!.Scene}");
            TestEventLog.Log("together_bind_started", ("scene", scene), ("state", state));
        }

        if (!leaving || _party == bind!.Memory) return;

        _send($"{PulseType}|go|{bind.Scene}");
        StartParty(bind.Memory);
        TestEventLog.Log("together_bind_leaving", ("scene", scene), ("memory", bind.Memory));
    }

    public void OnPulse(string[] parts) {
        if (parts.Length < 2) return;

        var scene = SceneManager.GetActiveScene().name;
        if (parts[1] == "orb") {
            if (_party == scene && !_ownOrb) _otherOrb = true;
            return;
        }

        if (parts.Length < 3 || parts[2] != scene || Binds.FirstOrDefault(b => b.Scene == scene) is not { } bind) return;

        if (parts[1] == "start") {
            // Who has it saw the memory, and is not taken into it again by a player who comes to it late
            if (PlayerData.instance?.GetBool(bind.Reward) == true) return;

            _held = bind;
            TestEventLog.Log("together_held", ("scene", scene));
        } else if (parts[1] == "go" && _held == bind && _due == null) {
            _due = bind;
            _dueUntil = Time.unscaledTime + FollowSeconds;
        }
    }

    /// <summary>Whether this player still has to go after the player who bound.</summary>
    public static bool IsFollowing { get; private set; }

    private void Follow(string scene) {
        IsFollowing = _due != null;
        if (_due is not { } bind) return;

        if (scene != bind.Scene || Time.unscaledTime > _dueUntil) {
            TestEventLog.Log("together_not_followed", ("scene", scene), ("memory", bind.Memory));
            _held = _due = null;
            IsFollowing = false;
            return;
        }

        if (BindFromPrompt(bind)) return;

        if (!ClientTeleportManager.CanTeleportNow(out _)) return;

        _held = _due = null;
        IsFollowing = false;
        // The benches of the shrine are blocked for who waits for the binder
        BindSequence.Release("together");
        StartParty(bind.Memory);
        TestEventLog.Log("together_followed", ("scene", scene), ("memory", bind.Memory));
        global::GameManager.instance.BeginSceneTransition(
            new global::GameManager.SceneLoadInfo {
                SceneName = bind.Memory,
                EntryGateName = "door_wakeOnGround",
                HeroLeaveDirection = GlobalEnums.GatePosition.unknown,
                EntryDelay = 0f,
                PreventCameraFadeOut = false,
                WaitForSceneTransitionCameraFade = true,
                Visualization = global::GameManager.SceneLoadVisualizations.Default
            }
        );
    }

    /// <summary>
    /// A player who talks to the same NPC has her hero held by the prompt and can not be moved. She binds too, so the
    /// game itself takes her into the memory. The others are not told of this bind.
    /// </summary>
    private bool BindFromPrompt(Bind bind) {
        if (bind.Prompt == null || Fsm(bind.Path, bind.Fsm) is not { } fsm || fsm.ActiveStateName != bind.Prompt) {
            return false;
        }

        _held = _due = null;
        IsFollowing = false;
        _toldStart = true;
        StartParty(bind.Memory);
        TestEventLog.Log("together_bound_along", ("scene", bind.Scene), ("memory", bind.Memory));
        fsm.SendEvent("BIND");
        return true;
    }

    private void StartParty(string memory) {
        _party = memory;
        _arrived = _ownOrb = _otherOrb = false;
        _partyUntil = Time.unscaledTime + FollowSeconds;
    }

    private void Memory(string scene) {
        if (_party == null) return;

        if (scene != _party) {
            // On the way in, or out again
            if (_arrived || Time.unscaledTime > _partyUntil) _party = null;
            return;
        }

        _arrived = true;
        var orb = GameObject.Find(Orb);
        var fsm = orb == null ? null : orb.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        if (fsm == null) return;

        if (fsm.ActiveStateName != "Idle") {
            _ownOrb = true;
            _otherOrb = false;
            // Again and again, for who is still on the way
            if (Time.unscaledTime < _nextSend || !_othersInScene()) return;

            _nextSend = Time.unscaledTime + RepeatSeconds;
            _send($"{PulseType}|orb");
            return;
        }

        if (!_otherOrb || _ownOrb || !ClientTeleportManager.CanTeleportNow(out _, true)) return;

        _otherOrb = false;
        _ownOrb = true;
        TestEventLog.Log("together_memory_end", ("scene", scene));
        StandAt(orb!.transform.position);
        fsm.SendEvent("INTERACT");
    }

    /// <summary>
    /// The cutscene that follows is at the thing and the camera stays by the hero: she is put where the game has her
    /// when she uses it.
    /// </summary>
    private static void StandAt(Vector3 thing) {
        var hero = HeroController.instance;
        var position = new Vector2(thing.x - OrbBeside, thing.y + OrbAbove);
        hero.transform.position = new Vector3(position.x, position.y, hero.transform.position.z);
        if (hero.rb2d != null) {
            hero.rb2d.linearVelocity = Vector2.zero;
            hero.rb2d.position = position;
        }

        global::GameManager.instance.cameraCtrl.PositionToHeroInstant(true);
    }

    private static string? State(string path, string name) {
        var fsm = Fsm(path, name);
        return fsm == null ? null : fsm.ActiveStateName;
    }

    private static PlayMakerFSM? Fsm(string path, string name) {
        var found = GameObject.Find(path);
        return found == null ? null : found.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == name);
    }
}
