// Part of the SSMP fork. Licensed under the GNU LGPL, version 2.1 or later (see LICENSE).

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using GlobalEnums;
using SSMP.Game.World;
using SSMP.Util;
using UnityEngine;
using UnityEngine.UI;
using Logger = SSMP.Logging.Logger;
using Object = UnityEngine.Object;
using W = SSMP.Ui.World.WorldWidgets;

namespace SSMP.Ui.World;

/// <summary>What a slot shows, see <see cref="SlotLook"/>.</summary>
internal record SlotInfo {
    public string Name { get; init; } = "";
    /// <summary>The smaller line under the name.</summary>
    public string Line { get; init; } = "";
    /// <summary>A word or two above the name, such as the state of a character.</summary>
    public string Tag { get; init; } = "";
    /// <summary>The tag is about something bad.</summary>
    public bool TagWarns { get; init; }
    /// <summary>A world: icons in place of the health of a character, and a larger name without a line.</summary>
    public WorldMarks? World { get; init; }
    /// <summary>The health, silk and money of a character.</summary>
    public CharacterSummary? Stats { get; init; }
    /// <summary>Whose resting place is the picture behind the texts.</summary>
    public CharacterSummary? Picture { get; init; }
    /// <summary>An empty slot, which only says what it is for.</summary>
    public bool Empty { get; init; }
    public bool Taken { get; init; }
}

/// <summary>
/// Draws entries as the save slots of the game look. The game's slot (<c>SaveSlotButton</c>) loads, clears and starts
/// single-player saves, so it is never copied: this reads what it consists of and builds new objects, of which only the
/// kinds in <see cref="CopyLooks"/> get a counterpart. Nothing is written to the original and nothing of it is called.
/// </summary>
internal class SlotLook {
    private readonly GameMenuLook? _look;
    private readonly SaveSlotButton? _source;
    private readonly RectTransform? _sourceRect;
    /// <summary>The slot of the game even if it cannot be used, for <see cref="Describe"/>.</summary>
    private readonly Transform? _found;
    private readonly HashSet<Transform> _skipped = [];
    /// <summary>What a slot needs, with everything above it: visible in the copy whatever the original shows.</summary>
    private readonly HashSet<Transform> _wanted = [];
    private readonly Font? _font;

    /// <summary>The slot of the game is an upright card of 475x840; this is its width as a part of its height.</summary>
    public const float Proportion = 475f / 840f;

    private const int TitleSize = 40;
    private const float IconSize = 56f;
    private const float IconStep = 68f;
    private const float AgeSize = 34f;

    /// <summary>From one slot of the game to the next, in widths of a slot; 0 if that is not known.</summary>
    public float Spacing { get; }

    /// <summary>What was measured on the game's slot, for tools.</summary>
    public string Source { get; } = "source=none";

    public SlotLook(GameMenuLook? look) {
        _look = look;
        try {
            var ui = global::UIManager.instance;
            var slot = ui != null ? ui.slotOne : null;
            _found = slot != null ? slot.transform : null;
            if (slot == null || slot.transform is not RectTransform rect || slot.background == null) {
                Log(false, slot == null ? "no slot" : "unexpected slot");
                return;
            }

            var size = rect.rect.size;
            var next = ui!.slotTwo;
            var spacing = next != null && size.x > 0f
                ? Mathf.Abs(rect.InverseTransformPoint(next.transform.position).x) / size.x
                : 0f;
            // A screen that the game has not laid out yet has them all in one place
            if (spacing is > 1f and < 2f) Spacing = spacing;
            Source = $"source={size.x:0}x{size.y:0} spacing={spacing:0.00}";
            // Something else than the upright card this was made for: its parts would end up anywhere
            if (size.x < 100f || Mathf.Abs(size.x / size.y - Proportion) > 0.12f) {
                Log(false, $"unexpected size {size.x:0}x{size.y:0}");
                return;
            }

            _font = slot.locationText != null ? slot.locationText.font : null;
            foreach (var part in Parts(slot)) Want(part, rect);
            foreach (var part in new UnityEngine.Component?[] {
                         slot.clearSaveButton, slot.clearSavePrompt, slot.clearSaveConfirmPrompt,
                         slot.restoreSaveButton, slot.saveCorruptedText, slot.saveIncompatibleText, slot.loadingText,
                         slot.defeatedText, slot.defeatedBackground, slot.brokenSteelOrb, slot.slotNumberText,
                         slot.locationText, slot.playTimeText, slot.newGameText, slot.completionText, slot.saveSlotCompletionIcons, slot.blackThreadInfectedGroup,
                         slot.blackThreadsParent
                     }) {
                if (part != null && !_wanted.Contains(part.transform)) _skipped.Add(part.transform);
            }

            if (slot.blackThreadOverlay != null) _skipped.Add(slot.blackThreadOverlay.transform);
            _source = slot;
            _sourceRect = rect;
            Log(true, "");
        } catch (Exception e) {
            Logger.Warn($"Could not read the look of the game's save slots: {e}");
            Log(false, e.GetType().Name);
        }
    }

