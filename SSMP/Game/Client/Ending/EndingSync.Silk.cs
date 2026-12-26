// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.BossDeath;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Ending;

/// <summary>
/// The end of Grand Mother Silk. Unlike Lost Lace, the sequence starts in every game by itself (the boss sends it
/// DEATH START) and waits for the input: whoever binds her or takes out the needolin first leads, and only their input
/// counts. The others go through the same states and record the same ending in their own save.
///
/// The FSM of a follower runs on by itself; only the states that the leader's input leads to are set from outside.
/// Without a leader everybody is back at the prompt. The cursed sequence asks for no input; there the leader only
/// matters for the cutscenes (skips, waiting).
/// </summary>
internal partial class EndingSync {
    private const string SilkRoot = "Boss Scene";
    private const string SilkObject = "Death Sequence";
    private const string CursedObject = "Death Sequence Cursed";
    private const string CursedFsm = "Contorl";

    private const string FirstPrompt = "Bind Or Needolin";

    /// <summary>States that the input of the leader leads to (or that the game reaches by itself just after).</summary>
    private static readonly string[] SilkInputStates =
        ["Bind 1", "Bind 2", "Bind 3", "Bind 4", "Needolin Strum", "Needolin Cancel"];

    /// <summary>States that wait for the input.</summary>
    private static readonly string[] SilkPrompts = [FirstPrompt, "Ready 1", "Ready 2", "Ready 3", "Ready 4"];

    /// <summary>The needolin is played: letting go leads back to the prompt.</summary>
    private static readonly string[] SnareStates =
        ["Needolin Strum", "Soul Snare Rising", "Soul Snare Rising 2", "Bell Attack Old"];

    /// <summary>From here on nothing is left to the input.</summary>
    private static readonly string[] SilkCommitted = [
        // Bound
        "Final Bind", "To End Cinematic A",
        // Snared
        "Bell Attack Uncancelable", "Void Appear Antic", "Void Hole Open", "Abyss Tendrils Up", "Pull Down",
        "Grab Hornet", "Shake Hornet 1", "Lace Arrive", "Lace Dash", "Lace Impact", "Pull Down 4", "Pull Down 5",
        "Black Out", "Audio End", "To End Cinematic C",
        // Cursed and embraced
        "Black Fader", "To Ending D", "Fade To Black", "To End Cinematic B"
    ];

    /// <summary>The start of the sequence, before there is anything to follow.</summary>
    private static readonly string[] SilkIntro = [
        "", "Init", "Idle", "Path Check", "Death Slashes Up", "Death Start", "Hornet Appear", "Hornet Attach",
        "Hornet Antic", "Bell Attack", "Strike Down", "Snare Impact", "Land", "Pre Bindable", "Soul Snare?"
    ];

    /// <summary>Prompts for input, which a follower is not shown.</summary>
    private static readonly string[] SilkPromptActions =
        ["ShowControlReminderSingleGroup", "SendEventToRegisterDelay"];

    /// <summary>Which of the two sequences the leader runs.</summary>
    private string _silkName = SilkObject;

    /// <summary>The last state that the leader reported, and the one the follower still has to go to.</summary>
    private string _leaderState = "";

    private (string State, int Binds)? _wanted;

    /// <summary>The follower's own "Soul Snare Ready", which the leader's replaces while following.</summary>
    private bool? _ownSnare;

    /// <summary>The players who were spectating when the fight was over.</summary>
    private BossDeathData? _silkFight;

    private static bool IsSilkSequence(PlayMakerFSM fsm) =>
        fsm.gameObject.scene.name == SilkScene &&
        (fsm.FsmName == FsmName && fsm.gameObject.name == SilkObject ||
         fsm.FsmName == CursedFsm && fsm.gameObject.name == CursedObject);

    private void ResetSilk() {
        _leaderState = "";
        _wanted = null;
        _ownSnare = null;
    }

    private bool LivingOthersInScene => _players.Values.Any(
        p => p.IsInLocalScene && _silkFight?.Spectators.Contains(p.Id) != true
    );

    private bool SilkRunning => _sequence && _sequence!.ActiveStateName is not ("" or "Init" or "Idle");

    private bool SilkKeepsSpectators(BossDeathData? fight) {
        _silkFight = fight;
        if (_role != Role.None || _pending != null || SilkRunning) return true;

        // The boss is beaten, the sequence about to start
        return fight?.Phase == BossFightPhase.Won && LivingOthersInScene;
    }

    private static PlayMakerFSM? SilkFsm(string name) {
        var root = GameObject.Find(SilkRoot);
        var owner = root ? root.transform.Find(name) : null;
        return owner ? owner!.GetComponents<PlayMakerFSM>().FirstOrDefault(IsSilkSequence) : null;
    }

