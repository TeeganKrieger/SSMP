// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SSMP.Game.Client.Skin;
using SSMP.Util;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.U2D;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The game's own art and sounds of binding the dead for a crest. They are loaded in the background from the game's
/// bundles, through the game's own loader, which counts who holds a bundle: what the game has loaded is used as it is
/// and nothing of the game's is unloaded. Whatever cannot be had is left to what is drawn and heard otherwise.
/// </summary>
internal static class ChapelArt {
    public const string Jump = "hornet_jump_ss", Sword = "hornet_sword_5", Hit = "boss_final_hit";
    public const string Loop = "hornet_crest_claim_loop";

    private const string Library = "Crest Get Anim";
    private const string BindSlash = "Silk_death_hornet_slashes0004";
    private const string FinalHit = "Boss Death FinalHit";
    private const string Atlas = "Beast_Slash";

    private record Item(string Asset, Type Type, string Bundle, params string[] Needs);

    private const string Sounds = "herosfxstatic_assets_all";

    /// <summary>The names of the bundle files, found with <c>/debug bundles</c> in the running game.</summary>
    private static readonly Item[] Items = [
        new(Atlas, typeof(SpriteAtlas), "beast_slash.spriteatlas"),
        new(BindSlash, typeof(RuntimeAnimatorController), "animations_assets_silkshared", "beast_slash.spriteatlas"),
        new(FinalHit, typeof(GameObject), "sharedeffects_assets_all", "textures_assets_", "textures_assets_shared",
            "herostatic_assets_all", "materials_assets_silkshared", "animations_assets_silkshared"),
        new(Jump, typeof(AudioClip), Sounds),
        new(Sword, typeof(AudioClip), Sounds),
        new(Loop, typeof(AudioClip), Sounds),
        new(Hit, typeof(AudioClip), "sfxstatic_assets_boss"),
        // Last: it waits for a room change
        new(Library, typeof(tk2dSpriteAnimation), "tk2danimations_assets_crestshrine",
            "tk2dcollections_assets_crestshrine")
    ];

    private static readonly Dictionary<string, Object> Found = new();
    private static readonly Dictionary<string, AsyncOperationHandle<IAssetBundleResource>> Held = new();

    /// <summary>Counts the sessions: a load of an earlier one ends itself.</summary>
    private static int _session;

    private static bool _begun, _now;

    /// <summary>Load it, once a session.</summary>
    /// <param name="now">Do not wait for a dark screen, as for a try by command.</param>
    public static void Prepare(bool now = false) {
        _now |= now;
        if (_begun) return;

        _begun = true;
        MonoBehaviourUtil.Instance.StartCoroutine(Load(_session));
    }

    /// <summary>Give back what was taken.</summary>
    public static void Unload() {
        _session++;
        _begun = _now = false;
        Found.Clear();
        foreach (var handle in Held.Values) {
            if (handle.IsValid()) Addressables.Release(handle);
        }

        Held.Clear();
    }

    public static AudioClip? Sound(string name) => Find(name) as AudioClip;

    private static Object? Find(string name) => Found.TryGetValue(name, out var found) && found != null ? found : null;

    private static IEnumerator Load(int session) {
        Dictionary<string, BundleCatalog.Entry> entries = null!;
        yield return BundleCatalog.Read(read => entries = read);

        var longest = 0f;
        foreach (var item in Items) {
            // The shrine's own two bundles are not held by the game elsewhere, and loading the collection's picture
            // costs a frame: while a room changes, when nothing of it is seen
            while (item.Type == typeof(tk2dSpriteAnimation) && !_now && !RoomChanging) {
                yield return null;
                if (session != _session) yield break;
            }

            string? why = null;
            foreach (var file in item.Needs.Append(item.Bundle)) {
                if (session != _session) yield break;

                if (!entries.TryGetValue(BundleCatalog.FileOf(file), out var entry)) {
                    why = $"no_bundle:{file}";
                    continue;
                }

                if (!Held.ContainsKey(file)) Held[file] = Addressables.LoadAssetAsync<IAssetBundleResource>(entry.Location);
                var handle = Held[file];
                while (handle.IsValid() && !handle.IsDone) {
                    yield return null;
                    longest = Mathf.Max(longest, Time.unscaledDeltaTime);
                }

                if (session != _session) yield break;

                if (handle.Status != AsyncOperationStatus.Succeeded || handle.Result?.GetAssetBundle() == null) {
                    why = $"not_loaded:{file}";
                }
            }

            var bundle = Held.TryGetValue(item.Bundle, out var own) && own.IsValid() &&
                         own.Status == AsyncOperationStatus.Succeeded ? own.Result?.GetAssetBundle() : null;
            var path = bundle == null ? null : bundle.GetAllAssetNames().FirstOrDefault(p => string.Equals(
                System.IO.Path.GetFileNameWithoutExtension(p), item.Asset, StringComparison.OrdinalIgnoreCase
            ));
            Object? made = null;
            if (bundle != null && path != null) {
                // A library is a component of a prefab of its name
                var library = item.Type == typeof(tk2dSpriteAnimation);
                var request = bundle.LoadAssetAsync(path, library ? typeof(GameObject) : item.Type);
                yield return request;
                if (session != _session) yield break;

                made = library && request.asset is GameObject prefab
                    ? prefab.GetComponent<tk2dSpriteAnimation>()
                    : request.asset;
                if (made is tk2dSpriteAnimation clips &&
                    clips.clips.Any(c => c.frames.Any(f => f.spriteCollection == null))) {
                    made = null;
                    why = "collection_missing";
                }
            }

            if (made != null) Found[item.Asset] = made;
            else why ??= path == null ? "no_asset" : "not_an_asset_of_its_kind";

            TestEventLog.Log("chapel_art", ("item", item.Asset), ("ok", made != null), ("why", why));
        }

        TestEventLog.Log("chapel_art_done", ("longest_frame_ms", System.Math.Round(longest * 1000f, 1)));
    }

