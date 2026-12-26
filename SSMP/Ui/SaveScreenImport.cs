// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using GlobalEnums;
using InControl;
using SSMP.Ui.World;
using SSMP.Util;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using W = SSMP.Ui.World.WorldWidgets;

namespace SSMP.Ui;

/// <summary>
/// "Import from Multiplayer" on the game's own save selection, below the selected slot if that one is empty, where a
/// used slot has its "Clear Save". An object of its own: the game's slots and their navigation are only read. While it
/// has the focus it is what the game's event system has selected, and again as soon as the lists are closed, so that no
/// press can reach the slot, which would start a new game.
/// </summary>
internal class SaveScreenImport {
    /// <summary>Presses and clicks are kept from the slots this long after the lists, against double ones.</summary>
    private const float ShieldTime = 0.5f;

    private readonly WorldUi _worldUi;
    private readonly Func<bool> _inMultiplayerFlow;

    private RectTransform? _root;
    private SaveScreenChoice? _choice;
    /// <summary>Stands in the same place if files keep the slot from being offered. Only a text.</summary>
    private Text? _hint;
    private GameObject? _shield;
    private float _shieldUntil;

    /// <summary>The empty slot that is selected, and whether the choice is offered for it.</summary>
    private SaveSlotButton? _slot;
    private bool _offered;
    /// <summary>The slot that the choice was last shown for.</summary>
    private SaveSlotButton? _shownFor;
    private bool _open;

    /// <summary>Set by whoever reads and writes the saves; nothing is offered without.</summary>
    public ISlotImport? Importer;

    public SaveScreenImport(WorldUi worldUi, Func<bool> inMultiplayerFlow) {
        _worldUi = worldUi;
        _inMultiplayerFlow = inMultiplayerFlow;
    }

    /// <summary>Whether the lists are open or were a moment ago: the save selection reacts to nothing.</summary>
    public bool Blocking => _shield != null && _shield.activeSelf;

    /// <summary>Call every frame.</summary>
    /// <param name="atTitle">Whether the title scene is loaded.</param>
    public void Update(bool atTitle) {
        if (_shield != null && !_open && Time.unscaledTime >= _shieldUntil && !Input.GetMouseButton(0)) {
            _shield.SetActive(false);
        }

        if (_open) {
            // An invite was accepted: the way goes on in the multiplayer menus
            if (_worldUi.IsImport && _inMultiplayerFlow()) _worldUi.Cancel();
            if (_worldUi.IsImport) return;

            Close();
        }

        var slot = atTitle ? SelectedEmptySlot() : null;
        if (slot == _slot) return;

        _slot = slot;
        Look();
    }

    /// <summary>Our own look at the disk, whatever the game shows: offer the import, say why not, or neither.</summary>
    private void Look() {
        var content = _slot != null && Importer != null ? Importer.Look(_slot.SaveSlotIndex) : SlotContent.Unknown;
        // Of a shape that is not known: better nothing than something in the wrong place
        var place = content != SlotContent.Unknown ? Place() : null;
        _offered = content == SlotContent.Nothing && place != null;
        if (_offered) Show(place!.Value);
        else Hide();

        if (content == SlotContent.Files && place != null) ShowHint(place.Value);
        else if (_hint != null) _hint.gameObject.SetActive(false);
    }

    private bool ChoiceSelected => _choice != null && EventSystem.current != null &&
                                   EventSystem.current.currentSelectedGameObject == _choice.gameObject;

    private static bool OnSaveScreen => global::UIManager.instance is { } um && um != null &&
                                        um.menuState == MainMenuState.SAVE_PROFILES;

    /// <summary>The slot of the save selection that is selected, if it is one that the game shows as empty.</summary>
    private SaveSlotButton? SelectedEmptySlot() {
        var events = EventSystem.current;
        if (Importer == null || events == null || !OnSaveScreen || _worldUi.IsOpen || _inMultiplayerFlow() ||
            !MenuInput.GameTakesInput) return null;

        var selected = events.currentSelectedGameObject;
        // Between two things that the mouse points at nothing is selected
        if (selected == null || ChoiceSelected) return IsEmpty(_slot) ? _slot : null;

        var um = global::UIManager.instance;
        var slots = new[] { um.slotOne, um.slotTwo, um.slotThree, um.slotFour };
        for (var i = 0; i < slots.Length; i++) {
            if (slots[i] == null || slots[i].gameObject != selected) continue;

            return slots[i].SaveSlotIndex == i + 1 && IsEmpty(slots[i]) ? slots[i] : null;
        }

        return null;
    }

