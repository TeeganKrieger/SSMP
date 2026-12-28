// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Linq;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.Entity;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.BossDeath;

/// <summary>
/// Keeps the objects of <see cref="BossStarterTable"/> in step between players. Whoever starts the fight, the scene
/// host's starter has to run its intro too, as only its boss runs: another player's start is told to it. Nobody may
/// start once the fight started or the boss is defeated, and the players who did not start it get the rebuilt room.
/// The game gives the player who started control back at the end of the boss's roar; for one whose boss does not run
/// the roar is let through, and a player who is stuck in an intro anyway gets control back.
/// </summary>
internal class BossStarterGuard {
    private const float Interval = 0.25f;

    /// <summary>How long an intro may hold the player before it counts as stuck.</summary>
    private const float StuckSeconds = 20f;

    /// <summary>Lookups per scene for objects that load after the scene.</summary>
    private const int MaxLookups = 40;

    private readonly NetClient _netClient;
    private readonly EntityManager _entityManager;
    private readonly ArenaSync _arenaSync;

    /// <summary>The objects of the current scene by name, with whether this guard switched them off.</summary>
    private readonly Dictionary<string, (PlayMakerFSM Fsm, bool Locked)> _objects = new();

    private readonly HashSet<string> _roomRebuilt = [];
    private string _scene = "";
    private int _lookups;
    private float _nextTick;
    private float _introSince = -1f;

    public BossStarterGuard(NetClient netClient, EntityManager entityManager, ArenaSync arenaSync) {
        _netClient = netClient;
        _entityManager = entityManager;
        _arenaSync = arenaSync;
    }

    /// <summary>
    /// Whether this player can still get the reward from its NPC in the current room, so that it must not be granted
    /// ahead of the game (which would take the NPC and its scene away).
    /// </summary>
    public static bool MayStillOffer(string bossScene) {
        var scene = SceneUtil.GetCurrentSceneName();
        return scene == bossScene && BossStarterTable.RewardSources.Any(
            s => s.Scene == scene && GameObject.Find(s.Holder) != null
        );
    }

    public void RegisterHooks() {
        Entity.Action.RoarStun.HeldForRoar = () => _ownIntro;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
    }

    public void DeregisterHooks() {
        Entity.Action.RoarStun.HeldForRoar = null;
        _ownIntro = false;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
        foreach (var name in _objects.Keys.ToArray()) {
            SetLocked(name, false, "disconnected");
        }

        foreach (var region in _challenges) {
            SetChallengeLocked(region, false, "disconnected");
        }

        _scene = "";
    }

    private void OnUpdate() {
        if (Time.unscaledTime < _nextTick) return;
        _nextTick = Time.unscaledTime + Interval;

        var scene = SceneUtil.GetCurrentSceneName();
        if (scene != _scene) {
            _scene = scene;
            _objects.Clear();
            _roomRebuilt.Clear();
            _lookups = 0;
            _introSince = -1f;
            _joinedAt = -1f;
            _introAsked = -1f;
            _introRequests.Clear();
            _starterRequests.Clear();
            _starterAsked = _landingSince = _heldSince = -1f;
            _ownIntro = false;
            _challenges.Clear();
            _challengeScans = 0;
            _sceneSince = Time.unscaledTime;
        }

        var pd = PlayerData.instance;
        if (pd == null || !_netClient.IsConnected) return;

        var isHost = _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost;

        TickChallenges(scene, isHost);

        foreach (var talk in BossStarterTable.RoomTalks) {
            if (talk.Scene == scene && FightRunning() && Find(talk.Object, talk.Leave) is { } fsm) {
                LeaveTalk(talk, fsm);
            }
        }

        foreach (var intro in BossStarterTable.RoomIntros) {
            if (intro.Scene == scene && Find(intro.Object, intro.FightState) is { } fsm) {
                TickRoomIntro(intro, fsm, isHost);
            }
        }

        foreach (var starter in BossStarterTable.Starters) {
            if (starter.Scene == scene && Find(starter.Object, starter.RoomState) is { } fsm) {
                // Manhunt: only runners start a boss
                if (Arena.HuntFights.LocalIsHunter) SetLocked(starter.Object, true, "hunter");
                else TickStarter(starter, fsm, pd, isHost);
            }
        }

        foreach (var source in BossStarterTable.RewardSources) {
            if (source.Scene != scene || Find(source.Object, source.State) is not { } fsm) continue;

            // Not while this player uses it
            if (fsm.ActiveStateName.StartsWith("Idle") && pd.GetBool(source.RewardFlag)) {
                SetLocked(source.Object, true, "has_reward");
            }
        }
    }

