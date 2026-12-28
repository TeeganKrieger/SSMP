// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Entity.Action;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// The talks of <see cref="BossStarterTable.TalkIntros"/>. A player who ends one has the scene host's boss start the
/// fight; once it runs, the talk of everybody else ends and their room is opened as the starting player's is. A box
/// of an NPC under a boss that is still open in a running fight is closed as well, and so is a talk whose NPC on an
/// enemy was switched off and nothing gives the player back.
/// </summary>
internal class IntroTalkSync {
    private const float Interval = 0.1f;

    /// <summary>How long the scene host waits for its boss to be ready.</summary>
    private const float RequestSeconds = 10f;

    /// <summary>After this long without a fight the talk of the starting player can be set off again.</summary>
    private const float AnswerSeconds = 12f;

    /// <summary>How long a boss fights without the end of a talk before the fight counts as started.</summary>
    private const float UnaskedSeconds = 4f;

    /// <summary>A repeatable fight whose boss has waited this long again is over.</summary>
    private const float WaitsAgainSeconds = 5f;

    /// <summary>The roar at the start of a fight, after which the host's camera locks of the intro go.</summary>
    private const float RoarSeconds = 4f;

    /// <summary>A fight that runs this long has no intro box left.</summary>
    private const float SafetySeconds = 2f;

    /// <summary>An NPC that waits for a range that is off this long can not be talked to anymore.</summary>
    private const float RangeSeconds = 1.5f;

    /// <summary>The longest the turn of the boss at the end of a talk takes.</summary>
    private const float WaitSeconds = 6f;

    /// <summary>A talk on a switched off NPC of a copy is given this long to be ended by the game.</summary>
    private const float LostSeconds = 5f;

    /// <summary>How often a walk up is told to the scene host, and how many times.</summary>
    private const float ArriveSeconds = 3f;
    private const int ArriveTries = 5;

    /// <summary>How long everybody has to have lost before a duel is ended.</summary>
    private const float LostAllSeconds = 3f;
    /// <summary>How long after its record ended a duel still spares who dies.</summary>
    private const float AfterDuelSeconds = 30f;

    /// <summary>How long a duel that counts as running may be without its boss before it is ended.</summary>
    private const float GoneSeconds = 3f;

    private const float UnmetSeconds = 1f;

    /// <summary>How long a duel goes on with no living player in its range.</summary>
    private const float NobodySeconds = 10f;

    /// <summary>
    /// How long the boss of a duel that is over may be away from where it is talked to before it is set back there:
    /// while nobody is near, while somebody could see it, and while it is on its way.
    /// </summary>
    private const float AwaySeconds = 4f;

    private const float SeenAwaySeconds = 12f;
    private const float UnderwaySeconds = 20f;
    private const float SeenDistance = 22f;
    private const float HomeHeight = 1.5f;
    private const int MaxReturns = 3;

    /// <summary>How often a player who has lost says so, and how long that counts.</summary>
    private const float OutSeconds = 1f;
    private const float OutValidSeconds = 3f;

    private readonly NetClient _netClient;
    private readonly EntityManager _entityManager;
    private readonly ArenaSync _arenaSync;
    private readonly Func<int> _others;
    private readonly Action _duelOver;

    /// <summary>Tells this game apart from the others in what the players of a room count.</summary>
    private readonly string _token = Guid.NewGuid().ToString("N");

    private bool OthersInScene => _others() > 0;

    private sealed class State {
        /// <summary>The fight was handled for this player.</summary>
        public bool Done;
        /// <summary>Scene host: the boss was seen waiting for the talk, and since when it no longer does.</summary>
        public bool BossWaited;
        public float BossLeftAt = -1f;
        /// <summary>Scene host: since when the boss of a running repeatable fight waits for the talk again.</summary>
        public float WaitsSince = -1f;
        /// <summary>The NPC FSM that was switched off.</summary>
        public PlayMakerFSM? Off;
        /// <summary>When this player asked the scene host to start, or -1.</summary>
        public float Asked = -1f;
        /// <summary>Scene host: until when a request waits for the boss, or -1.</summary>
        public float Requested = -1f;
        public float LocksOff = -1f;
        /// <summary>Scene host: the NPC whose own talk started the fight, which is told to the server once.</summary>
        public PlayMakerFSM? Sent;
        public float WaitingSince = -1f;
        public float RangeOffSince = -1f;
        /// <summary>The NPC FSM that entered its end state, which it may leave at once by switching itself off.</summary>
        public PlayMakerFSM? Ended;
        /// <summary>Scene host: until when a walk up of another player waits for the room, or -1.</summary>
        public float Arrived = -1f;
        public float NextArrive;
        public int Arrivals;
        /// <summary>The boss of this room load: the room is loaded anew under the same name by a lost duel.</summary>
        public GameObject? Boss;
        /// <summary>Scene host: since when a duel counts as running that its boss is not in, or -1.</summary>
        public float GoneSince = -1f;
        /// <summary>The other players who have lost this duel, with when they last said so.</summary>
        public readonly Dictionary<string, float> Out = new();
        public float LostAllSince = -1f;
        /// <summary>A duel ran in this room and its boss has not been back where it is talked to since.</summary>
        public bool Duelled;
        /// <summary>When a duel was last seen running.</summary>
        public float LastRunning = float.NegativeInfinity;
        /// <summary>Scene host: since when that boss has been away, or -1, and how often it was set back.</summary>
        public float AwaySince = -1f;
        public int Returns;
        /// <summary>The other players in the room while the duel ran.</summary>
        public int Others;
        /// <summary>The range of the duel in this room load.</summary>
        public AlertRange? Range;
        /// <summary>Scene host: since when no living player has been in that range, or -1.</summary>
        public float NobodySince = -1f;
        /// <summary>Scene host: since when a boss met before has not heard of it, or -1.</summary>
        public float UnmetSince = -1f;

        /// <summary>Control was given back for a talk that ended in a running fight: once, not for as long as it stays ended.</summary>
        public bool LateReleased;
    }

    /// <summary>The duel this player has lost and not joined again. Kept over the room being loaded anew.</summary>
    private string? _lost;
    private float _nextOut;

    private readonly Dictionary<string, State> _states = new();
    private string _scene = "";
    private float _nextTick;
    private float _fightSince = -1f;
    private bool _checked;
    private int _health;
    private Hook? _talkHook;
    private Hook? _stateHook;

    /// <summary>
    /// The NPC of this player's last talk on an enemy whose script runs elsewhere, with its names for the log. Kept
    /// apart from <see cref="_talker"/>: the safety net needs it after the NPC is destroyed or the enemy is gone.
    /// </summary>
    private PlayMakerNPC? _held;
    private string _heldName = "";

