// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// 2026-12-27: Every player's needle reaches the beast

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SSMP.Internals;
using SSMP.Util;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SSMP.Animation.Effects;

/// <summary>
/// The Bell Beast of another player. A called beast only exists in the caller's game, so that game reports what its
/// beast looks like (shown, clip, place) and the others draw a picture of it: a sprite without prompt or FSM, so
/// nobody else can be taken along. It can be struck, and the beast reacts for everybody.
/// </summary>
internal class BellBeastMirror : AnimationEffect {
    /// <summary>
    /// Name of the beast at the Bellway stations.
    /// </summary>
    private const string BeastName = "Bone Beast NPC";

    /// <summary>
    /// Visible flag, mirrored flag and two coordinates in front of the clip name.
    /// </summary>
    private const int HeaderLength = 10;

    /// <summary>
    /// How often a shown beast is reported again, for players who come into the room.
    /// </summary>
    private const float RepeatSeconds = 0.5f;

    /// <summary>
    /// The beast of the own game, found again after a scene change.
    /// </summary>
    private static tk2dSpriteAnimator? _local;

    private static float _nextSearch;
    private static float _nextRepeat;
    private static string? _sentClip;

    /// <summary>
    /// The beast's own place for being struck while it is up.
    /// </summary>
    private const string HitName = "Awake Hit Response";

    /// <summary>
    /// The local player struck the picture of another player's beast.
    /// </summary>
    public static Action? Struck;

    /// <inheritdoc/>
    public override byte[]? GetEffectInfo() => null;

    /// <summary>
    /// Whether this is the beast of a station.
    /// </summary>
    public static bool IsBeast(string name) => name == BeastName;

    /// <summary>
    /// Another player struck it: react if the own beast is up and at rest, the clip then reaches everybody.
    /// </summary>
    /// <returns>Whether it reacted.</returns>
    public static bool React() {
        var found = GameObject.Find(BeastName);
        var fsm = found
            ? found.GetComponents<PlayMakerFSM>().FirstOrDefault(f => f.FsmName == "Interaction")
            : null;
        if (!fsm || fsm!.ActiveStateName != "Idle" || !found!.GetComponent<MeshRenderer>().enabled) return false;

        fsm.SendEvent("HIT");
        return true;
    }

    /// <summary>
    /// Report the beast of the own game if it changed.
    /// </summary>
    /// <param name="send">Sends the effect info to the others.</param>
    public static void Tick(Action<byte[]> send) {
        if (!_local && Time.unscaledTime >= _nextSearch) {
            _nextSearch = Time.unscaledTime + RepeatSeconds;
            var found = GameObject.Find(BeastName);
            _local = found ? found.GetComponent<tk2dSpriteAnimator>() : null;
        }

        var clip = _local && IsShown(_local!) ? _local!.CurrentClip?.name : null;
        if (clip == _sentClip && (clip == null || Time.unscaledTime < _nextRepeat)) return;

        if (clip != _sentClip) {
            TestEventLog.Log("beast_shown", ("clip", clip ?? ""));
        }

        _sentClip = clip;
        _nextRepeat = Time.unscaledTime + RepeatSeconds;

        var name = Encoding.UTF8.GetBytes(clip ?? "");
        var info = new byte[HeaderLength + name.Length];
        if (clip != null) {
            var transform = _local!.transform;
            info[0] = 1;
            info[1] = (byte) (transform.lossyScale.x < 0f ? 1 : 0);
            BitConverter.GetBytes(transform.position.x).CopyTo(info, 2);
            BitConverter.GetBytes(transform.position.y).CopyTo(info, 6);
            name.CopyTo(info, HeaderLength);
        }

        send(info);
    }

    /// <summary>
    /// Forget what was sent, the players of a new room know nothing of it.
    /// </summary>
    public static void Reset() {
        _local = null;
        _nextSearch = 0f;
        _sentClip = null;
    }

    /// <inheritdoc/>
    public override void Play(GameObject playerObject, CrestType crestType, byte[]? effectInfo) {
        if (effectInfo is not { Length: >= HeaderLength }) return;

        var picture = Picture.Of(playerObject);
        if (effectInfo[0] == 0) {
            if (picture) picture!.Remove();
            return;
        }

        if (!picture) {
            picture = Picture.Create(playerObject);
            if (!picture) return;
        }

        var position = new Vector2(BitConverter.ToSingle(effectInfo, 2), BitConverter.ToSingle(effectInfo, 6));
        var clip = Encoding.UTF8.GetString(effectInfo, HeaderLength, effectInfo.Length - HeaderLength);
        picture!.Show(position, effectInfo[1] == 1, clip);
    }

