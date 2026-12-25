using System;
using System.Collections.Generic;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using W = SSMP.Ui.World.WorldWidgets;

namespace SSMP.Ui.World;

/// <summary>An entry of the list of a <see cref="Page"/>.</summary>
internal class PageRow {
    public string Key = "";
    public string Title = "";
    public string Right = "";
    public string Detail = "";
    public string Tag = "";
    public bool Enabled = true;
    /// <summary>Compact rows: the right text has arrows, which call <see cref="Page.Adjust"/>.</summary>
    public bool Arrows;
    /// <summary>Compact rows: the right text stands out, as a value that was changed.</summary>
    public bool Marked;
}

internal class PageButton {
    public string Label = "";
    public Action Press = () => { };
    public bool Enabled = true;
    /// <summary>Not null: also greyed unless the selected row passes.</summary>
    public Func<PageRow?, bool>? For;
}

/// <summary>What a screen shows. Set anew with every change; the selection is kept.</summary>
internal class Page {
    public string Id = "";
    public string Title = "";
    public string Notice = "";
    public string Error = "";
    public string Empty = "";
    public List<PageRow> Rows = [];
    public List<PageButton> Buttons = [];
    /// <summary>The row to select when the page is shown first. Without rows the second button is focused.</summary>
    public string? Select;
    public Action<PageRow> Choose = _ => { };
    public Action Back = () => { };
    /// <summary>Waiting for the server: nothing can be chosen, going back only after a while.</summary>
    public bool Busy;
    /// <summary>Not empty: work is going on, shown as this text. No input at all, going back neither.</summary>
    public string Locked = "";
    /// <summary>No page is drawn: only a dialog over what is there.</summary>
    public bool Bare;
    /// <summary>One line per row, with a line of help under the list.</summary>
    public bool Compact;
    /// <summary>Compact rows as the entries of the pause menu: only the title, in the middle.</summary>
    public bool Centred;
    /// <summary>What the selected row says under the list, if compact.</summary>
    public Func<PageRow, string>? Help;
    /// <summary>Not null: left and right change the selected row instead of leading to the buttons.</summary>
    public Action<PageRow, int>? Adjust;
}

/// <summary>
/// One menu over the whole screen: a title, a list of any length, a row of buttons and questions on top. It reads
/// keyboard, controller and mouse itself, the same way for each, and does not use the game's event system.
/// </summary>
internal class WorldScreen {
    private const float PanelWidth = 1240f;
    private const float PanelHeight = 1060f;
    private const float RowWidth = 1140f;
    private const float RowHeight = 100f;
    private const float RowStep = 105f;
    private const int VisibleRows = 6;
    private const float ListTop = 360f;
    private const float CompactHeight = 62f;
    private const float CompactStep = 64f;
    private const int CompactVisible = 9;
    private const float CompactTitle = 448f;
    private const float CompactFleur = 388f;
    private const float CompactTop = 345f;
    private const float CompactHelp = -285f;
    private const float CompactStatus = -348f;
    private const float CompactButtons = -418f;
    private const float CompactBottomFleur = -497f;
    private const float CentredStep = 80f;
    private const float CentredTop = 190f;
    /// <summary>A compact page is this wide where the screen allows it.</summary>
    private const float CompactWidth = 1500f;
    /// <summary>From the edge of a compact row to its texts: the cursors stand in between.</summary>
    private const float CompactInset = 70f;
    private const int RowSize = 36;
    private const int ValueSize = 34;
    /// <summary>Over the game's own dimming of the pause, as its option pages have it.</summary>
    private static readonly Color CompactDim = new(0f, 0f, 0f, 0.7f);

    /// <summary>The looks of the game's option pages for compact pages, or null for plain boxes.</summary>
    public GameMenuLook? Look;

    /// <summary>Whether entries are drawn as the game does: no boxes, its cursors beside the selected one.</summary>
    private bool GameLook => _page.Compact && Look is { HasCursors: true };
    private const int NameLimit = 32;
    /// <summary>Input is ignored this long after something opened, so that one press does not answer it too.</summary>
    private const float InputDelay = 0.2f;
    private const float BusyBackDelay = 10f;
    /// <summary>A locked page whose work never reports back can be left after this, as nothing else would help.</summary>
    private const float LockedBackDelay = 120f;

    private static readonly string[] Keys = ["ABCDEFGHIJ", "KLMNOPQRST", "UVWXYZ0123", "456789'-._:"];

    private GameObject? _root;
    private RectTransform? _pageRoot;
    private RectTransform? _modalRoot;
    private Page _page = new();
    private Modal? _modal;

    private int _row;
    private int _scroll;
    private int _button;
    private int _hover = -1;
    private bool _onButtons;
    private float _ignoreUntil;
    private float _busySince;
    private Vector3 _mouse;

    /// <summary>The scroll bar of a compact page, the part of it that the list runs along, and whether it is held.</summary>
    private RectTransform? _bar;
    private float _barTop;
    private float _barHeight;
    private bool _dragging;

    /// <summary>What the mouse can point at, filled while drawing.</summary>
    private readonly List<Target> _targets = [];

    private readonly List<Target> _modalTargets = [];

    private record Target(RectTransform Rect, Action Hover, Action Click);

    private record Widget(string Label, float Width, Action Press, bool Enabled = true);

