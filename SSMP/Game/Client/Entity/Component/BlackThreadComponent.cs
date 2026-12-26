// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using GlobalSettings;
using HutongGames.PlayMaker;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity.Action;
using SSMP.Networking.Client;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Entity.Component;

/// <inheritdoc />
/// The black thread of an enemy in act 3. The game decides all of it per machine: whether the enemy is threaded, which
/// attack it has, when it turns and when it attacks (a coroutine that only looks at the own hero). Here the scene host
/// decides, for all players of the room: its attack test looks at every player, and the client copy only shows what the
/// host says. The attack itself is the game's own object, switched on in every game, so it hurts each player by their
/// own collision and what it spawns is made once per game.
internal class BlackThreadComponent : EntityComponent {
    /// <summary>The distance and time of the game's own check before an enemy turns.</summary>
    private const float TurnRangeSqr = 64f;

    private const float TurnTime = 2f;

    /// <summary>The wait between two attack tests of the game, and the chance that a test leads to an attack.</summary>
    private const float AttackTestSeconds = 2f;

    private const float AttackChance = 0.5f;

    private const float SingTimeout = 5f;

    private const int TerrainMask = 256;

    /// <summary>The game only attacks from an enemy that is about on screen, this is the same for any player.</summary>
    private const float ScreenWidth = 18f;

    private const float ScreenHeight = 10f;

    private const byte NoAttack = byte.MaxValue;

    /// <summary>Stands for the scene host as the target of an attack.</summary>
    private const ushort SceneHostTarget = ushort.MaxValue;

    /// <summary>What the game may do on its own with a black thread state.</summary>
    private enum Mode {
        /// <summary>A client copy: everything comes from the scene host.</summary>
        Driven,

        /// <summary>An original that took over: whether it is threaded was decided by the previous host.</summary>
        Decided
    }

    /// <summary>What the scene host says.</summary>
    private record struct Snapshot(
        bool Threaded, byte Attack, bool Visible, bool Turned, bool WindUp, bool Running, bool Cancelled, byte Sequence,
        float ScaleX, float ScaleY, float Angle, int Seed, ushort Target
    );

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static readonly ConditionalWeakTable<BlackThreadState, StrongBox<Mode>> Modes = new();
    /// <summary>What to show when a copy comes on: the scene host's word may arrive while it is off.</summary>
    private static readonly ConditionalWeakTable<BlackThreadState, BlackThreadComponent> Copies = new();

    private static readonly List<Hook> Hooks = [];
    private static readonly System.Random Seeds = new();

    private readonly BlackThreadState _host;
    private readonly BlackThreadState _client;

    /// <summary>Scene host: what was sent last. Client: what was received last.</summary>
    private Snapshot _state = new() { Attack = NoAttack };

    private bool _received;
    private bool _wasClient;

    /// <summary>Whether the copy was on: the enemy was there for this player.</summary>
    private bool _shown;

    /// <summary>Scene host: the previous host's state still has to be put on the original, once it is on.</summary>
    private bool _takeOver;

    private Coroutine? _ownTest;
    private Coroutine? _ownWait;
    private Coroutine? _tint;

    public BlackThreadComponent(
        NetClient netClient,
        ushort entityId,
        HostClientPair<GameObject> gameObject,
        BlackThreadState host,
        BlackThreadState client
    ) : base(netClient, entityId, gameObject) {
        _host = host;
        _client = client;
        SetMode(client, Mode.Driven);
        Copies.Remove(client);
        Copies.Add(client, this);
    }

    #region Hooks

