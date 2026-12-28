// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).
// Changed 2026-12-27: pages, questions and closing fade on the title screen.
// Changed 2026-12-27: a row of a list can be a block that draws itself over several lines.

using System;
using System.Collections.Generic;
using System.Linq;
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
    public bool Enabled = true;
    /// <summary>The right text has arrows, which call <see cref="Page.Adjust"/>.</summary>
    public bool Arrows;
    /// <summary>The right text stands out, as a value that was changed.</summary>
    public bool Marked;
    /// <summary>The value is greyed, but can still be changed: it is not allowed.</summary>
    public bool Dim;
    /// <summary>Not empty: a list has this heading above the first of the rows that carry it.</summary>
    public string Heading = "";
    /// <summary>A short line beside the heading.</summary>
    public string HeadingNote = "";
    /// <summary>
    /// Entries: a line and a gap set this one apart from those below it. Such a page shows all of its entries, closer
    /// together if they are many.
    /// </summary>
    public bool SetApart;
    /// <summary>What the entry shows on a page of save slots.</summary>
    public SlotInfo? Slot;
    /// <summary>The column of the row on a page of columns.</summary>
    public int Column;
    /// <summary>Not null: the colour of the title.</summary>
    public Color? Color;
    /// <summary>Not null: a line of a table, with these side by side in place of the value.</summary>
    public string[]? Cells;
    /// <summary>The cells are the heads of the table.</summary>
    public bool Head;
    /// <summary>Of a list: the row is this, drawn by itself over several lines.</summary>
    public IPageBlock? Block;
}

/// <summary>A part of a list that draws itself, such as a timeline.</summary>
internal interface IPageBlock {
    /// <summary>How many lines of the list it takes.</summary>
    int Lines { get; }

    /// <summary>
    /// Draw into a box of that many lines. <c>target</c> makes something that the mouse can point at: its action
    /// selects it and says whether that changed anything.
    /// </summary>
    void Draw(RectTransform box, bool focused, Font? font, Action<RectTransform, Func<bool>> target);

    /// <summary>A direction while the row is selected: false leaves it to the page.</summary>
    bool Move(int x, int y);

    /// <summary>What it shows as text, for tools.</summary>
    string Describe();
}

/// <summary>The head of a column of a page of <see cref="PageKind.Columns"/>.</summary>
internal record PageColumn(string Heading, Color Color);

internal class PageButton {
    public string Label = "";
    public Action Press = () => { };
    public bool Enabled = true;
    /// <summary>Not null: also greyed unless the selected row passes.</summary>
    public Func<PageRow?, bool>? For;
}

/// <summary>How the entries of a page look.</summary>
internal enum PageKind {
    /// <summary>One line per entry, with its value at the right, as the game's option pages.</summary>
    List,
    /// <summary>Only names in the middle, as the pause menu: each one opens or does something.</summary>
    Entries,
    /// <summary>As the game's save selection, but any number of them.</summary>
    Slots,
    /// <summary>Names in columns side by side, each with its heading: left and right change the column.</summary>
    Columns
}

/// <summary>What a screen shows. Set anew with every change; the selection is kept.</summary>
internal class Page {
    public string Id = "";
    public PageKind Kind = PageKind.List;
    public string Title = "";
    /// <summary>A lasting line under the list. On lists and entries it gives way to an error or status.</summary>
    public string Notice = "";
    public string Error = "";
    /// <summary>What is going on or went well, in place of an error.</summary>
    public string Status = "";
    public string Empty = "";
    /// <summary>Columns: their heads, from left to right.</summary>
    public List<PageColumn> Columns = [];
    /// <summary>Above 0: the room of the values of a list, for long names with short values.</summary>
    public float ValueRoom;
    public List<PageRow> Rows = [];
    public List<PageButton> Buttons = [];
    /// <summary>Slots: what can be done with the selected one, below it as the game's "Clear Save".</summary>
    public List<PageButton> Actions = [];
    /// <summary>The row to select when the page is shown first. Without rows the second button is focused.</summary>
    public string? Select;
    /// <summary>The button to focus when the page is shown first, in place of a row.</summary>
    public int? Focus;
    public Action<PageRow> Choose = _ => { };
    public Action Back = () => { };
    /// <summary>Waiting for the server: nothing can be chosen, going back only after a while.</summary>
    public bool Busy;
    /// <summary>Not empty: work is going on, shown as this text. No input at all, going back neither.</summary>
    public string Locked = "";
    /// <summary>A short list, which starts lower on the page.</summary>
    public bool Short;
    /// <summary>The mouse selects by pointing and chooses with one click. Always so for entries and slots.</summary>
    public bool OneClick;
    /// <summary>What the selected row says under the list.</summary>
    public Func<PageRow, string>? Help;
    /// <summary>Not empty: a warning about the selected row, in place of the notice.</summary>
    public Func<PageRow, string>? Warning;
    /// <summary>A list whose help texts are long: they take up to two lines of one size.</summary>
    public bool TwoLineHelp;
    /// <summary>Not null: left and right change the selected row instead of leading to the buttons.</summary>
    public Action<PageRow, int>? Adjust;
}

/// <summary>
/// One menu over the whole screen: a title, a list of any length, a row of buttons and questions on top. It reads
/// keyboard, controller and mouse itself, the same way for each, and does not use the game's event system.
/// </summary>
internal class WorldScreen {
    private const float RowHeight = 62f;
    private const float RowStep = 64f;
    private const int VisibleRows = 9;
    private const float TitleY = 448f;
    private const float FleurY = 388f;
    private const float ListTop = 345f;
    private const float HelpY = -285f;
    private const float StatusY = -348f;
    private const float ButtonsY = -418f;
    private const float BottomFleurY = -497f;
    private const float ColumnStep = 500f;
    private const float ColumnWidth = 460f;
    private const float ColumnRowStep = 66f;
    private const float ColumnHeadY = 325f;
    private const int VisibleInColumn = 7;
    private const float EntryStep = 80f;
    private const float EntryTop = 190f;
    private const int VisibleEntries = 7;
    /// <summary>With an entry set apart: from the first entry to the last at most, above the messages.</summary>
    private const float EntrySpan = 530f;
    private const float ApartGap = 28f;
    private const float ShortTop = 200f;
    /// <summary>The slots are cards side by side, four at once as in the game and nearly as large.</summary>
    private const int MostCards = 4;
    private const float CardTop = 338f;
    private const float CardHeight = 546f;
    private const float CardWidth = CardHeight * SlotLook.Proportion;
    /// <summary>Room for the cursors between two cards.</summary>
    private const float CardGap = 50f;
    /// <summary>What the arrows need at both ends of the row together.</summary>
    private const float CardMargin = 240f;
    private const float CardBarY = 352f;
    private const float ActionY = -238f;
    private const float ActionStep = 170f;
    private const float SlotHelpY = -286f;
    private const float KeysTop = 170f;
    private const float KeyStep = 80f;
    /// <summary>Wide enough that the game's cursors fit between two letters.</summary>
    private const float KeyWidth = 118f;
    /// <summary>A page is this wide where the screen allows it.</summary>
    private const float PageWidth = 1500f;
    /// <summary>From the edge of a row to its texts: the cursors stand in between.</summary>
    private const float RowInset = 70f;
    private const int RowSize = 36;
    private const int ValueSize = 34;
    private const int TitleSize = 56;
    private const int EntrySize = 42;
    private const float EntryWidth = 600f;
    private const int HelpSize = 38;
    private const float TwoLineY = -281f;
    private const float TwoLineHeight = 92f;
    private const int TwoLineSize = 34;
    private const int HeadingSize = 38;
    private const int HeadingNoteSize = 28;
    private const int StatusSize = 34;
    private const int ButtonSize = 40;
    private const float ButtonGap = 16f;
    /// <summary>Over the game's own dimming of the pause, as its option pages have it.</summary>
    private static readonly Color PauseDim = new(0f, 0f, 0f, 0.7f);

    /// <summary>The looks of the game's option pages, or null for plain boxes. Taken anew each time this opens.</summary>
    private GameMenuLook? _look;