    /// <summary>The sequence that runs, or else the normal one.</summary>
    private void FindSilkSequence() {
        if (_sequence && (SilkRunning || Time.unscaledTime < _nextFind)) return;

        _nextFind = Time.unscaledTime + 0.5f;
        var normal = SilkFsm(SilkObject);
        var cursed = SilkFsm(CursedObject);
        _sequence = cursed && cursed!.ActiveStateName is not ("" or "Init" or "Idle") ? cursed : normal;
    }

    private void UpdateSilk() {
        TrackSilkExit();
        FindSilkSequence();
        TryJoin();
        if (!_sequence) return;

        if (_role == Role.None) WatchForSilkTake();
        if (_role == Role.None) TellThatSilkWaits();
        if (_role == Role.Leader) LeadSilk();
        if (_role == Role.Follower) FollowSilk();
        // Once the sequence has put its own figure of Hornet there, every game hides its hero, and the others' must go
        // too: also before anybody leads, and for who watches
        if (SilkShowsOwnHornet || _role != Role.None && OthersTakePart) HideRemotePlayers();
        else if (_role == Role.None) ShowRemotePlayers();
    }

    private bool SilkShowsOwnHornet =>
        SilkRunning && _sequence!.isActiveAndEnabled && _sequence.gameObject.name == SilkObject &&
        _sequence.ActiveStateName is not ("Path Check" or "Death Slashes Up");

    private bool SilkAllows(string? eventName) {
        if (eventName is not ("BIND" or "NEEDOLIN" or "CANCEL")) return true;
        // Only in the states that listen for the needolin CANCEL is an input
        if (eventName == "CANCEL" && !SnareStates.Contains(_sequence!.ActiveStateName)) return true;

        if (_role == Role.Follower) return false;
        if (_role == Role.Leader) return true;
        // Somebody else is about to be followed, or a spectator while a living player is there to do it
        return _pending == null &&
               !(HeroController.SilentInstance is { cState.dead: true } && LivingOthersInScene);
    }

    /// <summary>The own input (or the start of the cursed sequence) has taken the sequence.</summary>
    private void WatchForSilkTake() {
        var state = _sequence!.ActiveStateName;
        var cursed = _sequence.gameObject.name == CursedObject;
        var taken = cursed
            ? SilkRunning
            : SilkCommitted.Contains(state) || SilkInputStates.Contains(state) && state != "Needolin Cancel";
        if (!taken || _recorded || _pending != null || HeroController.SilentInstance == null) return;

        _role = Role.Leader;
        _arena = SilkScene;
        _leader = _username();
        _silkName = _sequence.gameObject.name;
        _committed = false;
        _watchesDead = false;
        _sentState = "";
        _participants.Clear();
        _participants.Add(_leader);
        var alone = !OthersInScene;
        if (!alone) Send("take", [_silkName, ..SpotValues(SilkScene)]);
        TestEventLog.Log("ending_leader_chosen", ("leader", _leader), ("own", true), ("alone", alone));
    }

    /// <summary>While the own game waits at the first prompt, say so for who comes in.</summary>
    private void TellThatSilkWaits() {
        if (_pending != null || !OthersInScene || !SilkPrompts.Contains(_sequence!.ActiveStateName) ||
            Time.unscaledTime - _sent < Heartbeat) return;

        _sent = Time.unscaledTime;
        Send("lies");
    }

    /// <summary>A player who came in after the boss died gets no DEATH START: start the sequence here.</summary>
    private void RaiseSilk(string sender) {
        if (_role != Role.None || _pending != null || _recorded) return;

        FindSilkSequence();
        if (StartSilk()) TestEventLog.Log("ending_sequence_raised", ("from", sender));
    }

    private bool StartSilk() {
        var hero = HeroController.SilentInstance;
        var gameManager = global::GameManager.SilentInstance;
        if (!_sequence || _sequence!.ActiveStateName != "Idle" || hero == null || hero.cState.transitioning ||
            gameManager == null || gameManager.IsInSceneTransition) return false;

        _sequence.SendEvent("DEATH START");
        return true;
    }

    private void OnSilkTake(string sender, string name, Spot? entrance) {
        if (name is not (SilkObject or CursedObject)) return;

        if (_role == Role.None || string.CompareOrdinal(sender, _leader) < 0) _silkName = name;
        OnTake(sender, Vector2.zero, false, entrance);
    }