    public static void RegisterHooks() {
        if (Hooks.Count > 0) return;

        Add("SetupThreaded", new Action<Action<BlackThreadState, bool>, BlackThreadState, bool>((orig, self, first) => {
            if (!Modes.TryGetValue(self, out _)) {
                orig(self, first);
                return;
            }

            // The game shows nothing black before the enemy turns, which it does in the setup left out here
            if (!self.IsVisiblyThreaded && Field(self, "isBlackThreadWorld") is true) {
                Call(self, "SetBlackThreadAmount", 0f);
            }
        }));
        foreach (var name in new[] { "BecomeThreaded", "BecomeThreadedNoSing" }) {
            Add(name, new Action<Action<BlackThreadState>, BlackThreadState>((orig, self) => {
                if (!IsDriven(self)) orig(self);
            }));
        }

        // Switching off ends the coroutines of the tint and the effects
        Add("OnEnable", new Action<Action<BlackThreadState>, BlackThreadState>((orig, self) => {
            orig(self);
            if (!IsDriven(self)) return;

            var known = Copies.TryGetValue(self, out var component);
            if (known) component!._shown = true;
            if (self.IsVisiblyThreaded) {
                Call(self, "StartPulseRoutine");
                if (Call(self, "MonitorActive") is IEnumerator monitor) self.StartCoroutine(monitor);
            } else if (known && component!._state.Visible) {
                self.OnStart();
                Call(self, "SetVisiblyThreaded");
                Call(self, "SetBlackThreadAmount", 1f);
            }
        }));
    }

    public static void DeregisterHooks() {
        foreach (var hook in Hooks) hook.Dispose();
        Hooks.Clear();
    }

    private static void Add(string name, Delegate detour) {
        try {
            Hooks.Add(new Hook(typeof(BlackThreadState).GetMethod(name, Members), detour));
        } catch (Exception e) {
            Logger.Warn($"Could not hook BlackThreadState.{name}: {e.Message}");
        }
    }

    private static bool IsDriven(BlackThreadState state) =>
        Modes.TryGetValue(state, out var mode) && mode.Value == Mode.Driven;

    private static void SetMode(BlackThreadState state, Mode mode) {
        Modes.Remove(state);
        Modes.Add(state, new StrongBox<Mode>(mode));
    }

    private static object? Field(BlackThreadState state, string name) =>
        typeof(BlackThreadState).GetField(name, Members)?.GetValue(state);

    private static void SetField(BlackThreadState state, string name, object? value) =>
        typeof(BlackThreadState).GetField(name, Members)?.SetValue(state, value);

    private static object? Call(BlackThreadState state, string name, params object[] args) =>
        typeof(BlackThreadState).GetMethod(name, Members)?.Invoke(state, args);

    #endregion

    /// <inheritdoc />
    public override void InitializeClient(uint sceneHostEpoch) {
        _wasClient = true;
    }

    /// <inheritdoc />
    public override void InitializeHost(uint sceneHostEpoch) {
        if (!_wasClient && !_received) return;

        _wasClient = false;
        // What the copy showed ends with it. Never decided: an enemy that was not on yet for anybody
        if (_received || _shown) {
            SetMode(_host, Mode.Decided);
            _takeOver = true;
        }
    }

    #region Scene host

    /// <inheritdoc />
    public override void OnUpdate() {
        if (IsControlled || _host == null || !_host.isActiveAndEnabled) return;

        if (_takeOver) {
            _takeOver = false;
            TakeOver();
        }

        if (!_host.IsBlackThreaded) {
            if (_state.Threaded) Send(new Snapshot { Attack = NoAttack });
            return;
        }

        // The game's own coroutines only see the own hero: these take their place
        if (Field(_host, "waitRangeRoutine") is Coroutine wait && wait != _ownWait) {
            _host.StopCoroutine(wait);
            _ownWait = _host.StartCoroutine(WaitForAnyPlayer());
            SetField(_host, "waitRangeRoutine", _ownWait);
        }

        if (Field(_host, "attackTestRoutine") is Coroutine test && test != _ownTest) {
            _host.StopCoroutine(test);
            _ownTest = _host.StartCoroutine(AttackTest());
            SetField(_host, "attackTestRoutine", _ownTest);
        }

        // A hit of another player arrives as health only, the game turns an enemy on the hit itself
        var health = _host.GetComponent<HealthManager>();
        if (!_host.IsVisiblyThreaded && health != null && _lastHp > health.hp &&
            Field(_host, "becomeThreadedRoutine") == null) {
            if (Field(_host, "waitRangeRoutine") is Coroutine waiting) _host.StopCoroutine(waiting);
            SetField(_host, "waitRangeRoutine", null);
            _host.BecomeThreaded();
        }

        _lastHp = health != null ? health.hp : 0;

        var next = _state with { Threaded = true, Attack = IndexOfChosen(_host) };
        if (_host.IsVisiblyThreaded && !next.Visible) {
            next.Visible = true;
            next.Turned = Field(_host, "becomeThreadedRoutine") != null;
        }

        // The game clears this when the attack is over or cancelled
        if (next.Running && Field(_host, "activeAttack") as GameObject is var active &&
            (!active || !active!.activeSelf)) {
            next.Running = false;
            next.Cancelled = active;
        }

        if (next != _state) Send(next);
    }