    #region Room talks

    /// <summary>Whether a boss fight runs in this room.</summary>
    public System.Func<bool> FightRunning = () => false;

    /// <summary>
    /// Another player talked to or challenged the NPC, and the fight runs: this player's room goes on as if their talk
    /// had ended, and a talk they are in is closed.
    /// </summary>
    private static void LeaveTalk(BossStarterTable.RoomTalk talk, PlayMakerFSM fsm) {
        var state = fsm.ActiveStateName;
        if (!fsm.isActiveAndEnabled || !talk.Before.Contains(state)) return;

        var challenging = false;
        var prompt = fsm.transform.Find(talk.Prompt);
        if (prompt != null && prompt.gameObject.activeSelf) {
            foreach (var region in prompt.GetComponents<PlayMakerFSM>()) {
                challenging |= region.ActiveStateName is not ("" or "Init" or "Idle" or "In Region" or "Exit");
                // The prompt of a player who stands in the region goes away
                if (region.ActiveStateName == "In Region") region.SendEvent("EXIT");
            }

            prompt.gameObject.SetActive(false);
        }

        var talking = false;
        var npc = fsm.transform.Find(talk.Npc);
        if (npc != null && npc.gameObject.activeSelf) {
            talking = npc.GetComponents<PlayMakerFSM>().Any(
                f => f.FsmName == talk.NpcFsm && f.ActiveStateName != "" && !talk.Quiet.Contains(f.ActiveStateName)
            );
            if (talking) IntroTalkSync.Close(npc.gameObject);
            npc.gameObject.SetActive(false);
        }

        if (talking || challenging) IntroTalkSync.Release();

        foreach (var name in talk.Sounds) {
            var sound = fsm.transform.Find(name);
            if (sound != null && sound.GetComponent<AudioSource>() is { } source) source.Stop();
        }

        EventRegister.SendEvent(talk.StopEvent);
        fsm.SetState(talk.Leave);
        TestEventLog.Log(
            "boss_room_talk_left", ("scene", talk.Scene), ("from", state), ("talking", talking),
            ("challenging", challenging)
        );
    }

    #endregion

    #region Room intros

    private const float IntroRequestSeconds = 6f;

    /// <summary>When the local room FSM was moved into the intro of another player, or -1.</summary>
    private float _joinedAt = -1f;

    /// <summary>Scene host: until when the intro that another player started is waited for, by fight.</summary>
    private readonly Dictionary<string, float> _introRequests = new();

    /// <summary>When this player asked the scene host to join their intro, or -1.</summary>
    private float _introAsked = -1f;

    /// <summary>"talk|intro|key": a player of the room is in the intro of a fight that only the scene host can run.</summary>
    public void OnPulse(string[] parts) {
        if (parts.Length < 3 || !_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost) return;

        if (parts[1] == "intro") _introRequests[parts[2]] = Time.unscaledTime + IntroRequestSeconds;
        else if (parts[1] == "starter") _starterRequests[parts[2]] = Time.unscaledTime + IntroRequestSeconds;
    }

    /// <summary>Move the room FSM into the intro if it still waits for a player.</summary>
    private bool JoinIntro(BossStarterTable.RoomIntro intro, PlayMakerFSM fsm) {
        var state = fsm.ActiveStateName;
        foreach (var (waiting, join) in intro.Joins) {
            if (state != waiting) continue;

            fsm.SetState(join);
            _joinedAt = Time.unscaledTime;
            TestEventLog.Log("boss_intro_joined", ("scene", intro.Scene), ("from", waiting), ("to", join));
            return true;
        }

        return false;
    }