    /// <summary>Loading, damaged and incompatible slots have other states.</summary>
    private static bool IsEmpty(SaveSlotButton? slot) =>
        slot != null && slot.isActiveAndEnabled && slot.interactable && slot.backButton != null &&
        slot.saveFileState == SaveSlotButton.SaveFileStates.Empty && slot.State == SaveSlotButton.SlotState.EmptySlot;

    private void ShowHint(Vector2 place) {
        if (_hint == null) {
            // Takes no input: no part of it can be pointed at or selected
            _hint = W.Paragraph(UiManager.UiGameObject!.transform, WorldUiTexts.ImportFilesLeft, 0f, 0f, 330f, 96f, 26,
                W.Faint);
            if (GameMenuLook.Load()?.EntryFont is { } font) _hint.font = font;
        }

        _hint.rectTransform.anchoredPosition = place;
        _hint.gameObject.SetActive(true);
    }

    private void Show(Vector2 place) {
        if (_root == null) Build();
        _root!.anchoredPosition = place;
        _root.gameObject.SetActive(true);
        _shownFor = _slot;
        TestEventLog.Log("slot_import_offered", ("slot", _slot!.SaveSlotIndex));
    }

    /// <summary>The place of the slot's "Clear Save" on our canvas, or null.</summary>
    private Vector2? Place() {
        var canvas = _slot!.GetComponentInParent<Canvas>();
        var clear = _slot.clearSaveButton;
        if (canvas == null || clear == null) return null;

        canvas = canvas.rootCanvas;
        var camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
        var rect = ((RectTransform) _slot.transform).rect;
        var height = _slot.transform.InverseTransformPoint(clear.transform.position).y;
        // Below the card, but not far
        if (height >= rect.yMin || height < rect.yMin - rect.height / 2f) return null;

        var world = _slot.transform.TransformPoint(new Vector3(rect.center.x, height, 0f));
        var ours = (RectTransform) UiManager.UiGameObject!.transform;
        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                ours, RectTransformUtility.WorldToScreenPoint(camera, world), null, out var point) ||
            !ours.rect.Contains(point)) return null;

        return point;
    }

    private void Build() {
        _root = W.Empty(UiManager.UiGameObject!.transform, "SSMP_SaveScreenImport", 0f, 0f, 330f, 80f);
        // To be pointed at; the slot is above it and not under it
        _root.gameObject.AddComponent<Image>().color = Color.clear;
        _choice = _root.gameObject.AddComponent<SaveScreenChoice>();
        _choice.Pressed = Open;
        _choice.Moved = Move;
        _choice.Left = () => Select(_slot);
        _choice.Build();

        var shield = W.Empty(UiManager.UiGameObject.transform, "SSMP_ClickShield", 0f, 0f, 0f, 0f);
        shield.anchorMin = Vector2.zero;
        shield.anchorMax = Vector2.one;
        shield.offsetMin = shield.offsetMax = Vector2.zero;
        shield.gameObject.AddComponent<Image>().color = Color.clear;
        _shield = shield.gameObject;
        _shield.SetActive(false);
    }

    private void Hide() {
        if (_root == null || !_root.gameObject.activeSelf) return;

        // The slot under it, as the game does when its "Clear Save" goes
        if (ChoiceSelected) Select(OnSaveScreen && !_inMultiplayerFlow() ? _shownFor : null);

        _root.gameObject.SetActive(false);
    }

    private static void Select(Selectable? target) {
        if (EventSystem.current != null) {
            EventSystem.current.SetSelectedGameObject(target != null ? target.gameObject : null);
        }
    }

    /// <summary>
    /// Down on an empty slot leads to the choice first, in place of the game's own way to its back button.
    /// </summary>
    /// <returns>Whether the move was used up.</returns>
    public bool TakeMove(HollowKnightInputModule module) {
        if (_open || !_offered || _slot == null || _choice == null || !_choice.isActiveAndEnabled ||
            EventSystem.current == null || EventSystem.current.currentSelectedGameObject != _slot.gameObject ||
            !module.VectorWasPressed) return false;

        var direction = module.thisVectorState;
        if (direction.y >= 0f || Mathf.Abs(direction.x) > Mathf.Abs(direction.y)) return false;

        EventSystem.current.SetSelectedGameObject(_choice.gameObject);
        module.SetVectorRepeatTimer();
        return true;
    }

    private void Move(MoveDirection direction) {
        if (_open || _slot == null) return;

        var target = direction switch {
            MoveDirection.Up => _slot,
            MoveDirection.Down => _slot.backButton,
            MoveDirection.Left => _slot.navigation.selectOnLeft,
            MoveDirection.Right => _slot.navigation.selectOnRight,
            _ => null
        };
        if (target != null && target.IsActive()) Select(target);
    }

    private void Open() {
        if (_open || !_offered || _slot == null || _worldUi.IsOpen || SelectedEmptySlot() != _slot) return;

        var number = _slot.SaveSlotIndex;
        // The disk may have changed since the choice was shown
        Look();
        if (!_offered) return;

        _open = true;
        // Also after a click: the slot must not be what the lists take the selection from, it would take it back
        Select(_choice);
        _shield!.SetActive(true);
        _shield.transform.SetAsLastSibling();

        TestEventLog.Log("world_ui", ("screen", "import"), ("action", "opened"), ("slot", number));
        var importer = Importer!;
        var store = importer.OpenStore();
        _worldUi.PickImport(store != null ? new StoreWorldSource(store) : null, number,
            choice => importer.Import(choice, number), Imported);
    }

    private void Close() {
        _open = false;
        _shieldUntil = Time.unscaledTime + ShieldTime;
        // The lists leave nothing selected
        if (OnSaveScreen && !_inMultiplayerFlow()) Select(_choice);
    }

    private void Imported() {
        Close();
        // What the game does for all four after its save folder changed: drops what it knew of the slot and reads it
        // again. It only reads
        if (_shownFor != null) _shownFor.ResetButton(global::GameManager.instance, OnSaveScreen);
    }
}

