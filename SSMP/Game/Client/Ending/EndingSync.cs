// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using TeamCherry.NestedFadeGroup;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using PmFsm = HutongGames.PlayMaker.Fsm;

namespace SSMP.Game.Client.Ending;

/// <summary>
/// The end of the Lost Lace fight. The player who takes Lace leads: the others of the room are led through the same
/// states of their own copy of the sequence, and see it from where the leader is. From the needle throw on each copy
/// runs by itself, so everybody gets the ending in their own save. The cutscenes are in EndingSync.Cinematics.cs, the
/// way back into the game is in EndingSync.WayBack.cs.
/// </summary>
internal partial class EndingSync {
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private const string Scene = "Abyss_Cocoon";
    private const string SequencePath = "Superjump Sequence";
    private const string FsmName = "Control";

    /// <summary>The states of the sequence in order, from the moment Lace is taken.</summary>
    private static readonly string[] States = [
        "Lift 1", "Lift 2", "Lift 3", "Look Back", "Silk Look", "Silk Scream", "Look Return", "Can Superjump",
        "Start Charge", "Charge New", "Charge Lv1", "Charge Lv2", "Charge Lv3", "Cancel Superjump", "Charged",
        "Superjump Throw", "Superjump Antic", "Superjump Launch", "Rising", "Crash", "Transition To Ending"
    ];

    /// <summary>From here on nothing is left to the input of the leader: the followers go on by themselves.</summary>
    private static readonly int CommitIndex = Array.IndexOf(States, "Superjump Throw");

    /// <summary>
    /// States that are over in the frame in which they start, so the leader never reports them: the first gives the
    /// camera free after the scream and shows the halo, the second starts the sound of the charge.
    /// </summary>
    private static readonly string[] InstantStates = ["Look Return", "Start Charge"];

    /// <summary>States before Lace can be taken, while spectators are kept to watch.</summary>
    private static readonly string[] BeforeTake = ["Start Pause", "Lace Rise Anim", "Interactible"];

    /// <summary>Actions that take or give silk, or prompt for input. A follower does not run them.</summary>
    private static readonly string[] LeaderOnlyActions = [
        "AddUsingSilk", "RemoveUsingSilk", "TakeSilkV2", "HeroRegenGainSilk", "HeroControllerMethods",
        "SendEventToRegisterDelay"
    ];

    private const float Heartbeat = 1f;

    /// <summary>
    /// A leader who is not heard for this long hangs. Otherwise there is no limit: they may take any time over her.
    /// </summary>
    private const float SilentLeader = 8f;

    /// <summary>The rise takes a few seconds. A spectator's dead hero may never get to its end by itself.</summary>
    private const float MaxRise = 20f;

    /// <summary>The speed that the sequence gives the hero for the rise.</summary>
    private const float RiseSpeed = 33f;

    /// <summary>How long a follower still rises after the leader is at the top.</summary>
    private const float RiseAfterLeader = 1f;

    /// <summary>How long a player who cannot follow yet (e.g. in the death animation) is waited for.</summary>
    private const float JoinWindow = 12f;

    private enum Role {
        None,
        Leader,
        Follower
    }

    private readonly NetClient _netClient;
    private readonly Dictionary<ushort, ClientPlayerData> _players;
    private readonly Func<string> _username;
    private readonly List<Hook> _hooks = [];

    private PlayMakerFSM? _sequence;
    private float _nextFind;

    private Role _role;
    private string _leader = "";
    private bool _committed;
    private bool _watchesDead;
    private float _heard;
    private float _sent;
    private string _sentState = "";
    private int _sequenceNumber;
    private int _heardNumber;
    private string _originalState = "";
    private float _risingSince;
    private float _leaderCrashed;
    private bool _riseRestored;

    /// <summary>Where the own hero stands as a follower, and which way they look.</summary>
    private (Vector2 Position, bool Right) _place;
    private readonly HashSet<string> _participants = [];

    /// <summary>The scene of the fight whose sequence the own player leads or follows.</summary>
    private string _arena = Scene;

    private (string Leader, Vector2 Position, bool Right, Spot? Entrance, float Deadline)? _pending;

    private readonly List<FsmStateAction> _disabled = [];
    private System.Action? _restoreRoom;
    private readonly HashSet<Renderer> _hidden = [];