    private int _lastHp;

    private void Send(Snapshot state) {
        var previous = _state;
        _state = state;

        var data = new EntityNetworkData { Type = EntityComponentType.BlackThread };
        var packet = data.Packet;
        packet.Write(state.Threaded);
        packet.Write(state.Attack);
        packet.Write(state.Visible);
        packet.Write(state.Turned);
        packet.Write(state.WindUp);
        packet.Write(state.Running);
        packet.Write(state.Cancelled);
        packet.Write(state.Sequence);
        packet.Write(state.ScaleX);
        packet.Write(state.ScaleY);
        packet.Write(state.Angle);
        packet.Write(state.Seed);
        packet.Write(state.Target);
        SendData(data);

        Log("black_thread_sent", previous, state);
    }

    private void Log(string name, Snapshot previous, Snapshot state) {
        var what = !state.Threaded ? "not_threaded"
            : state.Running && state.Sequence != previous.Sequence ? "attack"
            : previous.Running && !state.Running ? state.Cancelled ? "attack_cancelled" : "attack_end"
            : state.WindUp && !previous.WindUp ? "wind_up"
            : state.Visible && !previous.Visible ? "turned"
            : "threaded";
        TestEventLog.Log(
            name, ("ssmpId", EntityId), ("object", GameObject.Host != null ? GameObject.Host.name : null),
            ("what", what), ("attack", (int) state.Attack), ("sequence", (int) state.Sequence),
            ("target", state.Target == SceneHostTarget ? "host" : state.Target.ToString()), ("seed", state.Seed)
        );
    }

    /// <summary>Put the previous host's state on the original that runs from now on.</summary>
    private void TakeOver() {
        _host.OnStart();
        var last = _state;
        if (!_received || !last.Threaded) {
            if (_host.IsBlackThreaded) _host.ResetThreaded();
            _state = new Snapshot { Attack = NoAttack };
        } else {
            // The setup of the game leaves a threaded enemy alone, and a later reset sets it up anew
            Modes.Remove(_host);
            SetField(_host, "isThreaded", true);
            Choose(_host, last.Attack);
            if (last.Visible) {
                if (!_host.IsVisiblyThreaded) Call(_host, "SetVisiblyThreaded");
                else Call(_host, "StartPulseRoutine");
                Call(_host, "SetBlackThreadAmount", 1f);
                SetField(_host, "startAlreadyBlackThreadedOnEnable", true);
                Call(_host, "StartAttackTest");
            } else {
                _ownWait = _host.StartCoroutine(WaitForAnyPlayer());
                SetField(_host, "waitRangeRoutine", _ownWait);
            }

            SetStunBool(_host, false);
            // A running attack ended with the copy it was shown on
            _state = last with { WindUp = false, Running = false, Cancelled = true };
            Send(_state with { Target = SceneHostTarget });
        }

        TestEventLog.Log(
            "black_thread_taken_over", ("ssmpId", EntityId), ("object", _host.name),
            ("threaded", _received && last.Threaded), ("visible", last.Visible), ("attack", (int) last.Attack)
        );
    }

    private IEnumerator WaitForAnyPlayer() {
        var hero = HeroController.instance;
        while (hero == null || !hero.isHeroInPosition) {
            yield return null;
            hero = HeroController.instance;
        }

        var wait = new WaitForSeconds(0.5f);
        var left = TurnTime;
        while (left > 0f) {
            var near = LivingPlayers().Any(p =>
                ((Vector2) p.transform.position - (Vector2) _host.transform.position).sqrMagnitude <= TurnRangeSqr
            );
            left = near ? left - 0.5f : TurnTime;
            yield return wait;
        }

        SetField(_host, "waitRangeRoutine", null);
        _host.BecomeThreaded();
    }

