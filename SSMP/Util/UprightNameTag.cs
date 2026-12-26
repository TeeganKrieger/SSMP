// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using GlobalEnums;
using MonoMod.RuntimeDetour;
using SSMP.Game.Client;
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

    /// <summary>World units between the figure's top and the letters.</summary>
    private const float Clearance = 0.15f;

    /// <summary>The middle of the name above the player's origin, at least, at most and without a figure.</summary>
    private const float LowestHeight = 1.2f;

    private const float HighestHeight = 3.2f;
    private const float UsualHeight = 2.15f;

    /// <summary>The figure's top moves with every step: the name follows up at once and down only when it stays.</summary>
    private const float FallDelay = 0.5f;

    private const float RiseSpeed = 12f;
    private const float FallSpeed = 2f;

    private MeshRenderer? _renderer;
    private TextMeshPro? _text;
    private Renderer? _figure;

    private float _height = UsualHeight;
    private float _highSince;
    private float _loggedHeight;
    private float _loggedAt;

    /// <summary>Where the tag belongs, as part of the player.</summary>
    private Vector3 _home;

    /// <summary>How far it is to be above that, so that no other name is covered, and how far it is.</summary>
    private float _raiseTo;

    private float _raise;

    /// <summary>Seconds to fade a name out of the way of a prompt, or back.</summary>
    private const float FadeTime = 0.15f;

    /// <summary>The game's prompts on screen ("Take", "Listen", "Rest"): only the own player gets them.</summary>
    private static readonly List<(PromptMarker Prompt, Renderer[] Parts)> Prompts = [];

    private static Hook? _promptHook;

    /// <summary>How much of the name is to be seen.</summary>
    private float _shown = 1f;

    /// <summary>Whether the player is out of sight (in a closed ride), and the name with them.</summary>
    public bool Hidden { get; set; }

    private void Awake() {
        _home = transform.localPosition;
        _promptHook ??= new Hook(
            typeof(PromptMarker).GetMethod(nameof(PromptMarker.Show)),
            (Action<Action<PromptMarker>, PromptMarker>) OnPromptShow
        );
    }

    private static void OnPromptShow(Action<PromptMarker> orig, PromptMarker self) {
        orig(self);
        if (!Prompts.Exists(p => p.Prompt == self)) Prompts.Add((self, self.GetComponentsInChildren<Renderer>(true)));
    }

    /// <summary>Where the middle of the name belongs: above the figure as it is drawn now.</summary>
    private Vector3 Place() {
        var place = transform.parent.TransformPoint(_home);
        place.y = transform.parent.position.y + _height;
        return place;
    }

    private void OnEnable() => Tags.Add(this);

    private void OnDisable() {
        Tags.Remove(this);
        _raise = _raiseTo = 0f;
        // The object is reused for another player
        _height = UsualHeight;
        _figure = null;
        if (_shown < 1f && _text != null) _text.alpha = 1f;
        _shown = 1f;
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

        return new Rect((Vector2) Place() - size / 2f, size);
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

        if (selfTransform.parent != null) FollowFigure();
        FindRows();
        _raise = Mathf.MoveTowards(_raise, _raiseTo, RowSpeed * Time.unscaledDeltaTime);
        if (selfTransform.parent != null) {
            selfTransform.position = OnScreen(Place() + Vector3.up * _raise);
        }

        FadeForPrompts();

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
    /// Keep the name clear of the head in every pose, crest and skin: the top of what is drawn of the player says where
    /// the head is.
    /// </summary>
    private void FollowFigure() {
        var player = transform.parent;
        if (_figure == null) {
            // The own player draws itself; another one has a child that does
            var sprite = player.GetComponent<tk2dSprite>();
            if (sprite == null && player.Find(PlayerManager.PlayerObjectPrefabName) is { } child) {
                sprite = child.GetComponent<tk2dSprite>();
            }

            if (sprite != null) _figure = sprite.GetComponent<Renderer>();
        }

        var wanted = UsualHeight;
        var top = 0f;
        if (_figure != null && _figure.enabled && _figure.gameObject.activeInHierarchy &&
            _figure.bounds.size.y > 0f) {
            top = _figure.bounds.max.y - player.position.y;
            wanted = Mathf.Clamp(top + Clearance + HalfHeight(), LowestHeight, HighestHeight);
        }

        if (wanted >= _height - 0.05f) {
            _highSince = Time.unscaledTime;
            _height = Mathf.MoveTowards(_height, wanted, RiseSpeed * Time.unscaledDeltaTime);
        } else if (Time.unscaledTime - _highSince > FallDelay) {
            _height = Mathf.MoveTowards(_height, wanted, FallSpeed * Time.unscaledDeltaTime);
        }

        if (_text == null || Mathf.Abs(_height - _loggedHeight) < 0.25f || Time.unscaledTime - _loggedAt < 1f) return;

        _loggedHeight = _height;
        _loggedAt = Time.unscaledTime;
        TestEventLog.Log("name_tag_height", ("name", _text.text), ("height", _height), ("figureTop", top));
    }

    private float HalfHeight() {
        if (_text == null) _text = GetComponent<TextMeshPro>();
        if (_text == null || _text.textInfo == null || _text.textInfo.characterCount == 0) return 0.2f;

        var half = _text.textBounds.size.y * Mathf.Abs(transform.lossyScale.y) / 2f;
        return half is > 0f and < 2f ? half : 0.2f;
    }

    /// <summary>The game's prompt says what a button does: a name that would lie over it gives way.</summary>
    private void FadeForPrompts() {
        if (Prompts.Count == 0 && _shown >= 1f) return;

        var wanted = CoversPrompt() ? 0f : 1f;
        if (Mathf.Approximately(wanted, _shown) && wanted >= 1f) return;

        if (wanted < 1f && _shown >= 1f) TestEventLog.Log("name_tag_under_prompt", ("name", _text!.text));
        _shown = Mathf.MoveTowards(_shown, wanted, Time.unscaledDeltaTime / FadeTime);
        // Every frame while faded: a change of team colour brings the name back
        if (_text != null) _text.alpha = _shown;
    }

    private bool CoversPrompt() {
        Prompts.RemoveAll(p => p.Prompt == null || !p.Prompt.isActiveAndEnabled || !p.Prompt.IsVisible);
        if (Prompts.Count == 0 || Area() is not { } area) return false;

        var cameras = GameCameras.SilentInstance;
        if (cameras == null || cameras.mainCamera == null || cameras.hudCamera == null) return false;

        // The name is in the world, the prompt on the HUD: compared as places on the screen
        var centre = transform.position;
        var half = (Vector3) (area.size / 2f);
        var name = OnView(cameras.mainCamera, centre - half, centre + half);

        foreach (var (_, parts) in Prompts) {
            Bounds? drawn = null;
            foreach (var part in parts) {
                if (part == null || !part.enabled || !part.gameObject.activeInHierarchy ||
                    part.bounds.size == Vector3.zero) continue;

                if (drawn is not { } sum) {
                    drawn = part.bounds;
                    continue;
                }

                sum.Encapsulate(part.bounds);
                drawn = sum;
            }

            if (drawn is { } prompt && name.Overlaps(OnView(cameras.hudCamera, prompt.min, prompt.max))) return true;
        }

        return false;
    }

    private static Rect OnView(Camera camera, Vector3 min, Vector3 max) {
        Vector2 from = camera.WorldToViewportPoint(min);
        Vector2 to = camera.WorldToViewportPoint(max);
        return Rect.MinMaxRect(from.x, from.y, to.x, to.y);
    }

    /// <summary>A player at the upper edge keeps their name in view. One above the screen takes the name along.</summary>
    private Vector3 OnScreen(Vector3 place) {
        var cameras = GameCameras.SilentInstance;
        var camera = cameras != null ? cameras.mainCamera : null;
        if (camera == null) return place;

        var top = camera.ViewportToWorldPoint(new Vector3(0.5f, 1f, place.z - camera.transform.position.z)).y;
        if (transform.parent.position.y < top) place.y = Mathf.Min(place.y, top - HalfHeight() - Clearance);
        return place;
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