    private class Modal {
        public string Title = "";
        public string Message = "";
        /// <summary>Not null: the dialog asks for a name.</summary>
        public string? Name;
        /// <summary>The proposed name is replaced by the first letter that is typed.</summary>
        public bool Fresh;
        /// <summary>The proposal is not shown: an address that the field hides.</summary>
        public bool Hidden;
        public bool Upper = true;
        public int Limit = NameLimit;
        public Func<string, char, bool> Allowed = (_, _) => true;
        public List<List<Widget>> Grid = [];
        public int Line;
        public int Column;
        /// <summary>The copy of the game's own dialog that shows this question, if there is one.</summary>
        public GameQuestionDialog? Dialog;
        public Action Cancel = () => { };
    }

    public bool IsOpen => _root != null;

    /// <summary>Whether one of the buttons has the focus, not a row.</summary>
    public bool OnButtons => _onButtons;

    /// <summary>Whether a question or message lies over the page.</summary>
    public bool Asking => _modal != null;

    /// <summary>The width of a compact page, less on a narrow screen.</summary>
    private float Wide => Mathf.Min(CompactWidth, ((RectTransform) _root!.transform).rect.width - 260f);

    private float ValueWidth => Mathf.Min(680f, Wide * 0.45f);

    /// <summary>The room for the name of a compact row.</summary>
    private float NameWidth => Wide - ValueWidth - CompactInset * 2f;

    /// <summary>The room for its value, between the arrows.</summary>
    private float TextWidth => ValueWidth - 110f;

    /// <summary>A question is drawn as the game draws its own, in place of the page.</summary>
    private bool GameQuestion => GameLook && _modal is { Name: null };

    private int Visible => _page.Compact ? CompactVisible : VisibleRows;

    public void FocusRows() {
        if (_page.Rows.Count == 0) return;

        _onButtons = false;
        Draw();
    }

    public void FocusButton(int index) {
        if (index >= _page.Buttons.Count) return;

        _onButtons = true;
        _button = index;
        Draw();
    }

    public void Select(string key) {
        var index = _page.Rows.FindIndex(r => r.Key == key);
        if (index < 0) return;

        _row = index;
        FocusRows();
    }

    /// <summary>As the back button of the menus: closes a question, else leaves the page.</summary>
    public void Back() => GoBack();

    /// <summary>The ID of the page on show.</summary>
    public string PageId => IsOpen ? _page.Id : "";

    public void Show(Page page) {
        var isNew = !IsOpen || _page.Id != page.Id;
        var selected = !isNew && _row < _page.Rows.Count ? _page.Rows[_row].Key : page.Select;
        if (page.Busy && !(_page.Busy && !isNew)) _busySince = Time.unscaledTime;
        if (page.Locked.Length > 0) _busySince = Time.unscaledTime;

        Open();
        _page = page;

        var found = page.Rows.FindIndex(r => r.Key == selected);
        _row = found >= 0 ? found : System.Math.Max(0, System.Math.Min(isNew ? 0 : _row, page.Rows.Count - 1));
        if (isNew) {
            CloseModal();
            _scroll = 0;
            _hover = -1;
            // With nothing that can be chosen, the way to make something new is selected
            _onButtons = page.Rows.TrueForAll(r => !r.Enabled);
            _button = _onButtons ? System.Math.Min(1, page.Buttons.Count - 1) : 0;
            _ignoreUntil = Time.unscaledTime + InputDelay;
        }

        if (page.Rows.Count == 0) _onButtons = true;
        _button = System.Math.Max(0, System.Math.Min(_button, page.Buttons.Count - 1));
        // Not on a greyed button, as after the last world was deleted with the Delete button
        if (_onButtons && page.Buttons.Count > 0 && !Usable(page.Buttons[_button])) {
            var usable = page.Buttons.FindIndex(1, Usable);
            _button = System.Math.Max(0, usable);
        }
        Draw();
    }

    private bool Usable(PageButton button) => button.Enabled && (button.For == null || button.For(Selected));

    /// <summary>The row the buttons act on.</summary>
    public PageRow? Selected => _row < _page.Rows.Count ? _page.Rows[_row] : null;

    public void Close() {
        if (_root == null) return;

        CloseModal();
        Look?.Clear();
        Object.Destroy(_root);
        _root = null;
        _pageRoot = null;
        _targets.Clear();
        MonoBehaviourUtil.Instance.OnUpdateEvent -= Update;
        if (EventSystem.current != null) EventSystem.current.sendNavigationEvents = MenuInput.GameTakesInput;
    }

    public void Ask(string title, string message, Action<bool> answer, bool yesSelected = false) {
        var modal = new Modal { Title = title, Message = message, Cancel = () => Answer(false) };
        modal.Grid.Add([
            new Widget(WorldUiTexts.No, 220f, () => Answer(false)),
            new Widget(WorldUiTexts.Yes, 220f, () => Answer(true))
        ]);
        modal.Column = yesSelected ? 1 : 0;
        OpenModal(modal);
        return;

        void Answer(bool yes) {
            CloseModal();
            Draw();
            answer(yes);
        }
    }

    public void Tell(string title, string message, Action done) {
        var modal = new Modal { Title = title, Message = message, Cancel = Done };
        modal.Grid.Add([new Widget(WorldUiTexts.Ok, 220f, Done)]);
        OpenModal(modal);
        return;

        void Done() {
            CloseModal();
            Draw();
            done();
        }
    }