    private static IEnumerable<GameObject> LivingPlayers() =>
        PlayerTargetRegistry.GetTrackedPlayers().Where(p => !PlayerTargetRegistry.IsPlayerDead(p)).ToList();

    private Vector2 Centre() {
        var overridden = Field(_host, "overrideCentreOffset") is true;
        return Field(_host, overridden ? "centreOffsetOverride" : "centreOffset") is Vector2 offset
            ? offset
            : Vector2.zero;
    }

    /// <summary>The nearest player that the attack can reach and see, as the game tests for its hero.</summary>
    private GameObject? Victim(BlackThreadAttack attack) {
        var origin = (Vector2) _host.transform.TransformPoint(Centre());
        return LivingPlayers()
            .Where(p => Mathf.Abs(p.transform.position.x - origin.x) <= ScreenWidth &&
                        Mathf.Abs(p.transform.position.y - origin.y) <= ScreenHeight &&
                        attack.IsInRange(p.transform.position, origin) &&
                        !Physics2D.Linecast(origin, p.transform.position, TerrainMask))
            .OrderBy(p => ((Vector2) p.transform.position - origin).sqrMagnitude)
            .FirstOrDefault();
    }

    /// <summary>The game's attack test, for all players of the room.</summary>
    private IEnumerator AttackTest() {
        var names = typeof(BlackThreadState).GetField("_singingStateNames", BindingFlags.Static | BindingFlags.NonPublic)
                                            ?.GetValue(null) as string[] ?? [];
        var waited = 0f;
        while (true) {
            if (Field(_host, "chosenAttack") is not BlackThreadAttack attack) yield break;

            var queued = Field(_host, "queuedForceAttack") is true;
            if (!queued) {
                if (Call(_host, "get_IsEnemyHidden") is true) {
                    yield return null;
                    continue;
                }

                waited += Time.deltaTime;
                if (waited < AttackTestSeconds) {
                    yield return null;
                    continue;
                }

                waited = 0f;
                if (Victim(attack) == null || UnityEngine.Random.value >= AttackChance) continue;
            }

            SetField(_host, "queuedForceAttack", false);
            SetForcedSing(true);
            SetStunBool(_host, true);

            var sing = Field(_host, "singFsm") as PlayMakerFSM;
            var current = sing != null ? sing.ActiveStateName : "";
            var left = SingTimeout;
            if (!names.Contains(current.Trim())) {
                do {
                    yield return null;
                    if (sing != null && sing.ActiveStateName != current) {
                        current = sing.ActiveStateName;
                        if (names.Contains(current.Trim())) break;
                    }

                    left -= Time.deltaTime;
                } while (left > 0f);
            }

            if (left > 0f) {
                Call(_host, "StopPulseRoutine");
                Send(_state with { WindUp = true });
                yield return Tint(_host, true);

                var body = _host.GetComponent<Rigidbody2D>();
                if (body != null) body.linearVelocity = Vector2.zero;
                Attack(attack);
                if (_state.WindUp) Send(_state with { WindUp = false });
                var time = 0f;
                while (time < attack.Duration && Field(_host, "activeAttack") as GameObject) {
                    time += Time.deltaTime;
                    yield return null;
                }

                SetField(_host, "activeAttack", null);
                SetForcedSing(false);
                SetStunBool(_host, false);
                yield return Tint(_host, false);
                Call(_host, "StartPulseRoutine");
            } else {
                SetForcedSing(false);
                SetStunBool(_host, false);
            }
        }
    }

