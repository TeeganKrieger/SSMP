// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using InControl;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Reward;
using SSMP.Game.Client.Room;
using SSMP.Api.Server;
using SSMP.Game.Client.Arena;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Entity;
using SSMP.Game.Client.Teleport;
using SSMP.Game.Server.BossJoin;
using SSMP.Game.Settings;
using SSMP.Hooks;
using SSMP.Networking.Client;
using SSMP.Networking.Packet;
using SSMP.Networking.Packet.Data;
using SSMP.Networking.Packet.Update;
using SSMP.Ui;
using SSMP.Ui.Chat;
using SSMP.Ui.Component;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;

namespace SSMP.Game.Client.BossJoin;

/// <summary>
/// Client side of joining a running boss fight (see docs/design/boss-join.md): tells the server what it sees of the
/// boss, shows the offer, takes the input and moves the hero once the server granted it.
/// </summary>
internal class BossJoinManager {
    /// <summary>Seconds between two looks at the bosses of the scene.</summary>
    private const float ScanInterval = 0.2f;

    /// <summary>Seconds the conditions of the offer have to hold (arena membership follows the states).</summary>
    private const float OfferDelaySeconds = 1f;

    /// <summary>Seconds the full text is shown, after that the small reminder.</summary>
    private const float FullTextSeconds = 6f;

    /// <summary>Seconds after the offer until a teleport by itself (mode Auto).</summary>
    private const float AutoSeconds = 3f;

    private const float HoldSeconds = 1f;

    /// <summary>Seconds a wanted join waits for a controllable hero.</summary>
    private const float WaitSeconds = 5f;

    /// <summary>Seconds without an answer until the request is sent again.</summary>
    private const float AnswerSeconds = 3f;

    private const float ProtectionSeconds = 1.5f;

    /// <summary>Seconds the offer of a fight from hits is held back while doors of the room may still shut.</summary>
    private const float DoorOfferSeconds = 4f;

    /// <summary>Seconds between two reports of hits in a running fight: they keep it from ending.</summary>
    private const float HitRefreshSeconds = 5f;

    private const float PositionInterval = 0.5f;

    /// <summary>
    /// A report is sent again after this time: the server drops one that arrives before it knows of the scene change.
    /// </summary>
    private const float RefreshSeconds = 3f;

    private enum Source {
        None,
        DoubleTap,
        Hold,
        Auto
    }

    private readonly NetClient _netClient;
    private readonly IServerSettings _settings;
    private readonly ModSettings _modSettings;
    private readonly EntityManager _entityManager;
    private readonly ArenaSync _arenaSync;
    private readonly ClientTeleportManager _teleportManager;
    private readonly BossDeathManager _bossDeathManager;

    private readonly Dictionary<string, BossJoinData> _states = new();
    private readonly DoubleTapDetector _doubleTap = new();
    private readonly object _protection = new();
    private Hook? _takeDamageHook;
    private Hook? _enemyDamageHook;
    private readonly ScriptedDeaths _scriptedDeaths = new();
    private readonly BossWinWatch _wins;

    /// <summary>When the running fight of the current scene was heard of.</summary>
    private float _fightSince;

    // What was seen and reported of the current scene
    private string _scene = "";
    private bool _seenBoss;
    private bool _near;
    private bool _bossDead;
    private string? _bossName;

    /// <summary>The journal record of each boss body seen in the scene, looked up once.</summary>
    private readonly Dictionary<HealthManager, (EntityType Type, string Record)> _records = new();
    private (bool, bool, bool, bool?, Rect?) _reported;
    private Vector2? _sentPosition;
    private float _nextScan;
    private float _nextHit;
    private float _nextWalls;

    /// <summary>
    /// Title cards that mean a boss without doors is awake: each is shown by the boss's own script at its wake, never
    /// while it sleeps or once it is beaten. Fourth Chorus, Last Judge, Blue Whale, Second Sentinel, Sister Splinter,
    /// Lace, Trobbio, Palestag, Plasmified Zango, Seth, Voltvyrm, The Unravelled, Lost Garmond, Skull Tyrant, Summoned
    /// Saviour, Watcher, First Sinner, Pinstress, Bay Gull, Bell Beast, the Pirate Captain, Savage Beastfly, Nyleth,
    /// Moorwing, Widow, Disgraced Chef Lugoli, the Raging Conchflies, Father of the Flame, Groal, Tormented Trobbio, Moss
    /// Mother and the Kelp pirate. A room
    /// that does shut its doors hands the fight over to its arena, as after a first hit.
    /// </summary>
    private static readonly HashSet<string> WakeTitles = [
        "SONG_GOLEM", "LAST_JUDGE", "BAY_BLUE_WHALE", "SONG_KNIGHT", "SPLINTER_QUEEN", "LACE", "TROBBIO",
        "WHITE_CLOVERSTAG", "BLUE_ASSISTANT", "SETH", "ZAPNEST_BOSS", "WARD_BOSS", "GARMOND_BT", "SKULL_KING",
        "ABYSS_MASS", "GREY_CORAL_WARRIOR", "FIRST_WEAVER", "PINSTRESS", "BAY_GULL_BOSS", "BELLBEAST",
        "BAY_PIRATE_BOSS", "GIANT_BONE_FLYER", "FLOWER_QUEEN", "VAMPIRE_GNAT", "SPINNER", "CHEF", "DRILLERS",
        "WICKER_BUG", "SWAMP_SHAMAN", "TORMENTED_TROBBIO", "MOSSBONE_MOTHER", "BAY_PIRATE_KELP"
    ];

    /// <summary>
    /// Bosses without a title card: the states of their "Control" in which they are not fighting yet (or not any more).
    /// Going from one of these to any other state means awake.
    /// </summary>
    private static readonly Dictionary<EntityType, HashSet<string>> CalmStates = new() {
        // Bell Beast has a title card too; this holds where that one was not this game's own to show
        { EntityType.BellBeast, ["Init", "Dormant"] },
        // No title card: "START" is what takes her out of "Dormant"
        { EntityType.LostLace, ["Init", "Dormant"] },
        { EntityType.GrandMotherSilk, ["Init", "Dormant", "Ready"] }
    };

    /// <summary>The bosses of <see cref="CalmStates"/> that were last seen calm.</summary>
    private readonly HashSet<ushort> _calm = [];

    /// <summary>How long after the title somebody may still come near the boss to make it a running fight.</summary>
    private const float AwakeSeconds = 60f;

    private float _awakeUntil;
    private float _seenRemoteWake = float.NegativeInfinity;
    private float _nextAwake;
    private bool _awakeLogged;

    private const float AwakeRepeatSeconds = 1f;
    private float _nextPosition;
    private float _nextRefresh;