    private static void Log(bool found, string problem) =>
        TestEventLog.Log("save_slot_look", ("found", found), ("problem", problem));

    private static float Ratio(float value, float by) =>
        Mathf.Abs(by) > 0.00001f && Mathf.Abs(value) > 0.00001f ? value / by : 1f;

    private static IEnumerable<UnityEngine.Component?> Parts(SaveSlotButton slot) {
        foreach (var fleur in slot.frameFluers ?? []) yield return fleur;

        yield return slot.highlight;
        yield return slot.highlightImage;
        yield return slot.background;
        yield return slot.healthSlots;
        yield return slot.silkBar;
        yield return slot.rosaryText;
        yield return slot.shardText;
    }

    private void Want(UnityEngine.Component? part, Transform root) {
        for (var at = part != null ? part.transform : null; at != null && at != root.parent; at = at.parent) {
            _wanted.Add(at);
        }
    }

    /// <summary>A slot of this size. Plain if the game's look cannot be had.</summary>
    public SlotView Create(Transform parent, PageRow row, float width, float height) {
        var info = row.Slot ?? new SlotInfo { Name = row.Title };
        if (_source != null) {
            RectTransform? root = null;
            try {
                root = W.Empty(parent, "SSMP_Slot", 0f, 0f, width, height);
                return Build(root, info, width, height);
            } catch (Exception e) {
                Logger.Warn($"Could not build a slot from the game's look: {e}");
                TestEventLog.Log("save_slot_look", ("found", false), ("problem", "build " + e.GetType().Name));
                if (root != null) Object.Destroy(root.gameObject);
            }
        }

        return Plain(parent, info, width, height);
    }

    private SlotView Build(RectTransform root, SlotInfo info, float width, float height) {
        var source = _source!;
        var copies = new Dictionary<Transform, Transform>();
        // Nothing runs before the slot is complete
        root.gameObject.SetActive(false);
        var slot = (RectTransform) Copy(_sourceRect!, root, copies);
        slot.anchorMin = slot.anchorMax = slot.pivot = new Vector2(0.5f, 0.5f);
        var size = _sourceRect!.rect.size;
        slot.sizeDelta = size;
        var fit = Mathf.Min(width / size.x, height / size.y);
        slot.localScale = new Vector3(fit, fit, 1f);
        slot.anchoredPosition = Vector2.zero;

        var view = new SlotView(root, info, true);
        view.Fleurs.AddRange((source.frameFluers ?? []).Select(f => Find<Animator>(f, copies)).OfType<Animator>());
        view.Highlight = Find<Animator>(source.highlight, copies);
        if (Find<Image>(source.highlightImage, copies) is { } still) {
            var material = info.Empty ? source.highlightMatEmpty : source.highlightMatFull;
            if (material != null) still.material = material;
            if (view.Highlight == null) view.StillHighlight = still.gameObject;
        }

        var background = Find<Image>(source.background, copies)!;
        if (info.Empty) {
            background.enabled = false;
            foreach (Transform child in background.transform) child.gameObject.SetActive(false);
        } else {
            var sprite = Picture(source.saveSlots, info.Picture);
            background.sprite = sprite;
            background.enabled = sprite != null;
            if (info.Taken || info.World is { Age: CopyAge.Older }) background.color *= new Color(0.45f, 0.45f, 0.45f, 1f);
        }

        if (info.Stats is { } stats && !info.Empty) {
            if (source.healthSlots != null) Health(source.healthSlots, stats, copies);
            if (source.silkBar != null) Silk(source.silkBar, stats, copies);
            Money(source.rosaryGroup, source.rosaryText, stats.Rosaries, copies);
            Money(source.shardGroup, source.shardText, stats.Shards, copies);
        } else {
            Hide(source.activeSaveSlot, copies);
        }

        root.gameObject.SetActive(true);
        Texts(root, info, width, height, false);
        Still(root);
        return view;
    }