    /// <summary>
    /// Ask for a text. <c>cancelled</c> follows leaving without one, <c>allowed</c> says whether a letter may be added
    /// to the text so far.
    /// </summary>
    public void AskName(
        string title, string proposal, Action<string> done, Action? cancelled = null,
        Func<string, char, bool>? allowed = null, int limit = NameLimit, bool allowEmpty = false, bool hidden = false
    ) {
        var modal = new Modal {
            Title = title,
            Name = proposal.Length > limit ? proposal.Substring(0, limit) : proposal,
            Fresh = true,
            Hidden = hidden,
            Limit = limit,
            Cancel = () => {
                CloseModal();
                Draw();
                cancelled?.Invoke();
            }
        };
        if (allowed != null) modal.Allowed = allowed;
        BuildKeys(modal, Accept);
        // A controller player takes the proposal with one press
        modal.Line = modal.Grid.Count - 1;
        modal.Column = 1;
        OpenModal(modal);
        return;

        void Accept() {
            var name = modal.Name!.Trim();
            if (name.Length == 0 && !allowEmpty) return;

            CloseModal();
            Draw();
            done(name);
        }
    }

    private void BuildKeys(Modal modal, Action accept) {
        modal.Grid.Clear();
        foreach (var line in Keys) {
            var widgets = new List<Widget>();
            foreach (var letter in line) {
                var shown = modal.Upper ? letter : char.ToLowerInvariant(letter);
                widgets.Add(new Widget(shown.ToString(), 72f, () => Type(modal, shown), modal.Allowed("", shown)));
            }

            modal.Grid.Add(widgets);
        }

        modal.Grid.Add([
            new Widget(WorldUiTexts.Shift, 160f, () => {
                modal.Upper = !modal.Upper;
                BuildKeys(modal, accept);
                DrawModal();
            }),
            new Widget(WorldUiTexts.Space, 320f, () => Type(modal, ' '), modal.Allowed("", ' ')),
            new Widget(WorldUiTexts.Erase, 200f, () => Erase(modal))
        ]);
        modal.Grid.Add([
            new Widget(WorldUiTexts.Cancel, 220f, () => modal.Cancel()),
            new Widget(WorldUiTexts.Ok, 220f, accept)
        ]);
    }

    private void Type(Modal modal, char letter) {
        var text = modal.Fresh ? "" : modal.Name!;
        if (!modal.Allowed(text, letter)) return;

        if (modal.Fresh) {
            modal.Name = "";
            modal.Fresh = false;
        }

        if (modal.Name!.Length < modal.Limit) modal.Name += letter;
        DrawModal();
    }

    private void Erase(Modal modal) {
        // Erasing one letter of what is hidden would show the rest
        if (modal.Hidden && modal.Fresh) modal.Name = "";
        modal.Fresh = false;
        if (modal.Name!.Length > 0) modal.Name = modal.Name.Substring(0, modal.Name.Length - 1);
        DrawModal();
    }