    // The offer
    private float _conditionsSince;
    private float _offerSince;
    private bool _offered;
    private bool _autoDone;
    private bool _wasControllable;
    private float _holdSince;
    private bool _holdUsed;

    // A wanted join
    private Source _pending;
    private float _waitingSince;
    private float _requestSentAt;
    private bool _waitLogged;

    private float _protectedUntil;

    /// <summary>This player hit the boss of the fight, started it or joined it.</summary>
    private bool _tookPart;

    /// <summary>This player died in the room of the running fight and has not taken part again.</summary>
    private bool _respawned;

    /// <summary>Whether this player is where the fight is, also while it is offered to them.</summary>
    private bool _atBoss;

    private JoinPrompt? _prompt;
    private ComponentGroup? _textGroup;
    private ITextComponent? _text;
    private ComponentGroup? _smallGroup;
    private ITextComponent? _small;

    /// <summary>Raised when this player was moved into the running fight through the offer.</summary>
    public event System.Action? Joined;

    public BossJoinManager(
        NetClient netClient,
        IServerSettings settings,
        ModSettings modSettings,
        EntityManager entityManager,
        ArenaSync arenaSync,
        ClientTeleportManager teleportManager,
        BossDeathManager bossDeathManager
    ) {
        _netClient = netClient;
        _settings = settings;
        _modSettings = modSettings;
        _entityManager = entityManager;
        _arenaSync = arenaSync;
        _teleportManager = teleportManager;
        _bossDeathManager = bossDeathManager;
        _wins = new BossWinWatch(_scriptedDeaths, fill => Send(BossJoinKind.Boss, fill));

        _bossDeathManager.InOpenFightRoom = () => State is { Open: true };
        _bossDeathManager.RevivedUp = TakePart;
    }

    /// <summary>
    /// Whether the hero is between the walls that shut the arena of this scene, null where there are no such walls.
    /// Blue Angel's cave counts too: its gate is left off for who did not go in.
    /// </summary>
    private static bool? IsBetweenWalls() {
        var hero = HeroController.SilentInstance;
        if (hero == null) return null;
        if (!BodyWalls.TryGetInner(out var left, out var right)) return BlueAngelRoomSync.IsHeroInCave();

        var x = hero.transform.position.x;
        return x >= left && x <= right;
    }

    /// <summary>Whether the server says that a boss fight runs in this room.</summary>
    public bool IsFightRunning => State != null;

    private BossJoinData? State =>
        _states.TryGetValue(SceneUtil.GetCurrentSceneName(), out var state) && state.Running ? state : null;

    public void RegisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent += OnUpdate;
        _arenaSync.StartedHere += TakePart;
        _arenaSync.AtFight = IsAtFight;
        _scriptedDeaths.RegisterHooks();

        try {
            var damage = typeof(HealthManager).GetMethod(
                nameof(HealthManager.TakeDamage),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [typeof(HitInstance)], null
            );
            _enemyDamageHook = new Hook(damage, OnEnemyDamage);
        } catch (Exception e) {
            Logger.Error($"Could not hook HealthManager.TakeDamage for joining boss fights:\n{e}");
        }