    /// <summary>Scene host: aim at a player, switch the attack on here and tell the others.</summary>
    private void Attack(BlackThreadAttack attack) {
        var health = _host.GetComponent<HealthManager>();
        var spawned = Spawned(_host, attack);
        var hero = HeroController.instance;
        if (spawned == null || hero == null || health != null && health.isDead) return;

        // Gone out of reach during the wind-up: the game attacks all the same, towards the hero
        var victim = Victim(attack);
        var at = victim != null ? victim.transform : hero.transform;
        var target = victim != null && PlayerTargetRegistry.TryGetRemotePlayerInfo(victim, out var id, out _)
            ? id
            : SceneHostTarget;

        // As BlackThreadState.DoAttack does, with the chosen player for the hero
        spawned.SetActive(false);
        var transform = spawned.transform;
        transform.localScale = attack.Prefab.transform.localScale;
        var scale = transform.localScale;
        var lossy = transform.lossyScale;
        var centre = _host.transform.TransformPoint(Centre());
        if (lossy.x < 0f) scale.x *= -1f;
        if (at.position.x < centre.x) scale.x *= -1f;
        var angle = transform.localEulerAngles.z;
        if (attack.CounterRotate) {
            angle = -_host.transform.localEulerAngles.z;
            if (lossy.x < 0f && Mathf.Abs(Mathf.Abs(Mathf.DeltaAngle(angle, 0f)) - 90f) < 20f) angle += 180f;
        }

        var seed = Seeds.Next();
        Switch(_host, spawned, scale, angle, seed, target == SceneHostTarget ? null : target);
        Send(
            _state with {
                WindUp = false, Running = true, Cancelled = false, Sequence = (byte) (_state.Sequence + 1),
                ScaleX = scale.x, ScaleY = scale.y, Angle = angle, Seed = seed, Target = target,
                Attack = IndexOfChosen(_host)
            }
        );
    }

    private void SetForcedSing(bool value) =>
        typeof(BlackThreadState).GetProperty("IsInForcedSing", Members)?.GetSetMethod(true)?.Invoke(_host, [value]);

    #endregion

    #region Both sides

    private static IList<BlackThreadAttack> AttacksOf(BlackThreadState state) =>
        Field(state, "attacks") is BlackThreadAttack[] { Length: > 0 } own
            ? own
            : Effects.BlackThreadAttacksDefault ?? [];

    private static byte IndexOfChosen(BlackThreadState state) {
        var index = Field(state, "chosenAttack") is BlackThreadAttack chosen
            ? AttacksOf(state).IndexOf(chosen)
            : -1;
        return index is < 0 or >= NoAttack ? NoAttack : (byte) index;
    }

    private static BlackThreadAttack? Choose(BlackThreadState state, byte index) {
        var attacks = AttacksOf(state);
        if (index >= attacks.Count) return null;

        SetField(state, "chosenAttack", attacks[index]);
        SetField(state, "hasChosenAttack", true);
        return attacks[index];
    }

    /// <summary>The attack object that the game made below the enemy when it started.</summary>
    private static GameObject? Spawned(BlackThreadState state, BlackThreadAttack attack) =>
        Field(state, "spawnedAttackObjs") is Dictionary<BlackThreadAttack, GameObject> objects &&
        objects.TryGetValue(attack, out var found) && found
            ? found
            : null;

    private static void Switch(
        BlackThreadState state, GameObject attack, Vector3 scale, float angle, int seed, ushort? aimAt
    ) {
        var transform = attack.transform;
        var overridden = Field(state, "overrideCentreOffset") is true;
        if (Field(state, overridden ? "centreOffsetOverride" : "centreOffset") is Vector2 centre) {
            transform.localPosition = centre;
        }

        transform.localScale = scale;
        var euler = transform.localEulerAngles;
        euler.z = angle;
        transform.localEulerAngles = euler;
        SetField(state, "activeAttack", attack);
        // The same spread in every game, and what reads the hero's position reads the chosen player's
        SharedRolls.SeedRoom(attack, seed, aimAt);
        attack.SetActive(true);
    }

    private static void SetStunBool(BlackThreadState state, bool value) {
        if (Field(state, "stunControlAttackBool") is FsmBool abyss) abyss.Value = value;
    }

    private static IEnumerator Tint(BlackThreadState state, bool toBlack) {
        if (Field(state, "tk2dSprites") is not tk2dSprite[] sprites ||
            Field(state, "initialColors") is not Color[] colors) yield break;

        var duration = Effects.BlackThreadEnemyAttackTintDuration;
        var curve = Effects.BlackThreadEnemyAttackTintCurve;
        var starts = sprites.Select(s => s ? s.color : Color.white).ToArray();
        for (var elapsed = 0f; elapsed <= duration; elapsed += Time.deltaTime) {
            var amount = curve.Evaluate(elapsed / duration);
            for (var i = 0; i < sprites.Length; i++) {
                if (!sprites[i]) continue;

                sprites[i].color = toBlack
                    ? Color.Lerp(starts[i], Color.black, amount)
                    : Color.Lerp(Color.black, colors[i], amount);
            }

            yield return null;
        }
    }