    private void TryJoinSilk(string leader, Spot? entrance, float deadline) {
        if (Time.unscaledTime > deadline) {
            _pending = null;
            TestEventLog.Log("ending_follower_skipped", ("leader", leader), ("reason", "not_ready"));
            return;
        }

        var hero = HeroController.SilentInstance;
        var sequence = SilkFsm(_silkName);
        if (hero == null || !sequence || sequence!.ActiveStateName is "" or "Init") return;

        var dead = hero.cState.dead;
        if (Spectate.WorldSpectator.IsSpectating || dead && !BossDeathManager.IsHolding || hero.cState.transitioning) {
            return;
        }

        _sequence = sequence;
        _pending = null;
        var state = sequence.ActiveStateName;
        _role = Role.Follower;
        _arena = SilkScene;
        _leader = leader;
        _committed = false;
        _watchesDead = dead;
        _heard = Time.unscaledTime;
        _heardNumber = 0;
        _leaderState = "";
        _wanted = null;
        _participants.Clear();
        _participants.Add(leader);
        _participants.Add(_username());
        _sharedSpot = entrance;
        DisableSilkPrompts(sequence);
        StartSilk();

        Send("joined", [leader, ..SpotValues(SilkScene)]);
        TestEventLog.Log("ending_follower_started", ("leader", leader), ("spectator", dead), ("from", state));
    }

    private void DisableSilkPrompts(PlayMakerFSM fsm) {
        foreach (var action in fsm.FsmStates.SelectMany(s => s.Actions)) {
            if (!action.Enabled || !SilkPromptActions.Contains(action.GetType().Name)) continue;

            action.Enabled = false;
            _disabled.Add(action);
        }
    }

    private int Binds => _sequence!.FsmVariables.FindFsmInt("Binds Performed")?.Value ?? 0;

    private FsmBool? SnareReady => _sequence!.FsmVariables.FindFsmBool("Soul Snare Ready");

    private void LeadSilk() {
        var state = _sequence!.ActiveStateName;
        if (SilkCommitted.Contains(state)) _committed = true;

        if (!_committed) {
            var hero = HeroController.SilentInstance;
            if (hero != null && hero.cState.dead && LivingOthersInScene) {
                ReleaseSilk("leader_died");
                return;
            }

            // Let go of the needolin without having bound: anybody may choose again
            if (state == FirstPrompt && Binds == 0 && _sequence.gameObject.name == SilkObject) {
                ReleaseSilk("let_go");
                return;
            }
        }

        var heard = OthersTakePart || !_committed && OthersInScene;
        if (!heard || state == _sentState && Time.unscaledTime - _sent < Heartbeat) return;

        _sentState = state;
        _sent = Time.unscaledTime;
        Send(
            "state", [
                Number(++_sequenceNumber), state, Number(Binds), SnareReady?.Value == true ? "1" : "0",
                _sequence.gameObject.name, ..SpotValues(SilkScene)
            ]
        );
    }

    /// <summary>Parts: kind, sender, number, state, binds, snare ready, sequence and the entrance, if any.</summary>
    private void OnSilkState(string sender, string[] parts) {
        var name = parts[6];
        if (name is not (SilkObject or CursedObject)) return;

        var state = parts[3];
        if (_role == Role.None) {
            // Came in while somebody is at it, or missed the "take"
            if (_pending == null && !_recorded && !SilkCommitted.Contains(state)) {
                OnSilkTake(sender, name, ParseSpot(parts, 7));
            }
            return;
        }

        if (_role != Role.Follower || sender != _leader) return;

        _heard = Time.unscaledTime;
        _sharedSpot ??= ParseSpot(parts, 7);
        var number = (int) Parse(parts[2]);
        if (number <= _heardNumber) return;

        _heardNumber = number;
        var snare = SnareReady;
        if (snare != null) {
            _ownSnare ??= snare.Value;
            snare.Value = parts[5] == "1";
        }

        // The state is told again and again, it is gone to once
        if (state == _leaderState) return;

        _leaderState = state;
        if (SilkCommitted.Contains(state)) _committed = true;
        if (SilkCommitted.Contains(state) || SilkInputStates.Contains(state) || SilkPrompts.Contains(state)) {
            _wanted = (state, (int) Parse(parts[4]));
        }
    }

    private void FollowSilk() {
        var own = _sequence!.ActiveStateName;
        // The own timers may get there before the leader's word does
        if (SilkCommitted.Contains(own)) _committed = true;

        // Came in after the boss died, and could not start the sequence when joining
        if (own == "Idle") StartSilk();
        ApplyLeaderState();

        if (_committed) return;

        if (Player(_leader) is not { IsInLocalScene: true }) ReleaseSilk("leader_gone");
        else if (Time.unscaledTime - _heard > SilentLeader) ReleaseSilk("leader_silent");
    }