    /// <summary>Since when that NPC is off, and who had the control of the hero then.</summary>
    private float _lostSince = -1f;
    private int _lostVersion;

    /// <summary>The NPC that last opened a dialogue box for this player.</summary>
    private PlayMakerNPC? _talker;

    public IntroTalkSync(
        NetClient netClient, EntityManager entityManager, ArenaSync arenaSync, Func<int> others, Action duelOver
    ) {
        _netClient = netClient;
        _entityManager = entityManager;
        _arenaSync = arenaSync;
        _others = others;
        _duelOver = duelOver;
    }

    /// <summary>This player was moved into the running fight: they fight again.</summary>
    public void OnFightJoined() => _lost = null;

    public void RegisterHooks() {
        FinishedTalker = FindFinishedTalker;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
        EventHooks.SparesDeath.Add(SparesDeath);
        Room.DuelLossSync.Running["Library_09"] = () => BossStarterTable.TalkIntros.Any(
            i => i.Duel != null && i.Scene == "Library_09" && _arenaSync.IsFightStarted(i.Key)
        );
        try {
            _talkHook = new Hook(
                typeof(PlayMakerNPC).GetMethod(
                    "OnStartDialogue", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                ),
                new Action<Action<PlayMakerNPC>, PlayMakerNPC>((orig, self) => {
                    _talker = self;
                    _held = !IsHost && OnRemoteEnemy(self.transform) ? self : null;
                    if (_held is not null) {
                        var parent = self.transform.parent;
                        _heldName = parent == null ? self.name : parent.name + "/" + self.name;
                    }

                    orig(self);
                })
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook the start of a talk: {e.Message}");
        }

        try {
            _stateHook = new Hook(
                typeof(HutongGames.PlayMaker.Fsm).GetMethod(
                    nameof(HutongGames.PlayMaker.Fsm.EnterState), BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                ),
                new Action<Action<HutongGames.PlayMaker.Fsm, FsmState>, HutongGames.PlayMaker.Fsm, FsmState>((orig, self, state) => {
                    NoteEnd(self, state);
                    orig(self, state);
                })
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook the end of a talk: {e.Message}");
        }
    }

    /// <summary>
    /// The end of a talk is seen as it happens: Garmond's NPC switches itself off in that very state, so no later look
    /// finds it there.
    /// </summary>
    private void NoteEnd(HutongGames.PlayMaker.Fsm fsm, FsmState state) {
        foreach (var intro in BossStarterTable.TalkIntros) {
            if (state.Name != intro.Started || intro.Scene != _scene || fsm.Name != intro.Fsm) continue;

            var npc = fsm.GameObject;
            if (npc == null || npc.name != intro.Npc) continue;

            var boss = npc.transform.parent;
            if (boss == null || !boss.name.StartsWith(intro.Boss, StringComparison.Ordinal)) continue;

            Get(intro).Ended = fsm.FsmComponent;
        }
    }

    /// <summary>
    /// The talk NPC of a boss whose fight it has started, or null: for a new scene host, whose original never talked.
    /// </summary>
    public static Func<GameObject, GameObject?>? FinishedTalker { get; private set; }

    private GameObject? FindFinishedTalker(GameObject host) {
        var scene = SceneUtil.GetCurrentSceneName();
        var fsm = host.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        foreach (var intro in BossStarterTable.TalkIntros) {
            if (intro.Scene != scene || intro.Boss != host.name || !_arenaSync.IsFightStarted(intro.Key)) continue;

            // Still in the state that waits for the talk: somebody has to send the start
            if (fsm != null && fsm.Fsm.ActiveState?.Transitions.Any(t => t.EventName == intro.Event) == true) continue;

            var npc = host.transform.Find(intro.Npc);
            if (npc != null) return npc.gameObject;
        }

        return null;
    }

    public void DeregisterHooks() {
        FinishedTalker = null;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
        EventHooks.SparesDeath.Remove(SparesDeath);
        Room.DuelLossSync.Running.Remove("Library_09");
        _talkHook?.Dispose();
        _talkHook = null;
        _stateHook?.Dispose();
        _stateHook = null;
        _talker = null;
        _held = null;
        _lost = null;
        _states.Clear();
        _scene = "";
    }

    /// <summary>A player of the room finished a talk: the scene host's boss starts.</summary>
    public void OnPulse(string[] parts) {
        // Also kept by the others: any of them may be the scene host next
        if (parts.Length < 3) return;

        var intro = BossStarterTable.TalkIntros.FirstOrDefault(i => i.Key == parts[2]);
        if (intro == null) return;

        if (parts[1] == "start") Get(intro).Requested = Time.unscaledTime + RequestSeconds;
        else if (parts[1] == "arrive") Get(intro).Arrived = Time.unscaledTime + RequestSeconds;
        else if (parts[1] == "over" && intro.Duel != null) SayGone(intro.Duel);
        else if (parts[1] == "out" && parts.Length > 3) {
            var known = Get(intro).Out;
            if (!known.ContainsKey(parts[3])) GamePatcher.HoldSparRange();
            known[parts[3]] = Time.unscaledTime;
        }
    }

    private bool IsHost => _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost;

    private State Get(BossStarterTable.TalkIntro intro) {
        if (!_states.TryGetValue(intro.Key, out var state)) _states[intro.Key] = state = new State();
        return state;
    }

    private void OnUpdate() {
        if (Time.unscaledTime < _nextTick) return;
        _nextTick = Time.unscaledTime + Interval;

        var scene = SceneUtil.GetCurrentSceneName();
        if (scene != _scene) {
            _scene = scene;
            _states.Clear();
            _fightSince = -1f;
            _checked = false;
        }

        if (!_netClient.IsConnected || !_entityManager.IsSceneRoleDetermined) return;

        try {
            CloseLostTalk();
            CloseSwitchedOffTalk();
            foreach (var intro in BossStarterTable.TalkIntros) {
                if (intro.Scene == scene) Tick(intro);
            }

            HideDefeated();
            AttachDefeatNpc();
            SafetyNet();
        } catch (Exception e) {
            Logger.Warn($"Could not handle an intro talk: {e.Message}");
        }
    }

    private Entity.Entity? FindBoss(string name) =>
        _entityManager.ActiveEntities.FirstOrDefault(e => e.Object.Host != null && e.Object.Host.name == name);

    /// <summary>The copy of the boss that is this player's: the original on the scene host.</summary>
    private GameObject? Local(Entity.Entity boss) => IsHost ? boss.Object.Host : boss.Object.Client;

    private PlayMakerFSM? NpcFsm(BossStarterTable.TalkIntro intro, Entity.Entity boss) {
        var npc = Local(boss)?.transform.Find(intro.Npc);
        return npc == null
            ? null
            : npc.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == intro.Fsm);
    }

    private void Tick(BossStarterTable.TalkIntro intro) {
        if (FindBoss(intro.Boss) is not { } boss) return;

        var state = Get(intro);
        if (state.Boss != boss.Object.Host) {
            // A new room for this player: they are let into a running fight as anyone who comes late
            state.Boss = boss.Object.Host;
            state.Done = false;
            state.BossWaited = false;
            state.BossLeftAt = -1f;
            state.WaitsSince = -1f;
            state.Off = null;
            state.Sent = null;
            state.Asked = -1f;
            state.LocksOff = -1f;
            state.GoneSince = -1f;
            state.Range = null;
            state.NobodySince = -1f;
            state.UnmetSince = -1f;
        }

        var npc = NpcFsm(intro, boss);
        var npcState = npc != null && npc.isActiveAndEnabled ? npc.ActiveStateName : "";
        var started = _arenaSync.IsFightStarted(intro.Key);
        if (intro.Repeat is { } repeat) {
            if (IsHost && started && EndUnwon(intro, boss, state)) started = false;
            // Before the talk counts as ended again: this player would ask for the fight without having said yes
            if (!started && state.Done && npc != null && npcState == intro.Started) {
                npc.SendEvent(repeat.Cancel);
                npcState = npc.ActiveStateName;
            }
        }
        var endedNow = npc != null && state.Ended == npc;
        var ended = endedNow || npc != null && npcState == intro.Started;
        if (!ended) state.LateReleased = false;
        state.Ended = null;
        if (!started && intro.Arrive != null && npc != null) Arrive(intro, boss, state, npc);
        if (intro.Duel != null) Duel(intro, boss, state, started);
        // A talk that ends while a fight counts as running: nothing will come of it, but it holds the player
        if (!IsHost && started && state.Done && (endedNow || ended && !state.LateReleased)) {
            state.LateReleased = true;
            Release();
            TestEventLog.Log("intro_talk_late", ("scene", intro.Scene), ("npc", intro.Npc));
        }

        if (IsHost) {
            if (!started && ended && state.Sent != npc) {
                state.Sent = npc;
                _arenaSync.SendFightStarted(intro.Key);
                started = true;
                state.Done = true;
                TestEventLog.Log("intro_talk_started", ("scene", intro.Scene), ("by", "scene_host"));
            }

            if (state.Requested >= 0f) started |= StartForOther(intro, boss, state, started);

            // A fight that no talk started ends everybody's talk as well
            if (!started && intro.Arrive == null && intro.Duel == null && FightsUnasked(intro, boss, state)) {
                _arenaSync.SendFightStarted(intro.Key);
                started = true;
                TestEventLog.Log("intro_talk_started", ("scene", intro.Scene), ("by", "boss"));
            }
        } else if (!started && ended && state.Asked < 0f && OthersInScene) {
            state.Asked = Time.unscaledTime;
            _netClient.UpdateManager.AddRoomData(
                new RoomData { Kind = RoomDataKind.Pulse, Scene = _scene, Payload = "talk|start|" + intro.Key }
            );
            // The copy of the boss does not roar, which would give control back
            Release();
            TestEventLog.Log("intro_talk_asked", ("scene", intro.Scene), ("npc", intro.Npc));
        }

        if (!started) {
            if (_lost == intro.Key && _arenaSync.IsFightOver(intro.Key)) _lost = null;
            if (!IsHost && npc != null) Unstick(intro, state, npc, npcState);
            if (npc != null) RestoreRange(intro, boss, state, npc, npcState);

            // The fight was reset without the room being loaded again
            if (state.Off != null) state.Off.enabled = true;
            state.Off = null;
            state.LocksOff = -1f;
            if (state.Done) {
                state.Done = false;
                state.Asked = -1f;
                state.Sent = null;
            } else if (state.Asked >= 0f && Time.unscaledTime - state.Asked > AnswerSeconds) {
                state.Asked = -1f;
                // Switched off by its own end: on again it starts over, so the talk can be had once more
                if (npc != null && !npc.gameObject.activeSelf) npc.gameObject.SetActive(true);
                else if (npc != null && npc.ActiveStateName == intro.Started) npc.SetState("Idle");
                TestEventLog.Log("intro_talk_unanswered", ("scene", intro.Scene), ("npc", intro.Npc));
            }

            return;
        }

        if (state.LocksOff >= 0f && Time.unscaledTime >= state.LocksOff) {
            state.LocksOff = -1f;
            Switch(boss, intro.OffAfterRoar, false);
        }

        // Once, when the copy of this player is there
        if (!state.Done && npc != null) Open(intro, boss, state, npc);
    }

    /// <summary>
    /// Scene host: end the record of a repeatable fight whose boss lives and waits for the talk again (lost, left, or
    /// the room was loaded anew), so that it can be accepted once more.
    /// </summary>
    private bool EndUnwon(BossStarterTable.TalkIntro intro, Entity.Entity boss, State state) {
        var host = boss.Object.Host;
        var fsm = host == null || !host.activeInHierarchy
            ? null
            : host.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        var life = host == null ? null : host.GetComponent<HealthManager>();
        if (fsm == null || !fsm.isActiveAndEnabled || life == null || life.isDead || !Waits(fsm, intro.Event)) {
            state.WaitsSince = -1f;
            return false;
        }

        if (state.WaitsSince < 0f) state.WaitsSince = Time.unscaledTime;
        if (Time.unscaledTime - state.WaitsSince < WaitsAgainSeconds) return false;

        state.WaitsSince = -1f;
        state.BossWaited = false;
        state.BossLeftAt = -1f;
        _arenaSync.SendFightOver(intro.Key);
        TestEventLog.Log("intro_talk_fight_over", ("scene", intro.Scene), ("boss", intro.Boss));
        return true;
    }

    /// <summary>Whether a script stands in a state that the given event takes it out of.</summary>
    private static bool Waits(PlayMakerFSM fsm, string name) =>
        fsm.FsmStates.FirstOrDefault(s => s.Name == fsm.ActiveStateName)?.Transitions.Any(t => t.EventName == name) ==
        true;

    /// <summary>
    /// Scene host: the boss has left the state in which it waits for the talk, and the end of no talk was seen. Given
    /// some seconds, so that a talk that just ends is counted as such.
    /// </summary>
    private static bool FightsUnasked(BossStarterTable.TalkIntro intro, Entity.Entity boss, State state) {
        var host = boss.Object.Host;
        if (host == null || !host.activeInHierarchy) return false;

        var fsm = host.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        var life = host.GetComponent<HealthManager>();
        if (fsm == null || !fsm.isActiveAndEnabled || life == null || life.isDead) return false;

        if (fsm.FsmStates.FirstOrDefault(s => s.Name == fsm.ActiveStateName)?.Transitions
               .Any(t => t.EventName == intro.Event) == true) {
            state.BossWaited = true;
            state.BossLeftAt = -1f;
            return false;
        }

        if (!state.BossWaited) return false;

        if (state.BossLeftAt < 0f) state.BossLeftAt = Time.unscaledTime;
        return Time.unscaledTime - state.BossLeftAt >= UnaskedSeconds;
    }

    /// <summary>The fight runs: end this player's talk and open the room as the starting player's is.</summary>
    private void Open(BossStarterTable.TalkIntro intro, Entity.Entity boss, State state, PlayMakerFSM npc) {
        state.Done = true;
        var npcState = npc.isActiveAndEnabled ? npc.ActiveStateName : "";
        if (intro.Repeat is { } repeat) {
            Follow(intro, repeat, boss, npc, npcState);
            // Not the end of a talk of this player
            state.Ended = null;
        } else if (npcState != intro.Started) {
            // The scene host's switch of the NPC may be here before the word of the fight, in the middle of a talk
            var dialogue = npc.GetComponent<PlayMakerNPC>();
            var held = dialogue != null && dialogue.IsRunningDialogue &&
                       InteractManager.BlockingInteractable == dialogue;
            End(intro, npc, held || intro.Talking.Contains(npcState));
            state.Off = npc;
        }

        if (!IsHost) NonLethal(intro, boss);

        Switch(boss, intro.On, true);
        Switch(boss, intro.Off, false);
        state.LocksOff = Time.unscaledTime + RoarSeconds;
    }

    /// <summary>
    /// The talk NPC of a repeatable fight stays on: it shows the boss after the fight, so it goes where the talk of
    /// the accepting player is and waits there for the end.
    /// </summary>
    private void Follow(
        BossStarterTable.TalkIntro intro, BossStarterTable.Repeatable repeat, Entity.Entity boss, PlayMakerFSM npc,
        string npcState
    ) {
        var local = Local(boss);
        // Beaten: the script of this player's NPC is left to hear of the end
        if (local != null && local.GetComponent<HealthManager>() is { } life && (life.isDead || life.hp <= 0)) return;

        foreach (var name in repeat.Props) {
            var prop = local == null ? null : local.transform.Find(name);
            if (prop != null) prop.gameObject.SetActive(false);
        }

        if (local != null && local.TryGetComponent<MeshRenderer>(out var renderer)) renderer.enabled = true;
        if (npcState == intro.Started || !npc.isActiveAndEnabled) return;

        // The talk of this player may be open: closed, and the player given back
        var dialogue = npc.GetComponent<PlayMakerNPC>();
        var talking = intro.Talking.Contains(npcState) ||
                      dialogue != null && dialogue.IsRunningDialogue && InteractManager.BlockingInteractable == dialogue;
        var choosing = npc.FsmStates.FirstOrDefault(s => s.Name == npcState)?.Actions
                          .Any(a => a.GetType().Name.StartsWith("DialogueYesNo", StringComparison.Ordinal)) == true;
        if (talking) Close(npc.gameObject);
        if (choosing) DialogueYesNoBox.ForceClose();
        // Its start state tells the copy of the boss, whose script does not run here (or already fights)
        npc.SetState(intro.Started);
        if (talking) Release();

        TestEventLog.Log(
            "intro_talk_closed", ("scene", intro.Scene), ("npc", intro.Npc), ("from", npcState), ("talking", talking)
        );
    }

    /// <summary>
    /// A duel is over when its boss leaves, or when everybody in the room has lost it. The game would reload the room
    /// for the player who lost; the others stay, so the scene host takes the boss back to talking and ends the record.
    /// A player who has lost and not joined again says so: the boss may keep them in its sights all the same. A boss
    /// that gave up while somebody has not lost fights on, and a duel that its boss is no longer in is ended, so that
    /// nobody is offered a fight that is gone.
    /// </summary>
    private void Duel(BossStarterTable.TalkIntro intro, Entity.Entity boss, State state, bool started) {
        var duel = intro.Duel!;
        var hero = HeroController.instance;
        // A fighter who is gone may leave nobody in the range: who is in the room gets the time to come there
        if (started) {
            var others = _others();
            if (others < state.Others || hero != null && hero.cState.dead && _lost != intro.Key) {
                GamePatcher.HoldSparRange();
            }

            state.Others = others;
            state.Duelled = true;
            state.LastRunning = Time.unscaledTime;
            state.AwaySince = -1f;
            state.Returns = 0;
        } else {
            state.Others = 0;
        }

        if (started && hero != null && hero.cState.dead) _lost = intro.Key;

        if (started && _lost == intro.Key && !IsHost && OthersInScene && Time.unscaledTime >= _nextOut) {
            _nextOut = Time.unscaledTime + OutSeconds;
            _netClient.UpdateManager.AddRoomData(
                new RoomData {
                    Kind = RoomDataKind.Pulse, Scene = _scene, Payload = "talk|out|" + intro.Key + "|" + _token
                }
            );
        }

        var host = boss.Object.Host;
        if (!IsHost || host == null) {
            state.GoneSince = -1f;
            state.NobodySince = -1f;
            return;
        }

        var fsm = host.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        if (fsm == null) return;

        var running = fsm.isActiveAndEnabled;
        var gone = started && (!running || duel.GoneStates.Contains(fsm.ActiveStateName)) && hero != null &&
                   IsPlainPlay(hero);
        if (!gone) state.GoneSince = -1f;
        else if (state.GoneSince < 0f) state.GoneSince = Time.unscaledTime;
        else if (Time.unscaledTime - state.GoneSince >= GoneSeconds) {
            state.GoneSince = -1f;
            if (running) fsm.SetState(duel.LeftState);
            End(intro, state, "gone");
            _netClient.UpdateManager.AddRoomData(
                new RoomData { Kind = RoomDataKind.Pulse, Scene = _scene, Payload = "talk|over|" + intro.Key }
            );
            SayGone(duel);
            return;
        }

        if (!started && state.Duelled) BringHome(intro, state, host, fsm);

        if (!running) return;

        var now = fsm.ActiveStateName;
        // Whatever state its script is in: a scene host that took over mid-attack may never come to the state that
        // looks for the player
        if (started && NobodyNear(intro, state, host, fsm.ActiveStateName)) {
            if (fsm.FsmVariables.FindFsmBool(duel.LostBool) is { } stood) stood.Value = false;
            var body = host.GetComponent<Rigidbody2D>();
            if (body != null) body.linearVelocity = Vector2.zero;
            fsm.SetState(duel.LeftState);
            state.LostAllSince = -1f;
            End(intro, state, "nobody_near");
            return;
        }

        var lost = now == duel.LostState;
        var left = now == duel.LeftState;
        var fresh = state.Out.Values.Count(said => Time.unscaledTime - said <= OutValidSeconds);
        var allOut = started && _lost == intro.Key && fresh >= _others();
        if (lost && started && !allOut) {
            // Somebody has not lost: it was one player's defeat only
            if (fsm.FsmVariables.FindFsmBool(duel.LostBool) is { } gaveUp) gaveUp.Value = false;
            GamePatcher.HoldSparRange();
            fsm.SetState(duel.FightState);
            state.LostAllSince = -1f;
            TestEventLog.Log("intro_talk_duel_resumed", ("scene", intro.Scene));
            return;
        }

        if (!lost && !left && !allOut) {
            state.LostAllSince = -1f;
            return;
        }

        // The defeat is shown for a moment, and a player who just lost needs one to be back in the room
        if (!left) {
            if (state.LostAllSince < 0f) state.LostAllSince = Time.unscaledTime;
            if (Time.unscaledTime - state.LostAllSince < LostAllSeconds) return;

            state.LostAllSince = -1f;
            // Or the next fight would go straight back to the defeat
            if (fsm.FsmVariables.FindFsmBool(duel.LostBool) is { } flag) flag.Value = false;
            fsm.SetState(duel.LeftState);
        }

        if (started) End(intro, state, left ? "left" : lost ? "lost" : "all_lost");
    }

    /// <summary>Scene host: whether no living player has been in the range of a running duel for a while.</summary>
    private bool NobodyNear(BossStarterTable.TalkIntro intro, State state, GameObject boss, string now) {
        var duel = intro.Duel!;
        var health = boss.GetComponent<HealthManager>();
        if (health != null && (health.isDead || health.hp <= 0) || duel.Home.Dead.Any(now.StartsWith)) {
            state.NobodySince = -1f;
            return false;
        }

        if (state.Range == null) {
            state.Range = UnityEngine.Object
                .FindObjectsByType<AlertRange>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                .FirstOrDefault(r => r.name == duel.Range && r.gameObject.scene.name.StartsWith(intro.Scene));
        }

        // A range that is switched off holds nobody, which says nothing about the players
        var collider = state.Range != null && state.Range.isActiveAndEnabled
            ? state.Range.GetComponent<Collider2D>()
            : null;
        if (collider == null || !collider.enabled || GamePatcher.IsLivingPlayerInside(state.Range!)) {
            state.NobodySince = -1f;
            return false;
        }

        if (state.NobodySince < 0f) state.NobodySince = Time.unscaledTime;
        if (Time.unscaledTime - state.NobodySince < NobodySeconds) return false;

        state.NobodySince = -1f;
        return true;
    }

    /// <summary>
    /// Scene host, after a duel: whatever became of its boss, it has to end up where it can be talked to. It is given
    /// the time to walk there itself. One that does not (it fell, its script stopped or started over and put it away)
    /// is set there and taken through the end of a fight and its own appearing.
    /// </summary>
    private void BringHome(BossStarterTable.TalkIntro intro, State state, GameObject boss, PlayMakerFSM fsm) {
        var home = intro.Duel!.Home;
        var now = fsm.isActiveAndEnabled ? fsm.ActiveStateName : "";
        var health = boss.GetComponent<HealthManager>();
        if (health != null && (health.isDead || health.hp <= 0) || home.Dead.Any(now.StartsWith)) {
            state.AwaySince = -1f;
            return;
        }

        var position = boss.transform.position;
        var onFloor = position.x >= home.MinX && position.x <= home.MaxX &&
                      Mathf.Abs(position.y - home.Spot.y) <= HomeHeight;
        if (onFloor && now == home.Resting && boss.activeInHierarchy) {
            state.Duelled = false;
            state.AwaySince = -1f;
            return;
        }

        if (state.AwaySince < 0f) state.AwaySince = Time.unscaledTime;
        var wait = onFloor && home.Underway.Contains(now) ? UnderwaySeconds
            : IsNearPlayer(position) || IsNearPlayer(home.Spot) ? SeenAwaySeconds
            : AwaySeconds;
        if (Time.unscaledTime - state.AwaySince < wait || state.Returns >= MaxReturns) return;

        state.AwaySince = -1f;
        state.Returns++;
        if (!boss.activeSelf) boss.SetActive(true);
        boss.transform.position = new Vector3(home.Spot.x, home.Spot.y, position.z);
        var body = boss.GetComponent<Rigidbody2D>();
        if (body != null) {
            body.position = home.Spot;
            body.linearVelocity = Vector2.zero;
        }

        // A script that ran in circles was switched off by the game
        if (!fsm.enabled) fsm.enabled = true;
        var room = fsm.FsmVariables.FindFsmGameObject("Parent");
        if (room != null && room.Value == null && boss.transform.parent != null) {
            room.Value = boss.transform.parent.gameObject;
        }

        fsm.SetState(home.Cleanup);
        fsm.SetState(home.Appear);
        TestEventLog.Log(
            "intro_talk_boss_brought_home", ("scene", intro.Scene), ("from", now),
            ("x", System.Math.Round(position.x, 1)), ("y", System.Math.Round(position.y, 1))
        );
    }

    private static bool IsNearPlayer(Vector2 point) => PlayerTargetRegistry.GetTrackedPlayers()
        .Any(p => p != null && Vector2.Distance(p.transform.position, point) < SeenDistance);

    /// <summary>Scene host: end the record of a duel and the offer to join it.</summary>
    private void End(BossStarterTable.TalkIntro intro, State state, string why) {
        _arenaSync.SendFightOver(intro.Key);
        _duelOver();
        state.Out.Clear();
        _lost = null;
        TestEventLog.Log("intro_talk_duel_over", ("scene", intro.Scene), ("why", why));
    }

    private static void SayGone(BossStarterTable.Duel duel) => UiManager.InternalChatBox.AddMessage(
        $"The fight with {duel.Name} could not go on. It is over, {duel.Name} can be asked again."
    );

    /// <summary>
    /// The room tells a boss that was met before once, as it loads. The original of the scene host is switched off then
    /// (until the host is known), and its FSM is made anew as it is switched on: it would sit out in its first state.
    /// </summary>
    private static void MeetAgain(
        BossStarterTable.TalkIntro intro, BossStarterTable.Again met, GameObject boss, PlayMakerFSM room, State state
    ) {
        var fsm = boss.activeInHierarchy
            ? boss.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control")
            : null;
        if (room.ActiveStateName != met.State || fsm == null || fsm.ActiveStateName != met.Unmet) {
            state.UnmetSince = -1f;
            return;
        }

        // One that has the news leaves the state at once
        if (state.UnmetSince < 0f) state.UnmetSince = Time.unscaledTime;
        if (Time.unscaledTime - state.UnmetSince < UnmetSeconds) return;

        state.UnmetSince = -1f;
        var position = boss.transform.position;
        boss.transform.position = new Vector3(met.X, position.y, position.z);
        if (fsm.FsmVariables.FindFsmBool(met.Bool) is { } known) known.Value = true;
        fsm.SendEvent(met.Event);
        TestEventLog.Log("intro_talk_boss_met_again", ("scene", intro.Scene), ("boss", boss.name));
    }

    /// <summary>
    /// The player who walks up to a boss that has yet to come is not the scene host: the scene host's room is told,
    /// as its boss is the one that comes.
    /// </summary>
    private void Arrive(
        BossStarterTable.TalkIntro intro, Entity.Entity boss, State state, PlayMakerFSM npc
    ) {
        var arrive = intro.Arrive!;
        var room = boss.Object.Host == null ? null : boss.Object.Host.transform.parent;
        var fsm = room == null
            ? null
            : room.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == arrive.Fsm);
        if (fsm == null || !fsm.isActiveAndEnabled) return;

        if (IsHost) {
            if (arrive.Met is { } met) MeetAgain(intro, met, boss.Object.Host!, fsm, state);
            if (Time.unscaledTime > state.Arrived) return;

            if (arrive.Arrived.Contains(fsm.ActiveStateName)) {
                state.Arrived = -1f;
            } else if (fsm.ActiveStateName == arrive.Waiting) {
                state.Arrived = -1f;
                fsm.SendEvent(arrive.Event);
                TestEventLog.Log("intro_talk_arrived", ("scene", intro.Scene), ("by", "other_player"));
            }

            return;
        }

        // The NPC comes on once the scene host's boss is there
        if (npc.gameObject.activeSelf || state.Asked >= 0f || state.Arrivals >= ArriveTries ||
            Time.unscaledTime < state.NextArrive || !arrive.Arrived.Contains(fsm.ActiveStateName) ||
            !OthersInScene) {
            return;
        }

        state.Arrivals++;
        state.NextArrive = Time.unscaledTime + ArriveSeconds;
        _netClient.UpdateManager.AddRoomData(
            new RoomData { Kind = RoomDataKind.Pulse, Scene = _scene, Payload = "talk|arrive|" + intro.Key }
        );
        TestEventLog.Log("intro_talk_arrival_asked", ("scene", intro.Scene), ("npc", intro.Npc));
    }