/// <summary>The entry itself. Gets its events from the game's input module, like the entries of the game.</summary>
internal class SaveScreenChoice : Selectable, ISubmitHandler, ICancelHandler, IPointerClickHandler {
    private GameMenuLook? _look;
    private Text? _text;

    public Action Pressed = () => { };
    public Action<MoveDirection> Moved = _ => { };
    public Action Left = () => { };

    public void Build() {
        transition = Transition.None;
        navigation = new Navigation { mode = Navigation.Mode.None };
        _look = GameMenuLook.Load();
        _text = WorldScreen.Label(transform, WorldUiTexts.Import, 0f, 0f, 330f, 80f, 32, W.Faint, _look?.EntryFont);
        _text.raycastTarget = false;
    }

    public override void OnSelect(BaseEventData eventData) {
        if (_text == null) return;

        _text.color = _look is { HasCursors: true } ? W.Plain : W.Gold;
        var half = _text.preferredWidth / 2f + 30f;
        if (_look is { HasCursors: true }) _look.Cursors(transform, "import", -half, half, 0f);
        foreach (var graphic in GetComponentsInChildren<Graphic>(true)) {
            if (graphic.gameObject != gameObject) graphic.raycastTarget = false;
        }
    }

    public override void OnDeselect(BaseEventData eventData) {
        if (_text != null) _text.color = W.Faint;
        _look?.HideCursors();
    }

    // The base class would select on its own
    public override void OnPointerDown(PointerEventData eventData) { }

    public override void OnMove(AxisEventData eventData) {
        eventData.Use();
        Moved(eventData.moveDir);
    }

    public void OnSubmit(BaseEventData eventData) => Pressed();

    public void OnCancel(BaseEventData eventData) => Left();

    public void OnPointerClick(PointerEventData eventData) {
        if (eventData.button == PointerEventData.InputButton.Left) Pressed();
    }
}