    private static bool RoomChanging => global::GameManager.SilentInstance is { IsInSceneTransition: true };

    /// <summary>The stand-in clip of a phase, drawn in her place. False if it cannot be, then she is drawn as is.</summary>
    public static bool StandIn(GameObject who, string clip) {
        if (!SkinManager.HasDefaultSkin(who) || Find(Library) is not tk2dSpriteAnimation library ||
            library.GetClipByName(clip) is not { frames.Length: > 0 } found) return false;

        ChapelStandIn.Draw(who, found);
        return true;
    }

    /// <summary>The art of a stroke of the needle. False if there is none to show.</summary>
    /// <param name="who">She, hanging: the places are those of the game's scene, seen from there.</param>
    public static bool Stroke(GameObject who, bool stab, int strength) {
        var shown = false;
        try {
            if (stab && Find(Library) is tk2dSpriteAnimation library &&
                library.GetClipByName("Stab Effect") is { frames.Length: > 0 } effect) {
                Animation(who, effect, new Vector3(0.44f, 1.5f, -0.002f));
            }

            if (Find(BindSlash) is RuntimeAnimatorController slash) {
                var made = Place(who, "Bind Slash", new Vector3(1.63f, 0.44f, -0.002f));
                made.AddComponent<SpriteRenderer>();
                Order(who, made);
                made.AddComponent<Animator>().runtimeAnimatorController = slash;
                Object.Destroy(made, 1.5f);
                shown = true;
            }

            if (Find(FinalHit) is GameObject last) {
                Copy(who, last, new Vector3(-0.05f, -0.85f, -0.002f), 1f + 0.1f * strength);
                shown = true;
            }
        } catch (Exception e) {
            Logger.Warn($"Could not show the art of a bind: {e.Message}");
        }

        return shown;
    }

    /// <summary>The flash at the end of a bind, a clip that is the hero's own. False if she has none.</summary>
    public static bool Flash(GameObject who) {
        try {
            var hero = HeroController.SilentInstance;
            var clip = hero == null ? null : hero.GetComponent<tk2dSpriteAnimator>().Library.GetClipByName("Bind Flash");
            if (clip is not { frames.Length: > 0 }) return false;

            Animation(who, clip, new Vector3(0.44f, 0.74f, -0.002f));
            return true;
        } catch (Exception e) {
            Logger.Warn($"Could not show the flash of a bind: {e.Message}");
            return false;
        }
    }

    /// <summary>A clip of the game once, on an object of its own.</summary>
    private static void Animation(GameObject who, tk2dSpriteAnimationClip clip, Vector3 offset) {
        var made = Place(who, clip.name, offset);
        tk2dSprite.AddComponent(made, clip.frames[0].spriteCollection, clip.frames[0].spriteId);
        Order(who, made);
        made.AddComponent<tk2dSpriteAnimator>().Play(clip);
        Object.Destroy(made, clip.frames.Length / Mathf.Max(1f, clip.fps));
    }

    /// <summary>A copy of an effect of the game that only draws: no script of it ever wakes.</summary>
    private static void Copy(GameObject who, GameObject prefab, Vector3 offset, float scale) {
        var holder = new GameObject("SSMP Bind Effect Holder");
        holder.SetActive(false);
        try {
            var made = Object.Instantiate(prefab, holder.transform);
            // Twice: a part that another one needs can only go after that one
            for (var pass = 0; pass < 2; pass++) {
                foreach (var part in made.GetComponentsInChildren<MonoBehaviour>(true)) {
                    if (part != null && !Draws(part)) Object.DestroyImmediate(part);
                }
            }

            foreach (var part in made.GetComponentsInChildren<Component>(true)) {
                if (part is Collider2D or Rigidbody2D or AudioSource or Camera) Object.DestroyImmediate(part);
            }

            made.transform.position = who.transform.position + offset;
            made.transform.localScale *= scale;
            made.transform.SetParent(null, true);
            made.SetActive(true);
            Object.Destroy(made, 2f);
        } finally {
            Object.Destroy(holder);
        }
    }

    private static bool Draws(MonoBehaviour part) =>
        part is tk2dBaseSprite or tk2dSpriteAnimator ||
        part.GetType().Name is "DeactivateAfterDelay" or "DeactivateAfter2dtkAnimation" or "SimpleFadeOut" ||
        part.GetType().Name.StartsWith("NestedFadeGroup", StringComparison.Ordinal);

    private static GameObject Place(GameObject who, string name, Vector3 offset) {
        var made = new GameObject($"SSMP {name}");
        made.transform.position = who.transform.position + offset;
        return made;
    }

    private static void Order(GameObject who, GameObject made) {
        var look = who.GetComponent<MeshRenderer>();
        var renderer = made.GetComponent<Renderer>();
        if (look == null || renderer == null) return;

        renderer.sortingLayerID = look.sortingLayerID;
        renderer.sortingOrder = look.sortingOrder;
    }
}
