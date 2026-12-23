using System.Collections.Generic;
using GlobalEnums;
using SSMP.Game.Client.Ending;
using TMProOld;
using UnityEngine;

namespace SSMP.Util;

/// <summary>
/// Keeps a name tag readable: at the end of every frame (after animations and the game's own scale changes), the
/// world rotation is reset and the world x/y scale is made positive. The game's <c>KeepWorldScalePositive</c> only
/// corrects the scale in a batched update, so states that flip or rotate the player after it ran (e.g. sitting on a
/// bench or lying down) could leave the name tag mirrored for the rest of the frame.
/// Names that would be drawn over each other are put in rows.
/// </summary>
internal class UprightNameTag : MonoBehaviour {
    /// <summary>
    /// The frame in which it was last checked whether a cutscene runs, and the answer.
    /// </summary>
    private static int _checkedFrame = -1;

    private static bool _cutscene;

    /// <summary>World units that two names have to be apart sideways to stand in one row.</summary>
    private const float Gap = 0.2f;

    /// <summary>The same for a name that was moved up, so that it does not jump at the edge.</summary>
    private const float GapRaised = 0.7f;

    /// <summary>World units per second at which a name changes its row.</summary>
    private const float RowSpeed = 6f;

    /// <summary>The tags in use, the oldest first: who stands lower does not change while players move.</summary>
    private static readonly List<UprightNameTag> Tags = [];

    private static int _rowsFrame = -1;

    private MeshRenderer? _renderer;
    private TextMeshPro? _text;

    /// <summary>Where the tag belongs, as part of the player.</summary>
    private Vector3 _home;

    /// <summary>How far it is to be above that, so that no other name is covered, and how far it is.</summary>
    private float _raiseTo;

    private float _raise;

    /// <summary>Whether the player is out of sight (in a closed ride), and the name with them.</summary>
    public bool Hidden { get; set; }

    private void Awake() => _home = transform.localPosition;

    private void OnEnable() => Tags.Add(this);

    private void OnDisable() {
        Tags.Remove(this);
        _raise = _raiseTo = 0f;
    }

    /// <summary>
    /// Once a frame: find the lowest free row for every name.
    /// </summary>
    private static void FindRows() {
        if (_rowsFrame == Time.frameCount) return;

        _rowsFrame = Time.frameCount;
        var placed = new List<Rect>(Tags.Count);
        foreach (var tag in Tags) {
            var raised = tag._raiseTo > 0f;
            tag._raiseTo = 0f;
            if (tag.Hidden || tag.Area() is not { } area) continue;

            var bottom = area.y;
            var gap = raised ? GapRaised : Gap;
            // Every step goes above one that is placed, so there are no more steps than those
            for (var i = 0; i < placed.Count; i++) {
                var free = true;
                foreach (var other in placed) {
                    if (area.xMin >= other.xMax + gap || other.xMin >= area.xMax + gap ||
                        area.yMin >= other.yMax || other.yMin >= area.yMax) continue;

                    area.y = other.yMax;
                    free = false;
                }

                if (free) break;
            }

            tag._raiseTo = area.y - bottom;
            placed.Add(area);
        }
    }

    /// <summary>What the name covers in the world where it belongs, null without one.</summary>
    private Rect? Area() {
        if (_text == null) _text = GetComponent<TextMeshPro>();
        if (_text == null || transform.parent == null || string.IsNullOrEmpty(_text.text) ||
            _text.textInfo == null || _text.textInfo.characterCount == 0) return null;

        var letters = _text.textBounds;
        var scale = transform.lossyScale;
        var size = new Vector2(letters.size.x * Mathf.Abs(scale.x), letters.size.y * Mathf.Abs(scale.y));
        if (size.x is not (> 0f and < 100f) || size.y is not (> 0f and < 10f)) return null;

        return new Rect((Vector2) transform.parent.TransformPoint(_home) - size / 2f, size);
    }

    /// <summary>
    /// Correct the orientation of the name tag after all updates of this frame.
    /// </summary>
    private void LateUpdate() {
        // Only the renderer: whether the tag exists at all is the business of the settings and of spectating
        if (_renderer == null) {
            _renderer = GetComponent<MeshRenderer>();
        }

        if (_renderer != null) {
            _renderer.enabled = !Hidden && !IsCutscene();
        }

        var selfTransform = transform;

        if (selfTransform.rotation != Quaternion.identity) {
            selfTransform.rotation = Quaternion.identity;
        }

        FindRows();
        _raise = Mathf.MoveTowards(_raise, _raiseTo, RowSpeed * Time.unscaledDeltaTime);
        if (selfTransform.parent != null) {
            selfTransform.position = selfTransform.parent.TransformPoint(_home) + Vector3.up * _raise;
        }

        var lossyScale = selfTransform.lossyScale;
        if (lossyScale.x >= 0f && lossyScale.y >= 0f) {
            return;
        }

        var localScale = selfTransform.localScale;
        if (lossyScale.x < 0f) {
            localScale.x = -localScale.x;
        }

        if (lossyScale.y < 0f) {
            localScale.y = -localScale.y;
        }

        selfTransform.localScale = localScale;
    }

    /// <summary>
    /// Whether the own screen shows a cutscene or scripted scene, in which no name tag belongs: the game's
    /// cutscenes and cinematics, the shared ending, and every scene that hides the HUD and holds the hero.
    /// </summary>
    private static bool IsCutscene() {
        if (_checkedFrame == Time.frameCount) {
            return _cutscene;
        }

        _checkedFrame = Time.frameCount;

        var gameManager = global::GameManager.SilentInstance;
        var cameras = GameCameras.SilentInstance;
        var hero = HeroController.SilentInstance;
        var cutscene = gameManager != null && gameManager.GameState == GameState.CUTSCENE ||
                       EndingSync.InSequence ||
                       cameras != null && (cameras.IsInCinematic ||
                                           hero != null && hero.controlReqlinquished && !hero.cState.dead &&
                                           !cameras.IsHudVisible);

        if (cutscene != _cutscene) {
            _cutscene = cutscene;
            TestEventLog.Log("name_tags", ("hidden", cutscene));
        }

        return cutscene;
    }
}
