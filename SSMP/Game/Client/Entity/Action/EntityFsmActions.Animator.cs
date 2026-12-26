// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections;
using System.Linq;
using HutongGames.PlayMaker.Actions;
using SSMP.Networking.Packet.Data;
using SSMP.Util;
using UnityEngine;

// ReSharper disable UnusedMember.Local
// ReSharper disable UnusedParameter.Local

namespace SSMP.Game.Client.Entity.Action;

internal static partial class EntityFsmActions {
    /// <summary>
    /// Seconds a replayed animation waits for its object to be switched on.
    /// </summary>
    private const float AnimatorActiveWait = 1f;

    #region AnimatorPlay

    // The water of the Blueblood Whale's emerge: the clip switches its particles on
    private static bool GetNetworkDataFromAction(EntityNetworkData data, AnimatorPlay action) {
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target == null || target.GetComponent<Animator>() == null || action.stateName.Value is not { } state) {
            return false;
        }

        // The state name can be a variable that the copy never got
        data.Packet.Write(state);
        return true;
    }

    private static void ApplyNetworkDataFromAction(EntityNetworkData? data, AnimatorPlay action) {
        if (data == null) {
            return;
        }

        var state = data.Packet.ReadString();
        var target = action.Fsm.GetOwnerDefaultTarget(action.gameObject);
        if (target == null || !target.TryGetComponent<Animator>(out var animator)) {
            return;
        }

        var layer = action.layer.IsNone ? -1 : action.layer.Value;
        var time = action.normalizedTime.IsNone ? float.NegativeInfinity : action.normalizedTime.Value;

        // The same state may switch the object on a moment later (and off before that, to restart it)
        var delayed = action.State?.Actions.OfType<ActivateGameObjectDelay>().FirstOrDefault(a =>
            a.Enabled && a.activate.Value && action.Fsm.GetOwnerDefaultTarget(a.gameObject) == target
        );

        if (delayed == null && target.activeInHierarchy) {
            Play();
            return;
        }

        MonoBehaviourUtil.Instance.StartCoroutine(PlayWhenActive(delayed?.delay.Value));
        return;

        IEnumerator PlayWhenActive(float? delay) {
            // A disabled animator forgets what it was told to play
            if (delay is { } seconds) {
                yield return new WaitForSeconds(seconds);
                if (target != null) target.SetActive(true);
            }

            var end = Time.time + AnimatorActiveWait;
            while (target != null && !target.activeInHierarchy && Time.time < end) {
                yield return null;
            }

            if (target != null && target.activeInHierarchy) Play();
        }

        void Play() {
            animator.Play(state, layer, time);
            LogAttackObject(action, target);
        }
    }

    #endregion
}
