// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Linq;
using System.Reflection;
using HutongGames.PlayMaker.Actions;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client.BossDeath;
using SSMP.Game.Client.Entity;
using SSMP.Hooks;
using SSMP.Util;
using UnityEngine;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Shakra's duel (Greymoor_08). The fight runs on the scene host's Shakra; every player talks to their own copy, whose
/// <c>Dialogue</c> FSM keeps running (see <c>Entity.KeepsOwnFsm</c>). The scene host says whether she is
/// away, can be talked to or fights, and each copy's talk is put there. A player who says yes asks the scene host to
/// start. There is nothing to win but the talk after it, so no progress is given to anybody.
/// </summary>
internal class ShakraDuelSync {
    public const string PulseType = "shakra";

    private const string Fsm = "Dialogue";
    private const string Battle = "Start Battle";
    private const string Quest = "Shakra Final Quest";
    private const float Interval = 0.2f;
    private const float ResendSeconds = 2f;

    /// <summary>How long a request to fight waits for the other side.</summary>
    private const float AskSeconds = 10f;

    private enum Phase {
        Unknown,
        Away,
        Ready,
        Fight
    }

    /// <summary>States of the talk in which the player is held by it.</summary>
    private static readonly string[] Talking = [
        "Idle To Talk", "Convo Check", "Meet", "Reoffer", "Ask", "Respawned", "Shakra Defeated", "Decline", "Accept",
        "End Dialogue", "End Dialogue 2"
    ];

    private static readonly string[] NotThere = [
        "Init", "Start Away", "Mapper Call", "Mapper Call Test", "Test Scene?", "Away"
    ];

    private readonly EntityManager _entityManager;
    private readonly Func<bool> _othersInScene;
    private readonly Action<string> _send;
    private Hook? _leaveHook;

    private float _nextTick;
    private string _scene = "";
    private Phase _phase = Phase.Unknown;
    private bool _defeated;
    private float _sentAt;
    /// <summary>This player is in the running fight.</summary>
    private bool _joined;
    private float _askedAt = -1f;

    /// <summary>When this player's copy of the talk left the running fight by itself, or -1.</summary>
    private float _leftAt = -1f;
    private const float LeftSeconds = 3f;

    /// <summary>The copy is still in the fight that is over: no new yes.</summary>
    private bool _leftover;
    /// <summary>Scene host: until when another player's yes waits for her, or -1.</summary>
    private float _requestedUntil = -1f;
    private bool _wasHost;
    private bool _restore;
    private PlayMakerFSM? _pole;
    /// <summary>The talk prompt on this player's Shakra was switched off for the duel.</summary>
    private bool _promptOff;

    public ShakraDuelSync(EntityManager entityManager, Func<bool> othersInScene, Action<string> send) {
        _entityManager = entityManager;
        _othersInScene = othersInScene;
        _send = send;
    }

    private delegate void LeaveOrig(global::GameManager self, string seenBool);

    public void RegisterHooks() {
        EventHooks.SparesDeath.Add(SparesDeath);
        DuelLossSync.Running["Greymoor_08"] = () => _phase == Phase.Fight;
        try {
            _leaveHook = new Hook(
                typeof(global::GameManager).GetMethod(
                    "MapperLeavePreviousLocations", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic
                ),
                new Action<LeaveOrig, global::GameManager, string>(OnLeavePreviousLocations)
            );
        } catch (Exception e) {
            Logger.Warn($"Could not hook Shakra leaving her places: {e.Message}");
        }
    }

    public void DeregisterHooks() {
        EventHooks.SparesDeath.Remove(SparesDeath);
        DuelLossSync.Running.Remove("Greymoor_08");
        _leaveHook?.Dispose();
        _leaveHook = null;
        Clear();
    }

    public void Clear() {
        _phase = Phase.Unknown;
        _defeated = false;
        _joined = false;
        _askedAt = -1f;
        _leftAt = -1f;
        _leftover = false;
        _requestedUntil = -1f;
        _wasHost = false;
        _restore = false;
        _pole = null;
        _promptOff = false;
    }

    private static bool HasQuest => QuestManager.GetQuest(Quest) is { IsCompleted: true };

    /// <summary>
    /// Calling her moves her away from the places she was in. Not for a player who is only here because of another's
    /// quest: they would lose her there.
    /// </summary>
    private void OnLeavePreviousLocations(LeaveOrig orig, global::GameManager self, string seenBool) {
        if (SceneUtil.GetCurrentSceneName() == "Greymoor_08" && !HasQuest) return;

        orig(self, seenBool);
    }

