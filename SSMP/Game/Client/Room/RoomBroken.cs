using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Lamps, grass and other things of the room that were broken during a fight, for a player who enters it. Only what the
/// room forgets on the next visit: what a save remembers (walls, loot) is synced or personal elsewhere and never
/// touched. It is shown as broken without sound, pieces or drops.
/// </summary>
internal static class RoomBroken {
    /// <summary>The first part of an answer about one broken thing.</summary>
    public const string Type = "broken";

    /// <summary>Most things that are said; more than that is scenery nobody compares.</summary>
    private const int MaxSaid = 64;

    /// <summary>Scene host: the answers for what is broken now.</summary>
    public static IEnumerable<string> Answers() {
        var breakables = Object.FindObjectsByType<Breakable>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                               .Where(b => b.isBroken && Forgotten(b)).Cast<Component>();
        var grass = Object.FindObjectsByType<GrassCut>(FindObjectsInactive.Include, FindObjectsSortMode.None)
                          .Where(g => g.isCut && Forgotten(g)).Cast<Component>();

        return breakables.Concat(grass).Take(MaxSaid).Select(c => $"{Type}|{RoomSync.PathOf(c.transform)}");
    }

    /// <returns>What was done, empty if it already was so.</returns>
    public static string Apply(string[] parts) {
        var target = RoomSync.FindByPath<Transform>(parts[1]);
        if (target == null) return "missing";

        var done = "";
        var breakable = target!.GetComponent<Breakable>();
        if (breakable != null && !breakable!.isBroken && Forgotten(breakable)) {
            breakable.SetAlreadyBroken();
            breakable.isBroken = true;
            done = "broken";
        }

        var grass = target.GetComponent<GrassCut>();
        if (grass != null && !grass!.isCut && Forgotten(grass)) {
            Cut(grass);
            done = "broken";
        }

        return done;
    }

    private static bool Forgotten(Breakable breakable) =>
        !breakable.persistent && !breakable.silkDropsPersistent && !breakable.hitEventReciever &&
        IsOfRoom(breakable);

    private static bool Forgotten(GrassCut grass) => !grass.persistent && IsOfRoom(grass);

    /// <summary>Placed in the scene, so that the other player has it too, and not a part of an enemy.</summary>
    private static bool IsOfRoom(Component component) {
        if (component.gameObject.scene.name == "DontDestroyOnLoad" ||
            component.transform.root.name.EndsWith("(Clone)", StringComparison.Ordinal)) return false;

        for (var t = component.transform; t != null; t = t.parent) {
            if (t.GetComponent<HealthManager>() || RegisterRelay.IsSyncedEntity?.Invoke(t.gameObject) == true) {
                return false;
            }
        }

        return true;
    }

    /// <summary>The look that <see cref="GrassCut.Cut"/> leaves behind, without its effects.</summary>
    private static void Cut(GrassCut grass) {
        foreach (var renderer in grass.disable.Where(r => r)) renderer.enabled = false;
        foreach (var renderer in grass.enable.Where(r => r)) renderer.enabled = true;
        foreach (var collider in grass.disableColliders.Where(c => c)) collider.enabled = false;
        foreach (var collider in grass.enableColliders.Where(c => c)) collider.enabled = true;
        foreach (var gameObject in grass.enableGameObjects.Where(o => o)) gameObject.SetActive(true);
        grass.isCut = true;
    }
}
