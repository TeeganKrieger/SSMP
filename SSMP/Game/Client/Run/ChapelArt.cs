// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using SSMP.Game.Client.Skin;
using SSMP.Util;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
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
    private const string Wisp = "wispy_silk_particle";

    /// <summary>
    /// In the shrine the beams of the final hit stand: from the strikes of its lower half to those of its upper one, as
    /// read out of the running room. The prefab's own lie on their side.
    /// </summary>
    private static readonly Vector2 StrikesUp = new(-0.44f, 9f);

    private record Item(string Asset, Type Type, string Bundle, params string[] Needs);

    private const string Sounds = "herosfxstatic_assets_all";

    /// <summary>The names of the bundle files, as found in the running game.</summary>
    private static readonly Item[] Items = [
        new(Atlas, typeof(SpriteAtlas), "beast_slash.spriteatlas"),
        new(BindSlash, typeof(RuntimeAnimatorController), "animations_assets_silkshared", "beast_slash.spriteatlas"),
        new(FinalHit, typeof(GameObject), "sharedeffects_assets_all", "textures_assets_", "textures_assets_shared",
            "herostatic_assets_all", "materials_assets_silkshared", "animations_assets_silkshared"),
        new(Wisp, typeof(Texture2D), "textures_assets_"),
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
    /// <param name="now">Do not wait for a dark screen.</param>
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

    private static Sprite? _wisp;

    /// <summary>A wisp of the game's silk, for the mist around the column.</summary>
    public static Sprite? Mist() {
        if (Find(Wisp) is not Texture2D texture) return null;

        if (_wisp == null || _wisp.texture != texture) {
            _wisp = Sprite.Create(
                texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), texture.width
            );
        }

        return _wisp;
    }

    private static Object? Find(string name) => Found.TryGetValue(name, out var found) && found != null ? found : null;

    private static IEnumerator Load(int session) {
        Dictionary<string, IResourceLocation> entries = null!;
        yield return BundleCatalog.Read(read => entries = read);

        // What this takes of a frame itself; the frames in flight also hold whatever else the game loads
        var clock = new Stopwatch();
        var ownLongest = 0d;
        void Took() {
            ownLongest = System.Math.Max(ownLongest, clock.Elapsed.TotalMilliseconds);
            clock.Reset();
        }

        var longest = 0f;
        foreach (var item in Items) {
            // One a frame
            yield return null;
            // The shrine's own two bundles are not held by the game elsewhere, and loading the collection's picture
            // costs a frame: while a room changes, when nothing of it is seen
            while (item.Type == typeof(tk2dSpriteAnimation) && !_now && !RoomChanging) {
                yield return null;
                if (session != _session) yield break;
            }

            string? why = null;
            foreach (var file in item.Needs.Append(item.Bundle)) {
                if (session != _session) yield break;

                if (!entries.TryGetValue(BundleCatalog.FileOf(file), out var location)) {
                    why = $"no_bundle:{file}";
                    continue;
                }

                clock.Start();
                if (!Held.ContainsKey(file)) Held[file] = Addressables.LoadAssetAsync<IAssetBundleResource>(location);
                Took();
                var handle = Held[file];
                while (handle.IsValid() && !handle.IsDone) {
                    yield return null;
                    if (!RoomChanging) longest = Mathf.Max(longest, Time.unscaledDeltaTime);
                }

                if (session != _session) yield break;

                if (handle.Status != AsyncOperationStatus.Succeeded || handle.Result?.GetAssetBundle() == null) {
                    why = $"not_loaded:{file}";
                }
            }

            clock.Start();
            var bundle = Held.TryGetValue(item.Bundle, out var own) && own.IsValid() &&
                         own.Status == AsyncOperationStatus.Succeeded ? own.Result?.GetAssetBundle() : null;
            var path = bundle == null ? null : bundle.GetAllAssetNames().FirstOrDefault(p => string.Equals(
                System.IO.Path.GetFileNameWithoutExtension(p), item.Asset, StringComparison.OrdinalIgnoreCase
            ));
            Took();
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

        TestEventLog.Log(
            "chapel_art_done", ("own_ms", System.Math.Round(ownLongest, 1)),
            ("longest_frame_ms", System.Math.Round(longest * 1000f, 1))
        );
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
    public static bool Stroke(GameObject who, bool stab) {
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
                Copy(who, last, new Vector3(-0.05f, -0.85f, -0.002f));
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
    private static void Copy(GameObject who, GameObject prefab, Vector3 offset) {
        var clock = Stopwatch.StartNew();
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

            // Turned and sized on an object around it, so that its own animation does not undo it
            var (angle, size) = AsInShrine(made.transform);
            var pivot = new GameObject("SSMP Bind Effect");
            pivot.transform.position = who.transform.position + offset;
            made.transform.SetParent(pivot.transform, false);
            made.transform.localPosition = Vector3.zero;
            pivot.transform.rotation = Quaternion.Euler(0f, 0f, angle);
            pivot.transform.localScale = new Vector3(size, size, 1f);
            made.SetActive(true);
            Object.Destroy(pivot, 2f);
            TestEventLog.Log(
                "chapel_effect", ("name", prefab.name), ("angle", System.Math.Round(angle, 1)),
                ("scale", System.Math.Round(size, 2)), ("ms", System.Math.Round(clock.Elapsed.TotalMilliseconds, 1))
            );
        } finally {
            Object.Destroy(holder);
        }
    }

    /// <summary>How the prefab has to be turned and sized for its strikes to stand as in the shrine.</summary>
    private static (float Angle, float Scale) AsInShrine(Transform made) {
        var up = Middle(made, "Strike L");
        var down = Middle(made, "Strike R");
        if (up is not { } a || down is not { } b || (a - b).magnitude < 1f) return (-90f, 1f);

        return (Vector2.SignedAngle(a - b, StrikesUp), StrikesUp.magnitude / (a - b).magnitude);
    }

    /// <summary>The middle of the parts of a group of the prefab, seen from its root.</summary>
    private static Vector2? Middle(Transform made, string group) {
        var parts = made.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == group);
        if (parts == null || parts.childCount == 0) return null;

        var sum = Vector3.zero;
        foreach (Transform part in parts) sum += made.InverseTransformPoint(part.position);
        return Vector2.Scale(sum / parts.childCount, made.localScale);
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
