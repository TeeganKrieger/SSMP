// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Reflection;
using UnityEngine;

namespace SSMP.Game.Client.Room;

/// <summary>
/// The little birds that fly off when a player comes near. Whoever startles one, it flies for everybody. Which of them
/// sit there is rolled when the room loads, the same way for all (see SceneSeeds).
/// </summary>
internal static class BirdRoom {
    /// <summary>The first part of the pulse.</summary>
    public const string PulseType = "bird";

    /// <summary>The local player startles a bird from at most this far.</summary>
    private const float StartleDistance = 15f;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string CloneSuffix = "(Clone)";

    public static bool IsFleeing(FlockFlyer bird) =>
        typeof(FlockFlyer).GetField("isFleeing", Members)?.GetValue(bird) is true;

    public static bool IsStartledHere(FlockFlyer bird) =>
        HeroController.instance &&
        Vector2.Distance(bird.transform.position, HeroController.instance.transform.position) < StartleDistance;

    /// <summary>The path all games know the bird by: a puppet of the scene host's bird is a clone of it.</summary>
    public static string PathOf(FlockFlyer bird) {
        var path = RoomSync.PathOf(bird.transform);
        return path.EndsWith(CloneSuffix, StringComparison.Ordinal) ? path[..^CloneSuffix.Length] : path;
    }

    /// <returns>Whether the bird flies off here now.</returns>
    public static bool Play(string path) {
        var bird = RoomSync.FindByPath<FlockFlyer>(path);
        if (!bird || !bird!.isActiveAndEnabled) bird = RoomSync.FindByPath<FlockFlyer>(path + CloneSuffix);
        if (!bird || !bird!.isActiveAndEnabled || IsFleeing(bird)) return false;

        typeof(FlockFlyer).GetMethod("Flee", Members)?.Invoke(bird, null);
        return true;
    }
}
