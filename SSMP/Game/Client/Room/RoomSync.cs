// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changes:
// 2026-12-27: struck fused walls and pool rocks are the same for all (StruckParts), hidden heroes (HeroHiddenSync)
// 2026-12-27: Traps and crumbling platforms shared by world setting
// 2026-12-27: who enters later has an arena floor broken too (BrokenFloor)
// 2026-12-27: the scene host's lift stop counts (LiftSync), contact triggers passed by others (ContactChildren)
// 2026-12-27: all in the room go into the memory of a bind together (MemoryTogether)
// 2026-12-29: log lines for struck levers and for the scripts of lifts and toll machines (ScriptStateLog)
// 2026-12-29: one payment brings up an Understore toll bench for all (TollBenches), the lever lift of Under_01 moves
// for all aboard (UnderstoreLift)

using SSMP.Animation.Effects;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Ending;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Entity.Action;
using SSMP.Game.Client.Quest.Rooms;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Util;
using HutongGames.PlayMaker.Actions;
using UnityEngine;
using UnityEngine.SceneManagement;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using PmFsm = HutongGames.PlayMaker.Fsm;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The room objects that are not saved. A device that one player sets off (timed plate, timed switch, crumbling or
/// turning platform, trap plate) is set off for the others in the room, once per use. Traps and platforms that give
/// way only if the world shares them. A player who enters asks the
/// scene host once how the room is: the phase of the tickers and looping movements, the conveyors, and the room objects
/// that listened to signals (e.g. a raised spike floor).
/// </summary>
internal class RoomSync {
    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    /// <summary>Answers that arrive later than this after entering would move things in front of the player.</summary>
    private const float EntryWindow = 8f;

    /// <summary>
    /// Until when after the entry the state of the room is asked for. Long, because a game that stalls while it loads (a
    /// memory) would otherwise never ask.
    /// </summary>
    private const float AskWindow = 20f;

    /// <summary>How long the state of a room FSM is kept for the object to be switched on.</summary>
    private const float LaterSeconds = 6f;

    /// <summary>Objects closer than this to the hero are not moved.</summary>
    private const float HeroDistance = 8f;

    /// <summary>A platform or plate that was set off by the local player is this close to the hero.</summary>
    private const float TouchDistance = 6f;

    /// <summary>Seconds between two pulses of the same device.</summary>
    private const float PulseInterval = 0.3f;

    /// <summary>The most room objects that are watched for a later entrant.</summary>
    private const int MaxWatched = 32;

    private const int AnswersPerUpdate = 3;
    private const int MaxChildren = 64;
    private const int MaxPositions = 16;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private readonly NetClient _netClient;
    private readonly EntityManager _entityManager;
    private readonly Func<bool> _othersInScene;

    private readonly List<Hook> _hooks = [];
    private readonly PayGuard _payGuard;
    private readonly AdditiveSceneSync _additive;
    private readonly StartSignalSync _starts;
    private readonly BossWakeSync _wakes;
    private readonly SharedRoomOpening[] _openings;
    private readonly MemoryTogether _together;
    private readonly OceanRiseSync _ocean;
    private readonly GateBlockers _gateBlockers = new();
    private readonly KitchenGongSync _kitchenGong;
    private readonly RoomLooks _looks = new();
    private readonly RoomNeeds _needs;
    private readonly RoomQuests _quests;
    private readonly RoomVolumes _volumes;
    private readonly CentipedeRoom _centipede = new();
    private readonly FallTraps _traps;
    private readonly StruckParts _struckParts;

    /// <summary>Who of the room has a hidden Hornet.</summary>
    public readonly HeroHiddenSync HeroHidden;
    private readonly CrestShrineShow _crestShrine = new();
    private readonly CarriedBerryLeft _carriedBerry = new();
    private readonly ShrineGateLate _shrineGate;
    private readonly CrumbleTraps _crumbles = new();
    private readonly FleaRoom _fleas = new();

    /// <summary>The world's setting for traps and crumbling platforms.</summary>
    private readonly Func<bool> _sharedTraps;

    /// <summary>States of room FSMs that are switched off yet, and until when they are waited for.</summary>
    private readonly List<(string[] Parts, float Until)> _later = [];
    private float _nextLater;
    private readonly FollowSync _follow;
    private readonly SilkHairSync _silkHair;
    private readonly PyreSync _pyre;
    private readonly CoreSync _coreSync;
    private readonly WispSync _wisps;
    private readonly RandomPartsSync _randomParts;
    private readonly HeartEndingSync _hearts;
    private readonly SilkHeartOfferSync _silkHearts;
    private readonly BossScriptSync _bossScript;
    private readonly ScriptSounds _scriptSounds;
    private readonly ProjectileEnds _shots;
    private readonly GradeCatchUp _grade = new();
    private readonly CameraZones _cameraZones;
    private readonly SaviourRoomSync _saviourRoom;
    private readonly ShakraDuelSync _shakra;
    private readonly DuelLossSync _duelLoss;
    private readonly ConductorSync _conductor;
    private readonly HashSet<PlayMakerFSM> _watched = [];
    private readonly HashSet<PlayMakerFSM> _rejected = [];
    private PmFsm? _lastSender;
    private GameObject? _lastSenderObject;
    private int _lastSenderFrame;
    private readonly HashSet<EventRegister> _checkedRegisters = [];
    private readonly Dictionary<TimedTicker, int> _ticks = new();
    /// <summary>The swing each pendulum is in or rests after.</summary>
    private readonly Dictionary<TickedPendulum, Swing> _swings = new();

    /// <param name="ToEnd">Whether it goes to its end angle, else back to its start angle.</param>
    /// <param name="Since">When it began.</param>
    /// <param name="Period">Seconds from the swing before to this one, 0 if this is the first.</param>
    private readonly record struct Swing(bool ToEnd, float Since, float Period);
    private readonly Dictionary<LoopMovementTrack, float> _trackOffsets = new();
    private readonly Dictionary<string, float> _lastPulse = new();
    /// <summary>What to answer, read when it is sent: a phase is old a few frames later.</summary>
    private readonly Queue<Func<string?>> _answers = new();

    /// <summary>Moving parts that wait until the hero is not next to them.</summary>
    private readonly List<(Component Part, float Distance, Func<bool> Align)> _toAlign = [];
    private float _nextAlign;

    private readonly MoverClock _movers = new();
    private readonly CogworkGates _cogworkGates = new();
    private readonly SceneSeeds _seeds;
    private readonly MazeSync _maze;
    private readonly MelodyPlate _melodyPlate;
    private bool _mazeCounted;
    private readonly SharedChoices _choices;
    private readonly LiftSync _lifts;
    private readonly ScriptStateLog _scriptStates = new();
    private readonly TollBenches _tollBenches = new();
    private readonly UnderstoreLift _understoreLift;

    private float _enteredAt;

    private float _requestedAt;
    private bool _requested;
    private float _lastAnswer;

    /// <summary>Seconds before a live switch of the scene host is applied here.</summary>
    private const float SwitchDelay = 0.5f;

    private readonly Dictionary<string, (float Due, string[] Parts)> _switches = new();
    private float _nextSwitches;

    /// <summary>A room script may set up the camera this many seconds before the fight counts as started.</summary>
    private const float SwitchBeforeFight = 5f;

    private float? _fightSince;

    /// <summary>
    /// How long after a fight the room scripts have (the host's or the own) to give back what they switched on, before
    /// it is done for them.
    /// </summary>
    private const float GiveBackSeconds = 12f;

    private float? _giveBackAt;

    /// <summary>The earliest switch that belongs to the fight that ended, and the latest that is not of its ending.</summary>
    private float _endedSince;

    private float _endedUntil;

    private const float EndingSeconds = 5f;

    /// <summary>Whether a boss fight runs in this room: not while a boss only sleeps in it.</summary>
    public Func<bool>? FightRunning;

    /// <summary>A received pulse is being played: the device must not report it again.</summary>
    private bool _applying;

    public RoomSync(
        NetClient netClient, EntityManager entityManager, Func<bool> othersInScene, Func<int> others,
        Func<string> username, Func<bool> sharedTraps
    ) {
        _sharedTraps = sharedTraps;
        BellBeastMirror.Struck = () => {
            if (_netClient.IsConnected && othersInScene()) Send(RoomDataKind.Pulse, BeastPulse + "||");
        };
        FallTraps.Shared = () => TrapsShared;
        _netClient = netClient;
        _entityManager = entityManager;
        _othersInScene = othersInScene;
        _understoreLift = new UnderstoreLift(message => {
            if (_netClient.IsConnected && _othersInScene()) Send(RoomDataKind.Pulse, message);
        });
        _payGuard = new PayGuard(payment => {
            // Also with nobody else here: who comes later is told
            if (TollBenches.TryPath(payment.Split('|')[0], out var bench)) _tollBenches.Paid(bench);
            if (_netClient.IsConnected && _othersInScene()) Send(RoomDataKind.Pulse, "paid|" + payment);
        });
        HeroHidden = new HeroHiddenSync(
            () => _netClient.IsConnected && othersInScene(), message => Send(RoomDataKind.Pulse, message)
        );
        _traps = new FallTraps((trap, argument) => Pulse(FallTraps.PulseType, trap, argument));
        _struckParts = new StruckParts(
            () => entityManager.IsSceneRoleDetermined ? entityManager.IsSceneHost : null,
            () => _netClient.IsConnected && othersInScene(), message => Send(RoomDataKind.Pulse, message)
        );
        _follow = new FollowSync(entityManager);
        _silkHair = new SilkHairSync(entityManager);
        _cameraZones = new CameraZones(othersInScene);
        _quests = new RoomQuests(
            () => _netClient.IsConnected && othersInScene(), IsQuiet, () => _additive.OnQuestsRaised(),
            message => Send(RoomDataKind.Pulse, message)
        );
        _needs = new RoomNeeds(_looks, entityManager, othersInScene, message => Send(RoomDataKind.Pulse, message));
        _volumes = new RoomVolumes(
            () => entityManager.IsSceneRoleDetermined ? entityManager.IsSceneHost : null, othersInScene,
            message => Send(RoomDataKind.Pulse, message)
        );
        _pyre = new PyreSync(entityManager, othersInScene, message => Send(RoomDataKind.Pulse, message));
        _coreSync = new CoreSync(othersInScene, message => Send(RoomDataKind.Pulse, message));
        _hearts = new HeartEndingSync(
            entityManager, () => _netClient.IsConnected, _othersInScene,
            message => {
                if (_othersInScene()) Send(RoomDataKind.Pulse, message);
            }
        );
        _silkHearts = new SilkHeartOfferSync(
            entityManager, message => {
                if (_othersInScene()) Send(RoomDataKind.Pulse, message);
            }
        );
        _ocean = new OceanRiseSync(
            () => entityManager.IsSceneRoleDetermined ? entityManager.IsSceneHost : null, othersInScene,
            message => Send(RoomDataKind.Pulse, message)
        );
        _shrineGate = new ShrineGateLate(message => {
            if (_netClient.IsConnected && _othersInScene()) Send(RoomDataKind.Pulse, message);
        });
        _wisps = new WispSync(entityManager, message => Send(RoomDataKind.Pulse, message));
        _randomParts = new RandomPartsSync(entityManager, othersInScene, message => Send(RoomDataKind.Pulse, message));
        _seeds = new SceneSeeds(() => _netClient.IsConnected);
        _melodyPlate = new MelodyPlate(() => _netClient.IsConnected);
        _maze = new MazeSync(() => _netClient.IsConnected, _seeds.Common);
        _lifts = new LiftSync(
            () => _netClient.IsConnected && entityManager.IsSceneRoleDetermined && entityManager.IsSceneHost,
            (lift, stop) => Pulse(LiftSync.PulseType, lift, stop)
        );
        _choices = new SharedChoices(
            () => _netClient.IsConnected && entityManager.IsSceneRoleDetermined && entityManager.IsSceneHost,
            () => _netClient.IsConnected && entityManager.IsSceneRoleDetermined && !entityManager.IsSceneHost,
            othersInScene, message => Send(RoomDataKind.Pulse, message), _seeds.Common
        );
        float RoundTrip() => netClient.UpdateManager.AverageRtt / 1000f;
        _openings = [
            new SilkRoomSync(othersInScene, message => Send(RoomDataKind.Pulse, message), RoundTrip),
            new LostLaceRoomSync(othersInScene, message => Send(RoomDataKind.Pulse, message), RoundTrip),
            new NylethRoomSync(
                entityManager, othersInScene, message => Send(RoomDataKind.Pulse, message), RoundTrip
            ),
            new BlueAngelRoomSync(othersInScene, message => Send(RoomDataKind.Pulse, message), RoundTrip),
            new WhaleEscapeSync(othersInScene, message => Send(RoomDataKind.Pulse, message), RoundTrip),
            _kitchenGong = new KitchenGongSync(
                othersInScene, message => Send(RoomDataKind.Pulse, message), RoundTrip
            ),
            new ShrineTrapSync(othersInScene, message => Send(RoomDataKind.Pulse, message), RoundTrip)
        ];
        _duelLoss = new DuelLossSync(
            entityManager, others, username,
            payload => {
                if (_netClient.IsConnected) Send(RoomDataKind.Pulse, payload);
            }
        );
        _shakra = new ShakraDuelSync(
            entityManager, othersInScene,
            payload => {
                if (_netClient.IsConnected) Send(RoomDataKind.Pulse, payload);
            }
        );
        _saviourRoom = new SaviourRoomSync(
            () => entityManager.IsSceneRoleDetermined && entityManager.IsSceneHost, othersInScene,
            message => Send(RoomDataKind.Pulse, message)
        );
        _together = new MemoryTogether(
            () => _netClient.IsConnected && _othersInScene(), message => Send(RoomDataKind.Pulse, message)
        );
        _wakes = new BossWakeSync(
            entityManager, () => _netClient.IsConnected, othersInScene,
            message => Send(RoomDataKind.Pulse, message)
        );
        _scriptSounds = new ScriptSounds(
            () => entityManager.IsSceneRoleDetermined ? entityManager.IsSceneHost : null,
            message => {
                if (_netClient.IsConnected && _othersInScene()) Send(RoomDataKind.Pulse, message);
            }
        );
        _shots = new ProjectileEnds(
            () => _netClient.IsConnected && _othersInScene(), message => Send(RoomDataKind.Pulse, message)
        );
        _bossScript = new BossScriptSync(
            () => entityManager.IsSceneRoleDetermined ? entityManager.IsSceneHost : null,
            message => {
                if (_netClient.IsConnected && _othersInScene()) Send(RoomDataKind.Pulse, message);
            }
        );
        _starts = new StartSignalSync(
            index => {
                if (_netClient.IsConnected && !_entityManager.IsSceneHost &&
                    _entityManager.IsSceneRoleDetermined && _othersInScene()) {
                    Send(RoomDataKind.Pulse, "start|" + index.ToString(Invariant) + "|");
                }
            }
        );
        _additive = new AdditiveSceneSync(
            (loader, loaded) => {
                if (_netClient.IsConnected) Send(RoomDataKind.Loaded, loader + "|" + loaded);
            },
            () => _entityManager.IsSceneRoleDetermined ? _entityManager.IsSceneHost : null
        ) {
            Quiet = IsQuiet
        };
        _conductor = new ConductorSync(
            entityManager, () => _netClient.IsConnected, othersInScene,
            message => Send(RoomDataKind.Pulse, message),
            fsm => {
                if (_watched.Count < MaxWatched) _watched.Add(fsm);
            }
        );
    }

    /// <summary>A pulse of the talks that start a fight.</summary>
    public Action<string[]>? TalkPulse;

    /// <summary>A message about the shared end of a fight (Lost Lace, Grand Mother Silk), from any scene.</summary>
    public Action<string[]>? EndingMessage;

    /// <summary>Whether these gates may close now for the local player.</summary>
    public Func<IReadOnlyList<PlayMakerFSM>, bool> MayCloseGates {
        set => _conductor.MayCloseGates = value;
    }

    /// <summary>Whether a door that a battle does not close itself may close now for the local player.</summary>
    public KitchenGongSync.DoorTest MayCloseBattleDoors {
        set => _kitchenGong.MayClose = value;
    }

    private static string CurrentScene => SceneUtil.GetCurrentSceneName();

    public void RegisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged += OnSceneChanged;
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;

        Add(typeof(GrassCut), nameof(GrassCut.Cut), OnGrassCut);
        Add(typeof(TempPressurePlate), "PreActivate", OnTempPlate);
        Add(typeof(GetChildCount), nameof(GetChildCount.OnEnter), OnGetChildCount);
        Add(typeof(Lever), nameof(Lever.Hit), OnLeverHit);
        Add(typeof(Lever_tk2d), nameof(Lever_tk2d.Hit), OnOldLeverHit);
        Add(typeof(TrapPressurePlate), "OnInsideStateChanged", OnTrapPlate);
        Add(typeof(DropPlatform), "OnCollisionEnter2D", OnDropPlatform);
        Add(typeof(MinesFlipPlatform), "OnCollisionEnter2D", OnFlipPlatform);
        Add(typeof(FlockFlyer), "Flee", OnBirdFlee);
        Add(typeof(FlockFlyer), "Awake", OnBirdAwake);
        Add(typeof(FlockFlyer), "OnEnable", OnBirdEnabled);
        Add(typeof(ArmSpikePlat), nameof(ArmSpikePlat.DoLandRotate), OnLandRotate);
        Add(typeof(ArmSpikePlat), nameof(ArmSpikePlat.DoHitRotate), OnHitRotate);
        Add(typeof(TimedActivator), nameof(TimedActivator.StartActiveTimer), OnTimedActivator);
        Add(typeof(LiftControl), nameof(LiftControl.MoveToNextStop), OnLiftRide);
        Add(typeof(LiftControl), nameof(LiftControl.MoveToStop), OnLiftMove);
        Add(typeof(ActivateChildrenOnContact), "OnTriggerEnter2D", OnContactChildren);
        Add(typeof(TimedTicker), "Tick", OnTick);
        Add(typeof(TickedPendulum), "StartTick", OnPendulumStart);
        Add(typeof(TickedPendulum), "PlaySound", OnPendulumSwing);
        Add(typeof(LoopMovementTrack), "Update", OnTrackUpdate);
        Add(typeof(EventRegister), nameof(EventRegister.ReceiveEvent), OnReceiveEvent);
        Add(typeof(PmFsm), "ProcessEvent", OnProcessEvent);
        Add(typeof(PmFsm), "SwitchState", OnSwitchState);

        _payGuard.RegisterHooks();
        _traps.RegisterHooks();
        _additive.RegisterHooks();
        _starts.RegisterHooks();
        _conductor.RegisterHooks();
        _wakes.RegisterHooks();
        _shakra.RegisterHooks();
        _duelLoss.RegisterHooks();
        _hearts.RegisterHooks();
        _cameraZones.RegisterHooks();
        _looks.RegisterHooks();
        _quests.RegisterHooks();
        _scriptSounds.RegisterHooks();
        _shots.RegisterHooks();
        _seeds.RegisterHooks();
        _maze.RegisterHooks();
        _melodyPlate.RegisterHooks();
        _choices.RegisterHooks();
        Clear();
    }

    private void OnGetChildCount(Action<GetChildCount> orig, GetChildCount self) {
        orig(self);
        LeftChildren.Correct(self, _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost);
    }

    public void DeregisterHooks() {
        SSMP.Util.SceneEvents.ActiveSceneChanged -= OnSceneChanged;
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;

        foreach (var hook in _hooks) hook.Dispose();
        _hooks.Clear();
        _movers.Release();
        _payGuard.DeregisterHooks();
        _traps.DeregisterHooks();
        _additive.DeregisterHooks();
        _starts.DeregisterHooks();
        _conductor.DeregisterHooks();
        _wakes.DeregisterHooks();
        _shakra.DeregisterHooks();
        _duelLoss.DeregisterHooks();
        _hearts.DeregisterHooks();
        _silkHearts.Forget();
        _cameraZones.DeregisterHooks();
        _looks.DeregisterHooks();
        _quests.DeregisterHooks();
        _scriptSounds.DeregisterHooks();
        _shots.DeregisterHooks();
        _choices.DeregisterHooks();
        _seeds.DeregisterHooks();
        _maze.DeregisterHooks();
        _melodyPlate.DeregisterHooks();
        Clear();
    }

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterClientUpdatePacketHandler<RoomData>(ClientUpdatePacketId.Room, OnRoomData);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.Room);
    }

    private void Add(Type type, string name, Delegate detour) {
        try {
            _hooks.Add(new Hook(type.GetMethod(name, Members), detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook {type.Name}.{name}: {e.Message}");
        }
    }

    private static void OnGrassCut(Action<GrassCut, Collider2D> orig, GrassCut self, Collider2D collision) {
        RoomBroken.Note(self);
        orig(self, collision);
    }

    private void Clear() {
        _payGuard.Clear();
        _conductor.Clear();
        _wakes.Clear();
        _pyre.Clear();
        _coreSync.Clear();
        _wisps.Clear();
        _randomParts.Clear();
        _hearts.Clear();
        _silkHearts.Clear();
        _bossScript.Clear();
        _scriptSounds.Clear();
        _cogworkGates.Clear();
        _choices.Clear();
        _lifts.Clear();
        _scriptStates.Clear();
        _tollBenches.Clear();
        _understoreLift.Clear();
        _cameraZones.Clear();
        _looks.Clear();
        _needs.Clear();
        _quests.Clear();
        _volumes.Clear();
        _centipede.Clear();
        _traps.Clear();
        _struckParts.Clear();
        HeroHidden.Clear();
        _crestShrine.Clear();
        _carriedBerry.Clear();
        _shrineGate.Clear();
        _crumbles.Clear();
        _fleas.Clear();
        RoomBroken.Forget();
        _later.Clear();
        foreach (var opening in _openings) opening.Clear();
        _ocean.Clear();
        _gateBlockers.Clear();
        _saviourRoom.Clear();
        _watched.Clear();
        _rejected.Clear();
        _lastSender = null;
        _checkedRegisters.Clear();
        _ticks.Clear();
        _swings.Clear();
        _trackOffsets.Clear();
        _lastPulse.Clear();
        _answers.Clear();
        _switches.Clear();
        _fightSince = null;
        _giveBackAt = null;
        _toAlign.Clear();
        _movers.Release();
        _enteredAt = Time.unscaledTime;
        _requested = false;
        _mazeCounted = false;
        _melodyPlate.Clear();
    }

    /// <summary>This player is about to become the scene host of the current room.</summary>
    public void OnBecomingSceneHost() => _needs.OnBecomingHost();

    private void OnSceneChanged(Scene oldScene, Scene newScene) {
        _additive.OnRoomChanged(newScene.name);
        _seeds.OnRoomChanged(newScene.name);
        Clear();
    }

    /// <summary>No fight, talk, cutscene or change of rooms: something may appear in the room.</summary>
    private bool IsQuiet() {
        var gameManager = global::GameManager.instance;
        var hero = HeroController.instance;
        return gameManager && !gameManager.IsInSceneTransition &&
               gameManager.GameState == GlobalEnums.GameState.PLAYING && hero &&
               (!hero.controlReqlinquished || Spectate.WorldSpectator.IsSpectating) &&
               FightRunning?.Invoke() != true && !Arena.ArenaSync.ShutSides(out _, out _);
    }

    private void OnUpdate() {
        _payGuard.Update();
        _movers.Update(_netClient.IsConnected && _othersInScene());
        if (!_netClient.IsConnected) {
            _together.Reset();
            return;
        }

        _together.Update();
        HeroHidden.Update();
        _additive.Update();
        _conductor.Update();
        _wakes.Update();
        BlueAngelGrab.Update(_entityManager);
        _shakra.Update();
        _duelLoss.Update();
        foreach (var opening in _openings) opening.Update();
        _ocean.Update();
        _gateBlockers.Update();
        _follow.Update();
        _silkHair.Update();
        _pyre.Update();
        _coreSync.Update();
        _wisps.Update();
        _randomParts.Update();
        _hearts.Update();
        _silkHearts.Update();
        _bossScript.Update();
        _cogworkGates.Update();
        _choices.Update();
        _lifts.Update();
        _tollBenches.Update();
        _understoreLift.Update();
        _cameraZones.Update();
        _grade.Update();
        _saviourRoom.Update();
        _needs.Update();
        _quests.Update();
        _volumes.Update();
        _fleas.Update();
        _centipede.Update();
        _crestShrine.Update((phase, binds) => {
            if (_othersInScene()) {
                _netClient.UpdateManager.UpdatePlayerAnimation(
                    Animation.AnimationClip.DownedFall, 0, [(byte) phase, (byte) binds, 1]
                );
            }
        });
        _carriedBerry.Update();
        _shrineGate.Update();
        ApplyLater();
        SendSwitches();
        ApplySwitches();

        // A few per frame, so that a room with much in it does not make one huge packet
        for (var i = 0; i < AnswersPerUpdate && _answers.Count > 0; i++) {
            if (_answers.Dequeue()() is { } answer) Send(RoomDataKind.State, answer);
        }

        AlignWaiting();
        _melodyPlate.Update(Time.unscaledTime - _enteredAt);

        // As early as the server can take it: somebody else may come through the same door
        if (_entityManager.IsSceneRoleDetermined && Time.unscaledTime - _enteredAt >= 0.2f) {
            if (_maze.TakeOffer(CurrentScene) is { } doors) Send(RoomDataKind.Maze, doors);
            if (!_mazeCounted && _othersInScene() && _maze.CountMessage() is { } count) {
                _mazeCounted = true;
                Send(RoomDataKind.Pulse, count);
            }
        }

        if (_requested) return;

        // Once, shortly after entering a room that somebody else runs
        var since = Time.unscaledTime - _enteredAt;
        if (since < 0.5f || since > AskWindow || !_entityManager.IsSceneRoleDetermined ||
            _entityManager.IsSceneHost || !_othersInScene()) return;

        _requested = true;
        _requestedAt = Time.unscaledTime;
        TestEventLog.Log("room_state_asked", ("scene", CurrentScene), ("after", since));
        Send(RoomDataKind.StateRequest, "");
    }

    private void Send(RoomDataKind kind, string payload) {
        _netClient.UpdateManager.AddRoomData(
            new RoomData { Kind = kind, Scene = CurrentScene, Payload = payload }
        );
    }

    private void OnRoomData(RoomData data) {
        // Kept for every room, to be known while entering it
        if (data.Kind == RoomDataKind.Forgotten) {
            _additive.OnForget(data.Scene);
            _maze.OnForget(data.Scene);
            return;
        }

        if (data.Kind == RoomDataKind.Maze) {
            try {
                _maze.OnTold(data.Scene, data.Payload);
            } catch (Exception e) {
                Logger.Warn($"Could not follow the maze '{data.Payload}':\n{e}");
            }

            return;
        }

        if (data.Kind == RoomDataKind.Seed) {
            _seeds.OnTold(data.Payload);
            return;
        }

        if (data.Kind == RoomDataKind.Loaded) {
            var claim = data.Payload.Split('|');
            if (claim.Length == 2) _additive.OnClaim(data.Scene, claim[0], claim[1]);
            return;
        }

        if (data.Kind == RoomDataKind.Ending) {
            try {
                EndingMessage?.Invoke(data.Payload.Split('\n'));
            } catch (Exception e) {
                Logger.Warn($"Could not apply ending data '{data.Payload}':\n{e}");
            }

            return;
        }

        if (data.Scene != CurrentScene) return;

        try {
            switch (data.Kind) {
                case RoomDataKind.Pulse:
                    ApplyPulse(data.Payload.Split('|'));
                    break;
                case RoomDataKind.StateRequest:
                    _volumes.Resend();
                    _choices.Resend();
                    Answer();
                    break;
                case RoomDataKind.State:
                    if (_requested && Time.unscaledTime - _requestedAt < EntryWindow) {
                        ApplyState(data.Payload.Split('|'));
                    }

                    break;
            }
        } catch (Exception e) {
            _applying = false;
            Logger.Warn($"Could not apply room data '{data.Payload}':\n{e}");
        }
    }

    #region Devices

    private const string BeastPulse = "beast";

    /// <summary>The pulses of traps and of platforms that give way, which the world shares only if set to.</summary>
    private static readonly HashSet<string> TrapTypes =
        ["trap", "drop", "flip", "land", "turn", FallTraps.PulseType, CrumbleTraps.PulseType];

    /// <summary>In a fight they belong to it, whatever the setting. In a memory each player climbs alone.</summary>
    private bool TrapsShared => FightRunning?.Invoke() == true ||
                                _sharedTraps() && !Teleport.ClientTeleportManager.IsMemoryScene(
                                    UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);

    /// <summary>Report that the local player set off a device.</summary>
    private void Pulse(string type, Component device, string argument = "") {
        if (_applying || !_netClient.IsConnected || !_othersInScene()) return;
        if (TrapTypes.Contains(type) && !TrapsShared) return;

        var path = PathOf(device.transform);
        var key = type + path;
        if (_lastPulse.TryGetValue(key, out var last) && Time.unscaledTime - last < PulseInterval) return;

        _lastPulse[key] = Time.unscaledTime;
        Send(RoomDataKind.Pulse, $"{type}|{path}|{argument}");
        TestEventLog.Log("room_device_sent", ("scene", CurrentScene), ("type", type), ("object", device.name));
    }

    private static bool IsHeroWithin(Component component, float distance) {
        var hero = HeroController.instance;
        return hero && Vector2.Distance(hero.transform.position, component.transform.position) < distance;
    }

    private void OnTempPlate(Action<TempPressurePlate> orig, TempPressurePlate self) {
        // Only when the local hero pressed it, not for a press that is played or set from the scene. Who stands on it
        // is forgotten by now: the sinking plate has switched its collider off
        var touched = typeof(PressurePlateBase).GetField("isTouched", Members)?.GetValue(self) is true;
        orig(self);
        // The melody's plate holds who stands on it: nobody else gets its press
        if (touched && IsHeroWithin(self, HeroDistance) && !MelodyPlate.Is(self)) Pulse("plate", self);
    }

    private IHitResponder.HitResponse OnLeverHit(
        Func<Lever, HitInstance, IHitResponder.HitResponse> orig, Lever self, HitInstance hit
    ) {
        var result = orig(self, hit);
        // A lever that saves nothing: the saved ones are shown by their value
        var saved = Get(self, "persistent") as PersistentBoolItem;
        if (!result.Equals((IHitResponder.HitResponse) IHitResponder.Response.None) &&
            (Get(self, "doesNotActivate") is true ||
             !saved && string.IsNullOrEmpty(Get(self, "playerDataBool") as string))) {
            Pulse("lever", self);
        }

        LogLever(self, result);

        return result;
    }

    private IHitResponder.HitResponse OnOldLeverHit(
        Func<Lever_tk2d, HitInstance, IHitResponder.HitResponse> orig, Lever_tk2d self, HitInstance hit
    ) {
        var result = orig(self, hit);
        if (!result.Equals((IHitResponder.HitResponse) IHitResponder.Response.None) &&
            !self.GetComponent<PersistentBoolItem>() &&
            string.IsNullOrEmpty(Get(self, "setPlayerDataBool") as string)) {
            Pulse("oldlever", self);
        }

        LogLever(self, result);

        return result;
    }

    /// <summary>A lever was struck and took the hit, whether or not the others are told of it.</summary>
    private void LogLever(Component lever, IHitResponder.HitResponse result) {
        if (_applying || result.Equals((IHitResponder.HitResponse) IHitResponder.Response.None)) return;

        TestEventLog.Log("room_lever_hit", ("scene", CurrentScene), ("object", PathOf(lever.transform)));
    }

    private void OnTrapPlate(Action<TrapPressurePlate, bool> orig, TrapPressurePlate self, bool isInside) {
        var wasUp = Get(self, "dropRoutine") == null;
        orig(self, isInside);
        if (isInside && wasUp && Get(self, "dropRoutine") != null && IsHeroWithin(self, TouchDistance)) {
            Pulse("trap", self);
        }
    }

    private void OnDropPlatform(Action<DropPlatform, Collision2D> orig, DropPlatform self, Collision2D collision) {
        var wasStill = Get(self, "flipRoutine") == null;
        orig(self, collision);
        if (wasStill && Get(self, "flipRoutine") != null) Pulse("drop", self);
    }

    private void OnFlipPlatform(
        Action<MinesFlipPlatform, Collision2D> orig, MinesFlipPlatform self, Collision2D collision
    ) {
        var wasStill = Get(self, "flipRoutine") == null;
        orig(self, collision);
        if (wasStill && Get(self, "flipRoutine") != null) Pulse("flip", self);
    }

    private void OnBirdFlee(Action<FlockFlyer> orig, FlockFlyer self) {
        var sat = !BirdRoom.IsFleeing(self);
        orig(self);
        if (!sat || !BirdRoom.IsFleeing(self) || !BirdRoom.IsStartledHere(self)) return;

        if (_applying || !_netClient.IsConnected || !_othersInScene()) return;

        Send(RoomDataKind.Pulse, BirdRoom.PulseType + "|" + BirdRoom.PathOf(self) + "|");
        TestEventLog.Log(
            "room_device_sent", ("scene", self.gameObject.scene.name), ("type", BirdRoom.PulseType),
            ("object", self.name)
        );
    }

    private void OnBirdAwake(Action<FlockFlyer> orig, FlockFlyer self) =>
        _seeds.Common(self, "bird look", () => orig(self));

    private void OnBirdEnabled(Action<FlockFlyer> orig, FlockFlyer self) =>
        _seeds.Common(self, "bird", () => orig(self));

    private void OnLandRotate(Action<ArmSpikePlat> orig, ArmSpikePlat self) {
        var wasStill = Get(self, "rotateRoutine") == null;
        orig(self);
        if (wasStill && Get(self, "rotateRoutine") != null && IsHeroWithin(self, HeroDistance)) {
            Pulse("land", self);
        }
    }

    private void OnHitRotate(
        Action<ArmSpikePlat, HitInstance.HitDirection> orig, ArmSpikePlat self, HitInstance.HitDirection direction
    ) {
        var wasStill = Get(self, "rotateRoutine") == null;
        orig(self, direction);
        if (wasStill && Get(self, "rotateRoutine") != null) Pulse("turn", self, ((int) direction).ToString(Invariant));
    }

    private void OnTimedActivator(Action<TimedActivator> orig, TimedActivator self) {
        var wasIdle = Get(self, "activationRoutine") == null;
        orig(self);
        if (wasIdle && IsHeroWithin(self, 25f)) Pulse("timed", self);
    }

    /// <summary>
    /// The ride itself: stepping into the cage or pressing its button. Call plates are pulses of their own.
    /// </summary>
    private void OnLiftRide(Action<LiftControl> orig, LiftControl self) {
        var before = Get(self, "currentStop");
        orig(self);
        if (Get(self, "currentStop") is int stop && !Equals(before, stop)) {
            Pulse("lift", self, stop.ToString(Invariant));
        }
    }

    private void OnLiftMove(Action<LiftControl, int, bool> orig, LiftControl self, int stop, bool isControllingCamera) {
        orig(self, stop, isControllingCamera);
        _lifts.OnMove(self);
    }

    /// <summary>
    /// The local hero passed a trigger that holds entities, which only the scene host's trigger can bring to all.
    /// </summary>
    private void OnContactChildren(
        Action<ActivateChildrenOnContact, Collider2D> orig, ActivateChildrenOnContact self, Collider2D collision
    ) {
        orig(self, collision);

        var hero = HeroController.instance;
        if (!hero || !collision || collision.GetComponentInParent<HeroController>() != hero ||
            !_entityManager.IsSceneRoleDetermined || _entityManager.IsSceneHost ||
            Get(self, "activated") is not true ||
            !_entityManager.ActiveEntities.Any(e => e.Object.Host && e.Object.Host.transform.parent == self.transform)) {
            return;
        }

        Pulse("contact", self);
    }

    private void ApplyPulse(string[] parts) {
        if (parts[0] == "wake") {
            _wakes.OnPulse(parts);
            return;
        }

        if (parts[0] == MemoryTogether.PulseType) {
            _together.OnPulse(parts);
            return;
        }

        if (parts[0] == OceanRiseSync.PulseType) {
            _ocean.OnPulse(parts);
            return;
        }

        if (_openings.FirstOrDefault(o => o.PulseType == parts[0]) is { } opened) {
            opened.OnPulse(parts);
            return;
        }

        if (parts[0] == RoomVolumes.PulseType) {
            _volumes.OnPulse(parts);
            return;
        }

        if (parts[0] == RoomLooks.LiveType) {
            // A little later: the own room script may do the same by itself. The latest value of a thing counts
            if (parts.Length >= 4 && !_entityManager.IsSceneHost) {
                _switches[parts[1] + "|" + parts[2]] = (Time.unscaledTime + SwitchDelay, parts);
            }

            return;
        }

        if (parts[0] == RoomQuests.PulseType) {
            _quests.OnPulse(parts);
            return;
        }

        if (parts[0] == RoomNeeds.PulseType) {
            _needs.OnPulse(parts);
            return;
        }

        if (parts[0] == CoreSync.PulseType) {
            _coreSync.OnPulse(parts);
            return;
        }

        if (parts[0] == PyreSync.PulseType) {
            _pyre.OnPulse(parts);
            return;
        }

        if (parts[0] == MazeSync.PulseType) {
            if (_maze.OnCount(parts) is { } further) Send(RoomDataKind.Pulse, further);
            return;
        }

        if (parts[0] == SharedChoices.PulseType) {
            _choices.OnPulse(parts);
            return;
        }

        if (parts[0] == RandomPartsSync.PulseType) {
            _randomParts.OnPulse(parts);
            return;
        }

        if (parts[0] == HeartEndingSync.PulseType) {
            _hearts.OnMessage(parts);
            return;
        }

        if (parts[0] == ProjectileEnds.PulseType) {
            _shots.OnMessage(parts);
            return;
        }

        if (parts[0] == ScriptSounds.PulseType) {
            _scriptSounds.OnMessage(parts);
            return;
        }

        if (parts[0] == BossScriptSync.PulseType) {
            _bossScript.OnMessage(parts);
            return;
        }

        if (parts[0] == SilkHeartOfferSync.PulseType) {
            _silkHearts.OnMessage();
            return;
        }

        if (parts[0] == ShrineGateLate.PulseType) {
            _shrineGate.OnMessage();
            return;
        }

        if (parts[0] == WispSync.PulseType) {
            _wisps.OnPulse(parts);
            return;
        }

        if (parts[0] == DuelLossSync.PulseType) {
            _duelLoss.OnPulse(parts);
            return;
        }

        if (parts[0] == ShakraDuelSync.PulseType) {
            _shakra.OnPulse(parts);
            return;
        }

        if (parts[0] == "saviour") {
            _saviourRoom.OnPulse();
            return;
        }

        if (parts[0] == HeroHiddenSync.PulseType) {
            HeroHidden.OnTold(parts);
            return;
        }

        if (parts[0] == "talk") {
            TalkPulse?.Invoke(parts);
            return;
        }

        if (parts[0] == "signal") {
            _conductor.Apply(parts.Skip(1).ToArray(), false);
            return;
        }

        if (parts.Length < 3) return;

        if (parts[0] == "paid") {
            _payGuard.OnRemotePayment(parts[1], int.Parse(parts[2], Invariant));
            if (TollBenches.TryPath(parts[1], out var bench)) _tollBenches.Paid(bench);
            return;
        }

        if (parts[0] == "start") {
            if (_entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost) {
                _starts.Apply(int.Parse(parts[1], Invariant));
            }

            return;
        }

        if (parts[0] == UnderstoreLift.Type) {
            _understoreLift.OnStep(parts[1], int.Parse(parts[2], Invariant));
            return;
        }

        if (parts[0] == LiftSync.PulseType) {
            _lifts.OnPulse(parts);
            return;
        }

        if (parts[0] == "contact") {
            if (_entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost) {
                TestEventLog.Log(
                    "room_device_applied", ("scene", CurrentScene), ("type", parts[0]),
                    ("how", ContactChildren.Play(FindByPath<ActivateChildrenOnContact>(parts[1])))
                );
            }

            return;
        }

        _applying = true;
        var how = "played";
        switch (parts[0]) {
            case "plate":
                var plate = FindByPath<TempPressurePlate>(parts[1]);
                // Sinks and opens what it opens, for as long as the gate or lift takes to raise it again
                if (plate && plate!.isActiveAndEnabled && Get(plate, "isActivated") is false &&
                    !MelodyPlate.Is(plate)) {
                    // Not sent back when the local hero stands on it too
                    _lastPulse["plate" + PathOf(plate.transform)] = Time.unscaledTime;
                    typeof(PressurePlateBase).GetMethod("StartDrop", Members)?.Invoke(plate, [true]);
                    typeof(PressurePlateBase).GetMethod("PlaySound", Members)
                                             ?.Invoke(plate, [Get(plate, "dropSound")]);
                } else how = "not_needed";

                break;
            case "lever":
                var lever = FindByPath<Lever>(parts[1]);
                if (lever && lever!.isActiveAndEnabled && !lever.HitBlocked) RoomLiveState.PlayHit(lever);
                else how = "not_needed";

                break;
            case "oldlever":
                var oldLever = FindByPath<Lever_tk2d>(parts[1]);
                if (oldLever && oldLever!.isActiveAndEnabled) RoomLiveState.PullLever(oldLever);
                else how = "not_needed";

                break;
            case "trap":
                var trap = FindByPath<TrapPressurePlate>(parts[1]);
                if (trap && trap!.isActiveAndEnabled) {
                    var changed = typeof(TrapPressurePlate).GetMethod("OnInsideStateChanged", Members);
                    changed?.Invoke(trap, [true]);
                    // Nobody stands on it here, so it comes back up by itself
                    changed?.Invoke(trap, [false]);
                } else how = "not_needed";

                break;
            case StruckParts.StrikeType:
                how = _struckParts.Strike(parts[1]);
                break;
            case StruckParts.RockType:
                how = _struckParts.Drop(parts[1], parts[2]);
                break;
            case FallTraps.PulseType when parts.Length >= 4:
                how = _traps.Fall(parts[1], parts[2], parts[3]);
                break;
            case "drop":
                var drop = FindByPath<DropPlatform>(parts[1]);
                if (drop && drop!.isActiveAndEnabled && Get(drop, "flipRoutine") == null &&
                    typeof(DropPlatform).GetMethod("Flip", Members)?.Invoke(drop, null) is
                        System.Collections.IEnumerator flip) {
                    // The same warning as for the player who stands on it
                    typeof(DropPlatform).GetField("flipRoutine", Members)?.SetValue(drop, drop.StartCoroutine(flip));
                } else how = "not_needed";

                break;
            case "flip":
                var flipper = FindByPath<MinesFlipPlatform>(parts[1]);
                if (flipper && flipper!.isActiveAndEnabled && Get(flipper, "flipRoutine") == null &&
                    typeof(MinesFlipPlatform).GetMethod("Flip", Members)?.Invoke(flipper, null) is
                        System.Collections.IEnumerator turning) {
                    if (Get(flipper, "idleRoutine") is Coroutine idle) flipper.StopCoroutine(idle);
                    typeof(MinesFlipPlatform).GetField("flipRoutine", Members)
                                             ?.SetValue(flipper, flipper.StartCoroutine(turning));
                } else how = "not_needed";

                break;
            case BirdRoom.PulseType:
                how = BirdRoom.Play(parts[1]) ? "played" : "not_needed";
                break;
            case BeastPulse:
                how = BellBeastMirror.React() ? "played" : "not_needed";
                break;
            case CrumbleTraps.PulseType when parts.Length >= 4:
                var (played, once) = _crumbles.Play(parts[1], parts[2], parts[3]);
                // One that does not come back is gone for a later entrant too
                if (once) _traps.Remember(FindByPath<Transform>(parts[1]), parts[2]);
                how = played ? "played" : "not_needed";
                break;
            case "land":
            case "turn":
                var arm = FindByPath<ArmSpikePlat>(parts[1]);
                if (arm && arm!.isActiveAndEnabled) {
                    if (parts[0] == "land") arm.DoLandRotate();
                    else arm.DoHitRotate((HitInstance.HitDirection) int.Parse(parts[2], Invariant));
                } else how = "not_needed";

                break;
            case "lift":
                var lift = FindByPath<LiftControl>(parts[1]);
                if (!lift || !lift!.isActiveAndEnabled || Get(lift, "isUnlocked") is not true) {
                    how = "not_needed";
                    break;
                }

                var hero = HeroController.instance;
                var isRiding = hero && hero.transform.IsChildOf(lift.transform);
                // Not turned round under the local player while she rides it
                if (isRiding && Get(lift, "moveRoutine") != null) how = "riding";
                else RoomLiveState.RideTo(lift, int.Parse(parts[2], Invariant), isRiding);

                break;
            case "timed":
                var activator = FindByPath<TimedActivator>(parts[1]);
                if (activator && activator!.isActiveAndEnabled && Get(activator, "activationRoutine") == null) {
                    activator.StartActiveTimer();
                } else how = "not_needed";

                break;
        }

        _applying = false;
        TestEventLog.Log("room_device_applied", ("scene", CurrentScene), ("type", parts[0]), ("how", how));
    }

    #endregion

    #region Room state for a player who enters

    private void OnTick(Action<TimedTicker> orig, TimedTicker self) {
        _ticks[self] = _ticks.TryGetValue(self, out var count) ? count + 1 : 1;
        orig(self);
    }

    private void OnPendulumStart(Action<TickedPendulum> orig, TickedPendulum self) {
        // Begins again at its start angle
        _swings.Remove(self);
        orig(self);
    }

    /// <summary>The sound is played once at the start of every swing, and the swings alternate.</summary>
    private void OnPendulumSwing(Action<TickedPendulum, bool> orig, TickedPendulum self, bool isIn) {
        _swings[self] = _swings.TryGetValue(self, out var last)
            ? new Swing(!last.ToEnd, Time.time, Time.time - last.Since)
            : new Swing(true, Time.time, 0f);
        orig(self, isIn);
    }

    /// <summary>
    /// Take over the side of the host's pendulum, once both are well within a swing: near a tick one of them may
    /// already have turned. The ticks themselves are aligned by their ticker.
    /// </summary>
    /// <returns>Whether nothing is left to do.</returns>
    private bool AlignPendulum(TickedPendulum pendulum, bool hostToEnd, float hostElapsed, float period, float received) {
        var since = Time.time - received;
        if (since > 30f) return true;
        // Its own swing must have begun after the ticks were aligned
        if (!_swings.TryGetValue(pendulum, out var own) || own.Since <= received) return false;

        // The host has only just begun: the same ticks, so its own rhythm will do
        if (period <= 0.1f) period = own.Period;
        if (period <= 0.1f) return false;

        var host = (hostElapsed + since) / period;
        var phase = Mathf.Repeat(host, 1f);
        var ownPhase = (Time.time - own.Since) / period;
        if (phase is < 0.2f or > 0.8f || ownPhase is < 0.1f or > 0.9f) return false;

        var toEnd = Mathf.FloorToInt(host) % 2 == 0 ? hostToEnd : !hostToEnd;
        // Turns round at once and is on the host's side from the next swing on
        if (toEnd != own.ToEnd) RoomLiveState.Set(pendulum, "tickQueued", true);
        TestEventLog.Log(
            "room_pendulum_aligned", ("scene", CurrentScene), ("object", pendulum.name), ("turned", toEnd != own.ToEnd)
        );
        return true;
    }

    private void OnTrackUpdate(Action<LoopMovementTrack> orig, LoopMovementTrack self) {
        orig(self);
        if (_trackOffsets.Count == 0 || !_trackOffsets.TryGetValue(self, out var offset)) return;

        if (Get(self, "loopTime") is float loopTime and > 0f) {
            typeof(LoopMovementTrack).GetMethod("UpdateChildren", Members)
                                     ?.Invoke(self, [(Time.time + offset) / loopTime]);
        }
    }

    private void OnReceiveEvent(Action<EventRegister> orig, EventRegister self) {
        if (_netClient.IsConnected && self && _watched.Count < MaxWatched && _checkedRegisters.Add(self)) {
            try {
                // The same objects that a signal of the scene host reaches on the others
                if (RegisterRelay.WhyNot(self) == null) {
                    foreach (var fsm in self.GetComponents<PlayMakerFSM>()) _watched.Add(fsm);
                }
            } catch (Exception e) {
                Logger.Debug($"Could not check the listener '{self.name}': {e.Message}");
            }
        }

        orig(self);
    }

    private void OnSwitchState(Action<PmFsm, FsmState> orig, PmFsm self, FsmState toState) {
        var from = self.ActiveStateName;
        if (_netClient.IsConnected && toState != null) {
            try {
                var (state, once) = _crumbles.OnSwitch(self, toState);
                if (state != null) {
                    // Also with nobody else here: who comes later is told that it is gone
                    if (once && !_applying) _traps.Remember(self.FsmComponent.transform, self.FsmComponent.FsmName);
                    Pulse(CrumbleTraps.PulseType, self.FsmComponent, self.FsmComponent.FsmName + "|" + state);
                }
            } catch (Exception e) {
                Logger.Warn($"Could not share a platform or trap:\n{e}");
            }
        }

        orig(self, toState!);

        if (!_netClient.IsConnected || toState == null) return;

        try {
            _scriptStates.OnState(self.FsmComponent, from, toState.Name);
            _understoreLift.OnState(self.FsmComponent, from, toState.Name);
        } catch (Exception e) {
            Logger.Warn($"Could not log a script's step:\n{e}");
        }

        try {
            // A station's Bell Beast is struck: it reacts for everybody who has it up
            if (from == "Idle" && toState.Name == "Hit" && BellBeastMirror.IsBeast(self.GameObjectName)) {
                Pulse(BeastPulse, self.FsmComponent);

            }
        } catch (Exception e) {
            Logger.Warn($"Could not share the Bell Beast's reaction:\n{e}");
        }
    }

    private void OnProcessEvent(Action<PmFsm, FsmEvent, FsmEventData> orig, PmFsm self, FsmEvent fsmEvent,
        FsmEventData eventData) {
        // Cheap checks first, every event of every FSM comes through here
        var sender = PmFsm.EventData?.SentByFsm;
        if (sender != null && sender != self && _netClient.IsConnected && _watched.Count < MaxWatched) {
            // The event must arrive whatever happens here, e.g. a sender that is being unloaded
            try {
                Watch(self.FsmComponent, sender);
            } catch (Exception e) {
                Logger.Debug($"Could not check the receiver of '{fsmEvent?.Name}': {e.Message}");
            }
        }

        if (_netClient.IsConnected && !_conductor.OnEvent(self, fsmEvent, sender)) return;

        if (_netClient.IsConnected) {
            try {
                _traps.OnEvent(self, fsmEvent!);
            } catch (Exception e) {
                Logger.Debug($"Could not check the trap of '{fsmEvent?.Name}': {e.Message}");
            }
        }

        if (_netClient.IsConnected && !_struckParts.OnEvent(self, fsmEvent, sender)) return;

        if (!_wakes.Allow(self, fsmEvent)) return;

        if (_netClient.IsConnected && !BlueAngelGrab.Allow(self, fsmEvent)) return;

        orig(self, fsmEvent, eventData);
    }

    /// <summary>Remember a room object that a synced entity tells what to do.</summary>
    private void Watch(PlayMakerFSM fsm, PmFsm sender) {
        if (!fsm || _watched.Contains(fsm) || _rejected.Contains(fsm)) return;

        // A broadcast reaches every FSM of the room: the sender is looked up only once for it
        if (sender != _lastSender || Time.frameCount != _lastSenderFrame) {
            var from = sender.GameObject;
            _lastSender = sender;
            _lastSenderFrame = Time.frameCount;
            _lastSenderObject = from && RegisterRelay.IsSyncedEntity?.Invoke(from) == true ? from : null;
        }

        var source = _lastSenderObject;
        if (!source || fsm.transform.IsChildOf(source!.transform)) return;

        if (fsm.gameObject.scene.name == "DontDestroyOnLoad" ||
            RegisterRelay.IsSyncedEntity?.Invoke(fsm.gameObject) == true ||
            fsm.GetComponent<HealthManager>() || ClientHeroGuard.IsLocalHero(fsm.gameObject) ||
            // The arena sync runs the battle gates
            fsm.FsmGlobalTransitions.Any(t => t.EventName.StartsWith("BG ", StringComparison.Ordinal))) {
            _rejected.Add(fsm);
        } else {
            _watched.Add(fsm);
        }
    }

    /// <summary>Scene host: say how the room is.</summary>
    private void Answer() {
        TestEventLog.Log("room_state_request", ("scene", CurrentScene), ("sceneHost", _entityManager.IsSceneHost));
        if (!_entityManager.IsSceneHost || Time.unscaledTime - _lastAnswer < 0.2f) return;

        _lastAnswer = Time.unscaledTime;
        var count = 0;

        foreach (var ticker in Object.FindObjectsByType<TimedTicker>(FindObjectsSortMode.None).Take(32)) {
            var delay = ticker.TickDelay;
            var fraction = Get(ticker, "timeElapsed") is float elapsed && delay > 0f ? elapsed / delay : 0f;
            _ticks.TryGetValue(ticker, out var ticks);
            State("T", ticker, Number(fraction), Number(ticks), Number((int) (Get(ticker, "ticksMissed") ?? 0)));
        }

        foreach (var track in Object.FindObjectsByType<LoopMovementTrack>(FindObjectsSortMode.None).Take(32)) {
            if (Get(track, "loopTime") is not (float loopTime and > 0f)) continue;

            _trackOffsets.TryGetValue(track, out var offset);
            State("L", track, Number(Mathf.Repeat((Time.time + offset) / loopTime, 1f)));
        }

        // Parts that go round by a clock that starts when the room is loaded (e.g. the cogs on racks in the Cogwork
        // Core). Only those one can touch
        foreach (var part in Object.FindObjectsByType<VectorCurveAnimator>(FindObjectsSortMode.None)
                                   .Where(IsMovingPart).Take(64)) {
            count++;
            var path = PathOf(part.transform);
            var index = Array.IndexOf(part.GetComponents<VectorCurveAnimator>(), part);
            _movers.Share(part);
            _answers.Enqueue(() => part && Get(part, "elapsed") is float elapsed && Get(part, "delayLeft") is float delay
                ? $"V|{path}|{index}|{Number(elapsed)}|{Number(delay)}"
                : null);
        }

        // Spinning parts, swinging pendulums, looping animations and FSM clocks that start when the room is loaded
        foreach (var rotator in Object.FindObjectsByType<LoopRotator>(FindObjectsSortMode.None)
                                      .Where(r => r.GetComponentInChildren<DamageHero>(true)).Take(16)) {
            Later("R", rotator, () => Number(rotator.transform.localEulerAngles.z) + "|" +
                                      Number((float) (Get(rotator, "currentSpeed") ?? 0f)));
        }

        foreach (var pendulum in Object.FindObjectsByType<TickedPendulum>(FindObjectsSortMode.None).Take(16)) {
            Later("P", pendulum, () => _swings.TryGetValue(pendulum, out var swing)
                ? $"{(swing.ToEnd ? "1" : "0")}|{Number(Time.time - swing.Since)}|{Number(swing.Period)}"
                : null);
        }

        foreach (var animator in Object.FindObjectsByType<Animator>(FindObjectsSortMode.None)
                                       .Where(IsLoopingPart).OrderBy(StartsAtRandom).Take(48)) {
            Later("A", animator, () => {
                var state = animator.GetCurrentAnimatorStateInfo(0);
                return state.fullPathHash.ToString(Invariant) + "|" + Number(Mathf.Repeat(state.normalizedTime, 1f));
            });
        }

        foreach (var fsm in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)
                                  .Where(IsClockHazard).Take(32)) {
            Later("H", fsm, () => FsmClock.Read(fsm) is { } clock
                ? $"{fsm.FsmName}|{fsm.ActiveStateName}|{Number(clock.Phase)}"
                : null);
        }

        foreach (var zone in Object.FindObjectsByType<ConveyorZone>(FindObjectsSortMode.None).Take(16)) {
            State("C", zone, Number(zone.speed));
        }

        // Which way the random flips of seeded rolls have left their objects
        foreach (var flipped in SharedRolls.Flipped.Take(64)) {
            var scale = flipped.transform.localScale;
            State("M", flipped.transform, Number(scale.x), Number(scale.y));
        }

        foreach (var floor in BrokenFloor.Broken()) State(BrokenFloor.Type, floor, "1");

        foreach (var fsm in _watched) {
            if (!fsm || !fsm.gameObject.activeInHierarchy || string.IsNullOrEmpty(fsm.ActiveStateName)) continue;

            var bits = new StringBuilder();
            foreach (var child in Descendants(fsm.transform)) bits.Append(child.gameObject.activeSelf ? '1' : '0');

            var positions = string.Join(";", Positioned(fsm.transform).Select(t =>
                Number(t.localPosition.x) + "," + Number(t.localPosition.y)));
            State("F", fsm, fsm.FsmName, fsm.ActiveStateName, bits.ToString(), positions);
        }

        // What the room's FSMs set up for a fight, last: it may switch off what is said above
        if (IsBossAlive() && !Arena.ArenaSync.IsBeatenRoom()) {
            foreach (var message in _looks.Answers().ToArray()) {
                count++;
                _answers.Enqueue(() => message);
            }

            // Also what the fight needs, however it was switched; and kept by the entrant for a takeover
            foreach (var (mark, path) in _needs.Entries()) {
                count++;
                _answers.Enqueue(() => $"{RoomLooks.Type}|{path}|a|{(mark == '0' ? '0' : '1')}");
            }

            // What they play, after the objects they are on are switched on
            foreach (var path in _needs.Particles()) {
                count++;
                _answers.Enqueue(() => $"{RoomLooks.Type}|{path}|p|1");
            }

            _needs.Repeat();
        }

        // What fell is gone for the entrant too
        foreach (var message in TrapsShared ? _traps.Answers().ToArray() : []) {
            count++;
            _answers.Enqueue(() => message);
        }

        foreach (var message in _struckParts.Answers()) {
            count++;
            _answers.Enqueue(() => message);
        }

        foreach (var message in _tollBenches.Answers().Concat(_understoreLift.Answers()).ToArray()) {
            count++;
            _answers.Enqueue(() => message);
        }

        // Broken stays broken while anybody is in the room, fight or not
        foreach (var message in RoomBroken.Answers().ToArray()) {
            count++;
            _answers.Enqueue(() => message);
        }

        foreach (var message in _centipede.Answers().ToArray()) {
            count++;
            _answers.Enqueue(() => message);
        }

        // A heart ending that started: the entrant plays it too
        if (_hearts.Message() is { } ending) {
            count++;
            _answers.Enqueue(() => ending);
        }

        // What the conductor of a fight last said
        foreach (var message in _conductor.History().ToArray()) {
            count++;
            _answers.Enqueue(() => "signal|" + message);
        }

        TestEventLog.Log("room_state_sent", ("scene", CurrentScene), ("count", count));
        return;

        void State(string type, Component component, params string[] values) {
            count++;
            var answer = $"{type}|{PathOf(component.transform)}|{string.Join("|", values)}";
            _answers.Enqueue(() => answer);
        }

        // Read when sent
        void Later(string type, Component component, Func<string?> value) {
            count++;
            var path = PathOf(component.transform);
            _answers.Enqueue(() => component && value() is { } now ? $"{type}|{path}|{now}" : null);
        }
    }

    private bool IsBossAlive() =>
        _entityManager.ActiveEntities.Any(e => BossRegistry.IsLivingActiveBoss(e, true));

    private static bool StartsAtRandom(Animator animator) => animator.GetComponent<PlayFromRandomFrameMecanim>();

    private static bool IsLoopingPart(Animator animator) {
        if (!animator.isActiveAndEnabled || !animator.runtimeAnimatorController ||
            animator.gameObject.scene.name == "DontDestroyOnLoad" || animator.GetComponentInParent<HealthManager>() ||
            ClientHeroGuard.IsLocalHero(animator.gameObject) ||
            RegisterRelay.IsSyncedEntity?.Invoke(animator.gameObject) == true) return false;

        // Only what can hurt, carry or block, or starts anywhere in its loop (the cannons of the ships in the bay)
        if (!StartsAtRandom(animator) && !animator.GetComponentInChildren<DamageHero>(true) && !animator.GetComponentsInChildren<Collider2D>()
                .Any(c => !c.isTrigger && c.gameObject.layer == (int) GlobalEnums.PhysLayers.TERRAIN)) return false;

        var state = animator.GetCurrentAnimatorStateInfo(0);
        return state.loop && state.length > 0.5f;
    }

    private static bool IsClockHazard(PlayMakerFSM fsm) =>
        fsm.isActiveAndEnabled && fsm.GetComponentInChildren<DamageHero>(true) && !fsm.GetComponentInParent<HealthManager>() &&
        fsm.gameObject.scene.name != "DontDestroyOnLoad" &&
        RegisterRelay.IsSyncedEntity?.Invoke(fsm.gameObject) != true && FsmClock.Read(fsm) != null;

    /// <summary>Whether the hero is close to the object or to anything of it that can touch her.</summary>
    private static bool IsHeroNearParts(Component component, float distance) {
        var hero = HeroController.instance;
        if (!hero) return false;

        var position = hero.transform.position;
        return IsHeroWithin(component, distance) || component.GetComponentsInChildren<Collider2D>().Any(c =>
            c.enabled && Vector2.Distance(c.bounds.ClosestPoint(position), position) < distance);
    }

    private static bool IsMovingPart(VectorCurveAnimator part) =>
        part.isActiveAndEnabled && Get(part, "loop") is true && Get(part, "isAnimating") is true &&
        part.GetComponentInChildren<Collider2D>();

    /// <summary>Moving parts next to the hero are aligned once she is away from them, never into her.</summary>
    private void AlignWaiting() {
        if (_toAlign.Count == 0 || Time.unscaledTime < _nextAlign) return;

        _nextAlign = Time.unscaledTime + 0.25f;
        for (var i = _toAlign.Count - 1; i >= 0; i--) {
            var (part, distance, align) = _toAlign[i];
            if (part && IsHeroNearParts(part, distance)) continue;

            // False: not now (e.g. in the middle of a swing), try again
            if (!part || align()) _toAlign.RemoveAt(i);
        }
    }

    private void ApplyState(string[] parts) {
        if (parts[0] == "signal") {
            _conductor.Apply(parts.Skip(1).ToArray(), true);
            return;
        }

        if (parts[0] == HeartEndingSync.PulseType) {
            _hearts.OnMessage(parts);
            return;
        }

        // What is broken needs no value: only its path is said
        if (parts.Length < (parts[0] == RoomBroken.Type ? 2 : 3)) return;

        var how = "applied";
        switch (parts[0]) {
            case "T" when parts.Length >= 5:
                var ticker = FindByPath<TimedTicker>(parts[1]);
                if (!ticker) return;

                ApplyTicker(ticker!, Parse(parts[2]), (int) Parse(parts[3]), (int) Parse(parts[4]));
                break;
            case "L":
                var track = FindByPath<LoopMovementTrack>(parts[1]);
                if (!track || Get(track!, "loopTime") is not (float loopTime and > 0f)) return;

                var offset = Parse(parts[2]) * loopTime - Time.time;
                if (Get(track!, "childrenToMove") is Transform[] moved &&
                    moved.Any(t => t && IsHeroWithin(t, HeroDistance))) {
                    how = "hero_near";
                    // Taken over once she is away from them
                    _toAlign.Add((track!, HeroDistance, () => {
                        if (moved.Any(t => t && IsHeroWithin(t, HeroDistance))) return false;

                        _trackOffsets[track!] = offset;
                        return true;
                    }));
                } else {
                    _trackOffsets[track!] = offset;
                }

                break;
            case "V" when parts.Length >= 5:
                var movers = FindByPath<VectorCurveAnimator>(parts[1])?.GetComponents<VectorCurveAnimator>();
                var moverIndex = (int) Parse(parts[2]);
                if (movers == null || moverIndex < 0 || moverIndex >= movers.Length ||
                    Get(movers[moverIndex], "duration") is not (float duration and > 0f)) return;

                var mover = movers[moverIndex];
                // Also not when she stands where it may jump to
                var distance = HeroDistance + (mover is CurveOffsetAnimation ? mover.Offset.magnitude : 0f);
                how = IsHeroNearParts(mover, distance) ? "blending" : "applied";
                // Half the way to the server and back, as an estimate of how old the host's values are
                _movers.Follow(
                    mover, Parse(parts[3]), Parse(parts[4]), _netClient.UpdateManager.AverageRtt / 1000f, duration,
                    () => IsHeroNearParts(mover, distance)
                );
                break;
            case "R" when parts.Length >= 4:
                var rotator = FindByPath<LoopRotator>(parts[1]);
                if (!rotator) return;

                var (angle, speed, at) = (Parse(parts[2]), Parse(parts[3]), Time.time);
                // As far as anything of it can sweep to when it turns
                var reach = HeroDistance + rotator!.GetComponentsInChildren<Collider2D>()
                    .Select(c => Vector2.Distance(c.bounds.center, rotator.transform.position) + c.bounds.extents.magnitude)
                    .DefaultIfEmpty(0f).Max();
                _toAlign.Add((rotator, reach, () => {
                    var euler = rotator!.transform.localEulerAngles;
                    euler.z = angle + speed * (Time.time - at);
                    rotator.transform.localEulerAngles = euler;
                    return true;
                }));
                how = IsHeroNearParts(rotator, reach) ? "waiting" : "applied";
                break;
            case "P" when parts.Length >= 5:
                var pendulum = FindByPath<TickedPendulum>(parts[1]);
                if (!pendulum) return;

                var (toEnd, swingElapsed, period, swingReceived) =
                    (parts[2] == "1", Parse(parts[3]), Parse(parts[4]), Time.time);
                _toAlign.Add((pendulum!, HeroDistance,
                    () => AlignPendulum(pendulum!, toEnd, swingElapsed, period, swingReceived)));
                how = "waiting";
                break;
            case "A" when parts.Length >= 4:
                var animator = FindByPath<Animator>(parts[1]);
                if (!animator || !animator!.isActiveAndEnabled) return;

                var (hash, time, sent) = ((int) long.Parse(parts[2], Invariant), Parse(parts[3]), Time.time);
                // One in the background may change at any time
                var animatorDistance = StartsAtRandom(animator) ? -1f : HeroDistance;
                _toAlign.Add((animator, animatorDistance, () => {
                    var state = animator.GetCurrentAnimatorStateInfo(0);
                    // In another state than the host's it is not a matter of time
                    if (state.fullPathHash == hash && state.length > 0f) {
                        animator.Play(hash, 0, Mathf.Repeat(time + (Time.time - sent) * animator.speed / state.length, 1f));
                    }

                    return true;
                }));
                how = IsHeroNearParts(animator, animatorDistance) ? "waiting" : "applied";
                break;
            case "H" when parts.Length >= 5:
                var clockOwner = FindByPath<Transform>(parts[1]);
                var clockFsm = clockOwner
                    ? clockOwner!.GetComponents<PlayMakerFSM>().FirstOrDefault(c => c.FsmName == parts[2])
                    : null;
                if (!clockFsm || !FsmClock.Delay(clockFsm!, Parse(parts[4]))) return;

                break;
            case "C":
                var zone = FindByPath<ConveyorZone>(parts[1]);
                if (!zone || Mathf.Approximately(zone!.speed, Parse(parts[2]))) return;

                zone.speed = Parse(parts[2]);
                break;
            case "M" when parts.Length >= 4:
                var mirrored = FindByPath<Transform>(parts[1]);
                if (!mirrored) return;

                SharedRolls.SetFacing(mirrored!.gameObject, Parse(parts[2]), Parse(parts[3]));
                break;
            case RoomLooks.Type when parts.Length >= 4:
                how = _looks.Apply(parts);
                if (how == "") return;

                break;
            case TollBenches.StateType:
                how = _tollBenches.Paid(parts[1]);
                break;
            case UnderstoreLift.Type when parts.Length >= 3:
                how = _understoreLift.OnStep(parts[1], int.Parse(parts[2], Invariant));
                break;
            case StruckParts.StruckType:
                how = _struckParts.Remove(parts[1]);
                break;
            case FallTraps.StateType:
                how = _traps.Remove(parts[1], parts[2]);
                break;
            case RoomBroken.Type:
                how = RoomBroken.Apply(parts);
                if (how == "") how = "not_needed";
                break;
            case CentipedeRoom.Type:
                how = _centipede.Apply(parts);
                if (how == "") return;

                break;
            case "F" when parts.Length >= 6:
                how = ApplyFsm(parts);
                if (how == "") return;

                // Its part of the room may be switched on by an answer that is still to come
                if (how == "later") {
                    _later.Add((parts, Time.unscaledTime + LaterSeconds));
                    return;
                }

                break;
            case BrokenFloor.Type:
                how = BrokenFloor.Apply(FindByPath<Transform>(parts[1]));
                if (how == "") return;

                if (how == "later") {
                    _later.Add((parts, Time.unscaledTime + LaterSeconds));
                    return;
                }

                break;
            default:
                return;
        }

        TestEventLog.Log(
            "room_state_received", ("scene", CurrentScene), ("type", parts[0]), ("object", parts[1]), ("how", how)
        );
    }

    private void SendSwitches() {
        if (Time.unscaledTime < _nextSwitches) return;

        _nextSwitches = Time.unscaledTime + 0.25f;
        var fight = FightRunning?.Invoke() == true;
        if (fight) {
            _fightSince ??= Time.unscaledTime;
            _giveBackAt = null;
        } else if (_fightSince is { } started) {
            _endedSince = started - SwitchBeforeFight;
            _endedUntil = Time.unscaledTime - EndingSeconds;
            _fightSince = null;
            _giveBackAt = Time.unscaledTime + GiveBackSeconds;
        }

        if (_giveBackAt is { } due && Time.unscaledTime >= due) {
            _giveBackAt = null;
            _looks.GiveBack(_entityManager.IsSceneHost, _endedSince, _endedUntil);
        }

        if (!_entityManager.IsSceneHost) {
            _looks.ForgetWatched();
            return;
        }

        // Nobody to tell: whoever comes later asks for how it is then
        if (!_looks.HasWatched || !_othersInScene()) return;

        var since = (_fightSince ?? 0f) - SwitchBeforeFight;
        foreach (var message in _looks.Changes(fight, since).ToArray()) {
            Send(RoomDataKind.Pulse, message);
        }
    }

    private void ApplySwitches() {
        if (_switches.Count == 0) return;

        foreach (var pair in _switches.Where(p => Time.unscaledTime >= p.Value.Due).ToArray()) {
            _switches.Remove(pair.Key);
            var parts = pair.Value.Parts;
            var how = _looks.Apply(parts);
            if (how != "") {
                TestEventLog.Log("room_switch_applied", ("object", parts[1]), ("kind", parts[2]), ("how", how));
            }
        }
    }

    private void ApplyLater() {
        if (_later.Count == 0 || Time.unscaledTime < _nextLater) return;

        _nextLater = Time.unscaledTime + 0.2f;
        for (var i = _later.Count - 1; i >= 0; i--) {
            var (parts, until) = _later[i];
            var how = parts[0] == BrokenFloor.Type
                ? BrokenFloor.Apply(FindByPath<Transform>(parts[1]))
                : ApplyFsm(parts);
            if (how == "later" && Time.unscaledTime < until) continue;

            _later.RemoveAt(i);
            if (how == "") continue;

            TestEventLog.Log(
                "room_state_received", ("scene", CurrentScene), ("type", parts[0]), ("object", parts[1]),
                ("how", how == "later" ? "inactive" : how)
            );
        }
    }

    /// <summary>
    /// Take over the host's place in the ticking. If the parity of the ticks differs, what swings on each tick swings
    /// once more, so that the same side is out.
    /// </summary>
    private void ApplyTicker(TimedTicker ticker, float fraction, int hostTicks, int missed) {
        if (Get(ticker, "parentTicker") is TimedTicker parent && parent) {
            typeof(TimedTicker).GetField("ticksMissed", Members)?.SetValue(ticker, missed);
        } else {
            typeof(TimedTicker).GetField("timeElapsed", Members)
                               ?.SetValue(ticker, Mathf.Clamp01(fraction) * ticker.TickDelay);
        }

        _ticks.TryGetValue(ticker, out var ticks);
        _ticks[ticker] = hostTicks;
        if ((hostTicks - ticks) % 2 == 0) return;

        foreach (var plat in Object.FindObjectsByType<MetronomePlat>(FindObjectsSortMode.None)) {
            if (ReferenceEquals(Get(plat, "ticker"), ticker) && !IsHeroWithin(plat, HeroDistance)) {
                typeof(MetronomePlat).GetField("receivedEvent", Members)?.SetValue(plat, true);
            }
        }
    }

    private string ApplyFsm(string[] parts) {
        var owner = FindByPath<Transform>(parts[1]);
        var fsm = owner ? owner!.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == parts[2]) : null;
        if (!fsm) return "";
        if (!fsm!.isActiveAndEnabled || string.IsNullOrEmpty(fsm.ActiveStateName)) return "later";
        // Its states hide the hero: an entrant is left out of the sequence
        if (RegisterRelay.IsSyncedEntity?.Invoke(fsm.gameObject) == true || EndingSync.IsSequence(fsm)) return "";

        var changed = false;
        var near = IsHeroWithin(fsm, HeroDistance);
        var bits = parts[4];
        var children = Descendants(fsm.transform).ToList();
        // Another number of children means another object than the host's: better leave it
        if (children.Count == bits.Length) {
            for (var i = 0; i < bits.Length; i++) {
                var active = bits[i] == '1';
                if (children[i].gameObject.activeSelf == active || IsOwnState(children[i])) continue;
                // Never a wall on top of this player
                if (active && RoomLooks.IsWallAtHero(children[i].gameObject)) continue;

                children[i].gameObject.SetActive(active);
                changed = true;
            }
        }

        var moved = Positioned(fsm.transform).ToList();
        var positions = parts[5].Split(';');
        if (!near && positions.Length == moved.Count) {
            for (var i = 0; i < positions.Length; i++) {
                var xy = positions[i].Split(',');
                var position = moved[i].localPosition;
                var target = new Vector3(Parse(xy[0]), Parse(xy[1]), position.z);
                if (Vector3.Distance(position, target) < 0.05f) continue;

                moved[i].localPosition = target;
                changed = true;
            }
        }

        if (fsm.ActiveStateName != parts[3] && fsm.FsmStates.Any(s => s.Name == parts[3])) {
            EntityInitializer.CheckPreProcessFsm(fsm);
            if (RegisterRelay.MayShowState(fsm, parts[3])) {
                fsm.SetState(parts[3]);
                return "state";
            }

            return "state_unsafe";
        }

        return changed ? "objects" : "";
    }

    /// <summary>
    /// Pickups and saved objects follow the player's own save, enemies their entity: never switched from the host's.
    /// </summary>
    private static bool IsOwnState(Transform child) =>
        child.GetComponentInChildren<CollectableItemPickup>(true) ||
        child.GetComponentInChildren<PersistentBoolItem>(true) ||
        child.GetComponentInChildren<HealthManager>(true) ||
        RegisterRelay.IsSyncedEntity?.Invoke(child.gameObject) == true;

    private static IEnumerable<Transform> Descendants(Transform root) =>
        root.GetComponentsInChildren<Transform>(true).Where(t => t != root).Take(MaxChildren);

    /// <summary>The object and its direct children: what a spike floor or a wall moves.</summary>
    private static IEnumerable<Transform> Positioned(Transform root) {
        yield return root;

        for (var i = 0; i < root.childCount && i < MaxPositions - 1; i++) yield return root.GetChild(i);
    }

    #endregion

    private static string Number(float value) => value.ToString("0.###", Invariant);

    private static float Parse(string value) => float.Parse(value, Invariant);

    /// <summary>The path with sibling numbers, the same for every player who loaded the room.</summary>
    public static string PathOf(Transform transform) {
        var path = transform.name;
        for (var t = transform; t.parent; t = t.parent) {
            path = t.parent.name + "#" + t.GetSiblingIndex().ToString(Invariant) + "/" + path;
        }

        return path;
    }

    internal static T? FindByPath<T>(string path) where T : Component {
        foreach (var component in Object.FindObjectsByType<T>(
                     FindObjectsInactive.Include, FindObjectsSortMode.None
                 )) {
            if (component.name.Length <= path.Length && path.EndsWith(component.name, StringComparison.Ordinal) &&
                PathOf(component.transform) == path) return component;
        }

        return null;
    }

    private static object? Get(object target, string field) => RoomLiveState.Get(target, field);
}