    /// <summary>Whether the game is seen behind and has to be dimmed. The title menu's background is left as it is.</summary>
    public bool Dim;

    /// <summary>Whether what is behind is not to be seen at all: another screen that stays as it is.</summary>
    public bool Cover;

    /// <summary>Whether entries are drawn as the game does: no boxes, its cursors beside the selected one.</summary>
    private bool GameLook => _look is { HasCursors: true };

    private const int NameLimit = 32;
    /// <summary>Input is ignored this long after something opened, so that one press does not answer it too.</summary>
    private const float InputDelay = 0.2f;
    private const float BusyBackDelay = 10f;
    /// <summary>A locked page whose work never reports back can be left after this, as nothing else would help.</summary>
    private const float LockedBackDelay = 120f;

    /// <summary>Lines of one length, so that the keys stand in columns. The colon is beside "Space".</summary>
    private static readonly string[] Keys = ["ABCDEFGHIJ", "KLMNOPQRST", "UVWXYZ'-._", "1234567890"];

    /// <summary>The one screen that is shown and reads input. Opening another one closes it.</summary>
    private static WorldScreen? _front;

    private GameObject? _root;
    /// <summary>All that is drawn, over the background; it fades as one.</summary>
    private CanvasGroup? _content;
    private bool _fadingIn;
    private RectTransform? _pageRoot;
    private RectTransform? _modalRoot;
    private Page _page = new();
    /// <summary>The slots of the page, kept while it is redrawn so that their ornaments do not unfold each time.</summary>
    private readonly Dictionary<string, SlotView> _slots = new();
    private SlotLook? _slotLook;
    private Modal? _modal;

    private int _row;
    private int _scroll;
    private int _button;
    private int _hover = -1;
    private bool _onButtons;
    /// <summary>The action below the selected slot that has the focus, or -1.</summary>
    private int _action = -1;
    private float _ignoreUntil;
    private float _busySince;
    private Vector3 _mouse;

    /// <summary>The scroll bar of a page, the part of it that the list runs along, and whether it is held.</summary>
    private RectTransform? _bar;
    private float _barStart;
    private float _barLength;
    /// <summary>The bar over a row of slots runs from left to right.</summary>
    private bool _barAcross;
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

    /// <summary>Called when another screen has opened and closed this one.</summary>
    public Action? TakenOver;

    public bool IsOpen => _root != null;

    /// <summary>Whether any screen is in front now.</summary>
    /// <remarks>One that gives way does not while it asks: the answer would be lost.</remarks>
    public static bool AnyOpen => _front != null && (!_front.GivesWay || _front._modal != null);

    /// <summary>A screen that only fills a wait: whatever else wants to open does so and takes its place.</summary>
    public bool GivesWay;

    /// <summary>Above zero: drawn in this order, over other canvases, as the game's while it loads.</summary>
    public int SortingOrder;

    /// <summary>Put this over everything that the mod has drawn since it opened.</summary>
    public void Raise() => _root?.transform.SetAsLastSibling();


    /// <summary>Whether one of the buttons has the focus, not a row.</summary>
    public bool OnButtons => _onButtons;

    /// <summary>Whether a question or message lies over the page.</summary>
    public bool Asking => _modal != null;

    /// <summary>The width of a page, less on a narrow screen.</summary>
    private float Wide => Mathf.Min(PageWidth, ((RectTransform) _root!.transform).rect.width - 260f);

    /// <summary>With only a name and a value, those stand closer together.</summary>
    private float RowWidth => _page.Short ? Mathf.Min(1000f, Wide) : Wide;

    private float ValueWidth => _page.ValueRoom > 0f ? _page.ValueRoom : Mathf.Min(680f, RowWidth * 0.45f);

    /// <summary>The room for the name of a row.</summary>
    private float NameWidth => RowWidth - ValueWidth - RowInset * 2f;

    /// <summary>The room for its value, between the arrows.</summary>
    private float TextWidth => ValueWidth - 110f;

    /// <summary>A question is drawn as the game draws its own, in place of the page.</summary>
    private bool GameQuestion => GameLook && _modal is { Name: null };

    private bool ShowsAllEntries => _page.Kind == PageKind.Entries && _page.Rows.Exists(r => r.SetApart);

    private int Visible => ShowsAllEntries ? int.MaxValue : _page.Kind switch {
        PageKind.Slots => VisibleCards,
        PageKind.Entries => VisibleEntries,
        // Each column scrolls by itself
        PageKind.Columns => int.MaxValue,
        _ => VisibleRows
    };

    /// <summary>Whether pointing at an entry selects it.</summary>
    private bool PointSelects => _page.Kind != PageKind.List || _page.OneClick;