    public void OnPulse(string[] parts) {
        if (parts.Length < 3) return;

        if (parts[1] == "ask") {
            if (IsHost) _requestedUntil = Time.unscaledTime + AskSeconds;
            return;
        }

        if (parts[1] != "phase" || IsHost || !Enum.TryParse(parts[2], out Phase phase)) return;

        _phase = phase;
        _defeated = parts.Length > 3 && parts[3] == "1";
    }

    private bool IsHost => _entityManager.IsSceneRoleDetermined && _entityManager.IsSceneHost;

    public void Update() {
        if (Time.unscaledTime < _nextTick) return;
        _nextTick = Time.unscaledTime + Interval;

        var scene = SceneUtil.GetCurrentSceneName();
        if (scene != _scene) {
            _scene = scene;
            Clear();
        }

        if (scene != "Greymoor_08" || !_entityManager.IsSceneRoleDetermined) return;

        var shakra = _entityManager.ActiveEntities.FirstOrDefault(e => e.Type == EntityType.MapperSparNPC);
        if (shakra == null) return;

        try {
            KeepOwnProgress();

            var mine = IsHost ? shakra.Object.Host : shakra.Object.Client;
            var talk = mine ? Find(mine!, Fsm) : null;
            if (talk == null || !talk.isActiveAndEnabled || string.IsNullOrEmpty(talk.ActiveStateName)) return;

            if (IsHost) Host(mine!, talk);
            else Other(talk);

            KeepPromptOff(mine!, talk);
        } catch (Exception e) {
            Logger.Warn($"Could not handle Shakra's duel: {e.Message}");
        }
    }