    /// <summary>
    /// Nobody in the room of a running duel loses their rosaries. Whether a death kills is up to what dealt the last
    /// hit, and only the duellist's own say that it does not: anything else in the room would kill for real, a
    /// bystander as much as a fighter. Asked at the death itself, so nothing that was set before has to still be there.
    /// </summary>
    private bool SparesDeath() {
        try {
            if (!_netClient.IsConnected) return false;

            var scene = SceneUtil.GetCurrentSceneName();
            // A duel whose record has just ended may still be hitting: its deaths are spared all the same
            var intro = BossStarterTable.TalkIntros.FirstOrDefault(
                i => i.Duel != null && i.Scene == scene &&
                     (_arenaSync.IsFightStarted(i.Key) ||
                      Time.unscaledTime - Get(i).LastRunning < AfterDuelSeconds)
            );
            if (intro == null) return false;

            // Where to wake up in the room, which a room loaded anew has forgotten
            if (FindBoss(intro.Boss) is { } boss) NonLethal(intro, boss);
            TestEventLog.Log("intro_talk_death_spared", ("scene", scene));
            Room.DuelLossSync.Lose();
            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not check a death in a duel: {e.Message}");
            return false;
        }
    }

    /// <summary>
    /// Losing a duel does not kill: what the scene host's boss sets when its fight begins, for the other players in the
    /// room. The game clears it on the next scene change. It only says where to wake up, not that a death does not kill.
    /// </summary>
    private void NonLethal(BossStarterTable.TalkIntro intro, Entity.Entity boss) {
        var local = Local(boss);
        var fsm = local == null
            ? null
            : local.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        var gameManager = global::GameManager.instance;
        if (fsm == null || !gameManager) return;

        EntityInitializer.CheckPreProcessFsm(fsm);
        var next = fsm.FsmStates.SelectMany(s => s.Transitions).Where(t => t.EventName == intro.Event)
            .Select(t => t.ToState).ToArray();
        foreach (var action in fsm.FsmStates.Where(s => next.Contains(s.Name)).SelectMany(s => s.Actions)
                     .OfType<SetDeathRespawnNonLethal>()) {
            gameManager.SetNonlethalDeathRespawn(
                action.respawnMarkerName.Value, action.respawnType.Value, action.respawnFacingRight.Value
            );
            TestEventLog.Log(
                "intro_talk_non_lethal", ("scene", intro.Scene), ("marker", action.respawnMarkerName.Value)
            );
        }
    }