    /// <summary>
    /// The texts of a slot, in the game's places: its line at the bottom right and the name above it, as the game has
    /// the time and the place. A world has only its name there, and its icons where a character has its health.
    /// </summary>
    private void Texts(RectTransform root, SlotInfo info, float width, float height, bool plain) {
        // The game keeps its texts this far from the edge
        var room = width * 0.83f;
        if (info.Empty) {
            Own(root, info.Name, 0f, room, height * 0.3f, 38, W.Plain, TextAnchor.MiddleCenter);
            return;
        }

        if (info.World is { } world) {
            // With a line under it, the name stands where a character has its name
            if (info.Line.Length == 0) Title(root, info.Name, height * -0.28f, room, height * 0.29f);
            else {
                Title(root, info.Name, height * -0.165f, room, height * 0.198f);
                Own(root, info.Line, height * -0.348f, room, height * 0.154f, 25, W.Gold, TextAnchor.LowerRight);
            }

            var left = room / -2f + 8f;
            WorldIcons.Draw(root, world, left, height * 0.36f, IconSize, IconStep, _font);
            if (world.Age != CopyAge.Only) Age(root, world.Age == CopyAge.Newest, left, height * 0.36f - IconStep, room);
            return;
        }

        Own(root, info.Line, height * -0.348f, room, height * 0.154f, 25, info.Taken ? W.Warning : W.Plain,
            TextAnchor.LowerRight);
        Own(root, info.Tag, height * -0.02f, room, height * 0.08f, 26, info.TagWarns ? W.Warning : W.Gold,
            TextAnchor.LowerRight);
        Own(root, info.Name, height * -0.165f, room, height * 0.198f, 34, info.Taken ? W.Faint : W.Plain,
            TextAnchor.LowerRight);
        if (!plain || info.Stats is not { } stats) return;

        var values = Util.Texts.Get("characters.card_stats", ("health", stats.Health), ("silk", stats.Silk)) +
                     (stats.Rosaries is { } money ? Util.Texts.Get("characters.card_rosaries", ("money", money)) : "");
        Own(root, values, height * 0.225f, room, height * 0.34f, 30, W.Plain, TextAnchor.UpperLeft);
    }

    private static void Health(SaveProfileHealthBar source, CharacterSummary stats, Dictionary<Transform, Transform> copies) {
        var spool = Find<Image>(source.spoolImage, copies);
        if (spool != null && Enum.TryParse<SaveProfileHealthBar.CrestTypes>(stats.Crest, out var crest) &&
            source.crests != null && (int) crest < source.crests.Length && source.crests[(int) crest].SpoolImage != null) {
            spool.sprite = source.crests[(int) crest].SpoolImage;
        }

        if (Find<Image>(source.healthTemplate, copies) is not { } template) return;

        template.gameObject.SetActive(true);
        for (var i = 1; i < Mathf.Clamp(stats.Health, 0, 20); i++) {
            Object.Instantiate(template.gameObject, template.transform.parent, false);
        }
    }

