// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System.Collections.Generic;
using UnityEngine;

namespace SSMP.Game.Client.Run;

/// <summary>
/// The game's stand-in of Hornet at a shrine, drawn in somebody's place while hers is not: a picture only. It lasts as
/// long as it is drawn each frame; when that ends, by whatever way, she is seen again.
/// </summary>
internal class ChapelStandIn : MonoBehaviour {
    private const float HungrySeconds = 0.1f;

    private static readonly Dictionary<GameObject, ChapelStandIn> All = new();

    private GameObject _who = null!;
    private MeshRenderer _hers = null!;
    private tk2dSprite? _sprite;
    private tk2dSpriteAnimationClip _clip = null!;
    private float _since, _fed;
    private bool _hid;

    public static void Draw(GameObject who, tk2dSpriteAnimationClip clip) {
        var hers = who.GetComponent<MeshRenderer>();
        if (hers == null) return;

        if (!All.TryGetValue(who, out var one) || one == null) {
            one = new GameObject("SSMP Stand-in").AddComponent<ChapelStandIn>();
            one._who = who;
            one._hers = hers;
            All[who] = one;
        }

        if (one._clip != clip) {
            one._clip = clip;
            one._since = Time.time;
        }

        one._fed = Time.time;
        one.Show();
    }

    private void Show() {
        var at = (int) ((Time.time - _since) * _clip.fps);
        at = _clip.wrapMode == tk2dSpriteAnimationClip.WrapMode.Loop
            ? at % _clip.frames.Length
            : Mathf.Min(at, _clip.frames.Length - 1);
        var frame = _clip.frames[at];
        if (_sprite == null) {
            _sprite = tk2dSprite.AddComponent(gameObject, frame.spriteCollection, frame.spriteId);
        } else {
            _sprite.SetSprite(frame.spriteCollection, frame.spriteId);
        }

        var look = GetComponent<MeshRenderer>();
        look.sortingLayerID = _hers.sortingLayerID;
        look.sortingOrder = _hers.sortingOrder;
        transform.position = _who.transform.position;
        // Her size and the way she faces
        transform.localScale = _who.transform.lossyScale;
        if (_hers.enabled) {
            _hers.enabled = false;
            _hid = true;
        }
    }

    private void LateUpdate() {
        if (_who == null || !_who.activeInHierarchy || Time.time - _fed > HungrySeconds) {
            Destroy(gameObject);
            return;
        }

        Show();
    }

    // Also when a change of room takes it
    private void OnDestroy() {
        if (_hid && _hers != null) _hers.enabled = true;
        if (_who is not null && All.TryGetValue(_who, out var one) && ReferenceEquals(one, this)) All.Remove(_who);
    }
}