    /// <summary>
    /// The safety net of a player who does not run an enemy's script: a talk with an NPC on the enemy takes control, and
    /// the NPC is switched off or destroyed before the talk gave it back. Nothing that runs here will. Only while
    /// nobody else has taken control since, no box is open and the game is in plain play, and only after a while.
    /// </summary>
    private void CloseSwitchedOffTalk() {
        var held = _held;
        var hero = HeroController.instance;
        // By reference: a destroyed NPC still is what blocks the player, while control given back clears the field
        if (held is null || hero == null || !ReferenceEquals(InteractManager.BlockingInteractable, held) ||
            held != null && (!held.IsRunningDialogue || held.gameObject.activeInHierarchy) ||
            !hero.controlReqlinquished || !IsPlainPlay(hero) || BoxOpen()) {
            _lostSince = -1f;
            return;
        }

        if (_lostSince < 0f || _lostVersion != HeroController.ControlVersion) {
            _lostSince = Time.unscaledTime;
            _lostVersion = HeroController.ControlVersion;
            return;
        }

        if (Time.unscaledTime - _lostSince < LostSeconds) return;

        _lostSince = -1f;
        _held = null;
        _talker = null;
        TestEventLog.Log(
            "intro_talk_stuck_released", ("scene", _scene), ("npc", _heldName), ("destroyed", held == null)
        );
        if (held != null) Close(held.gameObject);
        Release();
    }

