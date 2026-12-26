// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.Entity;
using SSMP.Ui;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Losing a duel that does not kill (Shakra, Garmond in the Library, Pinstress). Alone the room loads again and the
/// duellist can be asked anew. With others in the room the duel goes on, so who lost sits it out: not attacked, their
/// hits do not count, free to watch. Once everybody in the room sits out, the scene host ends it as a loss. Garmond's
/// talk does that by itself (<c>IntroTalkSync</c>); for the other two it is done here.
/// </summary>
internal class DuelLossSync {
    public const string PulseType = "duel";

    private const string ShakraScene = "Greymoor_08";
    private const string GarmondScene = "Library_09";
    private const string PinstressScene = "Peak_07";

    private const float Interval = 0.2f;
    private const float ResendSeconds = 1f;

    /// <summary>How long another player's word that they sit out is good for.</summary>
    private const float ValidSeconds = 3f;

    /// <summary>Everybody has to sit out for this long: a room being loaded anew takes a moment.</summary>
    private const float AllOutSeconds = 1.5f;

    /// <summary>A duel that does not run for this long is over (a takeover and a reload are shorter).</summary>
    private const float OverSeconds = 4f;

    /// <summary>The name of the duellist's object in each room.</summary>
    private static readonly Dictionary<string, string> Duellists = new() {
        { ShakraScene, "Mapper Spar NPC" },
        { GarmondScene, "Garmond Fighter" },
        { PinstressScene, "Pinstress Boss" }
    };

    /// <summary>Whether the duel of a room runs, by scene; told by whoever knows.</summary>
    public static readonly Dictionary<string, Func<bool>> Running = new();

    private static DuelLossSync? _current;

    private readonly EntityManager _entityManager;
    private readonly Func<int> _others;
    private readonly Func<string> _username;
    private readonly Action<string> _send;

    private readonly Dictionary<string, float> _outNames = new();
    private Hook? _damageHook;
    private Hook? _hitHook;

    private string _scene = "";
    private bool _out;
    private float _nextTick;
    private float _sentAt;
    private float _allOutSince = -1f;
    private float _stoppedSince = -1f;
    /// <summary>The most HP the duellist of Shakra's duel had while it ran: what she starts a duel with.</summary>
    private int _fullHp;

    public DuelLossSync(EntityManager entityManager, Func<int> others, Func<string> username, Action<string> send) {
        _entityManager = entityManager;
        _others = others;
        _username = username;
        _send = send;
    }

    private delegate IHitResponder.HitResponse HitOrig(HealthManager self, HitInstance hit);

    public void RegisterHooks() {
        _current = this;
        PlayerTargetRegistry.SittingOut = IsSittingOut;
        PlayerTargetRegistry.AnySittingOut = () => _out || _outNames.Count > 0;
        try {
            _damageHook = new Hook(
                typeof(HeroController).GetMethod(
                    nameof(HeroController.TakeDamage), [
                        typeof(GameObject), typeof(CollisionSide), typeof(int), typeof(HazardType),
                        typeof(DamagePropertyFlags), typeof(bool)
                    ]
                ),
                OnTakeDamage
            );
            _hitHook = new Hook(typeof(HealthManager).GetMethod(nameof(HealthManager.Hit)), OnHit);
        } catch (Exception e) {
            Logger.Error($"Could not hook the hits of a lost duel:\n{e}");
        }
    }

    public void DeregisterHooks() {
        _current = null;
        PlayerTargetRegistry.SittingOut = null;
        PlayerTargetRegistry.AnySittingOut = null;
        _damageHook?.Dispose();
        _hitHook?.Dispose();
        _damageHook = _hitHook = null;
        Clear();
    }

    public void Clear() {
        _out = false;
        _outNames.Clear();
        _allOutSince = _stoppedSince = -1f;
        _fullHp = 0;
    }

    /// <summary>This player has just lost the duel of this room (a death that does not kill).</summary>
    public static void Lose() => _current?.OnLose();

    private void OnLose() {
        var scene = SceneUtil.GetCurrentSceneName();
        // Alone the game's own loss stands
        if (_out || !Duellists.ContainsKey(scene) || _others() == 0) return;

        _scene = scene;
        _out = true;
        _sentAt = 0f;
        TestEventLog.Log("duel_sitting_out", ("scene", scene));
        UiManager.InternalChatBox.AddMessage(
            "You lost the duel. It goes on while somebody still fights: watch, or leave the room."
        );
    }

    private bool IsSittingOut(GameObject player) {
        var hero = HeroController.instance;
        if (hero != null && hero.gameObject == player) return _out;

        return PlayerTargetRegistry.TryGetRemotePlayerInfo(player, out _, out var name) &&
               _outNames.TryGetValue(name, out var said) && Time.unscaledTime - said < ValidSeconds;
    }

    private void OnTakeDamage(
        Action<HeroController, GameObject, CollisionSide, int, HazardType, DamagePropertyFlags, bool> orig,
        HeroController self, GameObject go, CollisionSide side, int amount, HazardType hazard,
        DamagePropertyFlags flags, bool playWoundAudio
    ) {
        if (_out && hazard is HazardType.ENEMY or HazardType.EXPLOSION && SceneUtil.GetCurrentSceneName() == _scene) {
            return;
        }

        orig(self, go, side, amount, hazard, flags, playWoundAudio);
    }