    private void ApplyLeaderState() {
        if (_wanted is not { } wanted) return;

        var own = _sequence!.ActiveStateName;
        // The start of the sequence is seen as it is; the cursed one runs without input altogether
        if (SilkIntro.Contains(own) || _sequence.gameObject.name == CursedObject) return;

        _wanted = null;
        if (SilkCommitted.Contains(own)) return;

        var binds = _sequence.FsmVariables.FindFsmInt("Binds Performed");
        if (binds != null && SilkPrompts.Contains(wanted.State)) binds.Value = wanted.Binds;
        if (own == wanted.State) return;
        if (EnterSkippedBind(wanted.State, wanted.Binds, binds)) return;

        // A bind counts itself when it starts
        if (binds != null && SilkInputStates.Contains(wanted.State) && !wanted.State.StartsWith("Needolin")) {
            binds.Value = wanted.Binds - 1;
        }

        _sequence.SetState(wanted.State);
    }

    /// <summary>
    /// From the second stage on the leader's game came through "To Bind N", which changes the scene: at the second it
    /// puts the figure of Hornet away, as the boss is drawn with her from there on. A jump to the leader's state would
    /// leave that out and show two. So the stage is entered by that state, and missed earlier ones are made up.
    /// </summary>
    private bool EnterSkippedBind(string wanted, int binds, FsmInt? counter) {
        var parts = wanted.Split(' ');
        if (parts.Length != 2 || parts[0] is not ("Bind" or "Ready") || !int.TryParse(parts[1], out var stage)) {
            return false;
        }

        for (var level = 2; level <= stage; level++) {
            var name = "To Bind " + level;
            var switches = _sequence!.FsmStates.FirstOrDefault(s => s.Name == name)?.Actions
                .OfType<ActivateGameObject>()
                .Select(a => (Target: _sequence.Fsm.GetOwnerDefaultTarget(a.gameObject), On: a.activate.Value))
                .Where(a => a.Target != null)
                .ToArray();
            if (switches == null || switches.All(a => a.Target.activeSelf == a.On)) continue;

            TestEventLog.Log("ending_bind_caught_up", ("state", name), ("wanted", wanted), ("own", _sequence.ActiveStateName));
            if (level == stage) {
                // The state takes one off and the bind adds it again
                if (counter != null) counter.Value = binds;
                _sequence.SetState(name);
                return true;
            }

            foreach (var (target, on) in switches) target.SetActive(on);
        }

        return false;
    }

    /// <summary>
    /// No leader any more (gone, dead, silent, or they let go of the needolin): everybody is back at the prompt, with
    /// the binds that were done, and may go on.
    /// </summary>
    private void ReleaseSilk(string reason) {
        TestEventLog.Log(
            _role == Role.Leader ? "ending_leader_released" : "ending_follower_ended", ("leader", _leader),
            ("reason", reason)
        );
        foreach (var action in _disabled) action.Enabled = true;
        var sequence = _sequence;
        var snare = sequence ? SnareReady : null;
        if (snare != null && _ownSnare is { } own) snare.Value = own;

        Send("left");
        Reset();

        if (!sequence || !sequence!.isActiveAndEnabled || sequence.gameObject.name == CursedObject) return;

        var state = sequence.ActiveStateName;
        if (SnareStates.Contains(state)) {
            // The game's own way back from the needolin
            sequence.SetState("Needolin Cancel");
        } else if (PromptAfter(state) is { } prompt) {
            sequence.SetState(prompt);
        }
    }

    /// <summary>The prompt that a state of the binding leads to, null if none is to be set.</summary>
    private static string? PromptAfter(string state) => state switch {
        "Bind 1" or "Bind Burst 1" or "Lifeblood State? 2" => FirstPrompt,
        "Snare Break Effect" or "To Bind 2" or "Bind 2" or "Bind Burst 2" => "Ready 2",
        "To Bind 3" or "Bind 3" or "Bind Burst 3" => "Ready 3",
        "To Bind 4" or "Bind 4" or "Bind Burst 4" => "Ready 4",
        _ => null
    };

    /// <summary>Another player leads instead: their choice may be the other one.</summary>
    private void YieldSilk() {
        if (CurrentScene != SilkScene || !_sequence) return;

        _leaderState = "";
        if (SnareStates.Contains(_sequence!.ActiveStateName)) _sequence.SetState("Needolin Cancel");
    }

    /// <summary>What the sequence did to the own hero besides what every ending does.</summary>
    private static void GiveBackFromSilk() {
        var hero = HeroController.SilentInstance;
        var body = hero != null ? hero.GetComponent<Rigidbody2D>() : null;
        if (body != null) body.bodyType = RigidbodyType2D.Dynamic;
        // The binds switch the tools to "Cutscene", which also keeps the hero from losing health
        if (ToolItemManager.IsInCutscene) ToolItemManager.SetIsInCutscene(false);
        if (PlayerData.instance == null) return;

        PlayerData.instance.disablePause = false;
        PlayerData.instance.isInvincible = false;
    }
}