    /// <summary>No scene change, death, bench or roar, all of which hold the player for reasons of their own.</summary>
    private static bool IsPlainPlay(HeroController hero) {
        var gameManager = global::GameManager.instance;
        return gameManager && gameManager.GameState == GameState.PLAYING && !hero.cState.dead &&
               !hero.cState.hazardDeath && !hero.cState.hazardRespawning && !hero.cState.transitioning &&
               !PlayerData.instance.atBench && !RoarStun.IsHeld && !Teleport.TeleportRecovery.IsTransitionState();
    }

    /// <summary>Whether a dialogue box or a yes or no box is on the screen.</summary>
    private static bool BoxOpen() {
        const BindingFlags members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic |
                                     BindingFlags.Public;
        var box = typeof(DialogueBox).GetField("_instance", members)?.GetValue(null) as DialogueBox;
        if (box && typeof(DialogueBox).GetField("isDialogueRunning", members)?.GetValue(box) is true) return true;

        var choice = typeof(DialogueYesNoBox).GetField("_instance", members)?.GetValue(null) as DialogueYesNoBox;
        return choice && Room.RoomLiveState.Get(choice!, "pane") is InventoryPaneStandalone { IsPaneActive: true };
    }

    /// <summary>Whether an object is part of an enemy whose script runs on another player's game.</summary>
    private bool OnRemoteEnemy(Transform transform) =>
        _entityManager.ActiveEntities.Any(
            e => !e.LeftToPlayer &&
                 (e.Object.Client != null && transform.IsChildOf(e.Object.Client.transform) ||
                  e.Object.Host != null && transform.IsChildOf(e.Object.Host.transform))
        );