        try {
            var method = typeof(HeroController).GetMethod(
                nameof(HeroController.TakeDamage), [
                    typeof(GameObject), typeof(CollisionSide), typeof(int), typeof(HazardType),
                    typeof(DamagePropertyFlags), typeof(bool)
                ]
            );
            _takeDamageHook = new Hook(method, OnTakeDamage);
        } catch (Exception e) {
            Logger.Error($"Could not hook HeroController.TakeDamage for joining boss fights:\n{e}");
        }
    }

    public void DeregisterHooks() {
        MonoBehaviourUtil.Instance.OnUpdateEvent -= OnUpdate;
        _arenaSync.StartedHere -= TakePart;
        _arenaSync.AtFight = null;
        _scriptedDeaths.DeregisterHooks();
        _enemyDamageHook?.Dispose();
        _enemyDamageHook = null;
        _takeDamageHook?.Dispose();
        _takeDamageHook = null;

        _states.Clear();
        ResetScene("");
        Unprotect();
    }

    public void RegisterPacketHandlers(PacketManager packetManager) {
        packetManager.RegisterClientUpdatePacketHandler<BossJoinData>(ClientUpdatePacketId.BossJoin, OnData);
    }

    public void DeregisterPacketHandlers(PacketManager packetManager) {
        packetManager.DeregisterClientUpdatePacketHandler(ClientUpdatePacketId.BossJoin);
    }

    #region Packets

    private void OnData(BossJoinData data) {
        if (data.Kind == BossJoinKind.State) {
            var seen = _states.TryGetValue(data.Scene, out var known);
            if (seen && known!.Sequence > data.Sequence) return;

            if (data.Running && !(seen && known!.Running)) _fightSince = Time.unscaledTime;

            _states[data.Scene] = data;
            TestEventLog.Log(
                "boss_join_state", ("scene", data.Scene), ("running", data.Running), ("open", data.Open)
            );
        } else if (data.Kind == BossJoinKind.Answer) {
            OnAnswer(data);
        }
    }

    private void OnAnswer(BossJoinData data) {
        if (_pending == Source.None) return;

        if (!data.Granted) {
            Cancel(data.Text, true);
            return;
        }

        _requestSentAt = 0f;
        // The room was left while the answer was on its way
        if (data.Scene != SceneUtil.GetCurrentSceneName()) {
            Cancel(Texts.Get("join_fight.left_room"), false);
            return;
        }

        var position = _arenaSync.ClearOfDoors(new Vector2(data.Position.X, data.Position.Y));
        // Not controllable any more: stays pending and asks again
        if (!_teleportManager.TryJoinAt(position, out _)) return;

        _pending = Source.None;
        Protect();
        ArenaDoorPolicy.NoteJoined(position);
        Joined?.Invoke();
        TakePart();
        _arenaSync.JudgeNow();
        UiManager.InternalChatBox.AddMessage(_arenaSync.GauntletRuns
            ? Texts.Get("join_fight.joined_gauntlet", ("player", data.Text))
            : Texts.Get("join_fight.joined_fight", ("player", data.Text)));
        TestEventLog.Log(
            "boss_joined", ("scene", data.Scene), ("target", data.Text),
            ("to", TestEventLog.Position(data.Scene, position.x, position.y))
        );
    }

    /// <summary>Scene host: the fight ended without a winner, there is nothing left to join.</summary>
    public void ReportOver() {
        if (_netClient.IsConnected) Send(BossJoinKind.Over);
    }

    private void Send(BossJoinKind kind, Action<BossJoinData>? fill = null) {
        var data = new BossJoinData { Kind = kind, Scene = SceneUtil.GetCurrentSceneName() };
        fill?.Invoke(data);
        _netClient.UpdateManager.AddBossJoinData(data);
    }

    #endregion

    #region What happens to the boss

    /// <summary>
    /// A hit of the local hero counts when it takes health: a poke at something that cannot be hurt starts nothing.
    /// </summary>
    private void OnEnemyDamage(Action<HealthManager, HitInstance> orig, HealthManager self, HitInstance hit) {
        HealthManager? target = null;
        EntityType? boss = null;
        HealthManager? other = null;
        var before = 0;
        try {
            var own = GamePatcher.IsLocalHitSource(hit);
            if (own && IsArenaEnemy(self.transform)) TakePart();
            if (own && (boss = LivingBossAt(self.transform)) != null) {
                target = self.SendDamageTo != null ? self.SendDamageTo : self;
                before = target.hp;
            } else if (own && State is { Open: true }) {
                other = self.SendDamageTo != null ? self.SendDamageTo : self;
                before = other.hp;
            }
        } catch (Exception e) {
            Logger.Warn($"Could not check a hit for joining boss fights: {e.Message}");
        }

        orig(self, hit);

        if (target != null && target.hp < before) ReportHit("hit_boss", boss);
        if (other != null && other.hp < before) ReportBusy("hit_enemy");
    }

    private void OnTakeDamage(
        Action<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool> orig,
        HeroController self,
        GameObject go,
        CollisionSide damageSide,
        int damageAmount,
        HazardType hazardType,
        DamagePropertyFlags damagePropertyFlags,
        bool playWoundAudio
    ) {
        var playerData = PlayerData.instance;
        var before = playerData == null ? 0 : playerData.health + playerData.healthBlue;
        orig(self, go, damageSide, damageAmount, hazardType, damagePropertyFlags, playWoundAudio);

        try {
            if (playerData != null && playerData.health + playerData.healthBlue < before && go != null) {
                if (IsArenaEnemy(go.transform)) TakePart();
                if ((LivingBossAt(go.transform) ?? ThrowerOf(go.transform)) is { } boss) {
                    ReportHit("hit_by_boss", boss, playerData.health <= 0);
                    return;
                }

                // What an enemy of the room throws or does is part of the fight; its spikes and waters are not
                if (hazardType is HazardType.ENEMY or HazardType.EXPLOSION) ReportBusy("hit_by_enemy");

                if (State == null && _near) {
                    // Names what a boss hurts with that is no part of it, should a fight ever not begin with that
                    TestEventLog.Log(
                        "boss_damage_unmatched", ("scene", SceneUtil.GetCurrentSceneName()), ("source", go.name),
                        ("hazard", hazardType.ToString()), ("fatal", playerData.health <= 0)
                    );
                }
            }
        } catch (Exception e) {
            Logger.Warn($"Could not check a hit for joining boss fights: {e.Message}");
        }
    }

    /// <summary>Units from where the boss was last seen that still count as being at its fight.</summary>
    private const float BusyFromSeen = 40f;

    /// <summary>The same from a boss that waits, switched off or out of sight.</summary>
    private const float BusyFromBoss = 60f;

    private float _nextBusy;
    private float _nextBusyLog;

    /// <summary>The enemies that were there when the fight without doors began, null while none runs.</summary>
    private HashSet<ushort>? _enemiesAtStart;

    /// <summary>
    /// Tell the server that the fight without doors goes on although nobody hits its boss. Only from somebody alive who
    /// is at it: who walked away keeps no fight running.
    /// </summary>
    private void ReportBusy(string what) {
        var hero = HeroController.SilentInstance;
        if (Time.unscaledTime < _nextBusy || State is not { Open: true } || hero == null || hero.cState.dead ||
            !IsAtTheBoss(hero)) return;

        _nextBusy = Time.unscaledTime + HitRefreshSeconds;
        Send(BossJoinKind.Busy);
        if (Time.unscaledTime < _nextBusyLog) return;

        _nextBusyLog = Time.unscaledTime + 30f;
        TestEventLog.Log("boss_fight_busy", ("scene", SceneUtil.GetCurrentSceneName()), ("what", what));
    }

    private bool IsAtTheBoss(HeroController hero) {
        var at = (Vector2) hero.transform.position;
        if (_nearAt is { } seen && Vector2.Distance(seen, at) < BusyFromSeen) return true;

        return _entityManager.ActiveEntities.Any(entity =>
            BossObject(entity) is { } boss && IsAlive(entity, boss.GetComponent<HealthManager>()) &&
            Vector2.Distance(boss.transform.position, at) < BusyFromBoss
        );
    }

    /// <summary>
    /// An enemy that came with the fight (a wave, a summoned one) and lives near the hero: the fight goes on although
    /// nothing hits anything at the moment. What stood in the room before does not count.
    /// </summary>
    private void WatchFightEnemies() {
        if (State is not { Open: true }) {
            _enemiesAtStart = null;
            return;
        }

        var first = _enemiesAtStart == null;
        _enemiesAtStart ??= [];
        var hero = HeroController.SilentInstance;
        if (hero == null || !first && Time.unscaledTime < _nextBusy) return;

        foreach (var entity in _entityManager.ActiveEntities) {
            if (BossRegistry.IsFoughtAsBoss(entity.Type)) continue;

            var enemy = _entityManager.IsSceneHost ? entity.Object.Host : entity.Object.Client;
            if (enemy == null || !enemy.activeInHierarchy ||
                enemy.GetComponent<HealthManager>() is not { hp: > 0, isDead: false }) continue;

            if (first) {
                _enemiesAtStart.Add(entity.Id);
            } else if (!_enemiesAtStart.Contains(entity.Id) &&
                       Vector2.Distance(enemy.transform.position, hero.transform.position) < CloseDistance) {
                ReportBusy("enemy_alive");
                return;
            }
        }
    }

    private GameObject? BossObject(Entity.Entity entity) =>
        !BossRegistry.IsFoughtAsBoss(entity.Type) ? null :
        _entityManager.IsSceneHost ? entity.Object.Host : entity.Object.Client;

    /// <summary>
    /// A special death boss at zero HP is between phases until its real death was noted. Its copy on a client is never
    /// marked dead when the object stays (Widow's bind), so that note counts for it. Others are never marked at all,
    /// see <see cref="ScriptedDeaths"/>.
    /// </summary>
    private bool IsAlive(Entity.Entity entity, HealthManager? health) =>
        health == null
            ? BossRegistry.LivesWithoutHealth(entity.Type)
            : !health.isDead && (health.hp > 0 || health.hasSpecialDeath && !ArenaSync.BossDied) &&
              !(health.hasSpecialDeath && _scriptedDeaths.IsOver(entity.Type, health));

    /// <summary>
    /// The living boss of the scene that threw this: what it throws is no part of it, and may be the first thing that
    /// hits, or kills. A sleeping boss throws nothing.
    /// </summary>
    private EntityType? ThrowerOf(Transform source) {
        if (!_netClient.IsConnected) return null;

        foreach (var entity in _entityManager.ActiveEntities) {
            var boss = BossObject(entity);
            if (boss == null || !boss.activeInHierarchy || !IsAlive(entity, boss.GetComponent<HealthManager>())) {
                continue;
            }

            for (var t = source; t != null; t = t.parent) {
                if (BossRegistry.Throws(entity.Type, t.name)) return entity.Type;
            }
        }

        return null;
    }

    /// <summary>A part of a boss that still lives: what hits a dead one (Widow's bind) is no fight.</summary>
    private EntityType? LivingBossAt(Transform transform) {
        if (!_netClient.IsConnected) return null;

        foreach (var entity in _entityManager.ActiveEntities) {
            var boss = BossObject(entity);
            if (boss != null && IsPartOfBoss(transform, entity, boss)) {
                var alive = IsAlive(entity, boss.GetComponent<HealthManager>()) && !_scriptedDeaths.IsDying(entity.Type);
                return alive ? entity.Type : null;
            }
        }

        return null;
    }

    /// <summary>
    /// Below the boss, or once was: the finger blades of Grand Mother Silk leave her. One that is an entity of its own
    /// has a copy at the root, so the original that stands for it is asked about too.
    /// </summary>
    private bool IsPartOfBoss(Transform transform, Entity.Entity entity, GameObject boss) {
        if (transform.IsChildOf(boss.transform) || Room.RoomLooks.WasBelow(transform, boss)) return true;

        var original = entity.Object.Host;
        if (original == null) return false;

        foreach (var other in _entityManager.ActiveEntities) {
            var own = _entityManager.IsSceneHost ? other.Object.Host : other.Object.Client;
            if (other != entity && own != null && other.Object.Host != null && transform.IsChildOf(own.transform)) {
                return Room.RoomLooks.WasBelow(other.Object.Host.transform, original);
            }
        }

        return false;
    }

    /// <summary>Who started the fight, hit in it or was hit is in it: no offer until they die or leave.</summary>
    private void TakePart() {
        _tookPart = true;
        _respawned = false;
        _arenaSync.NoteFought();
    }

    /// <summary>
    /// An enemy of a running fight whose arena is not known, the waves before the boss included.
    /// </summary>
    private bool IsArenaEnemy(Transform transform) {
        // Also before the server knows of the fight: it learns of one from who is in it
        if (!_netClient.IsConnected || !_arenaSync.BoundsUnknown) return false;

        foreach (var entity in _entityManager.ActiveEntities) {
            var enemy = _entityManager.IsSceneHost ? entity.Object.Host : entity.Object.Client;
            if (enemy != null && transform.IsChildOf(enemy.transform)) return true;
        }

        return false;
    }

    private void ReportHit(string what, EntityType? boss, bool fatal = false) {
        TakePart();

        // An arena fight needs no hits, one without doors lives on them
        var state = State;
        if (fatal && state == null) _bossDeathManager.FirstBlowAt = Time.unscaledTime;
        // The killing blow always goes out: the server takes the death first and has to hear that the boss dealt it
        if (state is { Open: false } || !fatal && Time.unscaledTime < _nextHit) return;

        _nextHit = Time.unscaledTime + (state == null ? 1f : HitRefreshSeconds);
        var hasDoors = _arenaSync.HasDoors;
        Send(BossJoinKind.Hit, data => {
            // So that the server can tell the leftovers of a beaten boss from another one
            data.Boss = boss?.ToString() ?? "";
            data.HasDoors = hasDoors;
            data.Fatal = fatal;
        });
        TestEventLog.Log(
            "boss_hit_reported", ("scene", SceneUtil.GetCurrentSceneName()), ("what", what), ("doors", hasDoors),
            ("fatal", fatal)
        );
    }

    /// <summary>
    /// Look at the bosses of the scene and tell the server what changed.
    /// </summary>
    private void Scan(string scene) {
        var anyAlive = false;
        var near = false;
        var bossInSight = false;
        var camera = GameCameras.SilentInstance != null ? GameCameras.SilentInstance.mainCamera : null;
        var hero = HeroController.SilentInstance;
        bool? beyondGate = null;
        foreach (var entity in _entityManager.ActiveEntities) {
            // Shakra's duel is no fight to join (each player is asked by their own copy of her), but its win is told.
            // So is a mini boss's
            // Only the scene host follows wins, and only once the role is known: before that the copies for a scene
            // client are looked at, which never die and would hold up the win of the real boss for good
            var follows = _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost;
            var told = entity.Type == EntityType.MapperSparNPC ||
                       BossRegistry.IsBoss(entity.Type) && !BossRegistry.IsFoughtAsBoss(entity.Type);
            // The object of a beaten one may be gone already
            if (told && follows && entity.Object.Host != null &&
                entity.Object.Host.GetComponent<HealthManager>() is { isDead: false, hp: > 0 } duel) {
                _wins.Watch(entity.Type, duel);
            }

            var boss = BossObject(entity);
            if (boss == null) {
                // Without a known arena the fight is where its enemies are, also before the boss shows
                near |= _arenaSync.BoundsUnknown && camera != null && IsEnemyInSight(entity, camera);
                continue;
            }

            var health = boss.GetComponent<HealthManager>();
            if (!IsAlive(entity, health) || BossRegistry.IsBossHazard(entity.Type, boss.name)) continue;

            if (follows && health != null) _wins.Watch(entity.Type, health);

            // Dead for everybody already, while its death plays. Seen, also by who comes into that
            if (_scriptedDeaths.IsDying(entity.Type)) {
                _seenBoss = true;
                continue;
            }

            // A boss that waits or is away for a moment is alive too
            anyAlive = true;
            if (!boss.activeInHierarchy) continue;

            _seenBoss = true;
            _bossName = health != null ? NameOf(entity.Type, health) : BossNames.Of(entity.Type, null);
            // Seen through a shut gate is not at the boss
            var behind = hero != null &&
                         _arenaSync.IsBehindShutGate(hero.transform.position, boss.transform.position);
            beyondGate = (beyondGate ?? true) && behind;
            if (camera == null || behind) continue;

            var inSight = IsInSight(boss, camera);
            near |= inSight;
            bossInSight |= inSight;
        }

        // Kept while no boss is there to tell it by (Widow is away for a moment)
        if (beyondGate is { } beyond && beyond != _beyondGate) {
            _beyondGate = beyond;
            TestEventLog.Log("boss_beyond_gate", ("scene", scene), ("beyond", beyond));
        }

        _near = near;
        if (near) NoteNear(bossInSight);
        _bossDead = _seenBoss && !anyAlive;

        _wins.Check(scene, _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost);

        var boundsUnknown = _arenaSync.BoundsUnknown;
        var inside = IsBetweenWalls();
        var shutIn = _arenaSync.ShutInArea();
        var report = (_near, _bossDead, boundsUnknown, inside, shutIn);
        var refresh = report != default && Time.unscaledTime >= _nextRefresh;
        if (Time.unscaledTime >= _nextRefresh) _sentPosition = null;

        var position = GroundedPosition();
        if (report == _reported && position == null && !refresh) return;

        if (shutIn.HasValue != _reported.Item5.HasValue) {
            TestEventLog.Log("boss_shut_in", ("scene", scene), ("shut", shutIn.HasValue));
        }

        _reported = report;
        _nextRefresh = Time.unscaledTime + RefreshSeconds;
        if (position != null) {
            _sentPosition = position;
            _nextPosition = Time.unscaledTime + PositionInterval;
        }

        Send(BossJoinKind.Report, data => {
            data.Near = near;
            data.BossDead = _bossDead;
            data.BoundsUnknown = boundsUnknown;
            data.Walled = inside != null;
            data.Inside = inside == true;
            if (shutIn is { } area) {
                data.ShutIn = true;
                data.ShutMin = new SSMP.Math.Vector2(area.xMin, area.yMin);
                data.ShutMax = new SSMP.Math.Vector2(area.xMax, area.yMax);
            }

            if (position == null) return;

            data.HasPosition = true;
            data.Position = new SSMP.Math.Vector2(position.Value.x, position.Value.y);
        });
    }

    /// <summary>The scene host's own boss showed its title card.</summary>
    public void OnBossTitle(string key) {
        if (WakeTitles.Contains(key)) Awake();
    }

    /// <summary>
    /// Scene host: a boss without a title card left its calm states. Only the change counts, so that a game which takes
    /// the scene over in the middle of something starts no fight by it.
    /// </summary>
    private void WatchCalmBosses(string scene) {
        if (!_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost) return;

        foreach (var entity in _entityManager.ActiveEntities) {
            if (!CalmStates.TryGetValue(entity.Type, out var calm)) continue;

            var body = entity.Object.Host;
            if (body == null || !body.activeInHierarchy) continue;

            var state = entity.HostFsms.FirstOrDefault(f => f != null && f.FsmName == "Control")?.ActiveStateName;
            if (string.IsNullOrEmpty(state)) continue;

            if (calm.Contains(state!)) {
                _calm.Add(entity.Id);
            } else if (_calm.Remove(entity.Id)) {
                Awake();
                TestEventLog.Log("boss_awake_state", ("scene", scene), ("boss", entity.Type.ToString()), ("state", state));
            }
        }
    }

    private readonly Dictionary<ushort, BossActivity> _activity = new();
    private readonly HashSet<EntityType> _livingBodies = [];
    private float _nextActing;

    /// <summary>
    /// Scene host: a boss that fights keeps its fight without doors, also while nobody hits and nobody is hit. Only
    /// with a living player near it.
    /// </summary>
    private void WatchActingBosses(string scene) {
        if (!_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost || State is not { Open: true }) {
            _activity.Clear();
            return;
        }

        var now = Time.unscaledTime;
        // A boss can be more than one entity, with the health on one and the attacks on another: Fourth Chorus's
        // head has the health, the golem that swings has none
        _livingBodies.Clear();
        foreach (var entity in _entityManager.ActiveEntities) {
            if (BossRegistry.IsFoughtAsBoss(entity.Type) && entity.Object.Host != null &&
                entity.Object.Host.GetComponent<HealthManager>() is { } health && IsAlive(entity, health)) {
                _livingBodies.Add(entity.Type);
            }
        }

        foreach (var entity in _entityManager.ActiveEntities) {
            if (!BossRegistry.IsFoughtAsBoss(entity.Type)) continue;

            var body = entity.Object.Host;
            if (body == null || !body.activeInHierarchy) continue;

            var own = body.GetComponent<HealthManager>();
            if (!IsAlive(entity, own) && !(own == null && _livingBodies.Contains(entity.Type))) continue;

            if (!_activity.TryGetValue(entity.Id, out var activity)) _activity[entity.Id] = activity = new();
            CalmStates.TryGetValue(entity.Type, out var calm);

            var noted = "";
            foreach (var fsm in entity.HostFsms) {
                if (fsm == null || !fsm.isActiveAndEnabled || !BossActivity.Counts(fsm.FsmName)) continue;

                var state = fsm.ActiveStateName;
                if (string.IsNullOrEmpty(state)) continue;

                activity.Note(state, calm, now, fsm.FsmName);
                // For the log: an attack script says more than "Control"
                if (noted.Length == 0 || fsm.FsmName != "Control") noted = fsm.FsmName + ":" + state;
            }

            if (now < _nextActing || !activity.IsActing(now) || !PlayerTargetRegistry.GetTrackedPlayers().Any(
                    p => !PlayerTargetRegistry.IsPlayerDead(p) &&
                         Vector2.Distance(p.transform.position, body.transform.position) < BusyFromBoss
                )) continue;

            _nextActing = now + HitRefreshSeconds;
            Send(BossJoinKind.Acting);
            if (now < _nextBusyLog) continue;

            _nextBusyLog = now + 30f;
            TestEventLog.Log("boss_fight_busy", ("scene", scene), ("what", "boss_acting"), ("state", noted));
        }
    }

    /// <summary>
    /// Scene host: say that the boss is awake until the server has the fight. Once per title: a fight that ends again
    /// is not restarted by it.
    /// </summary>
    private void ReportAwake(string scene) {
        // A boss woken for another player counts as awake: its title may be the business of that player's room only
        if (Arena.ArenaSync.RemoteWakeAt > _seenRemoteWake) {
            _seenRemoteWake = Arena.ArenaSync.RemoteWakeAt;
            Awake();
        }

        if (Time.unscaledTime >= _awakeUntil || !_entityManager.IsSceneHost) return;

        if (State != null || _bossDead) {
            _awakeUntil = 0f;
            return;
        }

        // Repeated until somebody is near enough for the server to count it
        if (Time.unscaledTime < _nextAwake) return;

        _nextAwake = Time.unscaledTime + AwakeRepeatSeconds;
        Send(BossJoinKind.Awake);
        if (_awakeLogged) return;

        _awakeLogged = true;
        TestEventLog.Log("boss_awake_reported", ("scene", scene));
    }

    private void Awake() {
        _awakeUntil = Time.unscaledTime + AwakeSeconds;
        _nextAwake = 0f;
        _awakeLogged = false;
    }

    /// <summary>
    /// Scene host: walls that are not gates start a fight without doors like a hit does, and keep it alive. Sent after
    /// the report, so that the server knows who is inside.
    /// </summary>
    private void ReportWalls(string scene) {
        // Blue Angel's cave counts from the moment her fight is on for somebody in it, before any hit
        if (Time.unscaledTime < _nextWalls || !_entityManager.IsSceneRoleDetermined || !_entityManager.IsSceneHost ||
            _bossDead || !BodyWalls.Stand() && BlueAngelRoomSync.IsHeroInCave() == null) return;

        var state = State;
        if (state is { Open: false }) return;

        _nextWalls = Time.unscaledTime + (state == null ? 1f : HitRefreshSeconds);
        Send(BossJoinKind.Hit, data => data.Walled = true);
        if (state == null) TestEventLog.Log("boss_walls_reported", ("scene", scene));
    }

    /// <summary>
    /// Where the hero stands on the ground in the running fight, if that is news for the server.
    /// </summary>
    private Vector2? GroundedPosition() {
        var state = State;
        var hero = HeroController.SilentInstance;
        if (state == null || hero == null || Time.unscaledTime < _nextPosition) return null;

        var heroState = hero.cState;
        if (!heroState.onGround || heroState.dead || heroState.hazardDeath || heroState.hazardRespawning ||
            !IsAtBoss(state)) return null;

        var position = (Vector2) hero.transform.position;
        return _sentPosition != null && Vector2.Distance(position, _sentPosition.Value) < 1f ? null : position;
    }

    private static bool IsInSight(GameObject target, Camera camera) {
        var view = camera.WorldToViewportPoint(target.transform.position);
        return view.x is > -0.1f and < 1.1f && view.y is > -0.1f and < 1.1f;
    }

    private bool IsEnemyInSight(Entity.Entity entity, Camera camera) {
        var enemy = _entityManager.IsSceneHost ? entity.Object.Host : entity.Object.Client;
        return enemy != null && enemy.activeInHierarchy && enemy.GetComponent<HealthManager>() is { isDead: false } &&
               IsInSight(enemy, camera);
    }

    /// <summary>
    /// The name the messages use. Bodies with records of their own (Signis and Gron) are named together.
    /// </summary>
    private string? NameOf(EntityType type, HealthManager health) {
        if (!_records.ContainsKey(health)) _records[health] = (type, BossWinWatch.RecordOf(health.gameObject));

        var records = _records.Values.Where(r => r.Type == type && r.Record.Length > 0)
                              .Select(r => r.Record).Distinct().ToList();
        return BossNames.Of(type, records.Count == 1 ? BossNews.JournalName(records[0]) : null);
    }

    private void ResetScene(string scene) {
        // States of other scenes are old: the server sends the state on entering
        foreach (var other in _states.Keys.Where(s => s != scene).ToList()) _states.Remove(other);

        _scene = scene;
        _beyondGate = false;
        _scriptedDeaths.Clear();
        _wins.Clear();
        _seenBoss = _near = _bossDead = false;
        _nearUntil = 0f;
        _nearAt = null;
        _bossName = null;
        _records.Clear();
        _reported = default;
        _sentPosition = null;
        _nextWalls = 0f;
        _awakeUntil = 0f;
        _calm.Clear();
        _activity.Clear();
        _enemiesAtStart = null;
        // Gone at once with the room, as the game's own prompts
        if (_prompt != null) _prompt.Hide(true);
        _autoDone = false;
        _tookPart = _respawned = _atBoss = false;
        _pending = Source.None;
        ResetOffer();
    }

    private void ResetOffer() {
        _conditionsSince = 0f;
        _offered = false;
        _wasControllable = false;
        _holdSince = 0f;
        _doubleTap.Reset();
        ShowText(null, false);
    }

    #endregion

    #region Offer and input

    private void OnUpdate() {
        try {
            if (_protectedUntil > 0f && Time.unscaledTime >= _protectedUntil) Unprotect();

            if (!_netClient.IsConnected) return;

            var scene = SceneUtil.GetCurrentSceneName();
            if (scene != _scene) {
                Unprotect();
                ResetScene(scene);
            }

            if (Time.unscaledTime >= _nextScan) {
                _nextScan = Time.unscaledTime + ScanInterval;
                Scan(scene);
                WatchFightEnemies();
                ReportWalls(scene);
                WatchCalmBosses(scene);
                ReportAwake(scene);
                WatchActingBosses(scene);
            }

            UpdateOffer();
        } catch (Exception e) {
            _nextScan = Time.unscaledTime + 5f;
            Logger.Error($"Boss join update failed:\n{e}");
        }
    }

    /// <summary>
    /// Why there is no offer, or null when there is one.
    /// </summary>
    private string? Blocked(BossJoinData? state) {
        if (state == null) return "no_fight";
        if ((BossJoinMode) _settings.BossJoinMode == BossJoinMode.Off) return "off";
        if (state.Alone) return "nobody_alive";

        var hero = HeroController.SilentInstance;
        if (hero == null) return "no_hero";
        if (hero.cState.dead) {
            _nearAt = null;
            _nearUntil = 0f;
            _tookPart = false;
            _respawned = true;
        }

        if (hero.cState.dead || hero.cState.hazardDeath) return "dead";
        if (BossDeathManager.IsHolding || Spectate.WorldSpectator.IsSpectating) return "spectating";
        if (_bossDeathManager.IsLockedOut) return "locked_out";
        // Who is in the memory already only moves within it; from outside there is no way in
        if (ClientTeleportManager.IsMemoryScene(state.Scene) &&
            state.Scene != UnityEngine.SceneManagement.SceneManager.GetActiveScene().name) return "memory";
        // Both are asked each time: they remember when and where the boss was near
        _atBoss = IsAtBoss(state) | StayedInFight(state, hero);
        // Everybody in the room is asked who has not joined. In a known arena, being inside is joining, except after a
        // respawn there; without doors or known bounds only taking part is
        var unbounded = state.Open || _arenaSync.BoundsUnknown;
        if (!_respawned && (unbounded ? _tookPart : _atBoss)) return "inside";
        // Walls that start a fight before any hit have nobody who took part yet: who is between them is in it
        var between = IsBetweenWalls();
        if (between == true && !_respawned) return "inside";
        // Without doors or known bounds the offer is for who is away: somebody who stands at the fight just walks in.
        // Walls decide for themselves, a boss in sight from outside them cannot be walked up to
        if (unbounded && between == null && _atBoss && !_beyondGate) return "close";

        return null;
    }

    /// <summary>
    /// Inside the arena, or near the boss where there are no doors or no known bounds.
    /// </summary>
    private bool IsAtBoss(BossJoinData state) {
        if (!state.Open && !_arenaSync.BoundsUnknown) return _arenaSync.IsHeroInRunningArena;

        return Time.unscaledTime < _nearUntil;
    }

    /// <summary>
    /// Whether the local player is in a fight of an arena whose area is unknown: they took part, or they are at it. Who
    /// is asked to join is neither.
    /// </summary>
    private bool IsAtFight() {
        var hero = HeroController.SilentInstance;
        return _tookPart || !_beyondGate && (Time.unscaledTime < _nearUntil || hero != null && IsWhereItWasSeen(hero));
    }

    /// <summary>A boss or an enemy of the fight is in sight.</summary>
    private void NoteNear(bool boss) {
        var hero = HeroController.SilentInstance;
        if (hero == null || hero.cState.dead) return;

        // A boss that moves back and forth at the edge must not make the offer flicker
        var now = Time.unscaledTime;
        _nearUntil = now + NearHoldSeconds;
        // Where the boss was seen counts for as long as the hero stays there. An enemy of a wave that passed by does
        // not: who waits would be a fighter for ever
        if (!boss && _nearAt != null && float.IsPositiveInfinity(_nearAtUntil)) return;

        _nearAt = hero.transform.position;
        _nearAtUntil = boss ? float.PositiveInfinity : now + EnemySeenSeconds;
    }

    private bool IsWhereItWasSeen(HeroController hero) =>
        _nearAt is { } at && Time.unscaledTime < _nearAtUntil &&
        Vector2.Distance(at, (Vector2) hero.transform.position) < CloseDistance;

    /// <summary>
    /// A boss without doors can be out of sight for long (the Blueblood Whale dives): who stands where they saw it is
    /// still at the fight.
    /// </summary>
    private bool StayedInFight(BossJoinData state, HeroController hero) {
        if (!state.Open && !_arenaSync.BoundsUnknown) return false;

        return IsWhereItWasSeen(hero);
    }

    /// <summary>
    /// Units from where the hero was last near the boss, about a screen: beyond it they are offered the way back.
    /// </summary>
    private const float CloseDistance = 30f;

    /// <summary>Where the hero was when the boss of the running fight was last in sight.</summary>
    private Vector2? _nearAt;
    private float _nearAtUntil;

    private const float EnemySeenSeconds = 10f;

    private const float NearHoldSeconds = 5f;
    private float _nearUntil;

    /// <summary>A shut gate stands between the hero and every boss of the room.</summary>
    private bool _beyondGate;

    /// <summary>Why there was no offer at the last look (null: there was one, empty: no fight), to log changes.</summary>
    private string? _lastBlocked = "";

    private void UpdateOffer() {
        // Manhunt: no join offer, to nobody
        if (Arena.HuntFights.InMatch) {
            ResetOffer();
            return;
        }

        var state = State;
        var blocked = Blocked(state);
        if (state != null && blocked != _lastBlocked) {
            var hero = HeroController.SilentInstance;
            TestEventLog.Log(
                "boss_join_blocked", ("scene", _scene), ("reason", blocked), ("near", _near), ("open", state.Open),
                ("heroX", hero == null ? null : System.Math.Round(hero.transform.position.x, 1)),
                ("heroY", hero == null ? null : System.Math.Round(hero.transform.position.y, 1))
            );
        }

        var ended = state == null && _lastBlocked != "";
        _lastBlocked = state == null ? "" : blocked;
        if (blocked != null) {
            if (_offered) {
                TestEventLog.Log("boss_join_offer", ("scene", _scene), ("shown", false), ("reason", blocked));
            }

            // A fight that ended: the next one is offered anew
            if (state == null) {
                _autoDone = false;
                _nearAt = null;
            }

            // Not before there was a fight: the hit that starts one comes first
            if (ended) _tookPart = _respawned = false;

            // Pressed just as the last other fighter fell: say what to do instead of dropping it silently
            if (_pending != Source.None && blocked == "nobody_alive") {
                UiManager.InternalChatBox.AddMessage(Texts.Get("join_fight.nobody_alive"));
            }

            _pending = Source.None;
            ResetOffer();
            return;
        }

        var now = Time.unscaledTime;
        if (_conditionsSince <= 0f) _conditionsSince = now;
        if (now - _conditionsSince < OfferDelaySeconds) return;
        // Doors that shut now would make the offer pointless
        if (!_offered && state!.Open && now - _fightSince < DoorOfferSeconds && _arenaSync.HasDoors) return;

        if (!_offered) {
            _offered = true;
            _offerSince = now;
            TestEventLog.Log(
                "boss_join_offer", ("scene", _scene), ("shown", true), ("boss", _bossName),
                ("mode", ((BossJoinMode) _settings.BossJoinMode).ToString())
            );
        }

        // Menus, pause and typing: nothing is shown or taken
        if (!CanUseInput()) {
            _doubleTap.Reset();
            _holdSince = 0f;
            _wasControllable = false;
            ShowText(null, false);
            return;
        }

        var controllable = ClientTeleportManager.CanTeleportNow(out var why, true);
        var hold = _modSettings.Keybinds.JoinBossFight.IsPressed || _modSettings.Keybinds.JoinBossFightButton.IsPressed;
        var needolin = InputHandler.Instance.inputActions.DreamNail;

        if (_doubleTap.Update(needolin.WasPressed, needolin.IsPressed, _wasControllable, now)) {
            Want(Source.DoubleTap);
        }

        _wasControllable = controllable;

        var holdProgress = 0f;
        if (!hold) {
            _holdSince = 0f;
            _holdUsed = false;
        } else if (!_holdUsed) {
            if (_holdSince <= 0f) _holdSince = now;
            holdProgress = Mathf.Clamp01((now - _holdSince) / HoldSeconds);
            if (holdProgress >= 1f) {
                _holdUsed = true;
                _holdSince = 0f;
                Want(Source.Hold);
            }
        }

        // Never pulls back somebody who died in this fight
        // Nor moves somebody who stands at the fight already. Where walls of a body mark the fight, they decide: a part
        // of the Bell Eater is in sight from far outside
        var auto = (BossJoinMode) _settings.BossJoinMode == BossJoinMode.Auto && State is { Died: false } &&
                   (!_atBoss || IsBetweenWalls() == false);
        if (auto && !_autoDone && now - _offerSince >= AutoSeconds) {
            _autoDone = true;
            Want(Source.Auto);
        }

        if (_pending == Source.Auto && !auto) _pending = Source.None;

        if (_pending != Source.None) UpdatePending(controllable, why, hold, needolin.IsPressed);

        ShowOffer(now, auto, holdProgress, controllable, why);
    }

    private static bool CanUseInput() {
        var gameManager = global::GameManager.SilentInstance;
        return gameManager != null && InputHandler.Instance != null && gameManager.GameState == GameState.PLAYING &&
               !gameManager.IsGamePaused() && !EventHooks.IsReturningToMainMenu && !UiManager.InternalChatBox.IsOpen &&
               !ChatBox.IsInventoryOpen() && !ChatBox.IsAnyInputFieldFocused();
    }

    private void Want(Source source) {
        TestEventLog.Log("boss_join_input", ("scene", _scene), ("source", source.ToString()));
        if (_pending != Source.None) return;

        _pending = source;
        _waitingSince = Time.unscaledTime;
        _requestSentAt = 0f;
        _waitLogged = false;
    }

    private void UpdatePending(bool controllable, string why, bool hold, bool needolinDown) {
        var now = Time.unscaledTime;
        if (_requestSentAt > 0f && now - _requestSentAt < AnswerSeconds) return;

        // The player still plays the instrument of the double tap: wait, the game ends it by itself
        if (_pending == Source.DoubleTap && needolinDown) {
            _waitingSince = now;
            return;
        }

        if (controllable) {
            _requestSentAt = now;
            _waitingSince = now;
            Send(BossJoinKind.Request);
            TestEventLog.Log("boss_join_request", ("scene", _scene), ("source", _pending.ToString()));
            return;
        }

        if (!_waitLogged) {
            _waitLogged = true;
            TestEventLog.Log("boss_join_waiting", ("scene", _scene), ("reason", why));
        }

        // Auto waits as long as the offer stands, a held button as long as it is held
        if (_pending == Source.Hold && !hold ||
            _pending == Source.DoubleTap && now - _waitingSince > WaitSeconds) {
            Cancel(why, true);
        }
    }

    private void Cancel(string reason, bool tell) {
        _pending = Source.None;
        _requestSentAt = 0f;
        if (tell) UiManager.InternalChatBox.AddMessage(Texts.Get("join_fight.cannot_join", ("reason", reason)));

        TestEventLog.Log("boss_join_cancelled", ("scene", _scene), ("reason", reason));
    }

    private void ShowOffer(float now, bool auto, float holdProgress, bool controllable, string why) {
        // The names stand inside a sentence, some with "the"
        var gauntlet = _bossName == null && _arenaSync.GauntletRuns;
        var name = gauntlet ? Texts.Get("join_fight.the_gauntlet") :
            _bossName == null ? Texts.Get("join_fight.a_boss_fight") : char.ToUpper(_bossName[0]) + _bossName.Substring(1);
        var button = NeedolinButtonName();
        if (holdProgress > 0f) {
            var filled = (int) (holdProgress * 20);
            var bar = Texts.Get("join_fight.joining_bar", ("bar", new string('|', filled)), ("string", new string('.', 20 - filled)));
            ShowText(bar, false);
        } else if (_pending != Source.None) {
            ShowText(controllable ? Texts.Get("join_fight.joining") : Texts.Get("join_fight.joining_later", ("why", why)), false);
        } else if (auto && !_autoDone) {
            var seconds = Mathf.CeilToInt(AutoSeconds - (now - _offerSince));
            ShowText(Texts.Get("join_fight.started_auto", ("name", name), ("seconds", seconds)), false);
        } else if (now - _offerSince < FullTextSeconds) {
            var fight = gauntlet ? Texts.Get("join_fight.join_gauntlet") :
                _bossName == null ? Texts.Get("join_fight.join_fight") : Texts.Get("join_fight.join_against", ("boss", _bossName));
            ShowText(Texts.Get("join_fight.started_double_tap", ("name", name), ("button", button)), false, fight);
        } else if (gauntlet) {
            ShowText(Texts.Get("join_fight.double_tap_gauntlet", ("button", button)), true,
                Texts.Get("join_fight.join_gauntlet"));
        } else {
            ShowText(Texts.Get("join_fight.double_tap_fight", ("button", button)), true,
                Texts.Get("join_fight.join_fight"));
        }
    }

    /// <summary>
    /// The button that is bound to the Needolin, for the input device in use.
    /// </summary>
    private static string NeedolinButtonName() {
        var actions = InputHandler.Instance.inputActions;
        var action = actions.DreamNail;
        var button = action.GetControllerButtonBinding();
        var key = action.GetKeyOrMouseBinding();
        var pad = actions.LastInputType == BindingSourceType.DeviceBindingSource;
        if (button != InputControlType.None && (pad || InputHandler.KeyOrMouseBinding.IsNone(key))) {
            var handle = InputManager.ActiveDevice?.GetControl(button)?.Handle;
            // Square brackets: the text component reads <b> and <i> as formatting
            return $"[{(string.IsNullOrEmpty(handle) ? button.ToString() : handle)}]";
        }

        return $"[{key}]";
    }

    /// <summary>
    /// Show the offer in the game's prompt style, or as plain text where that is not to be had.
    /// </summary>
    /// <param name="text">The plain text, which the prompt shows as it is when it is no offer of the button.</param>
    /// <param name="small">The small form.</param>
    /// <param name="offer">What the double tap does; null when the text is not about the button.</param>
    private void ShowText(string? text, bool small, string? offer = null) {
        try {
            var prompt = text == null ? null : JoinPrompt.Get();
            if (prompt != null) {
                _prompt = prompt;
                prompt.Show(offer == null ? "" : Texts.Get("join_fight.double_tap"), offer ?? text!, offer != null, small);
                _textGroup?.SetActive(false);
                _smallGroup?.SetActive(false);
                return;
            }

            if (text == null && _prompt != null) _prompt.Hide(false);
            if (_textGroup == null) {
                if (text == null) return;

                _textGroup = new ComponentGroup(false);
                _text = new TextComponent(
                    _textGroup, new Vector2(960f, 210f), new Vector2(1200f, 40f), "", UiManager.NormalFontSize
                );
                _smallGroup = new ComponentGroup(false);
                _small = new TextComponent(_smallGroup, new Vector2(960f, 60f), new Vector2(800f, 30f), "", 16);
            }

            if (text != null) (small ? _small! : _text!).SetText(text);
            _textGroup.SetActive(text != null && !small);
            _smallGroup!.SetActive(text != null && small);
        } catch (Exception e) {
            Logger.Warn($"Could not show the boss join text: {e.Message}");
        }
    }

    #endregion

    #region Protection

    private void Protect() {
        HeroInvincibilitySource.Add(_protection);
        _protectedUntil = Time.unscaledTime + ProtectionSeconds;
    }

    private void Unprotect() {
        if (_protectedUntil <= 0f) return;

        _protectedUntil = 0f;
        HeroInvincibilitySource.Remove(_protection);
        TestEventLog.Log("boss_join_protection_ended");
    }

    #endregion
}
