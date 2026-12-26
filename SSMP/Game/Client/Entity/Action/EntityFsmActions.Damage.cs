// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using HutongGames.PlayMaker;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local

namespace SSMP.Game.Client.Entity.Action;

/// <summary>
/// Actions that switch the damage of an object on or off, or set its amount. An FSM does that to an attack object just
/// before it shows it, often one that it found in the same state (Trobbio's last flash is harmless that way). They are
/// sent in the order of the state, so the copy has the switch before the activation: the damage component sync comes
/// with a later update, and until then the copy hurts (or misses) although the original does not.
/// </summary>
internal static partial class EntityFsmActions {
    private static bool WriteDamageSwitch(FsmStateAction action, FsmOwnerDefault ownerDefault) {
        var target = action.Fsm.GetOwnerDefaultTarget(ownerDefault);
        return target != null && target.GetComponent<DamageHero>() != null;
    }

    private static void ApplyDamageSwitch(
        FsmStateAction action, FsmOwnerDefault ownerDefault, string value, System.Action<DamageHero> set
    ) {
        var target = action.Fsm.GetOwnerDefaultTarget(ownerDefault);
        var damageHero = target == null ? null : target.GetComponent<DamageHero>();
        if (damageHero != null) set(damageHero);

        // An empty target is logged too: the copy did not find what the original did
        TestEventLog.Log(
            "entity_damage_switch_replayed",
            ("action", action.GetType().Name), ("state", action.State?.Name),
            ("object", action.Fsm.GameObject != null ? action.Fsm.GameObject.name : null),
            ("target", damageHero != null ? damageHero.name : null), ("value", value)
        );
    }

    #region SetDamageHero

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetDamageHero action) {
        if (!WriteDamageSwitch(action, action.Target)) return false;

        data.Packet.Write(action.Enabled.Value);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetDamageHero action) {
        // No data while initialising a client copy: the damage component sync has the current values
        if (data == null) return;

        var enabled = data.Packet.ReadBool();
        ApplyDamageSwitch(action, action.Target, enabled.ToString(), damageHero => damageHero.enabled = enabled);
    }

    #endregion

    #region SetDamageHeroAndRecord

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetDamageHeroAndRecord action) {
        if (!WriteDamageSwitch(action, action.Target)) return false;

        data.Packet.Write(action.Enabled.Value);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetDamageHeroAndRecord action) {
        if (data == null) return;

        var enabled = data.Packet.ReadBool();
        ApplyDamageSwitch(
            action, action.Target, enabled.ToString(), damageHero => DamageHero.ToggleDamaged(damageHero, enabled)
        );
    }

    #endregion

    #region SetDamageHeroAmount

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetDamageHeroAmount action) {
        if (action.damageDealt.IsNone || !WriteDamageSwitch(action, action.target)) return false;

        data.Packet.Write(action.damageDealt.Value);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetDamageHeroAmount action) {
        if (data == null) return;

        var amount = data.Packet.ReadInt();
        ApplyDamageSwitch(action, action.target, amount.ToString(), damageHero => damageHero.damageDealt = amount);
    }

    #endregion

    #region SetDamageHeroDelay

    private static bool GetNetworkDataFromAction(EntityNetworkData data, SetDamageHeroDelay action) {
        if (!WriteDamageSwitch(action, action.Target)) return false;

        data.Packet.Write(action.Enabled.Value);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, SetDamageHeroDelay action) {
        if (data == null) return;

        var enabled = data.Packet.ReadBool();
        var delay = action.delay.Value;
        // Leaving the state before the time is up cancels it, as in the game
        new ActionInState {
            Fsm = action.Fsm,
            StateName = action.State.Name,
            Coroutine = MonoBehaviourUtil.Instance.StartCoroutine(Run())
        }.Register();

        IEnumerator Run() {
            if (delay > 0f) yield return new WaitForSeconds(delay);
            ApplyDamageSwitch(action, action.Target, enabled.ToString(), damageHero => damageHero.enabled = enabled);
        }
    }

    #endregion
}