    /// <summary>
    /// Another player of the room who has her while the own player does not follow (came in late, or could not join):
    /// Lace can not be taken until they are done or gone.
    /// </summary>
    private string? _holder;

    private float _holderHeard;
    private readonly Blocker _block;

    private class Blocker(EndingSync sync) : IInteractableBlocker {
        public bool IsBlocking => sync._holder != null;
    }

    private static EndingSync? _current;

    /// <summary>Whether the own player leads or follows the ending sequence right now.</summary>
    public static bool InSequence => _current is { _role: not Role.None };

    public EndingSync(NetClient netClient, Dictionary<ushort, ClientPlayerData> players, Func<string> username) {
        _netClient = netClient;
        _players = players;
        _username = username;
        _block = new Blocker(this);
        _current = this;
    }

    /// <summary>The sequence is only run by the players' own input and by this class, never set from outside.</summary>
    public static bool IsSequence(PlayMakerFSM fsm) =>
        fsm.FsmName == FsmName && fsm.gameObject.name == SequencePath || IsSilkSequence(fsm);

    private bool OthersInScene => _players.Values.Any(p => p.IsInLocalScene);

    private bool OthersTakePart => _participants.Any(name => name != _username() && IsConnected(name));

    private bool IsConnected(string name) => _players.Values.Any(p => p.Username == name);

    private ClientPlayerData? Player(string name) => _players.Values.FirstOrDefault(p => p.Username == name);

    private static string CurrentScene => SceneUtil.GetCurrentSceneName();

    public void RegisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnSceneChanged;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;

