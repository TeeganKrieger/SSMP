// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Reflection;
using HutongGames.PlayMaker.Actions;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Entity;

/// <summary>
/// Some bosses are immune to nail attacks unless the hero stands inside a range of the boss (Skull Tyrant: FSM
/// 'Protect From Below' with the range 'Can Nail Attack Range'). The FSMs of a client copy don't run, so the copy kept
/// the value it was copied with and could swallow every nail hit of the player. This does the check of that FSM for
/// the local player, whose hits are the ones the copy takes.
/// </summary>
internal class NailImmunityRange {
    private const string ImmunityMethod = "SetImmuneToNailAttacks";

    private static readonly FieldInfo? HeroInRangeField =
        typeof(AlertRange).GetField("isHeroInRange", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

    private readonly string _rangeName;
    private readonly HealthManager _clientHealth;
    private AlertRange? _range;
    private bool _searched;
    private bool? _lastImmune;

    private NailImmunityRange(string rangeName, HealthManager clientHealth) {
        _rangeName = rangeName;
        _clientHealth = clientHealth;
    }

    /// <summary>
    /// Create the check if an FSM of the host object (whose actions are loaded, unlike those of an inactive copy)
    /// controls the immunity with a range, or null if the entity has no such FSM.
    /// </summary>
    public static NailImmunityRange? Create(GameObject? host, HealthManager? clientHealth) {
        if (host == null || clientHealth == null || HeroInRangeField == null) {
            return null;
        }

        foreach (var fsm in host.GetComponents<PlayMakerFSM>()) {
            var states = fsm.Fsm?.States;
            if (states == null) {
                continue;
            }

            foreach (var state in states) {
                var setsImmunity = false;
                string? rangeName = null;
                foreach (var action in state.Actions ?? []) {
                    if (action is SendMessage message && message.functionCall?.FunctionName == ImmunityMethod) {
                        setsImmunity = true;
                    } else if (action is CheckAlertRangeByName check) {
                        rangeName = check.alertRangeName;
                    }
                }

                if (setsImmunity && !string.IsNullOrEmpty(rangeName)) {
                    return new NailImmunityRange(rangeName!, clientHealth);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Update the immunity of the client copy for the position of the local player. Without a usable range the copy is
    /// not immune: a hit that should have been blocked is better than a boss that can't be damaged.
    /// </summary>
    public void Update() {
        if (_clientHealth == null || !_clientHealth.gameObject.activeInHierarchy) {
            return;
        }

        if (!_searched) {
            _searched = true;
            _range = AlertRange.Find(_clientHealth.gameObject, _rangeName);
        }

        // The field and not IsHeroInRange(), which also counts other players
        var immune = _range != null && _range.isActiveAndEnabled && !(bool) HeroInRangeField!.GetValue(_range);
        _clientHealth.SetImmuneToNailAttacks(immune);

        if (_lastImmune != immune) {
            _lastImmune = immune;
            TestEventLog.Log(
                "client_nail_immunity",
                ("object", _clientHealth.name), ("immune", immune), ("range", _rangeName), ("rangeFound", _range != null)
            );
        }
    }
}