    public void FocusRows() {
        if (_page.Rows.Count == 0) return;

        _onButtons = false;
        _action = -1;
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

    /// <summary>As a direction of the keys, for tools.</summary>
    public void Direct(int x, int y) => Move(x, y);

    /// <summary>As the confirm button on what is selected.</summary>
    public void Press() => Activate();

    /// <summary>Whether a press counts already, and is not one that opened what is shown.</summary>
    public bool Listening => IsOpen && !_fadingIn && Time.unscaledTime >= _ignoreUntil && _page.Locked.Length == 0;

    /// <summary>The texts of a page with the size and the room they have, for measuring.</summary>
    public IEnumerable<(string Text, int Size, float Room)> Texts(Page page) {
        yield return (page.Title, TitleSize, Wide);
        foreach (var row in page.Rows) {
            if (page.Kind == PageKind.Entries) yield return (row.Title, EntrySize, EntryWidth);
            else yield return (row.Title, RowSize, NameWidth);

            if (row.Right.Length > 0) yield return (row.Right, ValueSize, TextWidth);
            if (page.Help != null) yield return (page.Help(row), HelpSize, Wide);
        }

        foreach (var button in page.Buttons) {
            yield return (button.Label, ButtonSize, ButtonWidth(page.Buttons.Count) - 16f);
        }
    }

    /// <summary>The same for messages, line by line.</summary>
    public IEnumerable<(string Text, int Size, float Room)> StatusTexts(params string[] messages) =>
        messages.SelectMany(m => m.Split('\n').Select(line => (line, StatusSize, IsLong(m) ? Wide * 2.6f : Wide)));

    /// <summary>What the look of the slots is taken from, see <see cref="SlotLook.Describe"/>.</summary>
    public string DescribeSlots() => IsOpen ? (_slotLook ?? new SlotLook(_look)).Describe() : "closed";

    /// <summary>The slots on show as they were built, to check them without a picture.</summary>
    public string MeasureSlots() {
        if (_root == null) return "closed";
        if (_page.Kind != PageKind.Slots || _slotLook == null) return "no slots on this page";

        var canvas = ((RectTransform) _root.transform).rect;
        var text = new System.Text.StringBuilder(
            $"canvas={canvas.width:0}x{canvas.height:0} screen={Screen.width}x{Screen.height} slots={_page.Rows.Count} " +
            $"visible={VisibleCards} first={_scroll} card={CardWidth:0}x{CardHeight:0} step={CardStep:0} " +
            $"{_slotLook.Source}\n");
        var outside = 0;
        for (var i = 0; i < _page.Rows.Count; i++) {
            if (!_slots.TryGetValue(_page.Rows[i].Key, out var view) || !view.Root.gameObject.activeSelf) continue;

            text.Append($"\"{_page.Rows[i].Title}\"{(i == _row && !_onButtons ? " selected" : "")}");
            outside += view.Measure(text);
        }

        return text.Append($"textsOutside={outside}").ToString();
    }

    /// <summary>The page as text, for tools: every row, the buttons, the lines under the list and a question.</summary>
    public string Describe() {
        if (!IsOpen) return "closed";

        var text = new System.Text.StringBuilder($"page={_page.Id} title={_page.Title}\n");
        for (var i = 0; i < _page.Rows.Count; i++) {
            var row = _page.Rows[i];
            if (row.Heading.Length > 0 && (i == 0 || _page.Rows[i - 1].Heading != row.Heading)) {
                text.Append("# ").Append(row.Heading).Append('\n');
            }

            if (_page.Kind == PageKind.Columns && (i == 0 || _page.Rows[i - 1].Column != row.Column)) {
                text.Append("# ").Append(_page.Columns[row.Column].Heading).Append('\n');
            }

            text.Append(i == _row && !_onButtons ? "> " : "  ").Append(row.Title);
            if (row.Right.Length > 0) text.Append(" = ").Append(row.Right);
            if (row.Cells != null) text.Append(" = ").Append(string.Join(" | ", row.Cells));
            if (row.Slot is { } slot) {
                if (slot.Line.Length > 0) text.Append(" | ").Append(slot.Line.Replace("\n", " / "));
                if (slot.Tag.Length > 0) text.Append(" | ").Append(slot.Tag);
            }

            if (!row.Enabled) text.Append(" (off)");
            if (row.Dim) text.Append(" (refused)");
            text.Append('\n');
            if (row.Block != null) text.Append(row.Block.Describe()).Append('\n');
        }

        for (var i = 0; i < _page.Buttons.Count; i++) {
            text.Append(_onButtons && i == _button ? "> [" : "  [").Append(_page.Buttons[i].Label)
                .Append(Usable(_page.Buttons[i]) ? "]\n" : "] (off)\n");
        }

        if (_page.Help != null && Selected is { } selected) text.Append("help=").Append(_page.Help(selected)).Append('\n');
        if (_page.Notice.Length > 0) text.Append("notice=").Append(_page.Notice).Append('\n');
        if (_page.Error.Length > 0) text.Append("error=").Append(_page.Error).Append('\n');
        if (_modal != null) text.Append("asking=").Append(_modal.Title).Append(' ').Append(_modal.Name ?? _modal.Message);
        return text.ToString();
    }

    /// <summary>As left or right on the selected row, for tools.</summary>
    public void Adjust(int direction) {
        if (_modal == null && Selected is { Enabled: true } row) _page.Adjust?.Invoke(row, direction);
    }

    /// <summary>The ID of the page on show.</summary>
    public string PageId => IsOpen ? _page.Id : "";

    public void Show(Page page) {
        var isNew = !IsOpen || _page.Id != page.Id;
        var selected = !isNew && _row < _page.Rows.Count ? _page.Rows[_row].Key : page.Select;
        if (page.Busy && !(_page.Busy && !isNew)) _busySince = Time.unscaledTime;
        if (page.Locked.Length > 0) _busySince = Time.unscaledTime;

        if (IsOpen && isNew) Leave();
        Open();
        _page = page;

        var found = page.Rows.FindIndex(r => r.Key == selected);
        _row = found >= 0 ? found : System.Math.Max(0, System.Math.Min(isNew ? 0 : _row, page.Rows.Count - 1));
        if (isNew) {
            CloseModal();
            _scroll = 0;
            _hover = -1;
            _action = -1;
            ClearSlots();
            // With nothing that can be chosen, the way to make something new is selected
            _onButtons = page.Rows.TrueForAll(r => !r.Enabled);
            _button = _onButtons ? System.Math.Min(1, page.Buttons.Count - 1) : 0;
            if (page.Focus is { } focus && focus < page.Buttons.Count && Usable(page.Buttons[focus])) {
                _onButtons = true;
                _button = focus;
            }

            _ignoreUntil = Time.unscaledTime + InputDelay;
        }

        if (page.Rows.Count == 0) _onButtons = true;
        if (_action >= page.Actions.Count || (_action >= 0 && !Usable(page.Actions[_action]))) _action = -1;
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

        if (_front == this) _front = null;
        var fades = Fades && _content!.alpha > 0.05f;
        if (fades) {
            // What is drawn stays on until it has faded out
            _root.name = "SSMP_MenuLeaving";
            if (_root.GetComponent<GraphicRaycaster>() is { } raycaster) Object.Destroy(raycaster);
            _root.GetComponent<Image>().raycastTarget = false;
            MenuFade.LeaveBehind(_root.AddComponent<CanvasGroup>());
            _modalRoot = null;
            _slots.Clear();
        }

        CloseModal();
        ClearSlots();
        _look = null;
        _slotLook = null;
        if (!fades) Object.Destroy(_root);
        _root = null;
        _content = null;
        _fadingIn = false;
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
            Leave();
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
            Leave();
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
                Leave();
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

            Leave();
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
                widgets.Add(new Widget(shown.ToString(), KeyWidth, () => Type(modal, shown), modal.Allowed("", shown)));
            }

            modal.Grid.Add(widgets);
        }

