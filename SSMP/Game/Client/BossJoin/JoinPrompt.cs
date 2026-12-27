// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using GlobalEnums;
using SSMP.Util;
using TeamCherry.NestedFadeGroup;
using TMProOld;
using UnityEngine;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;

namespace SSMP.Game.Client.BossJoin;

/// <summary>
/// The join offer in the look of the game's own button prompts ("Hold [button] Bind"): an own copy of the prompt object
/// (<c>ControlReminder</c>), so that no prompt of the game is replaced by it or removes it. The copy loses the game's
/// script and fade parts; this component fades and places it.
/// </summary>
internal class JoinPrompt : MonoBehaviour {
    private const float FadeInSeconds = 1f;
    private const float FadeOutSeconds = 0.5f;

    /// <summary>Size of the small form, as part of the large one.</summary>
    private const float SmallScale = 0.75f;

    /// <summary>Height of the small form on the screen, from the bottom.</summary>
    private const float SmallHeight = 0.06f;

    /// <summary>How far the offer moves up while a prompt of the game is shown, in units of the HUD.</summary>
    private const float Raise = 2.4f;

    /// <summary>Width of the content that the backboard of the game's prompt is made for, in units of the HUD.</summary>
    private const float BackboardContent = 6f;

    private const BindingFlags Members = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    private static JoinPrompt? _instance;
    private static float _nextSearch;
    private static bool _missingLogged;

    /// <summary>Drawing it failed: the offer is the plain text from then on.</summary>
    private static bool _broken;

    private LayoutGroup? _layout;
    private ActionButtonIcon _icon = null!;
    private TMP_Text _promptText = null!;
    private TMP_Text _actionText = null!;
    private Transform _game = null!;
    private readonly List<(TMP_Text Text, MeshRenderer Mesh, float Alpha)> _texts = [];
    private readonly List<(SpriteRenderer Sprite, float Alpha)> _sprites = [];
    private SpriteRenderer? _backboard;
    private Vector3 _backboardScale;
    private Vector3 _backboardPosition;
    private Vector3 _home;
    private Vector3 _scale;

    private bool _visible;
    private bool _small;
    private bool _button;
    private float _alpha;
    private InControl.BindingSourceType _device;

    private HeroActionButton _action = HeroActionButton.DREAM_NAIL;

    /// <summary>How much higher than usual the small form stands, as part of the screen's height.</summary>
    public float Lift;

    /// <summary>Also shown while the game's display is away, as it can be while watching.</summary>
    public bool WithoutHud;

    /// <summary>A thing in the world that the small form stands over, instead of low on the screen.</summary>
    public Transform? Over;

    /// <summary>How far above <see cref="Over"/>, in units of the world.</summary>
    private const float OverHeight = 2.3f;

    /// <summary>A prompt of its own for another offer, null while the game's object is not there.</summary>
    public static JoinPrompt? Create() {
        if (_broken) return null;

        try {
            return Build(out _);
        } catch (Exception e) {
            Logger.Debug($"Prompt: {e}");
            return null;
        }
    }

    /// <summary>
    /// The prompt, built on first use; null while the game's object is not there.
    /// </summary>
    public static JoinPrompt? Get() {
        if (_broken) return null;
        if (_instance != null) return _instance;
        if (Time.unscaledTime < _nextSearch) return null;

        _nextSearch = Time.unscaledTime + 2f;
        string why;
        try {
            _instance = Build(out why);
        } catch (Exception e) {
            why = e.Message;
            Logger.Debug($"Join prompt: {e}");
        }

        if (_instance == null && !_missingLogged) {
            _missingLogged = true;
            Logger.Info($"The game's button prompt is not available, the join offer is plain text: {why}");
            TestEventLog.Log("join_prompt_missing", ("why", why));
        }

        return _instance;
    }

