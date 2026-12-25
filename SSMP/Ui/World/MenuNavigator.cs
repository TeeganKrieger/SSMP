using System;
using System.Collections.Generic;
using SSMP.Ui.Component;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using W = SSMP.Ui.World.WorldWidgets;

namespace SSMP.Ui.World;

/// <summary>
/// Keyboard and controller for the multiplayer menu, which was made for the mouse. Whatever can be clicked and is on
/// show can be reached with the directions and pressed; text fields open the same name dialog as the world menus. A
/// frame shows the selection until the mouse is moved.
/// </summary>
internal class MenuNavigator {
    private const float InputDelay = 0.25f;
    private const float Border = 3f;

    /// <summary>The text fields and what they ask for, filled in by the menu that makes them.</summary>
    private static readonly Dictionary<GameObject, (IInputComponent Input, string Title)> Fields = new();

    public static void Register(IInputComponent input, string title) {
        if (input is Component.Component component) Fields[component.GameObject] = (input, title);
    }

    /// <summary>The panels that take the selection when they open, with the button that gives it back.</summary>
    private static readonly List<(GameObject Panel, GameObject Opener)> Panels = [];

    public static void RegisterPanel(GameObject panel, GameObject opener) => Panels.Add((panel, opener));

    private GameObject? _openPanel;

    /// <summary>The selection to come back to when another menu over this one closes.</summary>
    private RectTransform? _returnTo;

    private readonly Action _leaveMenu;
    private readonly WorldScreen _dialog = new();
    private readonly List<RectTransform> _items = [];

    private bool _active;
    private RectTransform? _focus;
    private Vector2 _lastPlace;
    /// <summary>The frame is shown and the object looks hovered. Not while the mouse is used.</summary>
    private bool _marked;
    private RectTransform? _hovered;
    /// <summary>Hidden while it looked hovered: told when it is back that it no longer is.</summary>
    private readonly HashSet<RectTransform> _stillHovered = [];
    private RectTransform? _frame;
    private Vector3 _mouse;
    private float _ignoreUntil;
    private bool _wasTyping;

    public MenuNavigator(Action leaveMenu) {
        _leaveMenu = leaveMenu;
    }

    /// <summary>The menu is about to be hidden for another one: keep the selection for the way back.</summary>
    public void Remember() => _returnTo = _focus;

    /// <summary>Call every frame.</summary>
    /// <param name="menuShown">Whether the multiplayer menu is on show.</param>
    public void Update(bool menuShown) {
        if (!menuShown) {
            Deactivate();
            return;
        }

        if (!_active) {
            _active = true;
            _focus = _returnTo;
            _returnTo = null;
            // For a controller from the start; keyboard and mouse share a player, so the first key shows it
            _marked = !Platform.Current.WasLastInputKeyboard;
            _mouse = Input.mousePosition;
            _ignoreUntil = Time.unscaledTime + InputDelay;
        }

        if (_dialog.IsOpen) {
            Mark(false);
            _ignoreUntil = Time.unscaledTime + InputDelay;
            return;
        }

        var events = EventSystem.current;
        var selected = events != null ? events.currentSelectedGameObject : null;
        var field = selected != null ? selected.GetComponent<InputField>() : null;
        var typing = field != null && field.isFocused;
        if (events != null) {
            events.sendNavigationEvents = false;
            // Nothing behind the menu may be selected, or a press would reach it
            if (!typing && selected != null) events.SetSelectedGameObject(null);
        }

        // A field that was clicked takes the keyboard: its letters are no menu buttons, also in the frame it ends
        var wasTyping = _wasTyping;
        _wasTyping = typing;
        if (typing || wasTyping) {
            Mark(false);
            return;
        }

        Collect();
        FollowPanels();
        KeepFocus();

        var mouseMoved = (Input.mousePosition - _mouse).sqrMagnitude > 4f;
        _mouse = Input.mousePosition;
        var clicked = Input.GetMouseButtonDown(0);
        if (mouseMoved || clicked) _marked = false;

        if (!clicked && Time.unscaledTime >= _ignoreUntil) Act();

        Mark(_active && _marked);
    }

    private void Act() {
        var input = MenuInput.Read();
        var handler = global::InputHandler.Instance;
        var pause = handler != null && handler.inputActions.Pause.WasPressed;
        if (input.Cancel || pause) {
            Back();
            return;
        }

        if (!input.Any || _focus == null) return;

        // The first press after the mouse only shows where one is
        if (!_marked) {
            _marked = true;
            PlaySelect();
            return;
        }

        if (input.Submit) Press(_focus);
        else if (Next(input.X, input.Y) is { } next) {
            _focus = next;
            ScrollTo(next);
            PlaySelect();
        }
    }