    private void TickRoomIntro(BossStarterTable.RoomIntro intro, PlayMakerFSM fsm, bool isHost) {
        var key = $"{intro.Scene}/{intro.Object}";
        var state = fsm.ActiveStateName;
        var started = _arenaSync.IsFightStarted(key);

        if (isHost) {
            if (!started && intro.IntroStates.Contains(state)) {
                _arenaSync.SendFightStarted(key);
            } else if (_introRequests.TryGetValue(key, out var until)) {
                // The boss is told by the room FSM of this player only
                if (started || Time.unscaledTime > until || JoinIntro(intro, fsm)) _introRequests.Remove(key);
            }

            return;
        }

        if (!started) {
            // This player walked in first
            if (!intro.IntroStates.Contains(state)) {
                _introAsked = -1f;
            } else if (_introAsked < 0f || Time.unscaledTime - _introAsked > IntroRequestSeconds) {
                _introAsked = Time.unscaledTime;
                _netClient.UpdateManager.AddRoomData(
                    new RoomData { Kind = RoomDataKind.Pulse, Scene = _scene, Payload = "talk|intro|" + key }
                );
                TestEventLog.Log("boss_intro_asked", ("scene", intro.Scene), ("state", state));
            }

            return;
        }

        if (JoinIntro(intro, fsm)) return;

        // The event that ends the intro comes from the boss of the scene host: a late player has missed it
        if (_joinedAt >= 0f && Time.unscaledTime - _joinedAt > StuckSeconds && intro.IntroStates.Contains(state)) {
            _joinedAt = -1f;
            fsm.SetState(intro.FightState);
            TestEventLog.Log("boss_intro_skipped", ("scene", intro.Scene), ("from", state));
        }
    }

    #endregion

    #region Challenge regions

    /// <summary>
    /// A "Challenge" region in front of a boss: it takes control of the hero and tells the boss to begin, and only the
    /// boss gives control back. Once the fight runs nobody can use it any more.
    /// </summary>
    private class ChallengeRegion {
        public PlayMakerFSM Fsm = null!;
        public string Key = "";
        public bool Locked;
        /// <summary>Since when the player waits for the boss to answer the challenge, or -1.</summary>
        public float WaitingSince = -1f;
        /// <summary>The player got control back since.</summary>
        public bool Answered;
    }

    /// <summary>
    /// The boss gives control back at the end of its roar. If it never heard the challenge, or is gone, the player
    /// would stand there for good.
    /// </summary>
    private static void ReleaseStuck(ChallengeRegion region) {
        var hero = HeroController.SilentInstance;
        if (region.Fsm.ActiveStateName != "Challenge Complete") {
            region.WaitingSince = -1f;
            region.Answered = false;
            return;
        }

        // The region stays in this state: whatever holds the player later has nothing to do with the challenge
        if (hero == null || !hero.controlReqlinquished || hero.cState.dead) region.Answered = true;
        if (region.Answered) return;

        if (region.WaitingSince < 0f) region.WaitingSince = Time.unscaledTime;
        if (Time.unscaledTime - region.WaitingSince < StuckSeconds) return;

        region.Answered = true;
        PlayerData.instance.disablePause = false;
        hero.StartAnimationControl();
        hero.RegainControl();
        TestEventLog.Log("boss_challenge_released", ("object", region.Fsm.name));
    }

    /// <summary>Seconds after entering a scene at which it is searched for challenge regions.</summary>
    private static readonly float[] ChallengeScanTimes = [0.5f, 2f, 6f];

    private readonly List<ChallengeRegion> _challenges = [];
    private int _challengeScans;
    private float _sceneSince;

    private void TickChallenges(string scene, bool isHost) {
        if (_challengeScans < ChallengeScanTimes.Length &&
            Time.unscaledTime - _sceneSince >= ChallengeScanTimes[_challengeScans]) {
            _challengeScans++;
            foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(
                         FindObjectsInactive.Include, FindObjectsSortMode.None
                     )) {
                if (fsm.FsmName != "Challenge" || _challenges.Any(c => c.Fsm == fsm) ||
                    fsm.FsmVariables.FindFsmGameObject("Receiver") == null) continue;

                _challenges.Add(new ChallengeRegion { Fsm = fsm, Key = $"{scene}/challenge/{fsm.name}" });
            }
        }