    private static JoinPrompt? Build(out string why) {
        var source = Resources.FindObjectsOfTypeAll<ControlReminder>()
                              .FirstOrDefault(r => r.gameObject.scene.IsValid());
        if (source == null) {
            why = "no ControlReminder";
            return null;
        }

        // Copied under an inactive object: no script of the copy wakes up, so it never listens to the game's events
        var holder = new GameObject("SSMP Join Prompt Holder");
        holder.SetActive(false);
        try {
            var copy = Instantiate(source.gameObject, holder.transform);
            copy.name = "SSMP Join Prompt";

            var reminder = copy.GetComponent<ControlReminder>();
            var template = Field<ControlReminderSingle>(reminder, "singleTemplate");
            var layout = Field<LayoutGroup>(reminder, "layoutGroup");
            var doubleParent = Field<GameObject>(reminder, "doubleParent");
            var icon = Field<ActionButtonIcon>(template, "actionIcon");
            var promptText = Field<TMP_Text>(template, "actionPromptText");
            var actionText = Field<TMP_Text>(template, "actionText");
            if (template == null || icon == null || promptText == null || actionText == null || doubleParent == null) {
                why = "its parts were not found";
                return null;
            }

            foreach (var other in copy.GetComponentsInChildren<ControlReminderSingle>(true)) {
                if (other != template) DestroyImmediate(other.gameObject);
            }

            doubleParent.SetActive(false);
            DestroyImmediate(reminder);
            foreach (var register in copy.GetComponentsInChildren<EventRegister>(true)) DestroyImmediate(register);
            // The fade parts hold how opaque each part is (the backboard is half clear). They go, so that only this
            // component writes the alpha: in a copy they do not do it again. The parts that use others go first
            var alphas = copy.GetComponentsInChildren<NestedFadeGroupBase>(true)
                             .Where(f => f.gameObject != copy)
                             .GroupBy(f => f.gameObject)
                             .ToDictionary(g => g.Key, g => g.First().AlphaSelf);
            var fades = copy.GetComponentsInChildren<NestedFadeGroupBase>(true);
            foreach (var fade in fades.OrderBy(f => f is NestedFadeGroup ? 1 : 0)) DestroyImmediate(fade);
            // The template is that component: its object has to be taken before it goes
            var single = template.gameObject;
            DestroyImmediate(template);
            single.SetActive(true);

            var view = copy.AddComponent<JoinPrompt>();
            view._layout = layout;
            view._icon = icon;
            view._promptText = promptText;
            view._actionText = actionText;
            view._game = source.transform;
            foreach (var text in copy.GetComponentsInChildren<TMP_Text>(true)) {
                if (text.transform.IsChildOf(doubleParent!.transform)) continue;

                view._texts.Add((text, text.GetComponent<MeshRenderer>(),
                    alphas.GetValueOrDefault(text.gameObject, 1f)));
            }

            foreach (var sprite in copy.GetComponentsInChildren<SpriteRenderer>(true)) {
                if (sprite.transform.IsChildOf(doubleParent!.transform)) continue;

                view._sprites.Add((sprite, alphas.GetValueOrDefault(sprite.gameObject, 1f)));
                if (sprite.name != "Backboard") continue;

                view._backboard = sprite;
                view._backboardScale = sprite.transform.localScale;
                view._backboardPosition = sprite.transform.localPosition;
            }

            view._home = source.transform.localPosition;
            view._scale = source.transform.localScale;
            // The game shrinks its own to nothing while the player is dead
            if (Mathf.Abs(view._scale.x) < 0.1f || Mathf.Abs(view._scale.y) < 0.1f) view._scale = Vector3.one;
            icon.liveUpdate = true;

            copy.SetActive(false);
            copy.transform.SetParent(source.transform.parent, false);
            copy.transform.localPosition = view._home;

            why = "";
            LogSource(source);
            return view;
        } finally {
            Destroy(holder);
        }
    }

    private static T? Field<T>(object? owner, string name) where T : class =>
        owner?.GetType().GetField(name, Members)?.GetValue(owner) as T;

    /// <summary>What was copied, and the prompts of the game's object: the first Bind is one of them.</summary>
    private static void LogSource(ControlReminder source) {
        var configs = Field<ControlReminder.SingleConfig[]>(source, "singleConfigs") ?? [];
        var prompts = new List<string>();
        foreach (var config in configs) {
            try {
                prompts.Add($"{config.AppearEvent}: {(string) config.Text} [{config.Button}]");
            } catch (Exception) {
                prompts.Add(config.AppearEvent);
            }
        }

        TestEventLog.Log(
            "join_prompt_source", ("object", source.gameObject.name), ("prompts", prompts),
            ("layer", source.gameObject.layer)
        );
    }

    /// <summary>
    /// Show the offer, or change what it says.
    /// </summary>
    /// <param name="prompt">The word at the button ("Double tap"), empty for none.</param>
    /// <param name="text">What it is about.</param>
    /// <param name="button">Whether the picture of a button belongs to it.</param>
    /// <param name="small">The small form out of the way.</param>
    /// <param name="action">Which button.</param>
    public void Show(
        string prompt, string text, bool button, bool small, HeroActionButton action = HeroActionButton.DREAM_NAIL
    ) {
        if (!_visible || _small != small) {
            var cameras = GameCameras.SilentInstance;
            TestEventLog.Log(
                "join_prompt", ("state", small ? "small" : "large"), ("prompt", prompt), ("text", text),
                ("button", button), ("hud", cameras != null && cameras.IsHudVisible)
            );
        }

        var changed = !gameObject.activeSelf || _button != button || _promptText.text != prompt ||
                      _actionText.text != text || _action != action;
        _action = action;
        _visible = true;
        _small = small;
        _button = button;
        if (!changed) return;

        gameObject.SetActive(true);
        _icon.gameObject.SetActive(button);
        _promptText.text = prompt;
        _actionText.text = text;
        if (button) _icon.SetAction(action);
        _promptText.ForceMeshUpdate();
        _actionText.ForceMeshUpdate();
    }