        Add(
            typeof(PmFsm).GetMethod("ProcessEvent", Members),
            (Action<Action<PmFsm, FsmEvent, FsmEventData>, PmFsm, FsmEvent, FsmEventData>) OnProcessEvent
        );
        RegisterCinematicHooks();
        Add(
            typeof(AudioManager).GetMethod(nameof(AudioManager.ApplyMusicCue), BindingFlags.Instance | BindingFlags.Public),
            (Action<Action<AudioManager, MusicCue, float, float, bool>, AudioManager, MusicCue, float, float, bool>)
            OnMusicCue
        );
        Reset();
    }

    public void DeregisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnSceneChanged;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;

        if (_role == Role.Follower && !_committed) Revert("disconnect");
        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        DeregisterCinematicHooks();
        ResetActThree();
        Reset();
    }

    private void Add(MethodBase? method, Delegate detour) {
        try {
            _hooks.Add(new Hook(method, detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {method?.DeclaringType?.Name}.{method?.Name} for the ending: {e.Message}");
        }
    }

    /// <summary>Forget the sequence: nobody leads, follows or waits any more.</summary>
    private void Reset() {
        ShowRemotePlayers();
        _role = Role.None;
        _leader = "";
        _committed = false;
        _watchesDead = false;
        _sentState = "";
        _sequenceNumber = 0;
        _heardNumber = 0;
        _participants.Clear();
        _pending = null;
        _disabled.Clear();
        _restoreRoom = null;
        _wayBackSpot = null;
        _sharedSpot = null;
        _holder = null;
        ResetSilk();
        ResetCinematics();
    }

    #region What the boss death mode asks

    /// <summary>
    /// Whether a spectator of this fight stays in the room: for the running sequence, or for one that somebody in the
    /// room who is alive can still start.
    /// </summary>
    public bool KeepsSpectators(string scene, BossDeathData? fight) {
        if (scene == SilkScene) return _netClient.IsConnected && SilkKeepsSpectators(fight);
        if (scene != Scene || !_netClient.IsConnected) return false;
        if (_role != Role.None || _pending != null || _holder != null) return true;
        if (!_sequence || !_players.Values.Any(p => p.IsInLocalScene && fight?.Spectators.Contains(p.Id) != true)) {
            return false;
        }

        // "Dormant" is also the state before the fight
        var state = _sequence!.ActiveStateName;
        return BeforeTake.Contains(state) || state == "Dormant" && fight?.Phase == BossFightPhase.Won;
    }

    /// <summary>An ending's prompt or the ending itself is on screen, where no text of the mod may lie.</summary>
    public bool OnScreen =>
        _role != Role.None || (CurrentScene == SilkScene && SilkShowsOwnHornet) ||
        (CurrentScene == Scene && _sequence && _sequence!.ActiveStateName == "Interactible");

    /// <summary>The player a spectator watches, if the sequence decides that.</summary>
    public ushort? SpectateTarget =>
        _role == Role.Follower && Player(_leader) is { IsInLocalScene: true } leader ? leader.Id : null;

    #endregion

    #region Messages

    /// <summary>Another player's message about the ending: the kind, the sender and the values.</summary>
    public void OnMessage(string[] parts) {
        if (parts.Length < 3 || parts[1] == _username()) return;

        // The fight that the message is about. What starts or moves a sequence only counts in its room
        var sender = parts[1];
        var arena = parts[2];
        parts = [parts[0], sender, ..parts.Skip(3)];
        if (parts[0] is "take" or "state" or "lies" && arena != CurrentScene) return;

        switch (parts[0]) {
            case "take" when arena == SilkScene && parts.Length >= 3:
                OnSilkTake(sender, parts[2], ParseSpot(parts, 3));
                break;
            case "state" when arena == SilkScene && parts.Length >= 7:
                OnSilkState(sender, parts);
                break;
            case "snared":
                _snarers.Add(sender.Replace("<", "").Replace(">", ""));
                break;
            case "lies" when arena == SilkScene:
                RaiseSilk(sender);
                break;
            case "take" when parts.Length >= 5:
                // With the leader's entrance, so that everybody comes back to the same spot
                var entrance = ParseSpot(parts, 5);
                OnTake(sender, new Vector2(Parse(parts[2]), Parse(parts[3])), parts[4] == "1", entrance);
                break;
            case "joined" when parts.Length >= 3:
                // Kept by everybody of the same leader, the cutscenes wait for all of them
                if (_role != Role.None && parts[2] == _leader) {
                    _sharedSpot ??= ParseSpot(parts, 3);
                    if (_participants.Add(sender)) {
                        TestEventLog.Log("ending_joined", ("player", sender), ("leader", _leader));
                    }
                }

                break;
            case "state" when parts.Length >= 4:
                if (_role == Role.Follower && sender == _leader) {
                    OnLeaderState((int) Parse(parts[2]), parts[3]);
                } else if (_role == Role.None) {
                    OnHolderState(sender, IndexOf(parts[3]));
                }

                break;
            case "lies":
                RaiseLace(sender);

                break;
            case "left":
                OnLeft(sender);
                break;
            case "at" when parts.Length >= 3:
                OnReached(sender, (int) Parse(parts[2]));
                break;
            case "skip" when parts.Length >= 3:
                if (_role == Role.Follower && sender == _leader) OnLeaderSkip((int) Parse(parts[2]));
                break;
        }
    }

    private void Send(string kind, params string[] values) {
        if (!_netClient.IsConnected) return;

        var arena = _role != Role.None ? _arena : CurrentScene;
        _netClient.UpdateManager.AddRoomData(
            new RoomData {
                Kind = RoomDataKind.Ending, Scene = arena,
                Payload = string.Join("\n", new[] { kind, _username(), arena }.Concat(values))
            }
        );
    }

    private void OnTake(string sender, Vector2 position, bool right, Spot? entrance) {
        if (CurrentScene != Scene && CurrentScene != SilkScene) return;

        // Two players took her at once: the first name leads, everybody comes to the same answer
        if (_role == Role.Leader) {
            if (_committed || string.CompareOrdinal(sender, _username()) > 0) return;

            TestEventLog.Log("ending_leader_yielded", ("to", sender));
            YieldSilk();
            _role = Role.None;
            _participants.Clear();
        } else if (_role == Role.Follower) {
            if (_committed || string.CompareOrdinal(sender, _leader) >= 0) return;

            _leader = sender;
            _leaderState = "";
            _wayBackSpot = entrance;
            _heardNumber = 0;
            _heard = Time.unscaledTime;
            _participants.Add(sender);
            _participants.Add(_username());
            _sharedSpot ??= entrance;
            Send("joined", [sender, ..SpotValues(_arena)]);
            TestEventLog.Log("ending_leader_chosen", ("leader", sender), ("own", false));
            return;
        }

        if (_pending is { } earlier && string.CompareOrdinal(sender, earlier.Leader) > 0) return;

        _pending = (sender, position, right, entrance, Time.unscaledTime + JoinWindow);
        TestEventLog.Log("ending_leader_chosen", ("leader", sender), ("own", false));
        TryJoin();
    }

    /// <summary>A sign of life of a player who has her, the own player not being with them.</summary>
    private void OnHolderState(string sender, int index) {
        if (CurrentScene != Scene || index < 0 || index >= CommitIndex && sender != _holder) return;

        if (_holder == null) TestEventLog.Log("ending_held", ("leader", sender));
        _holder = sender;
        _holderHeard = Time.unscaledTime;
        if (index < CommitIndex) RaiseLace(sender);
    }

    /// <summary>
    /// The sequence only starts in a game that saw her fall. Who came into the room afterwards is told by those who did
    /// (she lies there, or one of them has her), and has her rise in their own room.
    /// </summary>
    private void RaiseLace(string sender) {
        if (CurrentScene != Scene || _role != Role.None || _pending != null || _recorded || !SequenceReady ||
            _sequence!.ActiveStateName != "Dormant") return;

        TestEventLog.Log("ending_lace_raised", ("from", sender));
        _sequence.SetState("Lace Rise Anim");
    }

    /// <summary>While she lies here, say so for who comes in.</summary>
    private void TellThatSheLies() {
        if (_role != Role.None || !OthersInScene || _sequence!.ActiveStateName != "Interactible" ||
            Time.unscaledTime - _sent < Heartbeat) return;

        _sent = Time.unscaledTime;
        Send("lies");
    }

    /// <summary>Free again once the holder is gone or hangs. The prompt comes back by itself.</summary>
    private void WatchHolder() {
        if (_holder == null) return;

        if (_role != Role.None) _holder = null;
        else if (Player(_holder) is not { IsInLocalScene: true }) Release("leader_gone");
        else if (Time.unscaledTime - _holderHeard > SilentLeader) Release("leader_silent");
        else if (_sequence) {
            var interactible = _sequence!.GetComponent<InteractableBase>();
            if (interactible != null) interactible.AddBlocker(_block);
        }
    }

    private void Release(string reason) {
        TestEventLog.Log("ending_released", ("leader", _holder ?? ""), ("reason", reason));
        _holder = null;
    }

    private void OnLeft(string sender) {
        if (sender == _holder) Release("leader_left");
        _participants.Remove(sender);
        if (sender != _leader) return;

        if (_pending?.Leader == sender) _pending = null;
        if (_role == Role.Follower && !_committed) Revert("leader_left");
    }

    #endregion

    #region Follow

    private static int IndexOf(string state) => Array.IndexOf(States, state);

    private bool SequenceReady =>
        _sequence && _sequence!.isActiveAndEnabled && _sequence.ActiveStateName is not ("" or "Init");

    private void TryJoin() {
        if (_pending is not { } pending) return;

        if (CurrentScene == SilkScene) {
            TryJoinSilk(pending.Leader, pending.Entrance, pending.Deadline);
            return;
        }

        if (Time.unscaledTime > pending.Deadline || CurrentScene != Scene) {
            _pending = null;
            TestEventLog.Log("ending_follower_skipped", ("leader", pending.Leader), ("reason", "not_ready"));
            return;
        }

        var hero = HeroController.SilentInstance;
        if (!SequenceReady || hero == null) return;

        var dead = hero.cState.dead;
        // In the death animation: a spectator a moment later, or gone to the bench
        // A spectator of the whole world takes no part
        if (Spectate.WorldSpectator.IsSpectating ||
            dead && !BossDeathManager.IsHolding || hero.cState.hazardDeath || hero.cState.hazardRespawning ||
            hero.cState.transitioning) return;

        _pending = null;
        var state = _sequence!.ActiveStateName;
        var index = IndexOf(state);
        // Already further than the leader
        if (index >= CommitIndex) return;

        _role = Role.Follower;
        _arena = Scene;
        _leader = pending.Leader;
        _wayBackSpot = pending.Entrance;
        _sharedSpot = pending.Entrance;
        _committed = false;
        _watchesDead = dead;
        _heard = Time.unscaledTime;
        _heardNumber = 0;
        _originalState = index >= 0 ? "Interactible" : state;
        _participants.Clear();
        _participants.Add(_leader);
        _participants.Add(_username());

        _risingSince = _leaderCrashed = 0f;
        _riseRestored = false;
        _restoreRoom ??= RememberRoom(_sequence);
        DisableLeaderActions(_sequence);

        if (!dead) {
            TakeControl(hero);
            Place(hero, pending.Position, pending.Right);
            _place = (pending.Position, pending.Right);
        }

        var interactible = _sequence.GetComponent<InteractableBase>();
        if (interactible != null) interactible.Deactivate(false);

        // Lace is shown by the states before she can be taken
        if (index < 0 && state != "Interactible") _sequence.SetState("Lace Rise Anim");
        if (index < 0) _sequence.SetState("Lift 1");

        Send("joined", [_leader, ..SpotValues(_arena)]);
        TestEventLog.Log(
            "ending_follower_started", ("leader", _leader), ("spectator", dead), ("from", state),
            ("x", pending.Position.x), ("y", pending.Position.y)
        );
    }

    private static void TakeControl(HeroController hero) {
        FSMUtility.SendEventToGameObject(hero.gameObject, "FSM CANCEL");
        hero.RelinquishControl();
        hero.StopAnimationControl();
        PlayerData.instance.disableInventory = true;
    }

    private static void Place(HeroController hero, Vector2 position, bool right) {
        hero.transform.position = new Vector3(position.x, position.y, hero.transform.position.z);
        var body = hero.GetComponent<Rigidbody2D>();
        if (body != null) body.linearVelocity = Vector2.zero;
        if (right) hero.FaceRight();
        else hero.FaceLeft();
    }

    private void DisableLeaderActions(PlayMakerFSM fsm) {
        foreach (var action in fsm.FsmStates.SelectMany(s => s.Actions)) {
            if (!action.Enabled || !LeaderOnlyActions.Contains(action.GetType().Name)) continue;

            action.Enabled = false;
            _disabled.Add(action);
        }
    }

    private void OnLeaderState(int number, string state) {
        _heard = Time.unscaledTime;
        if (_committed && _leaderCrashed <= 0f && IndexOf(state) >= IndexOf("Crash")) _leaderCrashed = _heard;
        if (number <= _heardNumber || _committed || !SequenceReady) return;

        _heardNumber = number;
        var index = IndexOf(state);
        var own = IndexOf(_sequence!.ActiveStateName);
        if (index < 0) return;

        if (index >= CommitIndex) {
            Commit();
        } else if (own != index) {
            EnterInstantStates(own, index);
            _sequence.SetState(state);
        }
    }

    /// <summary>What the states between two reported ones do that nobody reports.</summary>
    private void EnterInstantStates(int from, int to) {
        foreach (var state in InstantStates) {
            var index = IndexOf(state);
            if (from >= index || index >= to) continue;

            _sequence!.SetState(state);
            TestEventLog.Log("ending_state_added", ("state", state));
        }
    }

    /// <summary>The rest of the sequence needs no input: from here on it runs here as for the leader.</summary>
    private void Commit() {
        _committed = true;
        var leader = Player(_leader);
        var hero = HeroController.SilentInstance;
        if (!_watchesDead && hero != null && leader is { IsInLocalScene: true, PlayerContainer: not null }) {
            var position = leader.PlayerContainer!.transform.position;
            hero.transform.position = new Vector3(position.x, position.y, hero.transform.position.z);
        }

        TestEventLog.Log("ending_committed", ("leader", _leader), ("spectator", _watchesDead));
        var own = IndexOf(_sequence!.ActiveStateName);
        if (own >= CommitIndex) return;

        EnterInstantStates(own, CommitIndex);
        _sequence.SetState("Superjump Throw");
    }

    /// <summary>
    /// The leader is gone before the cutscene: the room as it was, so that the player can take Lace themselves.
    /// </summary>
    private void Revert(string reason) {
        if (_arena == SilkScene) {
            ReleaseSilk(reason);
            return;
        }

        TestEventLog.Log("ending_follower_ended", ("leader", _leader), ("reason", reason));
        var sequence = _sequence;
        var restore = _restoreRoom;
        var dead = _watchesDead;
        foreach (var action in _disabled) action.Enabled = true;
        Send("left");
        Reset();

        if (!dead) GiveControlBack();
        if (!sequence || !sequence!.isActiveAndEnabled) return;

        try {
            // A boss that died before this player saw it sends no second signal
            sequence.SetState(_originalState is "Dormant" or "" ? "Start Pause" : _originalState);
            restore?.Invoke();
            // The entry of the state again, over what was just restored
            if (sequence.ActiveStateName == "Interactible") sequence.SetState("Interactible");
        } catch (Exception e) {
            Logger.Error($"Could not restore the ending sequence:\n{e}");
        }
    }

    /// <summary>Everything that the sequence did to the own hero and camera.</summary>
    private static void GiveControlBack() {
        var hero = HeroController.SilentInstance;
        if (hero != null) {
            DestroyDummy(hero);
            var renderer = hero.GetComponent<MeshRenderer>();
            if (renderer != null) renderer.enabled = true;
            hero.AffectedByGravity(true);
            hero.SetSilkRegenBlocked(false);
            var body = hero.GetComponent<Rigidbody2D>();
            if (body != null) body.linearVelocity = Vector2.zero;
            InteractManager.BlockingInteractable = null;
            hero.RegainControl(false);
            hero.StartAnimationControl();
        }

        if (PlayerData.instance != null) PlayerData.instance.disableInventory = false;
        ResetCamera();
    }

    private static void ResetCamera() {
        var cameras = GameCameras.SilentInstance;
        if (cameras == null) return;

        cameras.StopCameraShake();
        cameras.forceCameraAspect.SetFovOffset(0f, 0f, AnimationCurve.Linear(0f, 0f, 1f, 1f));
        cameras.cameraTarget.SetSuperJump(false, 0f);
    }

    /// <summary>The picture of Hornet that the sequence moves to the hero, so it goes on into other rooms.</summary>
    private static void DestroyDummy(HeroController hero) {
        var dummy = hero.transform.Find("Hornet Dummy");
        if (dummy != null) Object.Destroy(dummy.gameObject);
    }

    /// <summary>What the objects of the sequence look and sound like now.</summary>
    private static System.Action RememberRoom(PlayMakerFSM fsm) {
        var roots = new List<GameObject> { fsm.gameObject };
        roots.AddRange(
            fsm.FsmVariables.GameObjectVariables
               // Not the whole fight, the hero or the camera
               .Where(v => v.Name is not ("Boss Scene" or "Hero" or "Camera Target" or "CamLocks"))
               .Select(v => v.Value)
               .Where(o => o && o.scene == fsm.gameObject.scene)
        );

        var restore = new List<System.Action>();
        foreach (var part in roots.SelectMany(r => r.GetComponentsInChildren<Transform>(true)).Distinct()) {
            var gameObject = part.gameObject;
            var active = gameObject.activeSelf;
            restore.Add(() => {
                if (gameObject && gameObject.activeSelf != active) gameObject.SetActive(active);
            });

            foreach (var renderer in gameObject.GetComponents<Renderer>()) {
                var enabled = renderer.enabled;
                restore.Add(() => {
                    if (renderer) renderer.enabled = enabled;
                });
            }

            foreach (var group in gameObject.GetComponents<NestedFadeGroupBase>()) {
                var alpha = group.AlphaSelf;
                restore.Add(() => {
                    if (group) group.AlphaSelf = alpha;
                });
            }

            var animator = gameObject.GetComponent<Animator>();
            if (animator && animator.isActiveAndEnabled && animator.runtimeAnimatorController) {
                var state = animator.GetCurrentAnimatorStateInfo(0).fullPathHash;
                restore.Add(() => {
                    if (animator && animator.isActiveAndEnabled) animator.Play(state, 0, 1f);
                });
            }

            foreach (var source in gameObject.GetComponents<AudioSource>()) {
                var playing = source.isPlaying;
                restore.Add(() => {
                    if (source && !playing) source.Stop();
                });
            }
        }

        return () => {
            foreach (var action in restore) action();
        };
    }

    /// <summary>One Hornet on screen: the others are not drawn while the sequence runs.</summary>
    private void HideRemotePlayers() {
        foreach (var player in _players.Values) {
            if (!player.IsInLocalScene || player.PlayerContainer == null) continue;

            foreach (var renderer in player.PlayerContainer.GetComponentsInChildren<Renderer>()) {
                if (!renderer.enabled) continue;

                renderer.enabled = false;
                _hidden.Add(renderer);
            }
        }
    }

    private void ShowRemotePlayers() {
        foreach (var renderer in _hidden) {
            if (renderer) renderer.enabled = true;
        }

        _hidden.Clear();
    }

    #endregion

    #region Every frame

    private void OnProcessEvent(
        Action<PmFsm, FsmEvent, FsmEventData> orig, PmFsm self, FsmEvent fsmEvent, FsmEventData eventData
    ) {
        // Cheap checks first, every event of every FSM comes through here
        if (_sequence && ReferenceEquals(self, _sequence!.Fsm) && IsSilkSequence(_sequence)) {
            if (SilkAllows(fsmEvent?.Name)) orig(self, fsmEvent!, eventData);
            return;
        }

        if (_role != Role.None && _sequence && ReferenceEquals(self, _sequence!.Fsm)) {
            // A follower is moved by the leader's states only
            if (_role == Role.Follower && !_committed) return;
            if (self.ActiveStateName == "Crash" && fsmEvent?.Name == "FINISHED" && HoldsAtCrash()) return;
        }

        orig(self, fsmEvent!, eventData);
    }

    private void OnUpdate() {
        if (!_netClient.IsConnected) return;

        try {
            TrackEntrance();
            UpdateCinematics();
            UpdateActThree();
            if (CurrentScene == SilkScene) {
                UpdateSilk();
                return;
            }

            if (CurrentScene != Scene) return;

            FindSequence();
            WatchHolder();
            TryJoin();
            if (!_sequence) return;

            // As the room is before anybody takes her, for a follower whose leader goes away
            if (_role == Role.None && _restoreRoom == null && _sequence!.ActiveStateName == "Interactible") {
                _restoreRoom = RememberRoom(_sequence);
            }

            if (_role == Role.None) WatchForTake();
            if (_role == Role.None) TellThatSheLies();
            if (_role == Role.Leader) Lead();
            if (_role == Role.Follower) Follow();
            if (_role != Role.None && OthersTakePart) HideRemotePlayers();
        } catch (Exception e) {
            Logger.Error($"Ending sync failed:\n{e}");
            if (_role == Role.Follower && !_committed) Revert("error");
        }
    }

    private void FindSequence() {
        if (_sequence || Time.unscaledTime < _nextFind) return;

        _nextFind = Time.unscaledTime + 0.5f;
        var room = GameObject.Find("Boss Control");
        var owner = room ? room.transform.Find(SequencePath) : null;
        if (owner) _sequence = owner!.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == FsmName);
    }

    /// <summary>Only the own input brings the sequence from "Interactible" into these states.</summary>
    private void WatchForTake() {
        var index = IndexOf(_sequence!.ActiveStateName);
        if (index < 0 || index >= CommitIndex || _recorded || _pending != null) return;

        var hero = HeroController.SilentInstance;
        if (hero == null) return;

        _role = Role.Leader;
        _arena = Scene;
        _leader = _username();
        _committed = false;
        _watchesDead = false;
        _originalState = "Interactible";
        _participants.Clear();
        _participants.Add(_leader);
        _wayBackSpot = _entrance;
        _risingSince = _leaderCrashed = 0f;
        _riseRestored = false;
        var alone = !OthersInScene;
        if (!alone) {
            var position = hero.transform.position;
            string[] values = [Number(position.x), Number(position.y), hero.cState.facingRight ? "1" : "0"];
            Send("take", [..values, ..SpotValues(Scene)]);
        }

        TestEventLog.Log("ending_leader_chosen", ("leader", _leader), ("own", true), ("alone", alone));
    }

    private void Lead() {
        var state = _sequence!.ActiveStateName;
        var index = IndexOf(state);
        if (index < 0) return;

        if (index >= CommitIndex) _committed = true;

        // Died while still holding her (the sequence would go on by the input): free for the others
        var hero = HeroController.SilentInstance;
        if (!_committed && hero != null && hero.cState.dead) {
            _watchesDead = true;
            Revert("leader_died");
            ResetCamera();
            return;
        }

        LeadRise(state, hero);

        // The sign of life: for the followers, and for who came in since, so that they can not take her
        var heard = OthersTakePart || !_committed && OthersInScene;
        if (!heard || state == _sentState && Time.unscaledTime - _sent < Heartbeat) return;

        _sentState = state;
        _sent = Time.unscaledTime;
        Send("state", Number(++_sequenceNumber), state);
    }

    /// <summary>A leader's hero can lose the speed of the rise too, and the ending would never be reached.</summary>
    private void LeadRise(string state, HeroController? hero) {
        if (state != "Rising" || hero == null) return;

        if (_risingSince <= 0f) _risingSince = Time.unscaledTime;
        else if (Time.unscaledTime - _risingSince > MaxRise) {
            TestEventLog.Log("ending_rise_ended", ("leaderAtTop", false), ("y", hero.transform.position.y));
            _sequence!.SetState("Crash");
        } else {
            KeepRising(hero);
        }
    }

    private void Follow() {
        var hero = HeroController.SilentInstance;
        // A spectator's hero goes where the leader's is, the picture of Hornet is moved with it
        if (_watchesDead && hero != null && Player(_leader) is { IsInLocalScene: true, PlayerContainer: not null } shown) {
            var position = shown.PlayerContainer!.transform.position;
            hero.transform.position = new Vector3(position.x, position.y, hero.transform.position.z);
        }

        if (!_watchesDead && hero != null) HoldControl(hero);

        if (_committed) {
            if (_sequence!.ActiveStateName != "Rising") return;

            if (_risingSince <= 0f) _risingSince = Time.unscaledTime;
            else if (Time.unscaledTime - _risingSince > MaxRise ||
                     _leaderCrashed > 0f && Time.unscaledTime - _leaderCrashed > RiseAfterLeader) {
                TestEventLog.Log(
                    "ending_rise_ended", ("leaderAtTop", _leaderCrashed > 0f),
                    ("y", hero != null ? hero.transform.position.y : 0f)
                );
                _sequence.SetState("Crash");
            } else if (!_watchesDead && hero != null) KeepRising(hero);

            return;
        }

        if (Player(_leader) is not { IsInLocalScene: true }) Revert("leader_gone");
        else if (Time.unscaledTime - _heard > SilentLeader) Revert("leader_silent");
    }

    /// <summary>
    /// An own "take", attack or jump that was still running when the sequence began gives control back when it ends:
    /// the follower could walk around, and stayed on the ground at the launch.
    /// </summary>
    private void HoldControl(HeroController hero) {
        if (hero.cState.dead || hero.controlReqlinquished && !hero.acceptingInput) return;

        TestEventLog.Log(
            "ending_control_held", ("state", _sequence!.ActiveStateName), ("x", hero.transform.position.x),
            ("y", hero.transform.position.y)
        );
        TakeControl(hero);
        if (!_committed) Place(hero, _place.Position, _place.Right);
    }

    /// <summary>The sequence sets the speed once. Whatever takes it from this hero must not leave them behind.</summary>
    private void KeepRising(HeroController hero) {
        var body = hero.GetComponent<Rigidbody2D>();
        if (body == null || body.linearVelocity.y > RiseSpeed * 0.9f) return;

        if (!_riseRestored) {
            _riseRestored = true;
            TestEventLog.Log(
                "ending_rise_restored", ("y", hero.transform.position.y), ("speed", body.linearVelocity.y),
                ("gravity", body.gravityScale), ("body", body.bodyType.ToString())
            );
        }

        hero.AffectedByGravity(false);
        body.linearVelocity = new Vector2(0f, RiseSpeed);
    }

    private void OnSceneChanged(UnityEngine.SceneManagement.Scene from, UnityEngine.SceneManagement.Scene to) {
        _sequence = null;
        _nextFind = 0f;
        _pending = null;
        _holder = null;
        ShowRemotePlayers();
        OnCinematicScene(to.name);

        if (to.name == "Menu_Title") {
            Reset();
            return;
        }

        if (_role == Role.None) _restoreRoom = null;
        // After the ending is recorded the sequence is meant to leave the room
        if (_role == Role.None || _recorded || RankOf(to.name) > 0 || _returning) return;

        // Left the sequence before its end (e.g. /return force, or the server moved the player)
        TestEventLog.Log("ending_follower_ended", ("leader", _leader), ("reason", "left_scene"), ("scene", to.name));
        var dead = _watchesDead;
        var silk = _arena == SilkScene;
        Send("left");
        Reset();
        if (dead) return;

        GiveControlBack();
        if (silk) GiveBackFromSilk();
    }

    #endregion

    private static string Number(float value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static float Parse(string value) => float.Parse(value, CultureInfo.InvariantCulture);
}