    private IHitResponder.HitResponse OnHit(HitOrig orig, HealthManager self, HitInstance hit) {
        if (_out && Duellists.TryGetValue(_scene, out var duellist) &&
            self.name.StartsWith(duellist, StringComparison.Ordinal) && GamePatcher.IsLocalHitSource(hit)) {
            return IHitResponder.Response.None;
        }

        return orig(self, hit);
    }

    public void OnPulse(string[] parts) {
        if (parts.Length < 3) return;

        if (parts[1] == "out") {
            _outNames[parts[2]] = Time.unscaledTime;
        } else if (parts[1] == "lost" && parts[2] == SceneUtil.GetCurrentSceneName()) {
            OnLost();
        }
    }

    public void Update() {
        if (Time.unscaledTime < _nextTick) return;
        _nextTick = Time.unscaledTime + Interval;

        var scene = SceneUtil.GetCurrentSceneName();
        if (scene != _scene) {
            _scene = scene;
            Clear();
        }

        if (!Duellists.ContainsKey(scene)) return;

        try {
            var running = Running.TryGetValue(scene, out var runs) && runs();
            if (running) {
                _stoppedSince = -1f;
                if (scene == ShakraScene) NoteFullHp();
            } else if (_stoppedSince < 0f) {
                _stoppedSince = Time.unscaledTime;
            } else if (Time.unscaledTime - _stoppedSince > OverSeconds) {
                _out = false;
                _outNames.Clear();
                _fullHp = 0;
            }

            var others = _others();
            if (_out && others > 0 && Time.unscaledTime - _sentAt >= ResendSeconds) {
                _sentAt = Time.unscaledTime;
                _send($"{PulseType}|out|{_username()}");
            }

            var said = _outNames.Values.Count(at => Time.unscaledTime - at < ValidSeconds);
            var allOut = running && _out && said >= others && scene != GarmondScene &&
                         _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost;
            if (!allOut) {
                _allOutSince = -1f;
            } else if (_allOutSince < 0f) {
                _allOutSince = Time.unscaledTime;
            } else if (Time.unscaledTime - _allOutSince >= AllOutSeconds) {
                _allOutSince = -1f;
                if (scene == ShakraScene ? EndShakra() : EndPinstress()) {
                    TestEventLog.Log("duel_lost_by_all", ("scene", scene), ("others", others));
                    if (others > 0) _send($"{PulseType}|lost|{scene}");
                    OnLost();
                }
            }
        } catch (Exception e) {
            Logger.Warn($"Could not follow a lost duel: {e.Message}");
            _nextTick = Time.unscaledTime + 5f;
        }
    }

    /// <summary>The duel is over as a loss: what each player's own copies have to hear.</summary>
    private void OnLost() {
        if (SceneUtil.GetCurrentSceneName() == ShakraScene) {
            // Her line for who comes again after losing
            var talk = ShakraFsm("Dialogue");
            if (_out && talk?.FsmVariables.FindFsmBool("Hero Respawned") is { } again) again.Value = true;
        } else if (SceneUtil.GetCurrentSceneName() == PinstressScene) {
            // Her talk waits for the end of the duel; the scene host's was told by her own script
            foreach (var npc in Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)) {
                if (npc.FsmName == "NPC Control" && npc.ActiveStateName == "Battle Start") {
                    npc.SendEvent("BATTLE CANCELLED");
                }
            }
        }

        _out = false;
        _outNames.Clear();
    }

    private PlayMakerFSM? ShakraFsm(string name) {
        var shakra = _entityManager.ActiveEntities.FirstOrDefault(e => e.Type == EntityType.MapperSparNPC);
        var mine = _entityManager.IsSceneHost ? shakra?.Object.Host : shakra?.Object.Client;
        return mine == null ? null : mine.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == name);
    }

    private void NoteFullHp() {
        var shakra = _entityManager.ActiveEntities.FirstOrDefault(e => e.Type == EntityType.MapperSparNPC);
        var mine = _entityManager.IsSceneHost ? shakra?.Object.Host : shakra?.Object.Client;
        if (mine != null && mine.GetComponent<HealthManager>() is { } health) _fullHp = Mathf.Max(_fullHp, health.hp);
    }

    /// <summary>
    /// The end that her script gives a duel the player walks out of: she leaves, the call pole is freed, and she comes
    /// back to be asked again, with full health as after the room was loaded anew.
    /// </summary>
    private bool EndShakra() {
        var attack = ShakraFsm("Attack Enemies");
        if (attack == null || attack.ActiveStateName == "End Battle" ||
            attack.ActiveStateName.StartsWith("Defeat", StringComparison.Ordinal)) return false;

        var health = attack.GetComponent<HealthManager>();
        if (health != null && _fullHp > health.hp) health.hp = _fullHp;
        var body = attack.GetComponent<Rigidbody2D>();
        if (body != null) body.linearVelocity = Vector2.zero;
        attack.SetState("End Battle");
        return true;
    }

    /// <summary>Her own way out of a duel nobody is there for: she leaves, heals and goes back to sleep.</summary>
    private static bool EndPinstress() {
        var control = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None).FirstOrDefault(
            f => f.FsmName == "Control" && f.name.StartsWith("Pinstress Boss", StringComparison.Ordinal)
        );
        if (control == null || control.ActiveStateName is "Init" or "Dormant") return false;

        control.SendEvent("RANGE OUT");
        return true;
    }
}