    private void Open() {
        if (_root != null) return;

        _root = new GameObject("SSMP_WorldScreen");
        var rect = _root.AddComponent<RectTransform>();
        rect.SetParent(UiManager.UiGameObject!.transform, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        // Also takes the clicks that would go to what is behind
        _root.AddComponent<Image>().color = W.Dim;

        _ignoreUntil = Time.unscaledTime + InputDelay;
        _mouse = Input.mousePosition;
        MonoBehaviourUtil.Instance.OnUpdateEvent += Update;
    }

    private void OpenModal(Modal modal) {
        CloseModal();
        _modal = modal;
        _ignoreUntil = Time.unscaledTime + InputDelay;
        DrawModal();
    }

    private void CloseModal() {
        _modal = null;
        _modalTargets.Clear();
        if (_modalRoot != null) Object.Destroy(_modalRoot.gameObject);
        _modalRoot = null;
        _ignoreUntil = Time.unscaledTime + InputDelay;
    }

    private void Draw() {
        if (_root == null) return;

        _targets.Clear();
        _bar = null;
        if (_pageRoot != null) Object.Destroy(_pageRoot.gameObject);
        _pageRoot = null;
        if (_page.Bare) return;

        if (_page.Compact) _root.GetComponent<Image>().color = CompactDim;
        _pageRoot = W.Box(_root.transform, "Panel", 0f, 0f, PanelWidth, PanelHeight,
            GameLook ? Color.clear : W.PanelColor);
        if (!GameLook) W.Frame(_pageRoot, W.Edge);
        // Questions stay on top of a page that is redrawn under them
        _pageRoot.SetAsFirstSibling();

        if (_page.Compact) {
            Label(_pageRoot, _page.Title, 0f, CompactTitle, Wide, 70f, 56, GameLook ? W.Plain : W.Gold,
                Look?.TitleFont);
            if (Look == null) W.Box(_pageRoot, "Rule", 0f, CompactFleur, 500f, 2f, W.Edge);
            // A question has the ornaments to itself
            if (!GameQuestion) Look?.Fleurs(_root.transform, _page.Id, CompactFleur, CompactBottomFleur);
        } else {
            W.Line(_pageRoot, _page.Title, 0f, 480f, RowWidth, 64f, 54, W.Gold);
            W.Box(_pageRoot, "Rule", 0f, 440f, 500f, 2f, W.Edge);
        }

        if (_page.Notice.Length > 0) {
            W.Paragraph(_pageRoot, _page.Notice, 0f, 401f, RowWidth, 72f, 30, W.Faint);
        }

        DrawRows();
        DrawButtons();
        if (!GameLook) Look?.HideCursors();
        if (_bar == null || GameQuestion) Look?.HideScrollbar();

        var status = _page.Locked.Length > 0 ? _page.Locked : _page.Busy ? WorldUiTexts.Wait : _page.Error;
        if (status.Length > 0) {
            W.Line(_pageRoot, status, 0f, _page.Compact ? CompactStatus : -355f, RowWidth, 44f, 34,
                _page.Busy || _page.Locked.Length > 0 ? W.Gold : W.Error);
        }

        // The page was drawn anew under a question
        if (GameQuestion) DrawModal();
    }

    /// <summary>A whole text of a compact page, in the game's font if there is one: too long, it gets smaller.</summary>
    private static Text Label(Transform parent, string content, float x, float y, float width, float height,
        int size, Color color, Font? font, TextAnchor alignment = TextAnchor.MiddleCenter) {
        var text = W.Line(parent, "", x, y, width, height, size, color, alignment);
        if (font != null) text.font = font;
        text.text = content;
        Shrink(text, width);
        return text;
    }

    private static void Shrink(Text text, float width) {
        var wanted = text.preferredWidth;
        if (wanted <= width) return;

        text.fontSize = Mathf.FloorToInt(text.fontSize * width / wanted);
        while (text.fontSize > 8 && text.preferredWidth > width) text.fontSize--;
    }

    /// <summary>
    /// Measure names and values of a compact page as its rows would draw them: how many fit, and those that had to
    /// get smaller, with the share of their size that is left.
    /// </summary>
    public string Measure(IEnumerable<(string Text, bool Value)> texts) {
        if (_root == null || !_page.Compact) return "no compact page";

        var count = 0;
        var smaller = new List<string>();
        foreach (var (content, value) in texts) {
            var size = value ? ValueSize : RowSize;
            var text = Label(_root.transform, content, 0f, 0f, value ? TextWidth : NameWidth, 50f, size,
                Color.clear, Look?.EntryFont);
            count++;
            if (text.fontSize < size) smaller.Add($"{content}={(float) text.fontSize / size:0.00}");
            Object.Destroy(text.gameObject);
        }

        return $"checked={count} nameRoom={NameWidth:0} valueRoom={TextWidth:0} smaller={smaller.Count}" +
               (smaller.Count == 0 ? "" : ": " + string.Join("; ", smaller));
    }

    private void DrawRows() {
        var rows = _page.Rows;
        if (rows.Count == 0) {
            W.Paragraph(_pageRoot!, _page.Empty, 0f, 20f, RowWidth, 200f, 34, W.Faint);
            return;
        }

        var visible = Visible;
        var top = _page.Compact ? CompactTop : ListTop;
        var rowHeight = _page.Compact ? CompactHeight : RowHeight;
        var step = _page.Compact ? CompactStep : RowStep;

        _scroll = System.Math.Max(System.Math.Min(_scroll, _row), _row - visible + 1);
        _scroll = System.Math.Max(0, System.Math.Min(_scroll, rows.Count - visible));

        for (var i = 0; i < visible && _scroll + i < rows.Count; i++) {
            var y = top - rowHeight / 2f - i * step;
            if (_page.Centred) DrawCentredRow(_scroll + i, CentredTop - i * CentredStep);
            else if (_page.Compact) DrawCompactRow(_scroll + i, y);
            else DrawRow(_scroll + i, y);
        }

        if (_page.Help != null && Selected is { } selected) {
            var help = W.Paragraph(_pageRoot!, _page.Help(selected), 0f, CompactHelp, Wide, 84f, 38, W.Plain);
            // The default is coloured dimmer
            help.supportRichText = true;
        }

        if (rows.Count <= visible) return;

        // Where in the list one is
        var height = visible * step - (step - rowHeight);
        // Beyond the right cursor of a compact row
        var x = _page.Compact ? Wide / 2f + 62f : RowWidth / 2f + 20f;
        if (GameLook && Look!.Scrollbar(_root!.transform, x, top - height / 2f, height,
                (float) _scroll / (rows.Count - visible)) is { } bar) {
            KeepBar(bar, top, height);
            return;
        }

        var track = W.Box(_pageRoot!, "Track", x, top - height / 2f, 8f, height, W.Item);
        var thumb = System.Math.Max(30f, height * visible / rows.Count);
        var offset = (height - thumb) * _scroll / (rows.Count - visible);
        W.Box(_pageRoot!, "Thumb", x, top - offset - thumb / 2f, 8f, thumb, W.Gold);
        // Compact rows leave no room for the count under the list
        if (_page.Compact) {
            KeepBar(track, top, height);
            return;
        }

        W.Line(_pageRoot!, WorldUiTexts.Position(_row + 1, rows.Count), RowWidth / 2f - 100f, top - height - 24f,
            200f, 36f, 30, W.Faint, TextAnchor.MiddleRight);
    }

    private void KeepBar(RectTransform bar, float top, float height) {
        _bar = bar;
        _barTop = top;
        _barHeight = height;
    }

    /// <summary>A click on the scroll bar, and holding it, moves the list there.</summary>
    private bool DragBar(bool click) {
        if (!Input.GetMouseButton(0)) _dragging = false;
        if (_bar == null || _root == null || _modal != null) return false;

        var rect = (RectTransform) _root.transform;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, Input.mousePosition, null,
                out var mouse)) {
            return false;
        }