    private static void Silk(SaveProfileSilkBar source, CharacterSummary stats, Dictionary<Transform, Transform> copies) {
        var cursed = stats.Crest == "Cursed";
        Show(source.cursedAlt, cursed);
        Show(source.notBroken, !cursed && !stats.BrokenSpool);
        Show(source.brokenAlt, !cursed && stats.BrokenSpool);

        var silk = Mathf.Clamp(stats.Silk, 0, 30);
        if (Find<LayoutElement>(source.sizer, copies) is { } sizer) {
            sizer.preferredWidth = silk * source.widthPerSilk - source.baseWidth;
        }

        if (Find<Image>(source.silkChunkTemplate, copies) is not { } template ||
            source.silkChunkParent == null || !copies.TryGetValue(source.silkChunkParent, out var parent)) return;

        template.gameObject.SetActive(false);
        var variants = source.silkChunkVariants ?? [];
        for (var i = 0; i < silk && !stats.BrokenSpool; i++) {
            var chunk = Object.Instantiate(template.gameObject, parent, false);
            if (variants.Length > 0) chunk.GetComponent<Image>().sprite = variants[i * 7 % variants.Length];
            chunk.SetActive(true);
        }

        return;

        void Show(GameObject? part, bool shown) {
            if (part != null && copies.TryGetValue(part.transform, out var copy)) copy.gameObject.SetActive(shown);
        }
    }

    /// <summary>Rosaries or shards. Unknown for a character that was last saved with an older version.</summary>
    private static void Money(GameObject? group, Text? text, int? amount, Dictionary<Transform, Transform> copies) {
        var known = amount is >= 0;
        if (group != null && copies.TryGetValue(group.transform, out var copy)) copy.gameObject.SetActive(known);
        if (Find<Text>(text, copies) is not { } label) return;

        label.gameObject.SetActive(known);
        if (known) label.text = amount!.Value.ToString();
    }

    /// <summary>The picture that the game shows for a resting place.</summary>
    private static Sprite? Picture(SaveSlotBackgrounds? pictures, CharacterSummary? of) {
        if (pictures == null || of == null || of.PlayTime <= 0f) return null;

        // Read from its lists: the game's own method writes into them for the Bellhome
        if (Enum.TryParse<ExtraRestZones>(of.Rest, out var rest) && rest > ExtraRestZones.None) {
            if (rest == ExtraRestZones.Bellhome) {
                var painted = pictures.bellhomeBackgrounds?.FirstOrDefault(s => s != null);
                if (painted != null) return painted;
            } else if (pictures.extraAreaBackgrounds != null && (int) rest < pictures.extraAreaBackgrounds.Length &&
                       Choose(pictures.extraAreaBackgrounds[(int) rest]) is { } extra) {
                return extra;
            }
        }

        var areas = pictures.areaBackgrounds;
        if (areas == null || areas.Length == 0) return null;

        if (Enum.TryParse<MapZone>(of.Area, out var zone) && (int) zone >= 0 && (int) zone < areas.Length &&
            Choose(areas[(int) zone]) is { } area) {
            return area;
        }

        // What the game falls back to
        return areas.Length > 13 ? Choose(areas[13]) : null;

        Sprite? Choose(SaveSlotBackgrounds.AreaBackground? background) =>
            background == null || background.BackgroundImage == null ? null
            : of.Act3 && background.Act3BackgroundImage != null ? background.Act3BackgroundImage
            : background.BackgroundImage;
    }