    private void Back() {
        PlayCancel();
        // A sub menu has its own way back; else back to the main menu, as with Escape before
        foreach (var item in _items) {
            var button = item.GetComponent<Button>();
            if (button == null) continue;

            var label = item.GetComponentInChildren<Text>();
            if (item.name != "BackButton" && !(label != null && label.text == "CANCEL")) continue;

            button.onClick.Invoke();
            return;
        }

        _leaveMenu();
    }

    private void Collect() {
        _items.Clear();
        var root = UiManager.UiGameObject;
        if (root == null) return;

        foreach (var behaviour in root.GetComponentsInChildren<Selectable>()) {
            // Buttons of the sub menus and the text fields
            if (behaviour is Button or InputField) Add(behaviour.transform);
        }

        foreach (var trigger in root.GetComponentsInChildren<EventTrigger>()) {
            if (trigger.GetComponent<InputField>() == null &&
                trigger.triggers.Exists(t => t.eventID == EventTriggerType.PointerUp)) {
                Add(trigger.transform);
            }
        }

        void Add(Transform item) {
            if (item is RectTransform rect) _items.Add(rect);
        }
    }

    /// <summary>Into a panel as it opens, and back to its button as it closes.</summary>
    private void FollowPanels() {
        var open = Panels.Find(p => p.Panel != null && p.Panel.activeInHierarchy);
        if (open.Panel == _openPanel) return;

        var closed = _openPanel;
        _openPanel = open.Panel;
        if (open.Panel != null) {
            // Its first item from the top left
            var best = float.MaxValue;
            foreach (var item in _items) {
                if (!item.IsChildOf(open.Panel.transform)) continue;

                var place = Centre(item);
                var score = -place.y * 10000f + place.x;
                if (score >= best) continue;

                best = score;
                _focus = item;
            }
        } else if (Panels.Find(p => p.Panel == closed).Opener is { } opener) {
            foreach (var item in _items) {
                if (item.gameObject == opener) _focus = item;
            }
        }
    }

    private void KeepFocus() {
        if (_focus != null && _focus.gameObject.activeInHierarchy && _items.Contains(_focus)) {
            _lastPlace = Centre(_focus);
            return;
        }

        var had = !ReferenceEquals(_focus, null);
        _focus = null;
        var best = float.MaxValue;
        foreach (var item in _items) {
            var place = Centre(item);
            // What took the place of the last selection, else the first one from the top left
            var score = had ? (place - _lastPlace).sqrMagnitude : -place.y * 10000f + place.x;
            if (score >= best) continue;

            best = score;
            _focus = item;
        }

        if (_focus != null) _lastPlace = Centre(_focus);
    }

    /// <summary>Sideways within the line, up and down to the nearest line and there to the nearest one.</summary>
    private RectTransform? Next(int x, int y) {
        if (_focus == null) return null;

        var from = Centre(_focus);
        var height = Height(_focus);
        var scroll = _focus.GetComponentInParent<ScrollRect>();

        // Inside a list, stay in it as long as it goes on in that direction
        var inList = scroll != null ? Find(item => item.GetComponentInParent<ScrollRect>() == scroll) : null;
        return inList ?? Find(item => {
            var list = item.GetComponentInParent<ScrollRect>();
            // What is scrolled out of sight cannot be reached from outside its list
            return list == null || list == scroll || InView(list, item);
        });

        RectTransform? Find(Func<RectTransform, bool> allowed) {
            RectTransform? best = null;
            var bestScore = float.MaxValue;
            foreach (var item in _items) {
                if (item == _focus || !allowed(item)) continue;

                var delta = Centre(item) - from;
                var line = (Height(item) + height) / 3f;
                float score;
                if (y != 0) {
                    // Screen positions go up, the directions go down
                    var along = -delta.y * y;
                    if (along <= line) continue;

                    score = Mathf.Round(along / line) * 100000f + Mathf.Abs(delta.x);
                } else {
                    var along = delta.x * x;
                    if (along <= 1f || Mathf.Abs(delta.y) > line) continue;

                    score = along;
                }

                if (score >= bestScore) continue;

                bestScore = score;
                best = item;
            }

            return best;
        }
    }

    private void Press(RectTransform item) {
        PlaySubmit();
        if (Fields.TryGetValue(item.gameObject, out var field)) {
            Type(item.GetComponent<InputField>(), field.Input, field.Title);
            return;
        }

        if (item.GetComponent<Button>() is { } button) {
            if (button.interactable) button.onClick.Invoke();
            return;
        }

        // As a mouse click: the components look at all three
        var data = new PointerEventData(EventSystem.current);
        var target = item.gameObject;
        ExecuteEvents.Execute(target, data, ExecuteEvents.pointerEnterHandler);
        ExecuteEvents.Execute(target, data, ExecuteEvents.pointerDownHandler);
        ExecuteEvents.Execute(target, data, ExecuteEvents.pointerUpHandler);
    }