        // Wider than the track: the ornament that slides on it is
        var x = ((RectTransform) _bar.transform).anchoredPosition.x;
        if (click && Mathf.Abs(mouse.x - x) <= 36f && mouse.y <= _barTop && mouse.y >= _barTop - _barHeight) {
            _dragging = true;
        }

        if (!_dragging) return false;

        var rows = _page.Rows.Count;
        var hidden = rows - Visible;
        var scroll = Mathf.RoundToInt(Mathf.Clamp01((_barTop - mouse.y) / _barHeight) * hidden);
        if (scroll == _scroll || hidden <= 0) return true;

        _scroll = scroll;
        // The selection stays in view
        _row = Mathf.Clamp(_row, scroll, scroll + Visible - 1);
        _onButtons = false;
        Draw();
        return true;
    }

    private void DrawCentredRow(int index, float y) {
        var row = _page.Rows[index];
        var selected = index == _row && !_onButtons && _modal == null;
        var box = W.Box(_pageRoot!, "Row", 0f, y, 640f, CentredStep - 8f,
            GameLook ? Color.clear : selected ? W.ItemFocused : W.Item);
        var text = Label(box, row.Title, 0f, 0f, 600f, 60f, 42,
            !row.Enabled ? W.Disabled : selected && !GameLook ? W.Gold : W.Plain, Look?.EntryFont);
        if (selected && GameLook) {
            var half = text.preferredWidth / 2f + 40f;
            Look!.Cursors(_root!.transform, "row:" + row.Key, -half, half, y);
        }

        // As in the pause menu, pointing at an entry selects it
        _targets.Add(new Target(box, () => {
            if (_row == index && !_onButtons) return;

            _row = index;
            _onButtons = false;
            PlaySelect();
            Draw();
        }, () => ClickRow(index)));
    }

    private void DrawCompactRow(int index, float y) {
        var row = _page.Rows[index];
        var selected = index == _row;
        var focused = selected && !_onButtons && _modal == null;
        var wide = Wide;
        var box = W.Box(_pageRoot!, "Row", 0f, y, wide, CompactHeight,
            // The mouse needs something to see; the game's look has no boxes
            GameLook ? index == _hover ? new Color(1f, 1f, 1f, 0.06f) : Color.clear :
            focused ? W.ItemFocused : selected || index == _hover ? W.ItemSelected : W.Item);
        if (selected && !GameLook) W.Frame(box, focused ? W.Gold : W.Edge);
        // Kept beside the row that the buttons act on
        if (selected && GameLook && !_onButtons && _modal == null) {
            Look!.Cursors(_root!.transform, "row:" + row.Key, -wide / 2f + 12f, wide / 2f - 12f, y);
        }

        var left = -wide / 2f + CompactInset;
        var right = wide / 2f - CompactInset;
        var titleWidth = NameWidth;
        // A row that only the buttons act on has no cursors in the game's look: its title tells
        var lit = focused || (GameLook && selected);
        Label(box, row.Title, left + titleWidth / 2f, 0f, titleWidth, 50f, RowSize,
            !row.Enabled ? W.Disabled : lit ? W.Gold : W.Plain, Look?.EntryFont, TextAnchor.MiddleLeft);
        var value = !row.Enabled ? W.Disabled : row.Marked ? W.Warning : focused ? W.Gold : W.Plain;
        Label(box, row.Right, right - ValueWidth / 2f, 0f, TextWidth, 46f, ValueSize, value, Look?.EntryFont);

        if (row.Arrows && row.Enabled) {
            Arrow("<", right - ValueWidth + 24f, -1);
            Arrow(">", right - 24f, 1);
        }

        _targets.Add(new Target(box, () => HoverRow(index), () => ClickRow(index)));
        return;

        // Before the row among the targets, so that it gets the click
        void Arrow(string sign, float x, int direction) {
            var arrow = W.Empty(box, "Arrow", x, 0f, 60f, CompactHeight);
            W.Line(arrow, sign, 0f, 0f, 60f, 50f, 40, focused ? W.Gold : W.Faint);
            _targets.Add(new Target(arrow, () => HoverRow(index), () => {
                _row = index;
                _onButtons = false;
                PlaySelect();
                Draw();
                if (!_page.Busy) _page.Adjust?.Invoke(row, direction);
            }));
        }
    }

    private void HoverRow(int index) {
        if (_hover == index) return;

        _hover = index;
        Draw();
    }

    private void ClickRow(int index) {
        // A first click selects, so that the buttons can act on it; a second one chooses
        if (_row == index && !_onButtons) {
            Activate();
            return;
        }

        _row = index;
        _onButtons = false;
        PlaySelect();
        Draw();
    }

    private void DrawRow(int index, float y) {
        var row = _page.Rows[index];
        var selected = index == _row;
        var focused = selected && !_onButtons && _modal == null;
        var box = W.Box(_pageRoot!, "Row", 0f, y, RowWidth, RowHeight,
            focused ? W.ItemFocused : selected || index == _hover ? W.ItemSelected : W.Item);
        if (selected) W.Frame(box, focused ? W.Gold : W.Edge);
        if (focused) {
            // The marks on both sides, as the game's menus have them
            W.Box(box, "MarkLeft", -RowWidth / 2f + 14f, 0f, 6f, RowHeight - 30f, W.Gold);
            W.Box(box, "MarkRight", RowWidth / 2f - 14f, 0f, 6f, RowHeight - 30f, W.Gold);
        }

        var title = !row.Enabled ? W.Disabled : focused ? W.Gold : W.Plain;
        var detail = row.Enabled ? W.Faint : W.Disabled;
        const float left = -RowWidth / 2f + 34f;
        const float right = RowWidth / 2f - 34f;
        W.Line(box, row.Title, left + 350f, 22f, 700f, 46f, 40, title, TextAnchor.MiddleLeft);
        W.Line(box, row.Right, right - 170f, 22f, 340f, 40f, 32, detail, TextAnchor.MiddleRight);
        // The second line gets all the room that the tag leaves
        var tagWidth = 0f;
        if (row.Tag.Length > 0) {
            var tag = W.Line(box, row.Tag, right - 180f, -24f, 360f, 42f, 32, W.Warning, TextAnchor.MiddleRight);
            tagWidth = tag.preferredWidth + 24f;
        }

        var detailWidth = RowWidth - 68f - tagWidth;
        W.Line(box, row.Detail, left + detailWidth / 2f, -24f, detailWidth, 42f, 32, detail, TextAnchor.MiddleLeft);

        _targets.Add(new Target(box, () => HoverRow(index), () => ClickRow(index)));
    }

    private void DrawButtons() {
        var count = _page.Buttons.Count;
        if (count == 0) return;

        const float gap = 16f;
        var width = System.Math.Min(260f, (RowWidth - gap * (count - 1)) / count);
        var x = -(width * count + gap * (count - 1)) / 2f + width / 2f;
        for (var i = 0; i < count; i++) {
            var index = i;
            var button = _page.Buttons[i];
            var focused = _onButtons && i == _button && _modal == null;
            var enabled = Usable(button) && _page.Locked.Length == 0 && (!_page.Busy || i == 0);
            var y = _page.Compact ? CompactButtons : -440f;
            RectTransform box;
            if (GameLook) {
                box = GameEntry(_pageRoot!, button.Label, x, y, width, 40, focused, enabled, "button:" + i);
            } else {
                box = DrawWidget(_pageRoot!, button.Label, x, y, width, 74f, focused, enabled);
            }

            _targets.Add(new Target(box, () => {
                if (!Usable(button) || (_onButtons && _button == index)) return;

                _onButtons = true;
                _button = index;
                Draw();
            }, () => {
                if (!Usable(button)) return;

                _onButtons = true;
                _button = index;
                Activate();
            }));
            x += width + gap;
        }
    }

    /// <summary>A button as the game's menus have it: its text, and the cursors beside it while selected.</summary>
    private RectTransform GameEntry(Transform parent, string label, float x, float y, float width, int size,
        bool focused, bool enabled, string key) {
        var box = W.Empty(parent, "Button", x, y, width, 70f);
        var text = Label(box, label, 0f, 0f, width - 16f, 70f, size,
            !enabled ? W.Disabled : focused ? W.Gold : W.Plain, Look!.TitleFont);
        if (focused) {
            var half = Mathf.Min(text.preferredWidth, width - 16f) / 2f + 40f;
            Look.Cursors(_root!.transform, key, x - half, x + half, y);
        }

        return box;
    }

    /// <summary>A yes/no question as the game asks its own: in place of the page, without a box.</summary>
    private void DrawGameQuestion(Modal modal) {
        if (_pageRoot != null) _pageRoot.gameObject.SetActive(false);
        _modalRoot = W.Empty(_root!.transform, "Question", 0f, 0f, 1920f, 1080f);

        // The widgets are No and Yes, as the other dialogs have them
        var no = modal.Grid[0][0];
        var yes = modal.Grid[0][1];
        modal.Dialog = Look!.Question(_modalRoot, modal.Title, modal.Message, yes.Label, no.Label);
        if (modal.Dialog != null) {
            Look.HideFleurs();
            Answer(modal, 0, modal.Dialog.No, no);
            Answer(modal, 1, modal.Dialog.Yes, yes);
            modal.Dialog.Select(modal.Column == 1);
            return;
        }

        // Without the game's dialog: the same drawn here
        _modalRoot.sizeDelta = new Vector2(1920f, 1080f);
        _modalRoot.localScale = Vector3.one;
        Label(_modalRoot, modal.Title, 0f, 190f, Wide, 80f, 56, W.Plain, Look.TitleFont);
        Look.Fleurs(_root.transform, "question", 120f, CompactBottomFleur);
        var message = W.Paragraph(_modalRoot, modal.Message, 0f, 40f, 1100f, 90f, 40, W.Plain);
        if (Look.EntryFont != null) message.font = Look.EntryFont;

        // The game has Yes first
        var widgets = modal.Grid[0];
        for (var column = 0; column < widgets.Count; column++) {
            var widget = widgets[column];
            var first = column == 1;
            var x = Look.StackedAnswers ? 0f : first ? -160f : 160f;
            var y = Look.StackedAnswers ? first ? -80f : -160f : -110f;
            var box = GameEntry(_modalRoot, widget.Label, x, y, 260f, 44, column == modal.Column, true,
                "answer:" + column);
            Answer(modal, column, box, widget);
        }
    }

    /// <summary>The mouse on an answer of a game question.</summary>
    private void Answer(Modal modal, int column, RectTransform box, Widget widget) =>
        _modalTargets.Add(new Target(box, () => {
            if (modal.Column == column) return;

            modal.Column = column;
            PlaySelect();
            DrawModal();
        }, () => {
            modal.Column = column;
            PlaySubmit();
            widget.Press();
        }));

    private static RectTransform DrawWidget(Transform parent, string label, float x, float y, float width,
        float height, bool focused, bool enabled) {
        var box = W.Box(parent, "Button", x, y, width, height, focused ? W.ItemFocused : W.Item);
        W.Frame(box, focused ? W.Gold : W.Edge);
        W.Line(box, label, 0f, 0f, width - 16f, height, 32, !enabled ? W.Disabled : focused ? W.Gold : W.Plain);
        return box;
    }

    private void DrawModal() {
        var modal = _modal;
        if (modal == null || _root == null) return;

        // The copy of the game's dialog stays while its question is open, or its ornaments would unfold again
        if (modal.Dialog != null && _modalRoot != null) {
            if (_pageRoot != null) _pageRoot.gameObject.SetActive(false);
            modal.Dialog.Select(modal.Column == 1);
            return;
        }

        _modalTargets.Clear();
        Look?.HideCursors();
        if (_modalRoot != null) Object.Destroy(_modalRoot.gameObject);
        if (GameQuestion) {
            Look!.HideScrollbar();
            DrawGameQuestion(modal);
            return;
        }

        _modalRoot = W.Box(_root.transform, "Modal", 0f, 0f, 1920f * 2f, 1080f, new Color(0f, 0f, 0f, 0.7f));

        var named = modal.Name != null;
        var height = named ? 760f : 440f;
        var panel = W.Box(_modalRoot, "Question", 0f, 0f, 920f, height, W.PanelColor);
        W.Frame(panel, W.Gold);
        W.Line(panel, modal.Title, 0f, height / 2f - 60f, 860f, 56f, 42, W.Gold);

        float y;
        if (named) {
            var field = W.Box(panel, "Field", 0f, height / 2f - 150f, 760f, 70f, W.Item);
            W.Frame(field, W.Gold);
            var shown = modal.Hidden && modal.Fresh && modal.Name!.Length > 0 ? WorldUiTexts.Hidden : modal.Name;
            var text = W.Line(field, shown + (modal.Fresh ? "" : "_"), 0f, 0f, 720f, 60f, 36, W.Plain);
            if (modal.Fresh && modal.Name!.Length > 0) {
                var mark = W.Box(field, "Selected", 0f, 0f, System.Math.Min(720f, text.preferredWidth + 8f), 46f,
                    new Color(1f, 0.85f, 0.6f, 0.25f));
                mark.SetAsFirstSibling();
            }

            y = height / 2f - 250f;
        } else {
            W.Paragraph(panel, modal.Message, 0f, 15f, 820f, 190f, 32, W.Plain);
            y = -height / 2f + 75f;
        }

        for (var line = 0; line < modal.Grid.Count; line++) {
            var widgets = modal.Grid[line];
            // Some air above the line with OK and Cancel
            if (named && line == modal.Grid.Count - 1) y -= 20f;

            var total = -8f;
            foreach (var widget in widgets) total += widget.Width + 8f;
            var x = -total / 2f;
            for (var column = 0; column < widgets.Count; column++) {
                var widget = widgets[column];
                var focused = line == modal.Line && column == modal.Column;
                var box = DrawWidget(panel, widget.Label, x + widget.Width / 2f, y, widget.Width, 64f, focused,
                    widget.Enabled);
                var atLine = line;
                var atColumn = column;
                _modalTargets.Add(new Target(box, () => {
                    if (!widget.Enabled || (modal.Line == atLine && modal.Column == atColumn)) return;

                    modal.Line = atLine;
                    modal.Column = atColumn;
                    DrawModal();
                }, () => {
                    if (!widget.Enabled) return;

                    modal.Line = atLine;
                    modal.Column = atColumn;
                    PlaySubmit();
                    widget.Press();
                }));
                x += widget.Width + 8f;
            }

            y -= 74f;
        }
    }

    private void Update() {
        if (_root == null) return;

        // Nothing of the menu behind may be selected, or a press would reach it
        var events = EventSystem.current;
        if (events != null) {
            events.sendNavigationEvents = false;
            if (events.currentSelectedGameObject != null) events.SetSelectedGameObject(null);
        }

        var mouseMoved = (Input.mousePosition - _mouse).sqrMagnitude > 1f;
        _mouse = Input.mousePosition;
        if (Time.unscaledTime < _ignoreUntil) return;

        if (_page.Locked.Length > 0 && Time.unscaledTime - _busySince < LockedBackDelay) return;

        if (UpdateMouse(mouseMoved)) return;

        if (global::InputHandler.Instance == null) return;

        if (_modal?.Name != null && UpdateTyping()) return;

        var input = MenuInput.Read();
        if (input.Cancel) GoBack();
        else if (input.Submit) Activate();
        else if (input.Y != 0) Move(0, input.Y);
        else if (input.X != 0) Move(input.X, 0);
    }

    /// <summary>A keyboard in the name dialog: letters are text there and not the game's buttons.</summary>
    private bool UpdateTyping() {
        var modal = _modal!;
        var typed = Input.inputString;
        var enter = Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter);
        var escape = Input.GetKeyDown(KeyCode.Escape);
        var x = Input.GetKeyDown(KeyCode.LeftArrow) ? -1 : Input.GetKeyDown(KeyCode.RightArrow) ? 1 : 0;
        var y = Input.GetKeyDown(KeyCode.UpArrow) ? -1 : Input.GetKeyDown(KeyCode.DownArrow) ? 1 : 0;
        if (typed.Length == 0 && !enter && !escape && x == 0 && y == 0 && !Platform.Current.WasLastInputKeyboard) {
            return false;
        }

        foreach (var letter in typed) {
            if (letter == '\b') Erase(modal);
            else if (!char.IsControl(letter)) Type(modal, letter);
        }

        if (escape) {
            PlayCancel();
            modal.Cancel();
        } else if (enter) {
            // OK is selected from the start, so this takes the name unless the arrows went elsewhere
            Activate();
        } else if (x != 0 || y != 0) {
            Move(x, y);
        }

        return true;
    }

    private bool UpdateMouse(bool moved) {
        if (_modal == null && _page.Rows.Count > Visible) {
            var wheel = Input.mouseScrollDelta.y;
            if (wheel != 0f) {
                _row = System.Math.Max(0, System.Math.Min(_page.Rows.Count - 1, _row + (wheel > 0f ? -1 : 1)));
                _scroll += wheel > 0f ? -1 : 1;
                _onButtons = false;
                Draw();
                return true;
            }
        }

        var click = Input.GetMouseButtonDown(0);
        if (_page.Compact && DragBar(click)) return true;
        if (!click && !(moved && Cursor.visible)) return false;

        foreach (var target in _modal == null ? _targets : _modalTargets) {
            if (target.Rect == null ||
                !RectTransformUtility.RectangleContainsScreenPoint(target.Rect, Input.mousePosition, null)) continue;

            if (click) target.Click();
            else target.Hover();
            break;
        }

        // A click may also be bound to one of the game's buttons: it counts once
        return click;
    }

    private void Move(int x, int y) {
        if (_modal is { } modal) {
            if (GameQuestion) {
                // Towards Yes or towards No, as they are arranged
                var stacked = modal.Dialog?.Stacked ?? Look!.StackedAnswers;
                var step = stacked ? y : x;
                if (step == 0) return;

                modal.Column = step < 0 == (modal.Dialog?.YesFirst ?? true) ? 1 : 0;
                PlaySelect();
                DrawModal();
                return;
            }

            // Greyed keys are passed over, and lines that have no other
            if (y != 0) {
                // The button that lies below or above
                var fraction = (modal.Column + 0.5f) / modal.Grid[modal.Line].Count;
                for (var step = 1; step < modal.Grid.Count; step++) {
                    var line = (modal.Line + y * step + modal.Grid.Count * step) % modal.Grid.Count;
                    var widgets = modal.Grid[line];
                    var wanted = fraction * widgets.Count - 0.5f;
                    var column = -1;
                    for (var i = 0; i < widgets.Count; i++) {
                        if (widgets[i].Enabled &&
                            (column < 0 || System.Math.Abs(i - wanted) < System.Math.Abs(column - wanted))) {
                            column = i;
                        }
                    }

                    if (column < 0) continue;

                    modal.Line = line;
                    modal.Column = column;
                    break;
                }
            } else {
                var widgets = modal.Grid[modal.Line];
                for (var step = 1; step < widgets.Count; step++) {
                    var column = (modal.Column + x * step + widgets.Count * step) % widgets.Count;
                    if (!widgets[column].Enabled) continue;

                    modal.Column = column;
                    break;
                }
            }

            PlaySelect();
            DrawModal();
            return;
        }

        var rows = _page.Rows.Count;
        var buttons = _page.Buttons.Count;
        if (_onButtons) {
            if (x != 0 && buttons > 0) {
                // Past the greyed ones; the first is always there to go back
                do {
                    _button = (_button + x + buttons) % buttons;
                } while (_button != 0 && !Usable(_page.Buttons[_button]));
            } else if (y != 0 && rows > 0) _onButtons = false;
        } else if (x != 0 && _page.Adjust != null) {
            if (!_page.Busy && Selected is { } row) {
                PlaySelect();
                _page.Adjust(row, x);
            }

            return;
        } else if (x != 0) {
            // Sideways leads to the buttons and keeps the row they act on
            _onButtons = buttons > 0;
        } else if (_row + y < 0 || _row + y >= rows) {
            _onButtons = buttons > 0;
        } else {
            _row += y;
        }

        PlaySelect();
        Draw();
    }

    private void Activate() {
        if (_modal is { } modal) {
            PlaySubmit();
            modal.Grid[modal.Line][modal.Column].Press();
            return;
        }

        if (_onButtons) {
            if (_button >= _page.Buttons.Count) return;

            // The first button is always the way back
            if (_button == 0) {
                GoBack();
                return;
            }

            var button = _page.Buttons[_button];
            if (_page.Busy || !Usable(button)) return;

            PlaySubmit();
            button.Press();
        } else if (!_page.Busy && Selected is { } row) {
            PlaySubmit();
            _page.Choose(row);
        }
    }

    private void GoBack() {
        if (_modal is { } modal) {
            PlayCancel();
            modal.Cancel();
            return;
        }

        if (_page.Busy && Time.unscaledTime - _busySince < BusyBackDelay) return;

        PlayCancel();
        _page.Back();
    }

    private static void PlaySelect() => Audio()?.PlaySelect();

    private static void PlaySubmit() => Audio()?.PlaySubmit();

    private static void PlayCancel() => Audio()?.PlayCancel();

    private static MenuAudioController? Audio() {
        var ui = global::UIManager.instance;
        return ui != null && ui.uiAudioPlayer != null ? ui.uiAudioPlayer : null;
    }
}