        modal.Grid.Add([
            new Widget(WorldUiTexts.Shift, 220f, () => {
                modal.Upper = !modal.Upper;
                BuildKeys(modal, accept);
                DrawModal();
            }),
            new Widget(WorldUiTexts.Space, 320f, () => Type(modal, ' '), modal.Allowed("", ' ')),
            new Widget(WorldUiTexts.Erase, 260f, () => Erase(modal)),
            new Widget(":", KeyWidth, () => Type(modal, ':'), modal.Allowed("", ':'))
        ]);
        modal.Grid.Add([
            new Widget(WorldUiTexts.Cancel, 320f, () => modal.Cancel()),
            new Widget(WorldUiTexts.Ok, 320f, accept)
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

        var before = _front;
        _front = this;
        before?.Close();

        _root = new GameObject("SSMP_WorldScreen");
        var rect = _root.AddComponent<RectTransform>();
        rect.SetParent(UiManager.UiGameObject!.transform, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        // Also takes the clicks that would go to what is behind
        _root.AddComponent<Image>().color = Cover ? Color.black : Dim ? PauseDim : Color.clear;
        if (SortingOrder > 0) {
            var canvas = _root.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = SortingOrder;
            // A canvas of its own takes the clicks only with a raycaster of its own
            _root.AddComponent<GraphicRaycaster>();
        }
        var content = new GameObject("Content").AddComponent<RectTransform>();
        content.SetParent(rect, false);
        content.anchorMin = Vector2.zero;
        content.anchorMax = Vector2.one;
        content.offsetMin = content.offsetMax = Vector2.zero;
        _content = content.gameObject.AddComponent<CanvasGroup>();
        _fadingIn = Fades;
        _content.alpha = _fadingIn ? 0f : 1f;
        // The game may have made its menus anew since the last time
        _look = GameMenuLook.Load();

        _ignoreUntil = Time.unscaledTime + InputDelay;
        _mouse = Input.mousePosition;
        MonoBehaviourUtil.Instance.OnUpdateEvent += Update;
        if (before == null) return;

        // Last: what it calls may open or close menus itself
        TestEventLog.Log("menu_taken_over", ("page", before._page.Id));
        before.TakenOver?.Invoke();
    }

    /// <summary>Over the game, and where what is behind is hidden, a menu switches at once.</summary>
    private bool Fades => !Cover && MenuFade.OnTitle;

    /// <summary>
    /// What is on show is about to be replaced: it goes on to fade out by itself, and what is drawn from now on fades
    /// in after it. Input waits for that.
    /// </summary>
    private void Leave() {
        if (_root == null || _content == null || !Fades) return;

        _fadingIn = true;
        // Nothing of it has been seen yet: what still fades out is enough
        if (_content.alpha <= 0.05f) return;

        var old = new GameObject("SSMP_MenuLeaving").AddComponent<RectTransform>();
        old.SetParent(_root.transform, false);
        old.anchorMin = Vector2.zero;
        old.anchorMax = Vector2.one;
        old.offsetMin = old.offsetMax = Vector2.zero;
        var content = _content.transform;
        while (content.childCount > 0) content.GetChild(0).SetParent(old, false);

        // Beside the screen, so that it also goes on when this one closes
        old.SetParent(_root.transform.parent, true);
        old.SetSiblingIndex(_root.transform.GetSiblingIndex() + 1);
        var group = old.gameObject.AddComponent<CanvasGroup>();
        group.alpha = _content.alpha;
        MenuFade.LeaveBehind(group);
        _content.alpha = 0f;

        // The copies went with it, new ones are made
        _look?.Clear();
        _slots.Clear();
        _targets.Clear();
        _modalTargets.Clear();
        _pageRoot = _modalRoot = null;
        _bar = null;
        _dragging = false;
        TestEventLog.Log("menu_fade", ("from", _page.Id));
    }

    private void FadeIn() {
        if (Fades) {
            if (MenuFade.Leaving) return;

            if (_content!.alpha <= 0f) GameMenuLook.Animate(_content.transform, true);
            _content.alpha += MenuFade.Step;
            if (_content.alpha < 0.95f) return;
        }

        _content!.alpha = 1f;
        _fadingIn = false;
    }

    private void OpenModal(Modal modal) {
        Leave();
        CloseModal();
        _modal = modal;
        _look?.HideCursors();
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
        _pageRoot = W.Empty(_content!.transform, "Page", 0f, 0f, PageWidth, 1080f);
        // Questions stay on top of a page that is redrawn under them
        _pageRoot.SetAsFirstSibling();

        Label(_pageRoot, _page.Title, 0f, TitleY, Wide, 70f, TitleSize, GameLook ? W.Plain : W.Gold, _look?.TitleFont);
        if (_look == null) W.Box(_pageRoot, "Rule", 0f, FleurY, 500f, 2f, W.Edge);
        // A question has the ornaments to itself
        if (_modal == null) _look?.Fleurs(_content!.transform, _page.Id, FleurY, BottomFleurY);

        // Shown again below by whatever is selected
        if (_modal == null && _onButtons && _page.Buttons.Count == 0) _look?.HideCursors();
        DrawRows();
        DrawButtons();
        DrawStatus();
        if (_bar == null || _modal != null) _look?.HideScrollbar();
        Passive(_pageRoot);

        // The page was drawn anew under a question
        if (_modal != null) DrawModal();
    }

    /// <summary>Messages, notices and the help of the selected entry, all between the list and the buttons.</summary>
    private void DrawStatus() {
        var busy = _page.Busy || _page.Locked.Length > 0;
        var status = _page.Locked.Length > 0 ? _page.Locked : _page.Busy ? WorldUiTexts.Wait :
            _page.Error.Length > 0 ? _page.Error : _page.Status;
        var color = busy || _page.Error.Length == 0 ? W.Gold : W.Error;
        var help = _page.Help != null && Selected is { } selected ? _page.Help(selected) : "";

        if (_page.Kind == PageKind.Slots) {
            Text(help, SlotHelpY, 40f, 30, W.Plain);
            var notice = _page.Warning != null && Selected is { } row ? _page.Warning(row) : "";
            if (notice.Length == 0) notice = _page.Notice;
            var both = status.Length > 0 && notice.Length > 0;
            Text(status, both ? -322f : -341f, both ? 32f : 66f, 32, color);
            Text(notice, both ? -356f : -341f, both ? 36f : 66f, 30, W.Warning);
            return;
        }

        // A message of several lines takes the place of the help
        if (IsLong(status)) {
            Text(status, -315f, 140f, StatusSize, color);
            return;
        }

        // The default of a setting is coloured dimmer
        if (_page.TwoLineHelp) {
            if (help.Length > 0) TwoLines(_pageRoot!, help, Wide);
        } else if (Text(help, HelpY, 84f, HelpSize, W.Plain) is { } line) line.supportRichText = true;
        if (status.Length > 0) Text(status, StatusY, 44f, StatusSize, color);
        else Text(_page.Notice, StatusY, 44f, StatusSize, W.Warning);
        return;

        Text? Text(string content, float y, float height, int size, Color textColor) => content.Length == 0
            ? null
            : W.Paragraph(_pageRoot!, content, 0f, y, Wide, height, size, textColor);
    }

    /// <summary>
    /// The mouse is read by <see cref="Update"/>. Only the background takes the events of the canvas, so that nothing
    /// is clicked twice and nothing behind is clicked at all.
    /// </summary>
    private static void Passive(UnityEngine.Component root) {
        foreach (var graphic in root.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
    }

    /// <summary>
    /// Something the mouse can point at and click. The trigger is never reached by a real mouse (see
    /// <see cref="Passive"/>): with it, tools find and press the entries by their text.
    /// </summary>
    private void AddTarget(List<Target> targets, RectTransform rect, Action hover, Action click) {
        targets.Add(new Target(rect, hover, click));
        var entry = new EventTrigger.Entry { eventID = EventTriggerType.PointerClick };
        entry.callback.AddListener(_ => {
            if (_root != null && _front == this && _page.Locked.Length == 0) click();
        });
        rect.gameObject.AddComponent<EventTrigger>().triggers.Add(entry);
    }

    /// <summary>A whole text of a page, in the game's font if there is one: too long, it gets smaller.</summary>
    internal static Text Label(Transform parent, string content, float x, float y, float width, float height,
        int size, Color color, Font? font, TextAnchor alignment = TextAnchor.MiddleCenter) {
        var text = W.Line(parent, "", x, y, width, height, size, color, alignment);
        if (font != null) text.font = font;
        text.text = content;
        Shrink(text, width);
        return text;
    }

    internal static void Shrink(Text text, float width) {
        var wanted = text.preferredWidth;
        if (wanted <= width) return;

        text.fontSize = Mathf.FloorToInt(text.fontSize * width / wanted);
        while (text.fontSize > 8 && text.preferredWidth > width) text.fontSize--;
    }

    /// <summary>
    /// Measure names and values of a page as its rows would draw them: how many fit, and those that had to
    /// get smaller, with the share of their size that is left.
    /// </summary>
    public string Measure(IEnumerable<(string Text, bool Value)> texts) => Measure(texts.Select(t =>
        (t.Text, t.Value ? ValueSize : RowSize, t.Value ? TextWidth : NameWidth)));

    /// <summary>The same for texts of any size and room.</summary>
    public string Measure(IEnumerable<(string Text, int Size, float Room)> texts) {
        if (_root == null) return "no page";

        var count = 0;
        var smaller = new List<string>();
        foreach (var (content, size, room) in texts) {
            var text = Label(_root.transform, content, 0f, 0f, room, 50f, size, Color.clear, _look?.EntryFont);
            count++;
            if (text.fontSize < size) smaller.Add($"{content}={(float) text.fontSize / size:0.00}");
            Object.Destroy(text.gameObject);
        }

        return $"checked={count} nameRoom={NameWidth:0} valueRoom={TextWidth:0} smaller={smaller.Count}" +
               (smaller.Count == 0 ? "" : ": " + string.Join("; ", smaller));
    }

    /// <summary>
    /// A help text on up to two lines. Only where two do not hold it, as on a narrow screen, the letters get smaller;
    /// nothing is cut off.
    /// </summary>
    private static Text TwoLines(Transform parent, string content, float width) {
        var text = W.Paragraph(parent, "A", 0f, TwoLineY, width, TwoLineHeight, TwoLineSize, W.Plain);
        text.resizeTextForBestFit = false;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        text.supportRichText = true;
        var line = text.preferredHeight;
        text.text = content;
        while (text.fontSize > 18 && text.preferredHeight > line * 2.5f * text.fontSize / TwoLineSize) {
            text.fontSize--;
        }

        return text;
    }

    /// <summary>As <see cref="Measure(IEnumerable{ValueTuple{string, bool}})"/>, for two-line help texts.</summary>
    public string MeasureHelp(IEnumerable<(string Name, string Text)> texts) {
        if (_root == null) return "no page";

        var count = 0;
        var smaller = new List<string>();
        foreach (var (name, content) in texts) {
            var text = TwoLines(_root.transform, content, Wide);
            text.color = Color.clear;
            count++;
            if (text.fontSize < TwoLineSize) smaller.Add($"{name}={(float) text.fontSize / TwoLineSize:0.00}");
            Object.Destroy(text.gameObject);
        }

        return $"help={count} helpRoom={Wide:0} smallerHelp={smaller.Count}" +
               (smaller.Count == 0 ? "" : ": " + string.Join("; ", smaller));
    }

    /// <summary>A heading of a list: its name, the note at the other end and a thin line under both.</summary>
    private (RectTransform Box, Text Name, Text Note) DrawHeading(Transform parent, string name, string note,
        float y) {
        var box = W.Empty(parent, "Heading", 0f, y, RowWidth, RowHeight);
        var room = RowWidth - RowInset * 2f;
        var left = -room / 2f;
        var title = Label(box, name, left + room / 2f, 0f, room, 50f, HeadingSize, W.Gold, _look?.TitleFont,
            TextAnchor.MiddleLeft);
        var noteRoom = room - Mathf.Min(title.preferredWidth, room) - 40f;
        var text = Label(box, note, room / 2f - noteRoom / 2f, -4f, noteRoom, 40f, HeadingNoteSize, W.Faint,
            _look?.EntryFont, TextAnchor.MiddleRight);
        W.Box(box, "Rule", 0f, -RowHeight / 2f + 3f, room, 2f, W.Edge);
        return (box, title, text);
    }

    /// <summary>A heading as the list would draw it: the share of their size that its two texts keep.</summary>
    public string MeasureHeading(string name, string note) {
        if (_root == null) return "no page";

        var heading = DrawHeading(_root.transform, name, note, 0f);
        var result = $"{name}={(float) heading.Name.fontSize / HeadingSize:0.00}/" +
                     $"{(float) heading.Note.fontSize / HeadingNoteSize:0.00}";
        heading.Box.gameObject.SetActive(false);
        Object.Destroy(heading.Box.gameObject);
        return result;
    }

    /// <summary>Whether a heading stands above this row.</summary>
    private bool Headed(int row) => _page.Kind == PageKind.List && _page.Rows[row].Heading.Length > 0 &&
                                    (row == 0 || _page.Rows[row - 1].Heading != _page.Rows[row].Heading);

    /// <summary>How many lines a row takes: only a block of a list takes more than one.</summary>
    private int HeightOf(int row) =>
        _page.Kind == PageKind.List && _page.Rows[row].Block is { } block ? block.Lines : 1;

    /// <summary>The line of the list that a row starts on; headings take lines too.</summary>
    private int LineOf(int row) {
        var line = 0;
        for (var i = 0; i <= row; i++) {
            if (Headed(i)) line++;
            if (i < row) line += HeightOf(i);
        }

        return line;
    }

    private int LastLineOf(int row) => LineOf(row) + HeightOf(row) - 1;

    /// <summary>The first line that has to be in view with a row: its heading, if it has one.</summary>
    private int FirstLineOf(int row) => LineOf(row) - (Headed(row) ? 1 : 0);

    private int LineCount => _page.Rows.Count == 0 ? 0 : LastLineOf(_page.Rows.Count - 1) + 1;

    private void DrawRows() {
        var rows = _page.Rows;
        if (_page.Kind == PageKind.Columns) {
            DrawColumns();
            return;
        }

        if (rows.Count == 0) {
            W.Paragraph(_pageRoot!, _page.Empty, 0f, 40f, Wide, 200f, 38, W.Plain);
            return;
        }

        if (_page.Kind == PageKind.Slots) {
            DrawSlots();
            return;
        }

        var visible = Visible;
        var rowHeight = _page.Kind == PageKind.List ? RowHeight : EntryStep;
        var step = _page.Kind == PageKind.List ? RowStep : rowHeight;
        if (ShowsAllEntries && rows.Count > 1) {
            step = System.Math.Min(step, (EntrySpan - ApartGap) / (rows.Count - 1));
        }

        var gap = 0f;
        var top = _page.Kind switch {
            // Seven entries start higher, so that they end above the messages
            PageKind.Entries => EntryTop + EntryStep / 2f + (System.Math.Min(rows.Count, visible) > 6 ? 40f : 0f),
            _ => _page.Short ? ShortTop : ListTop
        };

        var lines = LineCount;
        _scroll = System.Math.Max(System.Math.Min(_scroll, FirstLineOf(_row)), LastLineOf(_row) - visible + 1);
        _scroll = System.Math.Max(0, System.Math.Min(_scroll, lines - visible));
        // A block is shown whole or not at all, without a gap where it was
        for (var index = 0; index < _row; index++) {
            var first = LineOf(index);
            if (first < _scroll && first + HeightOf(index) > _scroll) _scroll = first + HeightOf(index);
        }

        var line = 0;
        for (var index = 0; index < rows.Count && line < _scroll + visible; line += HeightOf(index), index++) {
            if (Headed(index)) {
                if (line >= _scroll) {
                    DrawHeading(_pageRoot!, rows[index].Heading, rows[index].HeadingNote,
                        top - rowHeight / 2f - (line - _scroll) * step);
                }

                line++;
            }

            if (line < _scroll || line + HeightOf(index) > _scroll + visible) continue;

            var y = top - rowHeight / 2f - (line - _scroll) * step - gap;
            switch (_page.Kind) {
                case PageKind.Entries:
                    DrawEntry(index, y, step - 8f);
                    if (rows[index].SetApart) {
                        W.Box(_pageRoot!, "Rule", 0f, y - (step + ApartGap) / 2f, 240f, 2f, W.Edge);
                        gap += ApartGap;
                    }

                    break;
                default:
                    if (rows[index].Block is { } block) DrawBlock(index, block, y + rowHeight / 2f);
                    else DrawRow(index, y);
                    break;
            }
        }

        if (lines <= visible) return;

        // Where in the list one is
        var height = visible * step - (step - rowHeight);
        // Beyond the right cursor of a row
        var x = RowWidth / 2f + 62f;
        if (GameLook && _look!.Scrollbar(_content!.transform, x, top - height / 2f, height,
                (float) _scroll / (lines - visible)) is { } bar) {
            KeepBar(bar, top, height, false);
            return;
        }

        var track = W.Box(_pageRoot!, "Track", x, top - height / 2f, 8f, height, W.Item);
        var thumb = System.Math.Max(30f, height * visible / lines);
        var offset = (height - thumb) * _scroll / (lines - visible);
        W.Box(_pageRoot!, "Thumb", x, top - offset - thumb / 2f, 8f, thumb, W.Gold);
        KeepBar(track, top, height, false);
    }

    /// <summary>The rows of a column, as their places in the list.</summary>
    private List<int> InColumn(int column) =>
        Enumerable.Range(0, _page.Rows.Count).Where(i => _page.Rows[i].Column == column).ToList();

    private void DrawColumns() {
        var count = _page.Columns.Count;
        // Narrower screens move them together
        var step = Mathf.Min(ColumnStep, Wide / count);
        var width = Mathf.Min(ColumnWidth, step - 40f);
        for (var column = 0; column < count; column++) {
            var x = (column - (count - 1) / 2f) * step;
            var head = _page.Columns[column];
            Label(_pageRoot!, head.Heading, x, ColumnHeadY, width, 56f, HeadingSize + 4, head.Color, _look?.TitleFont);
            W.Box(_pageRoot!, "Rule", x, ColumnHeadY - 34f, width - 60f, 2f, head.Color);

            var rows = InColumn(column);
            var at = System.Math.Max(0, rows.IndexOf(_row));
            var first = System.Math.Max(0, System.Math.Min(at - VisibleInColumn + 1, rows.Count - VisibleInColumn));
            for (var i = first; i < rows.Count && i < first + VisibleInColumn; i++) {
                DrawCell(rows[i], x, ColumnHeadY - 82f - (i - first) * ColumnRowStep, width);
            }

            // More than fit
            if (first > 0) W.Line(_pageRoot!, "...", x, ColumnHeadY - 46f, 80f, 30f, 28, W.Faint);
            if (first + VisibleInColumn < rows.Count) {
                W.Line(_pageRoot!, "...", x, ColumnHeadY - 82f - VisibleInColumn * ColumnRowStep + 30f, 80f, 30f, 28,
                    W.Faint);
            }
        }
    }

    private void DrawCell(int index, float x, float y, float width) {
        var row = _page.Rows[index];
        var selected = index == _row && !_onButtons && _modal == null;
        var box = W.Box(_pageRoot!, "Row", x, y, width, ColumnRowStep - 8f,
            GameLook ? Color.clear : selected ? W.ItemFocused : W.Item);
        var text = Label(box, row.Title, 0f, 0f, width - 100f, 50f, RowSize,
            !row.Enabled ? W.Disabled : row.Color ?? (selected ? W.Gold : W.Plain), _look?.EntryFont);
        if (selected && GameLook) {
            var half = text.preferredWidth / 2f + 34f;
            _look!.Cursors(_content!.transform, "row:" + row.Key, x - half, x + half, y);
        } else if (selected) {
            W.Frame(box, W.Gold);
        }

        AddTarget(_targets, box, () => HoverRow(index), () => ClickRow(index));
    }

    /// <summary>Up and down stay in a column, left and right go to the next one that has rows.</summary>
    private bool MoveInColumns(int x, int y) {
        var column = Selected?.Column ?? 0;
        var rows = InColumn(column);
        var at = System.Math.Max(0, rows.IndexOf(_row));
        if (x != 0) {
            for (var next = column + x; next >= 0 && next < _page.Columns.Count; next += x) {
                var there = InColumn(next);
                if (there.Count == 0) continue;

                _row = there[System.Math.Min(at, there.Count - 1)];
                return true;
            }

            return false;
        }

        if (at + y >= 0 && at + y < rows.Count) _row = rows[at + y];
        else if (y > 0 && _page.Buttons.Count > 0) _onButtons = true;
        else return false;

        return true;
    }

    private void KeepBar(RectTransform bar, float start, float length, bool across) {
        _bar = bar;
        _barStart = start;
        _barLength = length;
        _barAcross = across;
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
        var bar = _bar.anchoredPosition;
        var along = _barAcross ? mouse.x - _barStart : _barStart - mouse.y;
        var beside = _barAcross ? Mathf.Abs(mouse.y - bar.y) <= 14f : Mathf.Abs(mouse.x - bar.x) <= 36f;
        if (click && beside && along >= 0f && along <= _barLength) _dragging = true;

        if (!_dragging) return false;

        var hidden = LineCount - Visible;
        var scroll = Mathf.RoundToInt(Mathf.Clamp01(along / _barLength) * hidden);
        if (scroll == _scroll || hidden <= 0) return true;

        ScrollTo(scroll);
        return true;
    }

    /// <summary>Show the list from this line on. The selection stays in view.</summary>
    private void ScrollTo(int scroll) {
        _scroll = scroll;
        // Its heading does not pull the list back
        while (_row < _page.Rows.Count - 1 && FirstLineOf(_row) < scroll) _row++;
        while (_row > 0 && LineOf(_row) >= scroll + Visible) _row--;
        _onButtons = false;
        _action = -1;
        Draw();
    }

    private void DrawEntry(int index, float y, float height) {
        var row = _page.Rows[index];
        var selected = index == _row && !_onButtons && _modal == null;
        var box = W.Box(_pageRoot!, "Row", 0f, y, 640f, height,
            GameLook ? Color.clear : selected ? W.ItemFocused : W.Item);
        var text = Label(box, row.Title, 0f, 0f, EntryWidth, 60f, EntrySize,
            !row.Enabled ? W.Disabled : selected && !GameLook ? W.Gold : W.Plain, _look?.EntryFont);
        if (selected && GameLook) {
            var half = text.preferredWidth / 2f + 40f;
            _look!.Cursors(_content!.transform, "row:" + row.Key, -half, half, y);
        }

        AddTarget(_targets, box, () => HoverRow(index), () => ClickRow(index));
    }

    /// <summary>The width that the row of slots may take.</summary>
    private float CardRoom => ((RectTransform) _root!.transform).rect.width - CardMargin;

    /// <summary>As many as the game shows, fewer only on a narrow screen.</summary>
    private int VisibleCards =>
        Mathf.Clamp(Mathf.FloorToInt((CardRoom + CardGap) / (CardWidth + CardGap)), 1, MostCards);

    /// <summary>From one slot to the next: as in the game where the screen has the room.</summary>
    private float CardStep {
        get {
            var spacing = _slotLook is { Spacing: > 0f } look ? look.Spacing : 1.25f;
            var most = VisibleCards > 1 ? (CardRoom - CardWidth) / (VisibleCards - 1) : CardWidth + CardGap;
            return Mathf.Min(Mathf.Max(CardWidth * spacing, CardWidth + CardGap), most);
        }
    }

    /// <summary>The slots side by side. Fewer than fit are centred.</summary>
    private void DrawSlots() {
        _slotLook ??= new SlotLook(_look);
        var rows = _page.Rows;
        var visible = VisibleCards;
        var step = CardStep;
        _scroll = System.Math.Max(System.Math.Min(_scroll, _row), _row - visible + 1);
        _scroll = System.Math.Max(0, System.Math.Min(_scroll, rows.Count - visible));

        // The others go on where they are, or their ornaments would unfold with each move
        for (var i = 0; i < rows.Count; i++) {
            if (i >= _scroll && i < _scroll + visible && _modal == null) continue;
            if (_slots.TryGetValue(rows[i].Key, out var hidden)) hidden.Root.gameObject.SetActive(false);
        }

        foreach (var gone in _slots.Keys.Where(k => rows.TrueForAll(row => row.Key != k)).ToList()) {
            _slots[gone].Destroy();
            _slots.Remove(gone);
        }

        var shown = System.Math.Min(visible, rows.Count);
        var left = -(shown - 1) * step / 2f;
        for (var i = 0; i < shown; i++) DrawSlot(_scroll + i, left + i * step);

        var hiddenRows = rows.Count - visible;
        if (hiddenRows <= 0) return;

        // More of them at the left or right
        var length = (shown - 1) * step + CardWidth;
        if (_scroll > 0) Arrow("<", -1);
        if (_scroll < hiddenRows) Arrow(">", 1);
        var track = W.Box(_pageRoot!, "Track", 0f, CardBarY, length, 3f, W.Edge);
        var thumb = length * visible / rows.Count;
        W.Box(_pageRoot!, "Thumb", (length - thumb) * ((float) _scroll / hiddenRows - 0.5f), CardBarY, thumb, 6f,
            GameLook ? W.Plain : W.Gold);
        KeepBar(track, -length / 2f, length, true);
        return;

        void Arrow(string sign, int direction) {
            var arrow = W.Empty(_pageRoot!, "Arrow", direction * (length / 2f + 66f), CardTop - CardHeight / 2f, 60f,
                140f);
            W.Line(arrow, sign, 0f, 0f, 60f, 80f, 64, W.Plain);
            AddTarget(_targets, arrow, () => { }, () => {
                PlaySelect();
                ScrollTo(_scroll + direction);
            });
        }
    }

    private void DrawSlot(int index, float x) {
        const float y = CardTop - CardHeight / 2f;
        var row = _page.Rows[index];
        var selected = index == _row && !_onButtons;
        // An own object for the mouse: the slot itself outlives the page
        var box = W.Empty(_pageRoot!, "Slot", x, y, CardWidth, CardHeight);
        W.Line(box, "", 0f, 0f, 10f, 10f, 10, Color.clear).text = row.Title;
        AddTarget(_targets, box, () => HoverRow(index), () => ClickRow(index));
        if (_modal != null) return;

        if (!_slots.TryGetValue(row.Key, out var view) || !view.Shows(row)) {
            view?.Destroy();
            _slots[row.Key] = view = _slotLook!.Create(_content!.transform, row, CardWidth, CardHeight);
        }

        view.Place(x, y, selected && _action < 0);
        // Behind the texts and cursors of the page, before the background
        view.Root.SetAsFirstSibling();

        if (selected && _action < 0 && GameLook) {
            _look!.Cursors(_content!.transform, "row:" + row.Key, x - CardWidth / 2f - 22f, x + CardWidth / 2f + 22f, y);
        }

        if (!selected || _page.Busy || _page.Locked.Length > 0) return;

        var usable = Enumerable.Range(0, _page.Actions.Count).Where(i => Usable(_page.Actions[i])).ToList();
        for (var i = 0; i < usable.Count; i++) {
            var at = usable[i];
            var label = _page.Actions[at].Label;
            var actionX = x + (i - (usable.Count - 1) / 2f) * ActionStep;
            const float width = ActionStep - 14f;
            var focused = _action == at;
            var button = GameLook
                ? GameEntry(_pageRoot!, label, actionX, ActionY, width, 28, focused, true, "action:" + at)
                : DrawWidget(_pageRoot!, label, actionX, ActionY, width, 44f, focused, true);
            button.sizeDelta = new Vector2(width, 46f);
            AddTarget(_targets, button, () => {
                if (_action == at && !_onButtons) return;

                _onButtons = false;
                _action = at;
                PlaySelect();
                Draw();
            }, () => {
                _onButtons = false;
                _action = at;
                Activate();
            });
        }
    }

    private void HideSlots() {
        foreach (var view in _slots.Values) view.Root.gameObject.SetActive(false);
    }

    private void ClearSlots() {
        foreach (var view in _slots.Values) view.Destroy();
        _slots.Clear();
    }

    private void DrawBlock(int index, IPageBlock block, float top) {
        var height = block.Lines * RowStep - (RowStep - RowHeight);
        var box = W.Box(_pageRoot!, "Block", 0f, top - height / 2f, RowWidth, height, Color.clear);
        var focused = index == _row && !_onButtons && _modal == null;
        // The block shows its selection itself
        if (focused) _look?.HideCursors();
        // Before the row among the targets, so that they get the pointer
        block.Draw(box, focused, _look?.EntryFont, (rect, select) => {
            void Point() {
                // The pointer rests on it: only a change draws the page anew
                if (!select() && _row == index && !_onButtons) return;

                _row = index;
                _onButtons = false;
                PlaySelect();
                Draw();
            }

            AddTarget(_targets, rect, Point, Point);
        });
        AddTarget(_targets, box, () => { }, () => Select(_page.Rows[index].Key));
    }

    private void DrawRow(int index, float y) {
        var row = _page.Rows[index];
        var selected = index == _row;
        var focused = selected && !_onButtons && _modal == null;
        var wide = RowWidth;
        var box = W.Box(_pageRoot!, "Row", 0f, y, wide, RowHeight,
            // The mouse needs something to see; the game's look has no boxes
            GameLook ? index == _hover && !PointSelects ? new Color(1f, 1f, 1f, 0.06f) : Color.clear :
            focused ? W.ItemFocused : selected || index == _hover ? W.ItemSelected : W.Item);
        if (selected && !GameLook) W.Frame(box, focused ? W.Gold : W.Edge);
        // Kept beside the row that the buttons act on
        if (selected && GameLook && !_onButtons && _modal == null) {
            _look!.Cursors(_content!.transform, "row:" + row.Key, -wide / 2f + 12f, wide / 2f - 12f, y);
        }

        var left = -wide / 2f + RowInset;
        var right = wide / 2f - RowInset;
        // A table takes most of the line
        var cellRoom = (wide - RowInset * 2f) * 0.72f;
        var titleWidth = row.Cells == null ? NameWidth : wide - RowInset * 2f - cellRoom;
        // A row that only the buttons act on has no cursors in the game's look: its title tells
        var lit = focused || (GameLook && selected);
        Label(box, row.Title, left + titleWidth / 2f, 0f, titleWidth, 50f, RowSize,
            !row.Enabled ? W.Disabled : row.Color ?? (lit ? W.Gold : W.Plain), _look?.EntryFont, TextAnchor.MiddleLeft);
        var value = !row.Enabled || row.Dim ? W.Disabled : row.Marked ? W.Warning : focused ? W.Gold : W.Plain;
        Label(box, row.Right, right - ValueWidth / 2f, 0f, TextWidth, 46f, ValueSize, value, _look?.EntryFont);
        if (row.Cells != null) {
            var width = cellRoom / row.Cells.Length;
            for (var i = 0; i < row.Cells.Length; i++) {
                Label(box, row.Cells[i], right - cellRoom + width * (i + 0.5f), 0f, width - 8f, 46f,
                    row.Head ? HeadingNoteSize : ValueSize, row.Head ? W.Faint : value, _look?.EntryFont);
            }
        }

        if (row.Arrows && row.Enabled) {
            Arrow("<", right - ValueWidth + 24f, -1);
            Arrow(">", right - 24f, 1);
        }

        AddTarget(_targets, box, () => HoverRow(index), () => ClickRow(index));
        return;

        // Before the row among the targets, so that it gets the click
        void Arrow(string sign, float x, int direction) {
            var arrow = W.Empty(box, "Arrow", x, 0f, 60f, RowHeight);
            W.Line(arrow, sign, 0f, 0f, 60f, 50f, 40, focused ? W.Gold : W.Faint);
            AddTarget(_targets, arrow, () => HoverRow(index), () => {
                _row = index;
                _onButtons = false;
                PlaySelect();
                Draw();
                if (!_page.Busy) _page.Adjust?.Invoke(row, direction);
            });
        }
    }

    private void HoverRow(int index) {
        if (PointSelects) {
            if (_row == index && !_onButtons && _action < 0) return;

            _row = index;
            _onButtons = false;
            _action = -1;
            PlaySelect();
        } else if (_hover == index) {
            return;
        }

        _hover = index;
        Draw();
    }

    private void ClickRow(int index) {
        // Where the buttons act on the selected row, a first click selects and a second one chooses
        if (PointSelects || (_row == index && !_onButtons)) {
            _row = index;
            _onButtons = false;
            _action = -1;
            Activate();
            return;
        }

        _row = index;
        _onButtons = false;
        PlaySelect();
        Draw();
    }

    private float ButtonWidth(int count) =>
        System.Math.Min(320f, (Wide - ButtonGap * (count - 1)) / System.Math.Max(1, count));

    private static bool IsLong(string message) => message.Contains("\n") || message.Length > 75;

    private void DrawButtons() {
        var count = _page.Buttons.Count;
        if (count == 0) return;

        var width = ButtonWidth(count);
        var x = -(width * count + ButtonGap * (count - 1)) / 2f + width / 2f;
        for (var i = 0; i < count; i++) {
            var index = i;
            var button = _page.Buttons[i];
            var focused = _onButtons && i == _button && _modal == null;
            var enabled = Usable(button) && _page.Locked.Length == 0 && (!_page.Busy || i == 0);
            const float y = ButtonsY;
            RectTransform box;
            if (GameLook) {
                box = GameEntry(_pageRoot!, button.Label, x, y, width, ButtonSize, focused, enabled, "button:" + i);
            } else {
                box = DrawWidget(_pageRoot!, button.Label, x, y, width, 74f, focused, enabled);
            }

            AddTarget(_targets, box, () => {
                if (!Usable(button) || (_onButtons && _button == index)) return;

                _onButtons = true;
                _button = index;
                PlaySelect();
                Draw();
            }, () => {
                if (!Usable(button)) return;

                _onButtons = true;
                _button = index;
                Activate();
            });
            x += width + ButtonGap;
        }
    }

    /// <summary>A button as the game's menus have it: its text, and the cursors beside it while selected.</summary>
    private RectTransform GameEntry(Transform parent, string label, float x, float y, float width, int size,
        bool focused, bool enabled, string key) {
        var box = W.Empty(parent, "Button", x, y, width, 70f);
        var text = Label(box, label, 0f, 0f, width - 16f, 70f, size,
            !enabled ? W.Disabled : focused ? W.Gold : W.Plain, _look!.TitleFont);
        if (focused) {
            var half = Mathf.Min(text.preferredWidth, width - 16f) / 2f + 40f;
            _look.Cursors(_content!.transform, key, x - half, x + half, y);
        }

        return box;
    }

    /// <summary>A yes/no question as the game asks its own: in place of the page, without a box.</summary>
    private void DrawGameQuestion(Modal modal) {
        HidePage();
        _modalRoot = W.Empty(_content!.transform, "Question", 0f, 0f, 1920f, 1080f);

        // The widgets are No and Yes, as the other dialogs have them
        var no = modal.Grid[0][0];
        var yes = modal.Grid[0].Count > 1 ? modal.Grid[0][1] : no;
        // The game's dialog has room for one line; what needs an explanation is drawn here in the same way
        if (modal.Grid[0].Count == 2 && modal.Message.Length <= 40) {
            modal.Dialog = _look!.Question(_modalRoot, modal.Title, modal.Message, yes.Label, no.Label);
        }

        if (modal.Dialog != null) {
            _look!.HideFleurs();
            Answer(modal, 0, modal.Dialog.No, no);
            Answer(modal, 1, modal.Dialog.Yes, yes);
            modal.Dialog.Select(modal.Column == 1);
            return;
        }

        _modalRoot.sizeDelta = new Vector2(1920f, 1080f);
        _modalRoot.localScale = Vector3.one;
        Label(_modalRoot, modal.Title, 0f, 112f, Wide, 80f, TitleSize, W.Plain, _look!.TitleFont);
        _look.Fleurs(_content!.transform, "question", 190f, BottomFleurY);
        var message = W.Paragraph(_modalRoot, modal.Message, 0f, 5f, Mathf.Min(1200f, Wide), 130f, 38, W.Plain);
        if (_look.EntryFont != null) message.font = _look.EntryFont;

        // The game has Yes first
        var widgets = modal.Grid[0];
        for (var column = 0; column < widgets.Count; column++) {
            var widget = widgets[column];
            var first = column == 1;
            var single = widgets.Count == 1;
            var x = _look.StackedAnswers || single ? 0f : first ? -160f : 160f;
            var y = _look.StackedAnswers && !single ? first ? -105f : -180f : -130f;
            var box = GameEntry(_modalRoot, widget.Label, x, y, 260f, 44, column == modal.Column, true,
                "answer:" + column);
            Answer(modal, column, box, widget);
        }

        Passive(_modalRoot);
    }

    /// <summary>A question or a text entry stands in place of the page.</summary>
    private void HidePage() {
        if (_pageRoot != null) _pageRoot.gameObject.SetActive(false);
        HideSlots();
    }

    /// <summary>The mouse on an answer of a game question.</summary>
    private void Answer(Modal modal, int column, RectTransform box, Widget widget) =>
        AddTarget(_modalTargets, box, () => {
            if (modal.Column == column) return;

            modal.Column = column;
            PlaySelect();
            DrawModal();
        }, () => {
            modal.Column = column;
            PlaySubmit();
            widget.Press();
        });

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
            HidePage();
            modal.Dialog.Select(modal.Column == 1);
            return;
        }

        _modalTargets.Clear();
        if (_modalRoot != null) Object.Destroy(_modalRoot.gameObject);
        _look?.HideScrollbar();
        if (GameQuestion) {
            DrawGameQuestion(modal);
            return;
        }

        HidePage();
        _modalRoot = W.Empty(_content!.transform, "Modal", 0f, 0f, 1920f, 1080f);
        Label(_modalRoot, modal.Title, 0f, TitleY, Wide, 70f, TitleSize, GameLook ? W.Plain : W.Gold, _look?.TitleFont);
        if (_look == null) W.Box(_modalRoot, "Rule", 0f, FleurY, 500f, 2f, W.Edge);
        _look?.Fleurs(_content!.transform, "entry:" + modal.Title, FleurY, BottomFleurY);

        float y;
        if (modal.Name != null) {
            DrawTyped(modal);
            y = KeysTop;
        } else {
            W.Paragraph(_modalRoot, modal.Message, 0f, 40f, Mathf.Min(1200f, Wide), 190f, 38, W.Plain);
            y = -170f;
        }

        for (var line = 0; line < modal.Grid.Count; line++) {
            var widgets = modal.Grid[line];
            // OK and Cancel are where the buttons of a page are
            if (modal.Name != null && line == modal.Grid.Count - 1) y = ButtonsY;

            var total = 0f;
            foreach (var widget in widgets) total += widget.Width;
            var x = -total / 2f;
            for (var column = 0; column < widgets.Count; column++) {
                var widget = widgets[column];
                var focused = line == modal.Line && column == modal.Column;
                var at = x + widget.Width / 2f;
                var box = GameLook
                    ? GameEntry(_modalRoot, widget.Label, at, y, widget.Width, 40, focused, widget.Enabled,
                        $"key:{line}:{column}")
                    : DrawWidget(_modalRoot, widget.Label, at, y, widget.Width - 8f, 64f, focused, widget.Enabled);
                var atLine = line;
                var atColumn = column;
                AddTarget(_modalTargets, box, () => {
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
                });
                x += widget.Width;
            }

            y -= KeyStep;
        }

        Passive(_modalRoot);
    }

    /// <summary>The text typed so far, on a line.</summary>
    private void DrawTyped(Modal modal) {
        const float width = 900f;
        const float y = 285f;
        var hidden = modal is { Hidden: true, Fresh: true } && modal.Name!.Length > 0;
        var shown = hidden ? WorldUiTexts.Hidden : modal.Name!;
        var text = Label(_modalRoot!, shown + (modal.Fresh ? "" : "_"), 0f, y, width, 70f, 48,
            modal.Fresh ? W.Gold : W.Plain, null);
        W.Box(_modalRoot!, "Line", 0f, y - 42f, width, 2f, W.Faint);
        if (!modal.Fresh || modal.Name!.Length == 0) return;

        // Marked as a whole: the first letter replaces it
        var mark = W.Box(_modalRoot!, "Marked", 0f, y, text.preferredWidth + 16f, 60f, new Color(1f, 0.85f, 0.6f, 0.2f));
        mark.SetAsFirstSibling();
    }

    private void Update() {
        if (_root == null) return;

        if (_fadingIn) FadeIn();
        if (_front != this) return;

        // Nothing of the menu behind may be selected, or a press would reach it
        var events = EventSystem.current;
        if (events != null) {
            events.sendNavigationEvents = false;
            if (events.currentSelectedGameObject != null) events.SetSelectedGameObject(null);
        }

        var mouseMoved = (Input.mousePosition - _mouse).sqrMagnitude > 1f;
        _mouse = Input.mousePosition;
        if (_fadingIn || Time.unscaledTime < _ignoreUntil) return;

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

        // An address or a lobby code is often copied from a message
        var control = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl) ||
                      Input.GetKey(KeyCode.LeftCommand) || Input.GetKey(KeyCode.RightCommand);
        if (control && Input.GetKeyDown(KeyCode.V)) {
            typed = (GUIUtility.systemCopyBuffer ?? "").Trim();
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
        if (_modal == null && LineCount > Visible) {
            var wheel = Input.mouseScrollDelta.y;
            if (wheel != 0f) {
                _row = System.Math.Max(0, System.Math.Min(_page.Rows.Count - 1, _row + (wheel > 0f ? -1 : 1)));
                _scroll += wheel > 0f ? -1 : 1;
                _onButtons = false;
                _action = -1;
                Draw();
                return true;
            }
        }

        var click = Input.GetMouseButtonDown(0);
        if (DragBar(click)) return true;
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
        if (_modal == null && !_onButtons && Selected?.Block is { } block && block.Move(x, y)) {
            PlaySelect();
            Draw();
            return;
        }

        if (_modal is { } modal) {
            if (GameQuestion) {
                // Towards Yes or towards No, as they are arranged
                var stacked = modal.Dialog?.Stacked ?? _look!.StackedAnswers;
                var step = stacked ? y : x;
                if (step == 0 || modal.Grid[0].Count < 2) return;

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
        } else if (_action >= 0) {
            if (y != 0) {
                // Between the slot above and the buttons below
                _action = -1;
                _onButtons = y > 0 && buttons > 0;
            } else {
                var next = _action;
                do {
                    next += x;
                } while (next >= 0 && next < _page.Actions.Count && !Usable(_page.Actions[next]));

                if (next < 0 || next >= _page.Actions.Count) return;

                _action = next;
            }
        } else if (_page.Kind == PageKind.Columns) {
            if (!MoveInColumns(x, y)) return;
        } else if (_page.Kind == PageKind.Slots) {
            if (x != 0) {
                if (_row + x < 0 || _row + x >= rows) return;

                _row += x;
            } else if (y > 0) {
                _action = _page.Busy ? -1 : _page.Actions.FindIndex(Usable);
                _onButtons = _action < 0 && buttons > 0;
            } else {
                return;
            }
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
        } else if (_action >= 0) {
            if (_page.Busy || _action >= _page.Actions.Count || !Usable(_page.Actions[_action])) return;

            PlaySubmit();
            _page.Actions[_action].Press();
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