    public void Hide(bool instant) {
        if (_visible) TestEventLog.Log("join_prompt", ("state", "hidden"));
        _visible = false;
        if (instant) {
            _alpha = 0f;
            gameObject.SetActive(false);
        }
    }

    private void LateUpdate() {
        try {
            var cameras = GameCameras.SilentInstance;
            // A talk or a cutscene takes the HUD away, and the prompt with it
            var target = _visible && cameras != null && (WithoutHud || cameras.IsHudVisible) ? 1f : 0f;
            _alpha = Mathf.MoveTowards(
                _alpha, target, Time.unscaledDeltaTime / (target > _alpha ? FadeInSeconds : FadeOutSeconds)
            );
            if (!_visible && _alpha <= 0f) {
                gameObject.SetActive(false);
                return;
            }

            // Another device, or another binding after a change in the menu
            var input = InputHandler.Instance;
            if (_button && input != null && _device != input.lastActiveController) {
                _device = input.lastActiveController;
                _icon.RefreshButtonIcon();
            }

            ApplyAlpha();
            if (_layout != null) _layout.ForceUpdateLayoutNoCanvas();
            Place(cameras == null ? null : cameras.hudCamera);
        } catch (Exception e) {
            Logger.Warn($"Could not draw the join prompt: {e.Message}");
            _broken = true;
            gameObject.SetActive(false);
        }
    }

    private void ApplyAlpha() {
        foreach (var (text, mesh, full) in _texts) {
            var colour = text.color;
            var alpha = _alpha * full;
            if (!Mathf.Approximately(colour.a, alpha)) {
                colour.a = alpha;
                text.color = colour;
            }

            mesh.enabled = alpha > 0f;
        }

        foreach (var (sprite, full) in _sprites) {
            var colour = sprite.color;
            colour.a = _alpha * full;
            sprite.color = colour;
            sprite.enabled = colour.a > 0f;
        }
    }

    /// <summary>
    /// Centre the offer on the screen: the game's prompts are made for one word, ours reaches further to the right.
    /// The large form keeps the height of the game's prompts, the small one stands lower. Both move above a prompt of
    /// the game.
    /// </summary>
    private void Place(Camera? hudCamera) {
        transform.localScale = _small ? _scale * SmallScale : _scale;
        transform.localPosition = _home;
        if (_backboard != null) {
            _backboard.transform.localScale = _backboardScale;
            _backboard.transform.localPosition = _backboardPosition;
        }

        if (hudCamera == null || Content() is not { } shown) return;

        var depth = hudCamera.WorldToViewportPoint(shown.center).z;
        var goal = hudCamera.ViewportToWorldPoint(new Vector3(0.5f, SmallHeight + Lift, depth));
        var move = new Vector3(goal.x - shown.center.x, _small ? goal.y - shown.center.y : 0f, 0f);
        var cameras = GameCameras.SilentInstance;
        if (_small && Over != null && cameras != null && cameras.mainCamera != null) {
            var seen = cameras.mainCamera.WorldToViewportPoint(Over.position + Vector3.up * OverHeight);
            move = hudCamera.ViewportToWorldPoint(new Vector3(seen.x, seen.y, depth)) - shown.center;
            move.z = 0f;
        } else if (GamePromptShown()) move.y += Raise;
        transform.position += move;

        if (_backboard == null) return;

        var wider = Mathf.Max(1f, shown.size.x / transform.localScale.x / BackboardContent);
        _backboard.transform.localScale = Vector3.Scale(_backboardScale, new Vector3(wider, 1f, 1f));
        var at = _backboard.transform.position;
        at.x = shown.center.x + move.x;
        _backboard.transform.position = at;
    }

    /// <summary>What the offer covers, without its backboard.</summary>
    private Bounds? Content() {
        Bounds? bounds = null;
        foreach (var (text, mesh, _) in _texts) {
            // Not the bounds of the mesh: its unused corners lie in the middle of the text's box, which is far wider
            // than what is written, and would push the offer to the left
            if (text.text.Length == 0 || text.textInfo.characterCount == 0) continue;

            var letters = text.textBounds;
            var written = new Bounds(text.transform.TransformPoint(letters.min), Vector3.zero);
            written.Encapsulate(text.transform.TransformPoint(letters.max));
            Add(mesh, written);
        }

        foreach (var (sprite, _) in _sprites) {
            if (sprite != _backboard) Add(sprite, sprite.bounds);
        }

        return bounds;

        void Add(Renderer drawn, Bounds covered) {
            if (!drawn.enabled || !drawn.gameObject.activeInHierarchy || covered.size == Vector3.zero) return;

            if (bounds is { } all) {
                all.Encapsulate(covered);
                bounds = all;
            } else {
                bounds = covered;
            }
        }
    }

    private bool GamePromptShown() {
        if (_game == null) return false;

        foreach (Transform child in _game) {
            if (child.gameObject.activeSelf) return true;
        }

        return false;
    }
}
