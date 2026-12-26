// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Entity;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Room;

/// <summary>
/// Lamps, grass, poles and other things of the room that were broken, for a player who enters while somebody is in it:
/// as in the plain game they stay broken until the room is loaded anew. Only what the room forgets on the next visit:
/// what a save remembers (walls, loot) is synced or personal elsewhere and never touched, and what drops rosaries or
/// items stays whole, so that the entrant still gets their own. It is shown as broken without sound, pieces or drops.
/// </summary>
internal static class RoomBroken {
    /// <summary>The first part of an answer about one broken thing.</summary>
    public const string Type = "broken";

    /// <summary>Most things that are said; more than that is scenery nobody compares.</summary>
    private const int MaxSaid = 96;

    /// <summary>
    /// The grass that was cut in the loaded rooms. The game destroys a <see cref="GrassCut"/> once it has cut, so
    /// afterwards nothing tells that grass from grass that never had one.
    /// </summary>
    private static readonly HashSet<Transform> CutGrass = [];

    /// <summary>Note grass that is about to be cut.</summary>
    public static void Note(GrassCut grass) {
        if (grass && !grass.persistent && IsOfRoom(grass)) CutGrass.Add(grass.transform);
    }

    /// <summary>Forget the grass of rooms that are gone.</summary>
    public static void Forget() => CutGrass.RemoveWhere(t => !t);

    /// <summary>Scene host: the answers for what is broken now.</summary>
    public static IEnumerable<string> Answers() {
        // What one walks into or sees large first, grass last: there is the most of it
        var broken = Broken<Breakable>(b => b.isBroken && Forgotten(b))
            .Concat(Broken<BreakablePoleSimple>(p => p.activated && IsOfRoom(p)))
            .Concat(Broken<BreakablePole>(p => IsDown(p) && IsOfRoom(p)))
            .Concat(Broken<BreakableObject>(o => o.activated && IsOfRoom(o)))
            .Concat(Broken<BreakableInfectedVine>(v => v.activated && IsOfRoom(v)))
            .Concat(CutGrass.Where(t => t));

        return broken.Distinct().Take(MaxSaid).Select(t => $"{Type}|{RoomSync.PathOf(t)}");
    }

    private static IEnumerable<Transform> Broken<T>(Func<T, bool> isBroken) where T : Component =>
        Object.FindObjectsByType<T>(FindObjectsInactive.Include, FindObjectsSortMode.None)
              .Where(isBroken).Select(c => c.transform);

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
        if (grass != null && !grass!.isCut && !grass.persistent && IsOfRoom(grass)) {
            Cut(grass);
            // As the game leaves it, and to be said on should this player run the room next
            CutGrass.Add(target);
            Object.Destroy(grass);
            done = "broken";
        }

        var simple = target.GetComponent<BreakablePoleSimple>();
        if (simple != null && !simple!.activated && IsOfRoom(simple)) {
            Hide(target);
            // The top has flown off and lies somewhere: only what stays standing is shown
            if (simple.bottom) simple.bottom.SetActive(true);
            simple.activated = true;
            done = "broken";
        }

        var pole = target.GetComponent<BreakablePole>();
        if (pole != null && !IsDown(pole!) && pole!.spriteRenderer && IsOfRoom(pole)) {
            pole.spriteRenderer.sprite = pole.brokenSprite;
            pole.enabled = false;
            done = "broken";
        }

        var thing = target.GetComponent<BreakableObject>();
        if (thing != null && !thing!.activated && IsOfRoom(thing)) {
            Hide(target);
            thing.activated = true;
            done = "broken";
        }

        var vine = target.GetComponent<BreakableInfectedVine>();
        if (vine != null && !vine!.activated && IsOfRoom(vine)) {
            foreach (var blob in vine.blobs.Where(b => b)) blob.SetActive(false);
            vine.activated = true;
            done = "broken";
        }

        return done;
    }

    private static bool Forgotten(Breakable breakable) =>
        !breakable.persistent && !breakable.silkDropsPersistent && !breakable.hitEventReciever && !Pays(breakable) &&
        IsOfRoom(breakable);

    private static bool Pays(Breakable breakable) =>
        breakable.smallGeoDrops.End > 0 || breakable.mediumGeoDrops.End > 0 || breakable.largeGeoDrops.End > 0 ||
        breakable.largeSmoothGeoDrops.End > 0 || breakable.itemDropGroups is { Length: > 0 };

    private static bool IsDown(BreakablePole pole) =>
        pole.spriteRenderer && pole.brokenSprite && pole.spriteRenderer.sprite == pole.brokenSprite;

    private static void Hide(Transform target) {
        var renderer = target.GetComponent<SpriteRenderer>();
        if (renderer != null) renderer.enabled = false;
    }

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