    /// <summary>
    /// Build a new object that looks like this one, with everything under it. The kinds of components below are all
    /// that a copy can have; the original is only read.
    /// </summary>
    private Transform Copy(Transform source, Transform parent, Dictionary<Transform, Transform> copies) {
        var obj = new GameObject(source.name);
        var rect = obj.AddComponent<RectTransform>();
        rect.SetParent(parent, false);
        copies[source] = rect;
        if (source is RectTransform from) {
            rect.anchorMin = from.anchorMin;
            rect.anchorMax = from.anchorMax;
            rect.pivot = from.pivot;
            rect.sizeDelta = from.sizeDelta;
            rect.anchoredPosition3D = from.anchoredPosition3D;
        } else {
            rect.localPosition = source.localPosition;
        }

        rect.localRotation = source.localRotation;
        rect.localScale = source.localScale;

        var wanted = _wanted.Contains(source);
        CopyLooks(source, obj, wanted);
        obj.SetActive(wanted || source.gameObject.activeSelf);

        foreach (Transform child in source) {
            // Health and silk that the game added for its own save
            if (_skipped.Contains(child) || (child.name.EndsWith("(Clone)") && !_wanted.Contains(child))) continue;
            // Other pages of the slot, as its restore points, and effects
            if (!_wanted.Contains(child) && (source == _sourceRect || !HasLooks(child))) continue;

            Copy(child, rect, copies);
        }

        return rect;
    }

    private static bool HasLooks(Transform part) =>
        part.GetComponentInChildren<Graphic>(true) != null || part.GetComponentInChildren<LayoutElement>(true) != null;

    private static void CopyLooks(Transform source, GameObject target, bool wanted) {
        if (source.GetComponent<CanvasGroup>() is { } group && group != null) {
            var copy = target.AddComponent<CanvasGroup>();
            copy.alpha = wanted ? 1f : group.alpha;
            copy.interactable = false;
            copy.blocksRaycasts = false;
        }

        if (source.GetComponent<Image>() is { } image && image != null) {
            var copy = target.AddComponent<Image>();
            copy.sprite = image.sprite;
            copy.color = image.color;
            copy.material = image.material;
            copy.type = image.type;
            copy.preserveAspect = image.preserveAspect;
            copy.fillCenter = image.fillCenter;
            copy.fillMethod = image.fillMethod;
            copy.fillAmount = image.fillAmount;
            copy.fillClockwise = image.fillClockwise;
            copy.fillOrigin = image.fillOrigin;
            copy.pixelsPerUnitMultiplier = image.pixelsPerUnitMultiplier;
            copy.useSpriteMesh = image.useSpriteMesh;
            copy.maskable = image.maskable;
            copy.enabled = image.enabled;
            copy.raycastTarget = false;
        } else if (source.GetComponent<Text>() is { } text && text != null) {
            var copy = target.AddComponent<Text>();
            copy.font = text.font;
            copy.fontSize = text.fontSize;
            copy.fontStyle = text.fontStyle;
            copy.color = text.color;
            copy.material = text.material;
            copy.alignment = text.alignment;
            copy.alignByGeometry = text.alignByGeometry;
            copy.lineSpacing = text.lineSpacing;
            copy.horizontalOverflow = text.horizontalOverflow;
            copy.verticalOverflow = text.verticalOverflow;
            copy.maskable = text.maskable;
            copy.text = text.text;
            copy.supportRichText = false;
            copy.raycastTarget = false;
        }

        if (source.GetComponent<Mask>() is { } mask && mask != null) {
            target.AddComponent<Mask>().showMaskGraphic = mask.showMaskGraphic;
        }

        if (source.GetComponent<RectMask2D>() is { } clip && clip != null) {
            var copy = target.AddComponent<RectMask2D>();
            copy.padding = clip.padding;
            copy.softness = clip.softness;
        }

        // Outline is a Shadow too
        if (source.GetComponent<Shadow>() is { } shadow && shadow != null) {
            var copy = shadow is Outline ? target.AddComponent<Outline>() : target.AddComponent<Shadow>();
            copy.effectColor = shadow.effectColor;
            copy.effectDistance = shadow.effectDistance;
            copy.useGraphicAlpha = shadow.useGraphicAlpha;
        }

        if (source.GetComponent<LayoutElement>() is { } element && element != null) {
            var copy = target.AddComponent<LayoutElement>();
            copy.ignoreLayout = element.ignoreLayout;
            copy.minWidth = element.minWidth;
            copy.minHeight = element.minHeight;
            copy.preferredWidth = element.preferredWidth;
            copy.preferredHeight = element.preferredHeight;
            copy.flexibleWidth = element.flexibleWidth;
            copy.flexibleHeight = element.flexibleHeight;
            copy.layoutPriority = element.layoutPriority;
        }

        if (source.GetComponent<ContentSizeFitter>() is { } fitter && fitter != null) {
            var copy = target.AddComponent<ContentSizeFitter>();
            copy.horizontalFit = fitter.horizontalFit;
            copy.verticalFit = fitter.verticalFit;
        }

        if (source.GetComponent<HorizontalOrVerticalLayoutGroup>() is { } line && line != null) {
            HorizontalOrVerticalLayoutGroup copy = line is VerticalLayoutGroup
                ? target.AddComponent<VerticalLayoutGroup>()
                : target.AddComponent<HorizontalLayoutGroup>();
            Common(line, copy);
            copy.spacing = line.spacing;
            copy.childControlWidth = line.childControlWidth;
            copy.childControlHeight = line.childControlHeight;
            copy.childForceExpandWidth = line.childForceExpandWidth;
            copy.childForceExpandHeight = line.childForceExpandHeight;
            copy.childScaleWidth = line.childScaleWidth;
            copy.childScaleHeight = line.childScaleHeight;
            copy.reverseArrangement = line.reverseArrangement;
        } else if (source.GetComponent<GridLayoutGroup>() is { } grid && grid != null) {
            var copy = target.AddComponent<GridLayoutGroup>();
            Common(grid, copy);
            copy.cellSize = grid.cellSize;
            copy.spacing = grid.spacing;
            copy.startAxis = grid.startAxis;
            copy.startCorner = grid.startCorner;
            copy.constraint = grid.constraint;
            copy.constraintCount = grid.constraintCount;
        }

        // Unfolding ornaments. Without its events an animation can call nothing
        if (source.GetComponent<Animator>() is { } animator && animator != null &&
            animator.runtimeAnimatorController != null) {
            var copy = target.AddComponent<Animator>();
            copy.fireEvents = false;
            copy.updateMode = AnimatorUpdateMode.UnscaledTime;
            copy.applyRootMotion = false;
            copy.runtimeAnimatorController = animator.runtimeAnimatorController;
        }

        return;

        static void Common(LayoutGroup from, LayoutGroup to) {
            to.padding = new RectOffset(from.padding.left, from.padding.right, from.padding.top, from.padding.bottom);
            to.childAlignment = from.childAlignment;
        }
    }