    private static PlayMakerFSM? Find(GameObject obj, string name) =>
        obj.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == name);

    /// <summary>The call pole also notes where she was called from, which is not for a player without the quest.</summary>
    private void KeepOwnProgress() {
        if (HasQuest) return;

        if (!_pole) {
            _pole = Object.FindObjectsByType<PlayMakerFSM>(FindObjectsSortMode.None)
                          .FirstOrDefault(f => f.name == "Mapper Call Pole" && f.FsmName == "Control");
        }

        var keep = _pole ? _pole!.FsmVariables.FindFsmBool("z_Do Not Set Location") : null;
        if (keep != null) keep.Value = true;
    }

    private void Host(GameObject shakra, PlayMakerFSM talk) {
        if (!_wasHost) {
            _wasHost = true;
            // Promoted: the original takes over where the copy was
            _restore = _phase is Phase.Fight or Phase.Ready;
            _joined = _phase == Phase.Fight;
        }

        if (_restore) {
            _restore = false;
            var state = _phase == Phase.Fight ? Battle : "Idle";
            if (talk.ActiveStateName != state) talk.SetState(state);
            TestEventLog.Log("shakra_restored", ("state", state));
        }

        var now = talk.ActiveStateName;
        var phase = now == Battle ? Phase.Fight : NotThere.Contains(now) ? Phase.Away : Phase.Ready;

        if (_requestedUntil >= 0f) {
            var attack = Find(shakra, "Attack Enemies");
            if (phase == Phase.Fight) {
                _requestedUntil = -1f;
            } else if (Time.unscaledTime > _requestedUntil) {
                _requestedUntil = -1f;
                TestEventLog.Log("shakra_refused", ("talk", now), ("attack", attack?.ActiveStateName ?? ""));
            } else if (phase == Phase.Ready && attack != null && attack.ActiveStateName == "Idle") {
                _requestedUntil = -1f;
                if (Talking.Contains(now)) EndTalk(talk);
                talk.SetState(Battle);
                phase = Phase.Fight;
                TestEventLog.Log("shakra_started", ("by", "other_player"));
            }
        }

        if (phase == Phase.Fight && _phase != Phase.Fight) NonLethal(talk);

        var defeated = talk.FsmVariables.FindFsmBool("Shakra Defeated")?.Value == true || _defeated;
        var changed = phase != _phase || defeated != _defeated;
        _phase = phase;
        _defeated = defeated;
        if (_othersInScene() && (changed || Time.unscaledTime - _sentAt > ResendSeconds)) {
            _sentAt = Time.unscaledTime;
            _send($"{PulseType}|phase|{phase}|{(defeated ? "1" : "0")}");
            if (changed) TestEventLog.Log("shakra_phase", ("phase", phase.ToString()), ("defeated", defeated));
        }
    }

    /// <summary>Put this player's copy of the talk where the scene host's Shakra is.</summary>
    private void Other(PlayMakerFSM talk) {
        _wasHost = false;
        if (_phase == Phase.Unknown) return;

        if (_defeated && talk.FsmVariables.FindFsmBool("Shakra Defeated") is { } won) won.Value = true;

        var now = talk.ActiveStateName;
        if (_askedAt >= 0f && (_phase == Phase.Fight || Time.unscaledTime - _askedAt > AskSeconds)) {
            if (_phase != Phase.Fight) {
                // Not answered: let go
                EndFight();
                TestEventLog.Log("shakra_unanswered", ("state", now));
            }

            _askedAt = -1f;
        }

        if (now != Battle) _leftover = false;

        if (_phase == Phase.Fight) {
            _leftover = false;
            if (!_joined) {
                _joined = true;
                NonLethal(talk);
            }

            // Their own yes is about to get there
            if (now == Battle || now is "Accept" or "End Dialogue 2") {
                if (now == Battle) _leftAt = 0f;
                return;
            }

            // It was in the fight and is out of it: the end has come here first, the scene host's word is on its way
            if (_leftAt >= 0f) {
                if (_leftAt == 0f) _leftAt = Time.unscaledTime;
                if (Time.unscaledTime - _leftAt < LeftSeconds) return;
            }

            _leftAt = -1f;

            if (Talking.Contains(now)) EndTalk(talk);
            talk.SetState(Battle);
            TestEventLog.Log("shakra_joined", ("from", now));
            return;
        }

        _leftAt = -1f;
        if (now == Battle) {
            if (_joined) {
                // The fight is over: the call pole is freed as after a fight
                EndFight();
                _joined = false;
                _leftover = true;
            } else if (_leftover) {
                // Did not hear the end
                talk.SetState(_phase == Phase.Away ? "Away" : "Idle");
                TestEventLog.Log("shakra_leftover", ("phase", _phase.ToString()));
            } else if (_phase == Phase.Ready && _askedAt < 0f) {
                _askedAt = Time.unscaledTime;
                _send($"{PulseType}|ask|");
                TestEventLog.Log("shakra_asked");
            }

            return;
        }

        _joined = false;
        if (_phase == Phase.Ready && NotThere.Contains(now) && now != "Init") {
            talk.SetState("Idle");
        } else if (_phase == Phase.Away && !NotThere.Contains(now)) {
            if (Talking.Contains(now)) EndTalk(talk);
            talk.SetState("Away");
        }
    }

    /// <summary>
    /// No talk prompt on her while the duel runs, for anybody: the talk switches it off as it ends in a yes, which a
    /// Shakra that was put into the fight never ran.
    /// </summary>
    private void KeepPromptOff(GameObject shakra, PlayMakerFSM talk) {
        var prompt = shakra.GetComponent<InteractableBase>();
        if (!prompt) return;

        if (_phase == Phase.Fight) {
            if (prompt.IsDisabled) return;

            prompt.Deactivate(false);
            _promptOff = true;
            TestEventLog.Log("shakra_prompt_off", ("state", talk.ActiveStateName));
        } else if (_promptOff && talk.ActiveStateName == "Idle") {
            // Idle switches it on as it is entered; this is for one that was in it all along
            prompt.Activate();
            _promptOff = false;
        }
    }

    /// <summary>
    /// Her duel does not kill, whatever dealt the last hit: only her own hits say so, and anything else in the room
    /// would cost the rosaries. The same as in Garmond's duel.
    /// </summary>
    private bool SparesDeath() {
        try {
            if (_phase != Phase.Fight || SceneUtil.GetCurrentSceneName() != "Greymoor_08") return false;

            // Where to wake up, which the game forgets with every death
            var shakra = _entityManager.ActiveEntities.FirstOrDefault(e => e.Type == EntityType.MapperSparNPC);
            var mine = IsHost ? shakra?.Object.Host : shakra?.Object.Client;
            if (mine != null && Find(mine, Fsm) is { } talk) NonLethal(talk);

            TestEventLog.Log("shakra_death_spared");
            DuelLossSync.Lose();
            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not check a death in Shakra's duel: {e.Message}");
            return false;
        }
    }

    private static void EndFight() => EventRegister.SendEvent("MAPPER SPAR END");

    /// <summary>Close this player's talk and give back control.</summary>
    private static void EndTalk(PlayMakerFSM talk) {
        var asking = talk.ActiveStateName == "Ask";
        IntroTalkSync.Close(talk.gameObject);
        if (asking) DialogueYesNoBox.ForceClose();
        IntroTalkSync.Release();
    }

    /// <summary>Losing the duel does not kill: what her own yes sets, for everybody who is in the room.</summary>
    private static void NonLethal(PlayMakerFSM talk) {
        var accept = talk.FsmStates.FirstOrDefault(s => s.Name == "Accept");
        foreach (var action in accept?.Actions.OfType<SetDeathRespawnNonLethal>() ?? []) {
            var gameManager = global::GameManager.instance;
            if (gameManager) {
                gameManager.SetNonlethalDeathRespawn(
                    action.respawnMarkerName.Value, action.respawnType.Value, action.respawnFacingRight.Value
                );
            }
        }
    }
}