    /// <summary>
    /// A talk that only waits for the boss to move (on anybody but the scene host that copy may never report it) goes
    /// on to its end.
    /// </summary>
    private void Unstick(BossStarterTable.TalkIntro intro, State state, PlayMakerFSM npc, string npcState) {
        if (!intro.Waits.Contains(npcState)) {
            state.WaitingSince = -1f;
            return;
        }

        if (state.WaitingSince < 0f) state.WaitingSince = Time.unscaledTime;
        if (Time.unscaledTime - state.WaitingSince < WaitSeconds) return;

        state.WaitingSince = -1f;
        npc.SetState(intro.Started);
        TestEventLog.Log("intro_talk_unstuck", ("scene", intro.Scene), ("npc", intro.Npc), ("from", npcState));
    }

    /// <summary>
    /// A talk switches off the range that starts it. When it was lost with a change of the scene host, the NPC waits
    /// for that range again while it is still off, behind the wall that only the talk takes away.
    /// </summary>
    private void RestoreRange(
        BossStarterTable.TalkIntro intro, Entity.Entity boss, State state, PlayMakerFSM npc, string npcState
    ) {
        var root = Local(boss);
        var range = npc.FsmStates.FirstOrDefault(s => s.Name == npcState)?.Actions
                       .OfType<Trigger2dEvent>().Where(a => a.Enabled)
                       .Select(a => npc.Fsm.GetOwnerDefaultTarget(a.gameObject)).FirstOrDefault(o => o != null);
        if (root == null || range == null || range.activeSelf || !range.transform.IsChildOf(root.transform)) {
            state.RangeOffSince = -1f;
            return;
        }

        if (state.RangeOffSince < 0f) state.RangeOffSince = Time.unscaledTime;
        if (Time.unscaledTime - state.RangeOffSince < RangeSeconds) return;

        state.RangeOffSince = -1f;
        Switch(boss, intro.OffAfterRoar, false);
        range.SetActive(true);
        TestEventLog.Log("intro_talk_range_restored", ("scene", intro.Scene), ("npc", intro.Npc), ("range", range.name));
    }