    private static TComponent? Find<TComponent>(UnityEngine.Component? source, Dictionary<Transform, Transform> copies)
        where TComponent : UnityEngine.Component =>
        source != null && copies.TryGetValue(source.transform, out var copy) &&
        copy.TryGetComponent<TComponent>(out var found)
            ? found
            : null;

    private static void Hide(UnityEngine.Component? source, Dictionary<Transform, Transform> copies) {
        if (source != null && copies.TryGetValue(source.transform, out var copy)) copy.gameObject.SetActive(false);
    }

    /// <summary>A text over as many lines as its box holds. Too long, it gets smaller; it is never cut off.</summary>
    private void Own(RectTransform parent, string content, float y, float width, float height, int size, Color color,
        TextAnchor alignment, float x = 0f) {
        if (content.Length == 0) return;

        var text = W.Line(parent, "", x, y, width, height, size, color, alignment);
        if (_font != null) text.font = _font;
        // Readable on any picture
        var shadow = text.gameObject.AddComponent<Shadow>();
        shadow.effectColor = new Color(0f, 0f, 0f, 0.8f);
        shadow.effectDistance = new Vector2(2f, -2f);

        // A word is only broken where it would have to be tiny otherwise
        foreach (var word in content.Split(' ', '\n')) {
            text.text = word;
            while (text.fontSize > size * 0.65f && text.preferredWidth > width) text.fontSize--;
        }

        text.text = content;
        text.horizontalOverflow = HorizontalWrapMode.Wrap;
        while (text.fontSize > 10 && text.preferredHeight > height) text.fontSize--;
    }