    #endregion

    #region Scene client

    /// <inheritdoc />
    public override void Update(EntityNetworkData data, bool alreadyInSceneUpdate) {
        var packet = data.Packet;
        var state = new Snapshot(
            packet.ReadBool(), packet.ReadByte(), packet.ReadBool(), packet.ReadBool(), packet.ReadBool(),
            packet.ReadBool(), packet.ReadBool(), packet.ReadByte(), packet.ReadFloat(), packet.ReadFloat(),
            packet.ReadFloat(), packet.ReadInt(), packet.ReadUShort()
        );
        var previous = _state;
        _state = state;
        _received = true;

        if (!IsControlled || _client == null) return;

        Log("black_thread_received", previous, state);
        _client.OnStart();

        if (!state.Threaded) {
            if (_client.IsBlackThreaded) _client.ResetThreaded();
            return;
        }

        SetField(_client, "isThreaded", true);
        var attack = Choose(_client, state.Attack);
        SetStunBool(_client, state.WindUp || state.Running);

        // A copy that is off shows the present state when it comes on: OnEnable restarts its effects
        var shown = _client.isActiveAndEnabled;
        if (state.Visible && !_client.IsVisiblyThreaded && shown) {
            Call(_client, "SetVisiblyThreaded");
            if (state.Turned && !alreadyInSceneUpdate) _client.StartCoroutine(Turn());
            else Call(_client, "SetBlackThreadAmount", 1f);
        }

        if (!shown || attack == null) return;

        var spawned = Spawned(_client, attack);
        if (state.WindUp && !previous.WindUp) {
            Call(_client, "StopPulseRoutine");
            StartTint(true);
        }

        if (state.Running && (state.Sequence != previous.Sequence || !previous.Running)) {
            if (spawned == null) {
                // The game only makes the attack objects in a save of act 3
                TestEventLog.Log("black_thread_skipped", ("ssmpId", EntityId), ("reason", "no_attack_object"));
                return;
            }

            var hero = HeroController.instance;
            var aimAt = state.Target == SceneHostTarget ? data.SenderId : state.Target;
            spawned.SetActive(false);
            if (hero != null) {
                Switch(_client, spawned, new Vector3(state.ScaleX, state.ScaleY, attack.Prefab.transform.localScale.z),
                    state.Angle, state.Seed, aimAt);
            }
        } else if (!state.Running && (previous.Running || previous.WindUp && !state.WindUp)) {
            if (state.Cancelled && spawned != null) spawned.SetActive(false);
            SetField(_client, "activeAttack", null);
            StartTint(false);
        }
    }

    private void StartTint(bool toBlack) {
        if (_tint != null) _client.StopCoroutine(_tint);
        _tint = _client.StartCoroutine(TintThenPulse(toBlack));
    }

    private IEnumerator TintThenPulse(bool toBlack) {
        yield return Tint(_client, toBlack);
        if (!toBlack) Call(_client, "StartPulseRoutine");
    }

    /// <summary>The start effect and the fade of an enemy that turns, as BecomeThreadedRoutine has them.</summary>
    private IEnumerator Turn() {
        var effect = Effects.BlackThreadEnemyStartEffect;
        if (effect) {
            var overridden = Field(_client, "overrideCentreOffset") is true;
            var centre = Field(_client, overridden ? "centreOffsetOverride" : "centreOffset") is Vector2 offset
                ? offset
                : Vector2.zero;
            effect.Spawn(_client.transform, (Vector3) centre);
        }

        yield return new WaitForSeconds(0.4f);
        for (var elapsed = 0f; elapsed < 0.3f; elapsed += Time.deltaTime) {
            Call(_client, "SetBlackThreadAmount", elapsed / 0.3f);
            yield return null;
        }

        Call(_client, "SetBlackThreadAmount", 1f);
    }

    #endregion

    /// <inheritdoc />
    public override void Destroy() {
        if (_host != null) Modes.Remove(_host);
        if (_client != null) Modes.Remove(_client);
    }
}