    /// <summary>Scene host: tell the boss what another player's NPC told their copy of it.</summary>
    private bool StartForOther(
        BossStarterTable.TalkIntro intro, Entity.Entity boss, State state, bool started
    ) {
        if (started || Time.unscaledTime > state.Requested) {
            if (!started) TestEventLog.Log("intro_talk_refused", ("scene", intro.Scene), ("reason", "boss_not_waiting"));
            state.Requested = -1f;
            return false;
        }

        var host = boss.Object.Host;
        var fsm = host == null || !host.activeInHierarchy
            ? null
            : host.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Control");
        if (fsm == null || !fsm.isActiveAndEnabled ||
            fsm.FsmStates.FirstOrDefault(s => s.Name == fsm.ActiveStateName)?.Transitions
               .Any(t => t.EventName == intro.Event) != true) {
            return false;
        }

        state.Requested = -1f;
        // First: the roar of the boss then takes the host's hero as in its own fight
        if (NpcFsm(intro, boss) is { } npc) Open(intro, boss, state, npc);
        fsm.SendEvent(intro.Event);
        _arenaSync.SendFightStarted(intro.Key);
        TestEventLog.Log("intro_talk_started", ("scene", intro.Scene), ("by", "other_player"));
        return true;
    }

    /// <summary>
    /// Put the NPC where its end state leaves it, without telling the boss again, and switch its FSM off so that the
    /// talk does not start during the fight.
    /// </summary>
    private void End(BossStarterTable.TalkIntro intro, PlayMakerFSM npc, bool talking) {
        var end = npc.FsmStates.FirstOrDefault(s => s.Name == intro.Started);
        var from = npc.ActiveStateName;
        // A choice box is only closed when this talk is the one that asks
        var choosing = npc.FsmStates.FirstOrDefault(s => s.Name == from)?.Actions
                          .Any(a => a.GetType().Name.StartsWith("DialogueYesNo", StringComparison.Ordinal)) == true;
        npc.enabled = false;
        if (talking) Close(npc.gameObject);
        if (talking && (choosing || !npc.gameObject.activeInHierarchy)) DialogueYesNoBox.ForceClose();

        if (end != null) {
            EntityInitializer.CheckPreProcessFsm(npc);
            foreach (var action in end.Actions) {
                if (!action.Enabled) continue;

                if (action is ActivateGameObject activate) {
                    var target = npc.Fsm.GetOwnerDefaultTarget(activate.gameObject);
                    if (target != null) target.SetActive(activate.activate.Value);
                } else if (action is HutongGames.PlayMaker.Actions.SetPlayerDataBool { boolName.Value: { } flag, value.Value: true }) {
                    PlayerData.instance.SetBool(flag, true);
                }
            }
        }

        if (talking) Release();

        TestEventLog.Log(
            "intro_talk_closed", ("scene", intro.Scene), ("npc", intro.Npc), ("from", from), ("talking", talking)
        );
    }

    /// <summary>
    /// When the scene host changes, the other copy of an enemy becomes this player's. A talk with an NPC on the copy
    /// that went away can not go on: its box would stay open and hold the player for good. They can start it again.
    /// </summary>
    private void CloseLostTalk() {
        if (_talker is null) return;
        if (_talker == null || !_talker.IsRunningDialogue) {
            _talker = null;
            return;
        }

        if (_talker.gameObject.activeInHierarchy) return;

        var talker = _talker.transform;
        foreach (var entity in _entityManager.ActiveEntities) {
            var other = IsHost ? entity.Object.Client : entity.Object.Host;
            if (other == null || !talker.IsChildOf(other.transform)) continue;

            var name = _talker.name;
            Close(_talker.gameObject);
            Release();
            _talker = null;
            TestEventLog.Log("intro_talk_lost", ("scene", _scene), ("npc", name), ("sceneHost", IsHost));
            return;
        }
    }