    /// <summary>Under the icons, only if there are several copies of the world: a sign and a word.</summary>
    private void Age(RectTransform root, bool newest, float left, float y, float room) {
        WorldIcons.DrawAge(root, newest, left + AgeSize / 2f, y, AgeSize);
        var width = room - 8f - AgeSize - 10f;
        Own(root, newest ? WorldUiTexts.NewestCopy : WorldUiTexts.OlderCopy, y, width, AgeSize * 1.4f, 28,
            newest ? W.Gold : W.Plain, TextAnchor.MiddleLeft, left + AgeSize + 10f + width / 2f);
    }

    /// <summary>
    /// The name of a world at the bottom right, on up to three lines. What is longer ends in dots instead of
    /// getting small: it is the only text of the card. Only a long word makes the letters a little smaller.
    /// </summary>
    private void Title(RectTransform parent, string name, float y, float width, float height) {
        Own(parent, name, y, width, 10000f, TitleSize, W.Plain, TextAnchor.LowerRight);
        if (name.Length == 0) return;

        var text = parent.GetChild(parent.childCount - 1).GetComponent<Text>();
        text.rectTransform.sizeDelta = new Vector2(width, height);
        text.text = "A\nA\nA";
        var room = Mathf.Min(text.preferredHeight, height) + 1f;
        text.text = name;
        for (var length = name.Length - 1; length > 0 && text.preferredHeight > room; length--) {
            if (!char.IsHighSurrogate(name[length - 1])) text.text = name.Substring(0, length).TrimEnd() + "...";
        }
    }

    private static void Still(UnityEngine.Component root) {
        foreach (var graphic in root.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
    }

    /// <summary>The same card without anything of the game: a thin frame, golden while selected.</summary>
    private SlotView Plain(Transform parent, SlotInfo info, float width, float height) {
        var root = W.Empty(parent, "SSMP_Slot", 0f, 0f, width, height);
        var card = W.Box(root, "Card", 0f, 0f, width, height, new Color(0f, 0f, 0f, 0.45f));
        W.Frame(card, info.Taken ? W.Disabled : W.Edge);
        var selected = W.Empty(root, "Selected", 0f, 0f, width, height);
        W.Frame(selected, W.Gold, 3f);
        Texts(root, info, width, height, true);
        Still(root);
        return new SlotView(root, info, false) { StillHighlight = selected.gameObject };
    }

    /// <summary>What the game's slot consists of, with the places of its parts, to look at from tools.</summary>
    public string Describe() {
        if (_found == null) return "no slot of the game";

        var text = new StringBuilder($"used={_source != null} {Source}\n");
        Add(_found, 0);
        return text.ToString();

        void Add(Transform at, int depth) {
            var centre = at is RectTransform rect
                ? _found.InverseTransformPoint(rect.TransformPoint(rect.rect.center))
                : _found.InverseTransformPoint(at.position);
            var size = at is RectTransform sized ? sized.rect.size : Vector2.zero;
            text.Append(' ', depth * 2).Append(at.name)
                .Append(at.gameObject.activeSelf ? "" : " (off)")
                .Append(_skipped.Contains(at) ? " SKIPPED" : _wanted.Contains(at) ? " WANTED" : "")
                .Append($" at {centre.x:0},{centre.y:0} size {size.x:0}x{size.y:0} [")
                .Append(string.Join(",", at.GetComponents<UnityEngine.Component>().Where(c => c != null && c is not Transform)
                    .Select(c => c is Text t ? $"Text {t.fontSize} {t.alignment}" : c.GetType().Name)))
                .Append("]\n");
            if (_skipped.Contains(at)) return;

            foreach (Transform child in at) Add(child, depth + 1);
        }
    }
}

/// <summary>One slot on the page.</summary>
internal class SlotView(RectTransform root, SlotInfo info, bool gameLook) {
    private static readonly int Show = Animator.StringToHash("show");
    private static readonly int Hide = Animator.StringToHash("hide");

