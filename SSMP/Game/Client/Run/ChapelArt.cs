// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SSMP.Util;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceProviders;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The game's own art and sounds of binding the dead for a crest, behind the drawn look of <see cref="BindLight"/>.
/// Each is on only once the bundle that holds it is filled in below (found with <c>/debug bundles</c>); without it, or
/// if it cannot be had, what is drawn and heard stays as it is.
/// </summary>
internal static class ChapelArt {
    /// <summary>The stand-in clips and the stab's effect.</summary>
    public const string Library = "Crest Get Anim";

    public const string BindSlash = "Silk_death_hornet_slashes0004";
    public const string FinalHit = "Boss Death FinalHit";
    public const string HitFlash = "white_solid";
    public const string Jump = "hornet_jump_ss", Sword = "hornet_sword_5", Hit = "boss_final_hit";
    public const string Loop = "hornet_crest_claim_loop";

    /// <summary>The bundle file of each, empty while not known. The collection of the library comes with its needs.</summary>
    private static readonly (string Asset, string Bundle)[] Items = [
        (Library, ""), (BindSlash, ""), (FinalHit, ""), (HitFlash, ""), (Jump, ""), (Sword, ""), (Hit, ""), (Loop, "")
    ];

    private static readonly Dictionary<string, Object> Found = new();
    private static readonly List<AsyncOperationHandle<IAssetBundleResource>> Held = [];
    private static Coroutine? _load;
    private static bool _begun;

    /// <summary>Load what is filled in, once a session.</summary>
    public static void Prepare() {
        if (_begun || Items.All(i => i.Bundle.Length == 0)) return;

        _begun = true;
        _load = MonoBehaviourUtil.Instance.StartCoroutine(Load());
    }

    public static void Unload() {
        if (_load != null) MonoBehaviourUtil.Instance.StopCoroutine(_load);
        _load = null;
        _begun = false;
        Found.Clear();
        foreach (var handle in Held) {
            if (handle.IsValid()) Addressables.Release(handle);
        }

        Held.Clear();
    }

    public static AudioClip? Sound(string name) => Find(name) as AudioClip;

    /// <summary>A stand-in clip: "Stab Antic", "Stab", "Stab Land" or "Stab Effect".</summary>
    public static tk2dSpriteAnimationClip? Clip(string name) =>
        (Find(Library) as tk2dSpriteAnimation)?.GetClipByName(name);

    private static Object? Find(string name) => Found.TryGetValue(name, out var found) && found != null ? found : null;

    /// <summary>Through the game's own loader, which counts who holds a bundle.</summary>
    private static IEnumerator Load() {
        Dictionary<string, BundleCatalog.Entry> entries = null!;
        yield return BundleCatalog.Read(read => entries = read);

        var bundles = new Dictionary<string, AssetBundle>();
        foreach (var (asset, file) in Items) {
            if (file.Length == 0 || !entries.TryGetValue(BundleCatalog.FileOf(file), out var entry)) continue;

            // What it needs first, or its pictures are missing
            foreach (var needed in entry.Depends.Append(entry.File).ToList()) {
                if (bundles.ContainsKey(needed) || !entries.TryGetValue(needed, out var other)) continue;

                var handle = Addressables.LoadAssetAsync<IAssetBundleResource>(other.Location);
                Held.Add(handle);
                yield return handle;
                if (handle.Status == AsyncOperationStatus.Succeeded && handle.Result?.GetAssetBundle() is { } got) {
                    bundles[needed] = got;
                }
            }

            if (!bundles.TryGetValue(entry.File, out var bundle) || bundle.isStreamedSceneAssetBundle) continue;

            var path = bundle.GetAllAssetNames().FirstOrDefault(p => string.Equals(
                System.IO.Path.GetFileNameWithoutExtension(p), asset, StringComparison.OrdinalIgnoreCase
            ));
            if (path == null) continue;

            var type = asset == Library ? typeof(tk2dSpriteAnimation)
                : asset is BindSlash or FinalHit ? typeof(RuntimeAnimatorController)
                : asset == HitFlash ? typeof(Sprite) : typeof(AudioClip);
            var request = bundle.LoadAssetAsync(path, type);
            yield return request;
            // A library may be a component of a prefab of its name
            var made = request.asset;
            if (made == null && asset == Library) {
                var prefab = bundle.LoadAssetAsync<GameObject>(path);
                yield return prefab;
                made = (prefab.asset as GameObject)?.GetComponent<tk2dSpriteAnimation>();
            }

            if (made != null) Found[asset] = made;
        }

        _load = null;
        TestEventLog.Log("chapel_art", ("found", string.Join(",", Found.Keys)));
    }

    /// <summary>The art of a stroke, in place of the drawn beams. False if there is none to show.</summary>
    /// <param name="who">She, hanging: the places are those of the game's scene, seen from there.</param>
    public static bool Stroke(GameObject who, bool stab) {
        try {
            var shown = false;
            if (stab && Clip("Stab Effect") is { } clip) {
                var made = Place(who, "Stab Effect", new Vector3(0.44f, 1.5f, -0.002f), 1.5f);
                var sprite = tk2dSprite.AddComponent(made, clip.frames[0].spriteCollection, clip.frames[0].spriteId);
                sprite.gameObject.AddComponent<tk2dSpriteAnimator>().Play(clip);
                shown = true;
            }

            if (Find(BindSlash) is RuntimeAnimatorController slash) {
                Animated(who, slash, new Vector3(1.63f, 0.44f, -0.002f));
                shown = true;
            }

            if (Find(HitFlash) is Sprite flash) {
                var made = Place(who, "Hit Flash", new Vector3(1.6f, 3.18f, -0.003f), 0.1f);
                made.AddComponent<SpriteRenderer>().sprite = flash;
                Order(who, made);
            }

            return shown;
        } catch (Exception e) {
            Logger.Warn($"Could not show the art of a bind: {e.Message}");
            return false;
        }
    }

    /// <summary>The art at the end of the last bind, over the drawn burst.</summary>
    public static void Finish(GameObject who) {
        try {
            if (Find(FinalHit) is RuntimeAnimatorController last) Animated(who, last, new Vector3(-0.05f, -0.85f, -0.002f));
        } catch (Exception e) {
            Logger.Warn($"Could not show the art of the last bind: {e.Message}");
        }
    }

    private static void Animated(GameObject who, RuntimeAnimatorController controller, Vector3 offset) {
        var made = Place(who, controller.name, offset, 1.5f);
        made.AddComponent<SpriteRenderer>();
        Order(who, made);
        made.AddComponent<Animator>().runtimeAnimatorController = controller;
    }

    private static GameObject Place(GameObject who, string name, Vector3 offset, float seconds) {
        var made = new GameObject($"SSMP {name}");
        made.transform.position = who.transform.position + offset;
        Object.Destroy(made, seconds);
        return made;
    }

    private static void Order(GameObject who, GameObject made) {
        var look = who.GetComponent<MeshRenderer>();
        var renderer = made.GetComponent<SpriteRenderer>();
        if (look == null || renderer == null) return;

        renderer.sortingLayerID = look.sortingLayerID;
        renderer.sortingOrder = look.sortingOrder;
    }
}
