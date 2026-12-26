// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using System.Reflection;
using SSMP.Collection;
using SSMP.Util;
using UnityEngine;

namespace SSMP.Game.Client.Save;

/// <summary>
/// The one rule for which save data entry a scene object is. The game saves an item under the ID and scene name set on
/// the component, and only where they are empty under the object name and the base scene name (see the game's
/// <c>PersistentItem.EnsureSetup</c>). Some objects carry the names of an object in another room (both sides of a wall,
/// or what only shows the state of a gate): those are one item. The components are only read, never set up.
/// </summary>
internal static class SceneItemKeys {
    /// <summary>The differing keys that were logged already.</summary>
    private static readonly HashSet<string> Logged = [];

    private static readonly FieldInfo? BoolDontSave = typeof(PersistentItem<bool>).GetField("dontSave", Members);

    private static readonly FieldInfo? IntDontSave = typeof(PersistentItem<int>).GetField("dontSave", Members);

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static PersistentItemKey Of(PersistentBoolItem item) => BoolDontSave?.GetValue(item) is true
        // Never saved, e.g. on the copy of an entity: not one item with the original
        ? Named(item.gameObject)
        : Choose(
            item.gameObject, item.GetId(), item.GetSceneName(), SaveDataMapping.Instance.PersistentBoolIndices
        );

    public static PersistentItemKey Of(PersistentIntItem item) => IntDontSave?.GetValue(item) is true
        ? Named(item.gameObject)
        : Choose(
            item.gameObject, item.GetId(), item.GetSceneName(), SaveDataMapping.Instance.PersistentIntIndices
        );

    private static PersistentItemKey Named(GameObject owner) => new() {
        Id = owner.name,
        SceneName = global::GameManager.GetBaseSceneName(owner.scene.name)
    };

    public static PersistentItemKey Of(GeoRock rock) => Choose(
        rock.gameObject, rock.geoRockData?.id, rock.geoRockData?.sceneName, SaveDataMapping.Instance.GeoRockIndices
    );

    /// <summary>
    /// The saved key of the object, unless the mapping lacks it and has the one of the object name and its scene.
    /// </summary>
    private static PersistentItemKey Choose(
        GameObject owner, string? savedId, string? savedScene, BiLookup<PersistentItemKey, ushort> mapping
    ) {
        var named = Named(owner);
        var saved = new PersistentItemKey {
            Id = string.IsNullOrEmpty(savedId) ? named.Id : savedId!,
            SceneName = string.IsNullOrEmpty(savedScene) ? named.SceneName : savedScene!
        };
        if (saved.Equals(named)) return saved;

        var used = !mapping.TryGetValue(saved, out _) && mapping.TryGetValue(named, out _) ? named : saved;
        if (Logged.Add($"{named}{saved}{used}")) {
            TestEventLog.Log(
                "item_key_differs",
                ("object", owner.name), ("room", named.SceneName),
                ("saved", $"{saved.SceneName}|{saved.Id}"), ("used", $"{used.SceneName}|{used.Id}")
            );
        }

        return used;
    }
}
