// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Reflection;
using System.Text;
using MonoMod.RuntimeDetour;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Animation.Effects.Tools;

/// <summary>
/// The Silk Snare where it really is. The tool only tells that it was used; the game that used it reports the place
/// once its own snare stands.
/// </summary>
internal class SnarePlaced : AnimationEffect {
    /// <summary>
    /// Bytes of the two coordinates in front of the prefab name.
    /// </summary>
    private const int HeaderLength = 8;

    /// <summary>
    /// Hook on the snare being enabled.
    /// </summary>
    private static Hook? _enableHook;

    /// <summary>
    /// Called with the effect info of a snare of the own hero.
    /// </summary>
    private static Action<byte[]>? _onPlaced;

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo is not { Length: > HeaderLength }) return;

        var position = new Vector3(BitConverter.ToSingle(effectInfo, 0), BitConverter.ToSingle(effectInfo, 4));
        var name = Encoding.UTF8.GetString(effectInfo, HeaderLength, effectInfo.Length - HeaderLength);
        var placed = FsmToolReplica.PlaceSnare(playerObject, name, position);

        TestEventLog.Log(
            "remote_snare", ("name", name), ("x", position.x), ("y", position.y), ("placed", placed));
    }

    /// <summary>
    /// Start reporting the snares of the own hero.
    /// </summary>
    /// <param name="onPlaced">Sends the effect info to the others.</param>
    public static void Hook(Action<byte[]> onPlaced) {
        _onPlaced = onPlaced;
        _enableHook ??= new Hook(
            typeof(SilkSnare).GetMethod("OnEnable", BindingFlags.Instance | BindingFlags.Public |
                                                    BindingFlags.NonPublic)!,
            OnSnareEnable
        );
    }

    /// <summary>
    /// Stop reporting snares.
    /// </summary>
    public static void Unhook() {
        _enableHook?.Dispose();
        _enableHook = null;
        _onPlaced = null;
    }

    private static void OnSnareEnable(Action<SilkSnare> orig, SilkSnare self) {
        orig(self);
        MonoBehaviourUtil.Instance.StartCoroutine(Report(self));
    }

    private static IEnumerator Report(SilkSnare snare) {
        // Copies for other players and objects only created for the pool are renamed or disabled within this frame
        yield return null;

        if (!snare || !snare.gameObject.activeInHierarchy || snare.name.StartsWith("REMOTE ")) yield break;

        var position = snare.transform.position;
        var name = snare.name.Replace("(Clone)", "").Trim();
        var info = new byte[HeaderLength + Encoding.UTF8.GetByteCount(name)];
        BitConverter.GetBytes(position.x).CopyTo(info, 0);
        BitConverter.GetBytes(position.y).CopyTo(info, 4);
        Encoding.UTF8.GetBytes(name, 0, name.Length, info, HeaderLength);

        TestEventLog.Log("snare_placed", ("name", name), ("x", position.x), ("y", position.y));
        _onPlaced?.Invoke(info);
    }
}