    private static bool IsShown(tk2dSpriteAnimator beast) =>
        beast.gameObject.activeInHierarchy && beast.GetComponent<MeshRenderer>().enabled;

    /// <summary>
    /// The picture of one other player's beast. It goes away by itself when that player leaves the room or
    /// disconnects, and with the own room.
    /// </summary>
    private class Picture : MonoBehaviour {
        /// <summary>
        /// Without a report for this long the picture is removed.
        /// </summary>
        private const float TimeoutSeconds = 3f;

        private static readonly List<Picture> All = [];

        private GameObject _player = null!;
        private tk2dSpriteAnimator _own = null!;
        private tk2dSpriteAnimator _animator = null!;
        private MeshRenderer _renderer = null!;
        private float _lastReport;
        private string _clip = "";

        public static Picture? Of(GameObject player) {
            All.RemoveAll(picture => !picture);
            return All.FirstOrDefault(picture => picture._player == player);
        }

        /// <summary>
        /// Draw a new picture from the sprites of the beast that this room has in the own game, shown or not.
        /// </summary>
        public static Picture? Create(GameObject player) {
            var own = Resources.FindObjectsOfTypeAll<tk2dSpriteAnimator>()
                               .FirstOrDefault(a => a.name == BeastName && a.gameObject.scene.isLoaded);
            if (!own) {
                TestEventLog.Log("remote_beast_missing");
                return null;
            }

            var obj = new GameObject("REMOTE BELL BEAST") { layer = own!.gameObject.layer };
            var sprite = own.GetComponent<tk2dSprite>();
            tk2dBaseSprite.AddComponent<tk2dSprite>(obj, sprite.Collection, sprite.spriteId);
            var animator = obj.AddComponent<tk2dSpriteAnimator>();
            animator.Library = own.Library;

            var picture = obj.AddComponent<Picture>();
            picture._player = player;
            picture._own = own;
            picture._animator = animator;
            picture._renderer = obj.GetComponent<MeshRenderer>();
            picture.AddHitBox();
            All.Add(picture);
            return picture;
        }

        private void AddHitBox() {
            var shape = _own.transform.Find(HitName);
            if (!shape || !shape!.TryGetComponent<PolygonCollider2D>(out var own)) return;

            var obj = new GameObject(HitName) { layer = shape.gameObject.layer };
            obj.transform.SetParent(transform, false);
            obj.transform.localPosition = shape.localPosition;
            var collider = obj.AddComponent<PolygonCollider2D>();
            collider.isTrigger = true;
            collider.pathCount = own.pathCount;
            for (var i = 0; i < own.pathCount; i++) collider.SetPath(i, own.GetPath(i));
            obj.AddComponent<HitBox>().Owner = this;
        }

        public void Show(Vector2 position, bool mirrored, string clip) {
            _lastReport = Time.unscaledTime;

            var scale = _own.transform.lossyScale;
            scale.x = mirrored ? -Mathf.Abs(scale.x) : Mathf.Abs(scale.x);
            transform.localScale = scale;
            transform.position = new Vector3(position.x, position.y, _own.transform.position.z);

            // A repeated report must not start a finished clip again
            if (clip == _clip) return;

            _clip = clip;
            _animator.Play(clip);
            TestEventLog.Log("remote_beast", ("clip", clip), ("x", position.x), ("y", position.y));
        }

        public void Remove() {
            All.Remove(this);
            Object.Destroy(gameObject);
            TestEventLog.Log("remote_beast", ("clip", ""));
        }

        private void LateUpdate() {
            if (!_player || !_player.activeInHierarchy || !_own || Time.unscaledTime - _lastReport > TimeoutSeconds) {
                Remove();
                return;
            }

            // Never a second beast in the same place: not next to the own one, nor to another picture
            _renderer.enabled = !IsShown(_own) &&
                                !All.TakeWhile(other => other != this)
                                    .Any(other => other && other._renderer.enabled);
        }

        /// <summary>
        /// Notices the local player's needle on the picture.
        /// </summary>
        private class HitBox : MonoBehaviour {
            public Picture Owner = null!;

            private void OnTriggerEnter2D(Collider2D other) {
                if (!Owner._renderer.enabled || !other.CompareTag("Nail Attack") ||
                    RemoteAttackComponent.IsRemoteAttack(other.gameObject)) return;

                Struck?.Invoke();
            }
        }
    }
}