    /// <summary>
    /// Captain Blueblood waits for a last talk after the fight. A player who had it gets the room again without the
    /// fight, while the scene host's captain still waits: the copy of him is not part of that room anymore.
    /// </summary>
    private void HideDefeated() {
        if (IsHost || _scene != "Bay_Treasure_Island" || FindBoss("Bay Pirate Boss") is not { } boss) return;

        var room = boss.Object.Host.transform.parent;
        var copy = boss.Object.Client;
        if (room == null || room.gameObject.activeInHierarchy || copy == null || !copy.activeSelf) return;

        var npc = copy.transform.Find("Final Defeat NPC");
        if (npc == null || !npc.gameObject.activeSelf) return;

        copy.SetActive(false);
        TestEventLog.Log("defeated_boss_hidden", ("scene", _scene), ("object", copy.name));
    }

    /// <summary>
    /// The beaten captain of Bay Town: every player has the talk with an NPC of their own, whose FSM still has the
    /// switched off original as the body. It is given the copy, so that he gets up, jumps away and is gone for this
    /// player. Not before the FSM has found the battle scene above the original.
    /// </summary>
    private void AttachDefeatNpc() {
        if (IsHost || _scene != "Bay_01" || FindBoss("Bay Defeat NPC") is not { } npc ||
            FindBoss("Bay Pirate Boss") is not { } boss || npc.Object.Client == null || boss.Object.Client == null ||
            !npc.Object.Client.activeInHierarchy) {
            _jumpSince = -1f;
            _npcSince = -1f;
            return;
        }

        // Once he lies there: from now on only the talk of this player moves him
        if (_npcSince < 0f) _npcSince = Time.unscaledTime;
        if (!boss.LeftToPlayer && Time.unscaledTime - _npcSince > SettleSeconds) {
            boss.LeftToPlayer = true;
            // The NPC too: at the end of the scene host's talk it hides the captain, whom its copy has as its body
            npc.LeftToPlayer = true;
            TestEventLog.Log("defeated_boss_left_to_player", ("scene", _scene), ("object", boss.Object.Client.name));
        }

        foreach (var fsm in npc.Object.Client.GetComponents<PlayMakerFSM>()) {
            if (fsm.FsmName == "Control") FinishJump(fsm);

            var body = fsm.FsmVariables.GameObjectVariables.FirstOrDefault(v => v.Name == "Parent");
            var battle = fsm.FsmVariables.GameObjectVariables.FirstOrDefault(v => v.Name == "Battle Scene");
            if (body == null || body.Value != boss.Object.Host || battle?.Value == null) continue;

            body.Value = boss.Object.Client;
            TestEventLog.Log("defeat_npc_attached", ("scene", _scene), ("object", npc.Object.Client.name));
        }
    }

    /// <summary>
    /// The jump waits for the end of an animation of the body, which never comes if the body goes away or is animated
    /// by the scene host meanwhile. It would hold the player for good.
    /// </summary>
    private void FinishJump(PlayMakerFSM fsm) {
        if (fsm.ActiveStateName != "Jump Away") {
            _jumpSince = -1f;
            return;
        }

        if (_jumpSince < 0f) _jumpSince = Time.unscaledTime;
        if (Time.unscaledTime - _jumpSince < JumpSeconds) return;

        _jumpSince = -1f;
        EventRegister.SendEvent("SUBS DEPART");
        fsm.SetState("Jump Away End");
        TestEventLog.Log("defeat_npc_jump_finished", ("scene", _scene), ("object", fsm.gameObject.name));
    }

    private const float JumpSeconds = 5f;

    /// <summary>How long the beaten boss needs to come to rest.</summary>
    private const float SettleSeconds = 1.5f;
    private float _npcSince = -1f;
    private float _jumpSince = -1f;

    /// <summary>Close the dialogue box of an NPC, which also gives back control and the HUD.</summary>
    internal static void Close(GameObject npc) {
        var dialogue = npc.GetComponent<PlayMakerNPC>();
        if (dialogue != null && dialogue.IsRunningDialogue) dialogue.CloseDialogueBox(true, true, null);
    }

    internal static void Release() {
        var hero = HeroController.instance;
        if (hero == null || hero.cState.dead) return;

        PlayerData.instance.disablePause = false;
        GameCameras.instance.HUDIn();
        // A roar holds the player and lets go by itself
        if (RoarStun.IsHeld) return;

        hero.StartAnimationControl();
        hero.RegainControl();
    }

    private static void Switch(Entity.Entity boss, string[] names, bool on) {
        var room = boss.Object.Host == null ? null : boss.Object.Host.transform.parent;
        if (room == null) return;

        foreach (var name in names) {
            var target = room.Find(name);
            if (target != null) target.gameObject.SetActive(on);
        }
    }

    /// <summary>
    /// A box of a child of a living boss that is open in a running fight, when the player is hurt or the fight has
    /// run for a while, would stay over the fight until pressed away.
    /// </summary>
    private void SafetyNet() {
        var health = PlayerData.instance == null ? 0 : PlayerData.instance.health + PlayerData.instance.healthBlue;
        var hurt = health < _health;
        _health = health;

        var running = _arenaSync.IsHeroInRunningArena || BossStarterTable.TalkIntros.Any(
            i => i.Scene == _scene && _arenaSync.IsFightStarted(i.Key)
        );
        if (!running) {
            _fightSince = -1f;
            _checked = false;
            return;
        }

        if (_fightSince < 0f) _fightSince = Time.unscaledTime;
        var due = !_checked && Time.unscaledTime - _fightSince >= SafetySeconds;
        if (!due && !hurt) return;

        _checked |= due;
        foreach (var entity in _entityManager.ActiveEntities) {
            var boss = Local(entity);
            var life = boss == null ? null : boss.GetComponent<HealthManager>();
            if (life == null || life.isDead || life.hp <= 0 || !BossRegistry.IsBoss(entity.Type) &&
                !BossStarterTable.TalkIntros.Any(i => i.Scene == _scene && i.Boss == entity.Object.Host?.name)) {
                continue;
            }

            foreach (var npc in boss!.GetComponentsInChildren<PlayMakerNPC>()) {
                // The boss's own lines are part of its fight
                if (npc.gameObject == boss || !npc.IsRunningDialogue) continue;

                Close(npc.gameObject);
                Release();
                TestEventLog.Log(
                    "intro_talk_box_closed", ("scene", _scene), ("npc", npc.name), ("why", hurt ? "hurt" : "time")
                );
            }
        }
    }
}