        foreach (var region in _challenges) {
            if (region.Fsm == null) continue;

            var receiver = region.Fsm.FsmVariables.FindFsmGameObject("Receiver")?.Value;
            if (receiver == null || !EntityRegistry.TryGetEntry(receiver, out _)) continue;

            ReleaseStuck(region);

            var idle = region.Fsm.ActiveStateName is "" or "Init" or "Idle" or "In Region" or "Exit";
            var started = _arenaSync.IsFightStarted(region.Key);
            if (!idle) {
                _arenaSync.NoteStartedHere();
                if (isHost && !started) _arenaSync.SendFightStarted(region.Key);
                continue;
            }

            // Also when the fight was started in another way: the boss would not hear the challenge any more
            started |= _arenaSync.IsHeroInRunningArena;
            // Anybody may challenge: the scene host's boss is told (BossWakeSync), and control comes back after its roar
            SetChallengeLocked(region, started, "fight_started");
        }
    }

    /// <summary>
    /// The region hears that the player enters its outer trigger only once: a player who already stands inside when it
    /// is unlocked would see the prompt, but could not use it.
    /// </summary>
    private static void EnterIfInside(PlayMakerFSM fsm) {
        var hero = HeroController.SilentInstance;
        var outer = fsm.FsmVariables.FindFsmGameObject("Taunt Region")?.Value;
        if (hero == null || outer == null || fsm.ActiveStateName != "Idle") return;

        // With the body, not its middle: the trigger may be a thin strip along the ground
        var body = hero.GetComponent<Collider2D>();
        if (body == null || !outer.GetComponents<Collider2D>().Any(c => c.enabled && Touches(c, body))) return;

        fsm.SendEvent("ENTER");
        TestEventLog.Log("boss_challenge_entered", ("object", fsm.name));
    }

    private static bool Touches(Collider2D trigger, Collider2D body) {
        var distance = trigger.Distance(body);
        return distance.isValid && distance.distance <= 0.05f;
    }

    private static void SetChallengeLocked(ChallengeRegion region, bool locked, string reason) {
        if (region.Fsm == null || (!locked && !region.Locked)) return;

        var collider = region.Fsm.GetComponent<Collider2D>();
        if (locked) {
            // The prompt of a player who stands in the region goes away
            if (region.Fsm.ActiveStateName == "In Region") region.Fsm.SendEvent("EXIT");
            if (collider != null) collider.enabled = false;
        } else if (collider != null) {
            collider.enabled = true;
        }

        if (region.Locked == locked) return;

        region.Locked = locked;
        if (!locked) EnterIfInside(region.Fsm);
        TestEventLog.Log("boss_challenge_lock", ("object", region.Fsm.name), ("locked", locked), ("reason", reason));
    }

    #endregion

    private void TickStarter(BossStarterTable.Starter starter, PlayMakerFSM fsm, PlayerData pd, bool isHost) {
        var state = fsm.ActiveStateName;
        var key = $"{starter.Scene}/{starter.Object}";
        var inIntro = starter.IntroStates.Contains(state);
        var started = _arenaSync.IsFightStarted(key);

        // "Set Respawn" is where the intro ends and the FSM stays
        if (inIntro && !started && isHost) {
            _arenaSync.SendFightStarted(key);
            _roomRebuilt.Add(key);
            TestEventLog.Log("boss_starter_started", ("scene", starter.Scene), ("object", starter.Object));
        }

        Watchdog(starter, fsm, state);

        var defeated = pd.GetBool(starter.DefeatFlag);
        if (isHost) {
            JoinStarter(starter, fsm, state, key, started || defeated);
            // The state of this tick is gone after joining: an "Idle" from before would switch the prompt on again,
            // which then lies over the NPC that comes after the fight
            state = fsm.ActiveStateName;
        } else if (_entityManager.IsSceneRoleDetermined) {
            TellStarter(starter, fsm, state, key, inIntro && !started && !defeated);
            TickOwnIntro(starter, state);
        }

        // Only once the FSM has looked up its objects
        if (started && (state is "Idle" or "Encountered" or "Complete" || !fsm.enabled) && _roomRebuilt.Add(key)) {
            RebuildRoom(starter, fsm);
        }

        // Never touch the object while this player is using it. A switched off FSM is one this guard switched off
        if (state is "Idle" or "Encountered" || !fsm.enabled) {
            var reason = started ? "fight_started" : defeated ? "defeated" : null;
            SetLocked(starter.Object, reason != null, reason ?? "open");
        }
    }

    /// <summary>Scene host: until when another player's start of a starter is acted on, by fight.</summary>
    private readonly Dictionary<string, float> _starterRequests = new();

    /// <summary>When this player last told the scene host of their start, or -1.</summary>
    private float _starterAsked = -1f;

    /// <summary>Since when this player's starter waits for the boss, or -1.</summary>
    private float _landingSince = -1f;

    /// <summary>How long it may wait before it is told that it happened.</summary>
    private const float LandingSeconds = 3f;

    /// <summary>This player, not the scene host, started the fight and is still held by it.</summary>
    private bool _ownIntro;

    /// <summary>Since when they are held after the intro of the starter ended, or -1.</summary>
    private float _heldSince = -1f;

    /// <summary>How long the roar of the boss may take after that.</summary>
    private const float RoarSeconds = 12f;

    /// <summary>
    /// The player who started is let go by the roar of the boss. If it never reaches them they would stand there for
    /// the whole fight and after it.
    /// </summary>
    private void TickOwnIntro(BossStarterTable.Starter starter, string state) {
        if (!_ownIntro || starter.IntroStates.Contains(state) && state != "Set Respawn") {
            _heldSince = -1f;
            return;
        }

        var hero = HeroController.SilentInstance;
        if (hero == null || !hero.controlReqlinquished || hero.cState.dead) {
            _ownIntro = false;
            return;
        }

        if (_heldSince < 0f) _heldSince = Time.unscaledTime;
        if (Time.unscaledTime - _heldSince < RoarSeconds) return;

        _ownIntro = false;
        hero.StartAnimationControl();
        hero.RegainControl();
        PlayerData.instance.isInvincible = false;
        GameCameras.instance.HUDIn();
        TestEventLog.Log("boss_starter_released", ("scene", starter.Scene), ("object", starter.Object));
    }

    /// <summary>A player other than the scene host is in the intro: tell the one whose boss runs.</summary>
    private void TellStarter(
        BossStarterTable.Starter starter, PlayMakerFSM fsm, string state, string key, bool starting
    ) {
        // Their own starter waits for a boss that does not move in this game
        if (state != starter.Landing.State) {
            _landingSince = -1f;
        } else if (_landingSince < 0f) {
            _landingSince = Time.unscaledTime;
        } else if (Time.unscaledTime - _landingSince >= LandingSeconds) {
            _landingSince = -1f;
            fsm.SendEvent(starter.Landing.Event);
        }

        if (!starting) {
            _starterAsked = -1f;
            return;
        }

        if (_starterAsked >= 0f && Time.unscaledTime - _starterAsked < IntroRequestSeconds) return;

        _starterAsked = Time.unscaledTime;
        _ownIntro = true;
        _netClient.UpdateManager.AddRoomData(
            new RoomData { Kind = RoomDataKind.Pulse, Scene = _scene, Payload = "talk|starter|" + key }
        );
        TestEventLog.Log("boss_starter_asked", ("scene", starter.Scene), ("state", state));
    }

    /// <summary>Scene host: run the intro that another player started, without doing anything to this hero.</summary>
    private void JoinStarter(
        BossStarterTable.Starter starter, PlayMakerFSM fsm, string state, string key, bool over
    ) {
        if (!_starterRequests.TryGetValue(key, out var until)) return;

        if (over || Time.unscaledTime > until) {
            _starterRequests.Remove(key);
            return;
        }

        var join = starter.Joins.FirstOrDefault(j => j.Waiting == state).Join;
        var next = fsm.FsmStates.FirstOrDefault(s => s.Name == join);
        var hero = HeroController.SilentInstance;
        // In the middle of an own look at it: that goes on and starts the fight itself
        if (join == null || next == null || hero == null) return;

        _starterRequests.Remove(key);
        SetLocked(starter.Object, true, "fight_started");
        fsm.enabled = true;

        var off = next.Actions.Where(a => a.Enabled && ActsOn(fsm, a, hero.gameObject)).ToList();
        foreach (var action in off) action.Enabled = false;
        try {
            // The state is entered within this call
            fsm.SetState(join);
        } finally {
            foreach (var action in off) action.Enabled = true;
        }

        TestEventLog.Log("boss_starter_joined", ("scene", starter.Scene), ("from", state), ("to", join));
    }

    /// <summary>Whether the action animates or messages the hero.</summary>
    private static bool ActsOn(PlayMakerFSM fsm, FsmStateAction action, GameObject hero) {
        var type = action.GetType();
        if (!type.Name.StartsWith("Tk2dPlay") && type.Name != "SendMessage") return false;

        var field = type.GetField("gameObject");
        return field?.GetValue(action) is FsmOwnerDefault target && fsm.Fsm.GetOwnerDefaultTarget(target) == hero;
    }

    /// <summary>
    /// The room change of the intro, for a player whose own starter never ran it. Camera locks are left out: they
    /// follow where the starting player stands.
    /// </summary>
    private void RebuildRoom(BossStarterTable.Starter starter, PlayMakerFSM fsm) {
        var state = fsm.FsmStates.FirstOrDefault(s => s.Name == starter.RoomState);
        if (state == null) return;

        var changed = 0;
        foreach (var action in state.Actions.OfType<ActivateGameObject>()) {
            var target = fsm.Fsm.GetOwnerDefaultTarget(action.gameObject);
            if (target == null || target == fsm.gameObject || target.name.StartsWith("CamLock")) continue;

            target.SetActive(action.activate.Value);
            changed++;
        }

        foreach (var roomEvent in starter.RoomEvents) {
            EventRegister.SendEvent(roomEvent);
        }

        TestEventLog.Log("boss_starter_room", ("scene", starter.Scene), ("objects", changed));
    }

    private void Watchdog(BossStarterTable.Starter starter, PlayMakerFSM fsm, string state) {
        var hero = HeroController.instance;
        // The last intro state is left out: the FSM stays in it during the whole fight
        if (hero == null || state == "Set Respawn" || !starter.IntroStates.Contains(state)) {
            _introSince = -1f;
            return;
        }

        if (_introSince < 0f) {
            _introSince = Time.unscaledTime;
            return;
        }

        if (Time.unscaledTime - _introSince < StuckSeconds) return;

        _introSince = -1f;
        fsm.SetState("Idle");
        hero.RegainControl();
        hero.StartAnimationControl();
        PlayerData.instance.isInvincible = false;
        GameCameras.instance.HUDIn();
        TestEventLog.Log(
            "boss_starter_stuck_released", ("scene", starter.Scene), ("object", starter.Object), ("state", state)
        );
    }

    private PlayMakerFSM? Find(string name, string stateName) {
        if (_objects.TryGetValue(name, out var found) && found.Fsm != null) return found.Fsm;
        if (_lookups >= MaxLookups) return null;

        _lookups++;
        var fsm = Resources.FindObjectsOfTypeAll<PlayMakerFSM>().FirstOrDefault(
            f => f.gameObject.name == name && f.gameObject.scene.IsValid() &&
                 f.FsmStates.Any(s => s.Name == stateName)
        );
        if (fsm != null) _objects[name] = (fsm, false);

        return fsm;
    }

    private void SetLocked(string name, bool locked, string reason) {
        if (!_objects.TryGetValue(name, out var entry) || entry.Fsm == null) return;

        var interactable = entry.Fsm.GetComponent<InteractableBase>();
        var collider = entry.Fsm.GetComponent<Collider2D>();

        if (locked) {
            // Every time: the FSM or the interactable may switch itself on again
            if (interactable != null && interactable.enabled) {
                interactable.Deactivate(false);
                interactable.enabled = false;
            }

            if (collider != null) collider.enabled = false;
            // A refight starts by range instead of by interaction
            if (entry.Fsm.ActiveStateName == "Encountered") entry.Fsm.enabled = false;
        } else if (entry.Locked) {
            entry.Fsm.enabled = true;
            if (collider != null) collider.enabled = true;
            if (interactable != null) {
                interactable.enabled = true;
                interactable.Activate();
            }
        }

        if (entry.Locked == locked) return;

        _objects[name] = (entry.Fsm, locked);
        TestEventLog.Log("boss_starter_lock", ("object", name), ("locked", locked), ("reason", reason));
    }
}