    private void Type(InputField field, IInputComponent input, string title) {
        TestEventLog.Log("menu_text_entry", ("field", title));
        var limit = field.characterLimit > 0 ? field.characterLimit : 64;
        _dialog.Show(new Page { Id = "text", Bare = true });
        _dialog.AskName(
            title, input.GetInput(),
            text => {
                input.SetInput(text);
                _dialog.Close();
            },
            _dialog.Close,
            // The rules of the field itself
            (text, letter) => field.onValidateInput == null ||
                              field.onValidateInput(text, text.Length, letter) != '\0',
            limit, true, input is HiddenInputComponent
        );
    }

    /// <summary>Show or hide the frame and the hovered look.</summary>
    private void Mark(bool shown) {
        var wanted = shown && _focus != null ? _focus : null;
        if (_hovered != wanted) {
            if (_hovered != null) _stillHovered.Add(_hovered);
            if (wanted != null) {
                _stillHovered.Remove(wanted);
                var data = new PointerEventData(EventSystem.current);
                ExecuteEvents.Execute(wanted.gameObject, data, ExecuteEvents.pointerEnterHandler);
            }

            _hovered = wanted;
        }

        Unhover();

        if (wanted == null) {
            if (_frame != null) _frame.gameObject.SetActive(false);
            return;
        }

        if (_frame == null) _frame = CreateFrame();

        var corners = new Vector3[4];
        wanted.GetWorldCorners(corners);
        var scale = _frame.lossyScale.x > 0f ? _frame.lossyScale.x : 1f;
        _frame.gameObject.SetActive(true);
        _frame.SetAsLastSibling();
        _frame.position = (corners[0] + corners[2]) / 2f;
        _frame.sizeDelta = (Vector2) (corners[2] - corners[0]) / scale + new Vector2(Border * 2f, Border * 2f);
    }

    private void Unhover() {
        _stillHovered.RemoveWhere(item => {
            if (item == null) return true;
            // An inactive object gets no events: later
            if (!item.gameObject.activeInHierarchy) return false;

            // The mouse really is over it: leaving is then the mouse's own doing
            if (!RectTransformUtility.RectangleContainsScreenPoint(item, Input.mousePosition, null)) {
                var data = new PointerEventData(EventSystem.current);
                ExecuteEvents.Execute(item.gameObject, data, ExecuteEvents.pointerExitHandler);
            }

            return true;
        });
    }

    /// <summary>Four lines that stretch with their parent and let the mouse through.</summary>
    private static RectTransform CreateFrame() {
        var frame = W.Empty(UiManager.UiGameObject!.transform, "SSMP_MenuSelection", 0f, 0f, 0f, 0f);
        Line(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, Border));
        Line(new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, Border));
        Line(new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(Border, 0f));
        Line(new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(Border, 0f));
        return frame;

        void Line(Vector2 min, Vector2 max, Vector2 size) {
            var line = W.Box(frame, "Line", 0f, 0f, 0f, 0f, W.Gold);
            line.anchorMin = min;
            line.anchorMax = max;
            line.sizeDelta = size;
            line.GetComponent<Image>().raycastTarget = false;
        }
    }

    private void Deactivate() {
        if (!_active) return;

        _active = false;
        _openPanel = null;
        _dialog.Close();
        Mark(false);
        if (_frame != null) Object.Destroy(_frame.gameObject);
        _frame = null;
        _focus = null;
        if (EventSystem.current != null) EventSystem.current.sendNavigationEvents = MenuInput.GameTakesInput;
    }

    private static Vector2 Centre(RectTransform item) => item.TransformPoint(item.rect.center);

    private static float Height(RectTransform item) => item.rect.height * item.lossyScale.y;

    private static bool InView(ScrollRect list, RectTransform item) {
        var view = list.viewport;
        return view == null || view.rect.Contains((Vector2) view.InverseTransformPoint(Centre(item)));
    }

    private static void ScrollTo(RectTransform item) {
        var list = item.GetComponentInParent<ScrollRect>();
        if (list == null || list.viewport == null || list.content == null) return;

        var view = list.viewport;
        var y = view.InverseTransformPoint(Centre(item)).y;
        var half = item.rect.height / 2f + 4f;
        var move = y + half > view.rect.yMax ? view.rect.yMax - y - half
            : y - half < view.rect.yMin ? view.rect.yMin - y + half
            : 0f;
        if (move != 0f) list.content.anchoredPosition += new Vector2(0f, move);
    }

    private static MenuAudioController? Audio() {
        var ui = global::UIManager.instance;
        return ui != null && ui.uiAudioPlayer != null ? ui.uiAudioPlayer : null;
    }

    private static void PlaySelect() => Audio()?.PlaySelect();

    private static void PlaySubmit() => Audio()?.PlaySubmit();

    private static void PlayCancel() => Audio()?.PlayCancel();
}