    private bool _selected;
    private bool _drawn;

    public RectTransform Root { get; } = root;
    public List<Animator> Fleurs { get; } = [];
    public Animator? Highlight { get; set; }
    /// <summary>A highlight without an animation.</summary>
    public GameObject? StillHighlight { get; set; }

    public bool Shows(PageRow row) => Root != null && info.Equals(row.Slot);

    public void Place(float x, float y, bool selected) {
        Root.anchoredPosition = new Vector2(x, y);
        var again = !_drawn || !Root.gameObject.activeSelf;
        if (!Root.gameObject.activeSelf) Root.gameObject.SetActive(true);
        // Being switched off puts an animation back to its start
        if (again) {
            foreach (var fleur in Fleurs) Trigger(fleur, true);
        }

        if (StillHighlight != null) StillHighlight.SetActive(selected);
        if (Highlight != null && (again ? selected : selected != _selected)) Trigger(Highlight, selected);
        _drawn = true;
        _selected = selected;
    }

    private static void Trigger(Animator animator, bool show) {
        if (animator == null || !animator.isActiveAndEnabled) return;

        animator.ResetTrigger(show ? Hide : Show);
        animator.SetTrigger(show ? Show : Hide);
    }

    /// <summary>
    /// Write down where the slot, its pictures and its texts are, in the units of the canvas from the middle of the
    /// slot. Texts as they are drawn, not their boxes.
    /// </summary>
    /// <returns>How many texts leave the slot.</returns>
    public int Measure(StringBuilder text) {
        var card = Root.rect;
        var at = Root.anchoredPosition;
        text.Append($" look={(gameLook ? "game" : "plain")} at {at.x:0},{at.y:0} size {card.width:0}x{card.height:0}\n");
        foreach (var image in Root.GetComponentsInChildren<Image>(false)) {
            if (!image.enabled || image.color.a <= 0f) continue;

            var box = image.rectTransform.rect;
            text.Append($"  image {image.name} {Place(image, box.min, box.max, out _)}\n");
        }

        var outside = 0;
        foreach (var label in Root.GetComponentsInChildren<Text>(false)) {
            if (label.text.Length == 0) continue;

            var verts = label.cachedTextGenerator.verts;
            var where = "not drawn yet";
            var inside = true;
            if (verts.Count > 0) {
                Vector2 min = verts[0].position, max = min;
                foreach (var vert in verts) {
                    min = Vector2.Min(min, vert.position);
                    max = Vector2.Max(max, vert.position);
                }

                where = Place(label, min / label.pixelsPerUnit, max / label.pixelsPerUnit, out inside);
            }

            if (!inside) outside++;
            text.Append($"  text \"{label.text.Replace("\n", " / ")}\" font={label.fontSize} {where}{(inside ? "" : " OUTSIDE")}{(label.text.EndsWith("...") ? " SHORTENED" : "")}\n");
        }

        return outside;

        string Place(Graphic part, Vector2 min, Vector2 max, out bool within) {
            Vector2 low = Root.InverseTransformPoint(part.transform.TransformPoint(min));
            Vector2 high = Root.InverseTransformPoint(part.transform.TransformPoint(max));
            within = low.x >= card.xMin - 1f && high.x <= card.xMax + 1f && low.y >= card.yMin - 1f &&
                     high.y <= card.yMax + 1f;
            var middle = (low + high) / 2f;
            return $"at {middle.x:0},{middle.y:0} size {high.x - low.x:0}x{high.y - low.y:0}";
        }
    }

    public void Destroy() {
        if (Root != null) Object.Destroy(Root.gameObject);
    }
}
