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
    /// <summary>Left, where the game has the health, if <see cref="Stats"/> is null.</summary>
    public string People { get; init; } = "";
    /// <summary>Left below it, standing out.</summary>
    public string Tag { get; init; } = "";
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
    /// <summary>The size of the original on our canvas, and the distance to the next one.</summary>
    private readonly Vector3 _scale = Vector3.one;
    private readonly float _pitch;

    public SlotLook(GameMenuLook? look) {
        _look = look;
        try {
            var ui = global::UIManager.instance;
            var slot = ui != null ? ui.slotOne : null;
            _found = slot != null ? slot.transform : null;
            if (slot == null || slot.transform is not RectTransform rect || slot.locationText == null ||
                slot.background == null || rect.rect.width < 100f || rect.rect.height < 20f) {
                Log(false, slot == null ? "no slot" : "unexpected slot");
                return;
            }

            var canvas = rect.GetComponentInParent<Canvas>(true);
            var root = canvas != null ? canvas.rootCanvas.transform.lossyScale : Vector3.one;
            _scale = new Vector3(Ratio(rect.lossyScale.x, root.x), Ratio(rect.lossyScale.y, root.y), 1f);
            var next = ui!.slotTwo;
            _pitch = next != null && Mathf.Abs(root.y) > 0.00001f
                ? Mathf.Abs(next.transform.position.y - rect.position.y) / Mathf.Abs(root.y)
                : 0f;
            if (_pitch < 20f) _pitch = rect.rect.height * Mathf.Abs(_scale.y);

            foreach (var part in Parts(slot)) Want(part, rect);
            foreach (var part in new UnityEngine.Component?[] {
                         slot.clearSaveButton, slot.clearSavePrompt, slot.clearSaveConfirmPrompt,
                         slot.restoreSaveButton, slot.saveCorruptedText, slot.saveIncompatibleText, slot.loadingText,
                         slot.defeatedText, slot.defeatedBackground, slot.brokenSteelOrb, slot.slotNumberText,
                         slot.completionText, slot.saveSlotCompletionIcons, slot.blackThreadInfectedGroup,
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
        yield return slot.locationText;
        yield return slot.playTimeText;
        yield return slot.newGameText;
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
        slot.sizeDelta = _sourceRect!.rect.size;

        // As large as in the game, unless four of them or the actions beside them need the room
        var wide = _sourceRect.rect.width;
        var picture = source.background.rectTransform.rect.width;
        if (picture > wide * 0.4f && picture < wide) wide = picture;
        var fit = Mathf.Min(height / _pitch, width / (wide * Mathf.Abs(_scale.x)), 1.15f);
        slot.localScale = new Vector3(_scale.x * fit, _scale.y * fit, 1f);
        slot.anchoredPosition = Vector2.zero;

        var view = new SlotView(root, info);
        view.Fleurs.AddRange((source.frameFluers ?? []).Select(f => Find<Animator>(f, copies)).OfType<Animator>());
        view.Highlight = Find<Animator>(source.highlight, copies);
        if (view.Highlight == null && Find<Image>(source.highlightImage, copies) is { } still) {
            view.StillHighlight = still.gameObject;
        }

        var background = Find<Image>(source.background, copies)!;
        var location = Find<Text>(source.locationText, copies)!;
        var time = Find<Text>(source.playTimeText, copies);
        // The room of a text in the units of the slot: half of it, the other half has the health and names
        var half = width * 0.47f / Mathf.Abs(slot.localScale.x);

        if (info.Empty) {
            background.gameObject.SetActive(false);
            foreach (var part in new UnityEngine.Component?[] {
                         source.healthSlots, source.silkBar, source.rosaryText, source.shardText, source.locationText,
                         source.playTimeText, source.activeSaveSlot
                     }) {
                Hide(part, copies);
            }

            Hide(source.rosaryGroup != null ? source.rosaryGroup.transform : null, copies);
            Hide(source.shardGroup != null ? source.shardGroup.transform : null, copies);
            var label = source.newGameText != null && copies.TryGetValue(source.newGameText.transform, out var empty)
                ? empty.GetComponentInChildren<Text>(true)
                : null;
            if (label != null) Write(label, info.Name, half * 2f, W.Plain);
            else Own(root, info.Name, 0f, 0f, width, 40, W.Plain, TextAnchor.MiddleCenter);
            root.gameObject.SetActive(true);
            return view;
        }

        Hide(source.newGameText, copies);
        var sprite = Picture(source.saveSlots, info.Picture);
        background.sprite = sprite;
        background.enabled = sprite != null;
        if (info.Taken) background.color *= new Color(0.45f, 0.45f, 0.45f, 1f);

        Write(location, info.Name, half, info.Taken ? W.Faint : location.color);
        if (time != null) Write(time, info.Line, half, info.Taken ? W.Warning : time.color);
        else Own(root, info.Line, width * 0.25f, -height * 0.2f, width * 0.45f, 28, info.Taken ? W.Warning : W.Plain,
            TextAnchor.MiddleRight);

        var health = source.healthSlots;
        if (info.Stats is { } stats) {
            if (health != null) Health(health, stats, copies);
            if (source.silkBar != null) Silk(source.silkBar, stats, copies);
            Money(source.rosaryGroup, source.rosaryText, stats.Rosaries, copies);
            Money(source.shardGroup, source.shardText, stats.Shards, copies);
        } else {
            Hide(health, copies);
            Hide(source.silkBar, copies);
            Money(source.rosaryGroup, source.rosaryText, null, copies);
            Money(source.shardGroup, source.shardText, null, copies);
        }

        root.gameObject.SetActive(true);

        // Where the health begins in the game, the names and the state do too
        var left = -width / 2f + 60f;
        if (health != null) {
            var corner = root.InverseTransformPoint(copies[health.transform].TransformPoint(
                ((RectTransform) health.transform).rect.min)).x;
            if (corner > -width / 2f && corner < -width / 5f) left = corner;
        }

        var room = -left - 20f;
        var both = info.People.Length > 0 && info.Tag.Length > 0;
        // With the health shown, the state goes under the name instead: it has its own line there
        if (info.People.Length > 0) Own(root, info.People, left + room / 2f, both ? 20f : 0f, room, 30, W.Plain);
        if (info.Tag.Length > 0) Own(root, info.Tag, left + room / 2f, both ? -22f : 0f, room, 28, W.Warning);
        Still(root);
        return view;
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

            Copy(child, rect, copies);
        }

        return rect;
    }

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

    private static void Write(Text text, string content, float width, Color color) {
        text.text = content;
        text.color = color;
        text.resizeTextForBestFit = false;
        text.horizontalOverflow = HorizontalWrapMode.Overflow;
        text.verticalOverflow = VerticalWrapMode.Overflow;
        WorldScreen.Shrink(text, width);
    }

    private void Own(RectTransform parent, string content, float x, float y, float width, int size, Color color,
        TextAnchor alignment = TextAnchor.MiddleLeft) =>
        WorldScreen.Label(parent, content, x, y, width, 44f, size, color, _look?.EntryFont, alignment);

    private static void Still(UnityEngine.Component root) {
        foreach (var graphic in root.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
    }

    private SlotView Plain(Transform parent, SlotInfo info, float width, float height) {
        var root = W.Empty(parent, "SSMP_Slot", 0f, 0f, width, height);
        var line = info.Taken ? W.Disabled : W.Edge;
        W.Box(root, "Top", 0f, height / 2f - 6f, width * 0.8f, 2f, line);
        W.Box(root, "Bottom", 0f, -height / 2f + 6f, width * 0.8f, 2f, line);
        if (info.Empty) {
            Own(root, info.Name, 0f, 0f, width - 40f, 40, W.Plain, TextAnchor.MiddleCenter);
        } else {
            var half = width / 2f - 40f;
            var people = info.Stats is { } stats
                ? $"Health {stats.Health}   Silk {stats.Silk}" + (stats.Rosaries is { } money ? $"   Rosaries {money}" : "")
                : info.People;
            Own(root, info.Name, width / 4f, 24f, half, 38, info.Taken ? W.Faint : W.Plain, TextAnchor.MiddleRight);
            Own(root, info.Line, width / 4f, -26f, half, 28, info.Taken ? W.Warning : W.Faint,
                TextAnchor.MiddleRight);
            Own(root, people, -width / 4f, info.Tag.Length > 0 ? 20f : 0f, half, 30, W.Plain);
            Own(root, info.Tag, -width / 4f, people.Length > 0 ? -22f : 0f, half, 28, W.Warning);
        }

        Still(root);
        return new SlotView(root, info);
    }

    /// <summary>What the game's slot consists of, with the places of its parts, to look at from tools.</summary>
    public string Describe() {
        if (_found == null) return "no slot of the game";

        var text = new StringBuilder($"used={_source != null} scale={_scale} pitch={_pitch:0}\n");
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
internal class SlotView(RectTransform root, SlotInfo info) {
    private static readonly int Show = Animator.StringToHash("show");
    private static readonly int Hide = Animator.StringToHash("hide");

    private bool _selected;
    private bool _drawn;

    public RectTransform Root { get; } = root;
    public List<Animator> Fleurs { get; } = [];
    public Animator? Highlight { get; set; }
    /// <summary>A highlight without an animation.</summary>
    public GameObject? StillHighlight { get; set; }

    /// <summary>Whether the slot itself shows that it is selected.</summary>
    public bool HasHighlight => Highlight != null || StillHighlight != null;

    public bool Shows(PageRow row) => Root != null && info.Equals(row.Slot);

    public void Place(float y, bool selected) {
        Root.anchoredPosition = new Vector2(0f, y);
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

    public void Destroy() {
        if (Root != null) Object.Destroy(Root.gameObject);
    }
}
