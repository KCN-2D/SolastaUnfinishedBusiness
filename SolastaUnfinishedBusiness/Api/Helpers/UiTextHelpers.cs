using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using I2.Loc;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.Api.Helpers;

internal static class UiTextHelpers
{
    private static Image _characterModelProgress;
    private static Image _characterModelInputBlocker;
    private static TMP_Text _characterModelLabel;
    private static TextAlignmentOptions _characterModelLabelAlignment;

    internal static void RefreshCharacterModelStatus(MessageModal modal, string content, int progress)
    {
        var refreshInput = !_characterModelInputBlocker || _characterModelInputBlocker.transform.parent != modal.transform ||
                           !_characterModelInputBlocker.gameObject.activeInHierarchy;
        if (!_characterModelInputBlocker || _characterModelInputBlocker.transform.parent != modal.transform)
        {
            var blocker = new GameObject("UB_CharacterModelInputBlocker", typeof(RectTransform), typeof(Image));
            blocker.transform.SetParent(modal.transform, false);
            blocker.transform.SetAsFirstSibling();
            var area = (RectTransform)blocker.transform;
            area.anchorMin = Vector2.zero;
            area.anchorMax = Vector2.one;
            area.offsetMin = area.offsetMax = Vector2.zero;
            _characterModelInputBlocker = blocker.GetComponent<Image>();
            _characterModelInputBlocker.color = new Color(0, 0, 0, 0.45f);
            _characterModelInputBlocker.raycastTarget = true;
        }
        _characterModelInputBlocker.gameObject.SetActive(true);
        modal.contentLabel.Text = content;
        var label = modal.contentLabel.TMP_Text;
        if (!_characterModelLabel)
        {
            _characterModelLabel = label;
            _characterModelLabelAlignment = label.alignment;
        }
        label.alignment = TextAlignmentOptions.Center;
        var rect = label.rectTransform;
        var height = label.GetPreferredValues().y + rect.offsetMin.y - rect.offsetMax.y + (progress >= 0 ? 14 : 0);
        var background = modal.contentBackground;
        background.sizeDelta = new Vector2(background.sizeDelta.x, height);
        modal.panel.RectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
            1 + height - background.offsetMax.y);
        if (!_characterModelProgress || _characterModelProgress.transform.parent != background)
        {
            var bar = new GameObject("UB_CharacterModelProgress", typeof(RectTransform), typeof(Image));
            bar.transform.SetParent(background, false);
            var barRect = (RectTransform)bar.transform;
            barRect.anchorMin = Vector2.zero;
            barRect.anchorMax = Vector2.right;
            barRect.pivot = Vector2.zero;
            barRect.offsetMin = new Vector2(20, 8);
            barRect.offsetMax = new Vector2(-20, 13);
            _characterModelProgress = bar.GetComponent<Image>();
            _characterModelProgress.color = new Color(0.95f, 0.65f, 0.4f, 1);
            _characterModelProgress.raycastTarget = false;
        }
        _characterModelProgress.gameObject.SetActive(progress >= 0);
        _characterModelProgress.rectTransform.localScale = new Vector3(Mathf.Max(0, progress) / 100f, 1, 1);
        if (refreshInput) Canvas.ForceUpdateCanvases();
    }

    internal static void HideCharacterModelProgress()
    {
        if (_characterModelProgress) _characterModelProgress.gameObject.SetActive(false);
        if (_characterModelInputBlocker) _characterModelInputBlocker.gameObject.SetActive(false);
    }

    internal static void ReleaseCharacterModelStatus(MessageModal modal)
    {
        if (_characterModelLabel && _characterModelLabel == modal.contentLabel.TMP_Text)
            _characterModelLabel.alignment = _characterModelLabelAlignment;
        _characterModelLabel = null;
        HideCharacterModelProgress();
    }

    private const int CardFitSearchIterations = 8;
    private const string SideLabelProxyName = "UB_VerticalSideLabelProxy";
    private const float CjkTwoLineSpacing = -6f;
    private const int DeferredSpellBoxFitFrames = 2;
    private const int DeferredActionItemCaptionFitFrames = 2;
    private const int DeferredSingleLineFitFrames = 2;
    private const float PreferredSizeTolerance = 0.5f;
    private const float TitleMinFontScale = 0.72f;
    private const float TitleAbsoluteMinFontSize = 8f;
    private const float ActionCaptionMinFontScale = 0.58f;
    private const float ActionCaptionAbsoluteMinFontSize = 7f;
    private const float TagMinFontScale = 0.65f;
    private const float TagAbsoluteMinFontSize = 7f;
    private const float SideLabelMinFontScale = 0.52f;
    private const float SideLabelAbsoluteMinFontSize = 6f;
    private const float CjkSideLabelLineSpacing = -10f;
    private const float StatTitleMinFontScale = 0.62f;
    private const float StatTitleAbsoluteMinFontSize = 7f;
    private const float StatValueMinFontScale = 0.72f;
    private const float StatValueAbsoluteMinFontSize = 8f;
    private const int MaxSpellLevel = 9;
    private static Dictionary<string, string> _spellSortTitles;

    internal static void ConfigureCharacterSelectionScroll(ScrollRect scroll)
    {
        if (!scroll)
        {
            return;
        }

        var viewport = scroll.viewport ? scroll.viewport : scroll.transform as RectTransform;
        if (!viewport)
        {
            return;
        }

        // ScrollRect sensitivity uses local UI units, so the visible axis gives a
        // consistent wheel step across horizontal cards and vertical descriptions.
        var length = scroll.horizontal && !scroll.vertical ? viewport.rect.width : viewport.rect.height;
        scroll.scrollSensitivity = Mathf.Clamp(length * 0.10f, 36f, 96f);
    }

    internal static void SortSpellDefinitions(List<SpellDefinition> spells, IComparer<SpellDefinition> comparer)
    {
        // Keep each native comparer and release translations at the end of this sort.
        var previousTitles = _spellSortTitles;
        _spellSortTitles = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            spells.Sort(comparer);
        }
        finally
        {
            _spellSortTitles = previousTitles;
        }
    }

    internal static string LocalizeSpellSortTitle(string key, bool forceCaps, GameObject parent, string language)
    {
        if (_spellSortTitles == null || key == null || forceCaps || parent || language != null)
        {
            return Gui.Localize(key, forceCaps, parent, language);
        }

        if (!_spellSortTitles.TryGetValue(key, out var title))
        {
            title = Gui.Localize(key);
            _spellSortTitles.Add(key, title);
        }

        return title;
    }

    private static readonly (string Roman, int Level)[] SpellLevelTokens =
    [
        ("VIII", 8),
        ("VII", 7),
        ("VI", 6),
        ("IX", 9),
        ("IV", 4),
        ("III", 3),
        ("II", 2),
        ("V", 5),
        ("I", 1)
    ];

    private static readonly string[] SpellLevelTitleLabels = new string[MaxSpellLevel + 1];
    private static readonly string[] SpellLevelBodyLabels = new string[MaxSpellLevel + 1];
    private static readonly string[] VerticalLineGlyphCandidates = ["\uFE31", "\uFE32", "\uFF5C"];
    private static readonly string[] VerticalEnDashGlyphCandidates = ["\uFE32", "\uFE31", "\uFF5C"];
    private static readonly Dictionary<int, Dictionary<string, string>> VerticalGlyphCache = [];
    private static readonly Dictionary<string, VerticalGlyphRule> VerticalGlyphRules = new(StringComparer.Ordinal)
    {
        ["\u002D"] = new VerticalGlyphRule(VerticalLineGlyphCandidates, "|"),
        ["\u2010"] = new VerticalGlyphRule(VerticalLineGlyphCandidates, "|"),
        ["\u2011"] = new VerticalGlyphRule(VerticalLineGlyphCandidates, "|"),
        ["\u2012"] = new VerticalGlyphRule(VerticalLineGlyphCandidates, "|"),
        ["\u2013"] = new VerticalGlyphRule(VerticalEnDashGlyphCandidates, "|"),
        ["\u2014"] = new VerticalGlyphRule(VerticalLineGlyphCandidates, "|"),
        ["\u2015"] = new VerticalGlyphRule(VerticalLineGlyphCandidates, "|"),
        ["\u2212"] = new VerticalGlyphRule(VerticalLineGlyphCandidates, "|"),
        ["\u30FC"] = new VerticalGlyphRule(VerticalLineGlyphCandidates, "|"),
        ["\uFF70"] = new VerticalGlyphRule(VerticalLineGlyphCandidates, "|"),
        ["\u3001"] = new VerticalGlyphRule(new[] { "\uFE11" }),
        ["\u3002"] = new VerticalGlyphRule(new[] { "\uFE12" }),
        ["\uFF0C"] = new VerticalGlyphRule(new[] { "\uFE10" }),
        ["\uFF1A"] = new VerticalGlyphRule(new[] { "\uFE13" }),
        ["\uFF1B"] = new VerticalGlyphRule(new[] { "\uFE14" }),
        ["\uFF01"] = new VerticalGlyphRule(new[] { "\uFE15" }),
        ["\uFF1F"] = new VerticalGlyphRule(new[] { "\uFE16" }),
        ["\u0028"] = new VerticalGlyphRule(new[] { "\uFE35" }),
        ["\u0029"] = new VerticalGlyphRule(new[] { "\uFE36" }),
        ["\uFF08"] = new VerticalGlyphRule(new[] { "\uFE35" }),
        ["\uFF09"] = new VerticalGlyphRule(new[] { "\uFE36" }),
        ["\uFF5B"] = new VerticalGlyphRule(new[] { "\uFE37" }),
        ["\uFF5D"] = new VerticalGlyphRule(new[] { "\uFE38" }),
        ["\u3014"] = new VerticalGlyphRule(new[] { "\uFE39" }),
        ["\u3015"] = new VerticalGlyphRule(new[] { "\uFE3A" }),
        ["\u3010"] = new VerticalGlyphRule(new[] { "\uFE3B" }),
        ["\u3011"] = new VerticalGlyphRule(new[] { "\uFE3C" }),
        ["\u300A"] = new VerticalGlyphRule(new[] { "\uFE3D" }),
        ["\u300B"] = new VerticalGlyphRule(new[] { "\uFE3E" }),
        ["\u3008"] = new VerticalGlyphRule(new[] { "\uFE3F" }),
        ["\u3009"] = new VerticalGlyphRule(new[] { "\uFE40" }),
        ["\u300C"] = new VerticalGlyphRule(new[] { "\uFE41" }),
        ["\u300D"] = new VerticalGlyphRule(new[] { "\uFE42" }),
        ["\u300E"] = new VerticalGlyphRule(new[] { "\uFE43" }),
        ["\u300F"] = new VerticalGlyphRule(new[] { "\uFE44" }),
        ["\u3016"] = new VerticalGlyphRule(new[] { "\uFE45" }),
        ["\u3017"] = new VerticalGlyphRule(new[] { "\uFE46" }),
        ["\uFF3B"] = new VerticalGlyphRule(new[] { "\uFE47" }),
        ["\uFF3D"] = new VerticalGlyphRule(new[] { "\uFE48" })
    };

    private static string SpellLevelBodyLanguageCode { get; set; }

    internal static string NormalizeSpellLevelBodyText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        EnsureSpellLevelBodyCache();

        foreach (var (roman, level) in SpellLevelTokens)
        {
            var bodyLabel = SpellLevelBodyLabels[level];

            if (string.IsNullOrEmpty(bodyLabel))
            {
                continue;
            }

            var titleLabel = SpellLevelTitleLabels[level];

            if (!string.IsNullOrEmpty(titleLabel) &&
                !string.Equals(titleLabel, bodyLabel, StringComparison.Ordinal))
            {
                text = text.Replace(titleLabel, bodyLabel);
            }

            if (ContainsWholeAsciiToken(text, roman))
            {
                text = ReplaceWholeAsciiToken(text, roman, bodyLabel);
            }
        }

        return text;
    }

    internal static void FitSingleLine(GuiLabel label, float minFontScale = TitleMinFontScale,
        float absoluteMin = TitleAbsoluteMinFontSize)
    {
        if (!label)
        {
            return;
        }

        FitSingleLine(label.TMP_Text, minFontScale, absoluteMin);
    }

    internal static void FitResourceCounter(GuiLabel label)
    {
        var text = label?.TMP_Text;

        if (!text)
        {
            return;
        }

        // Bind can populate a hidden panel; refit once its native layout becomes active.
        ApplyConstrainedSingleLineFit(text, StatValueMinFontScale, StatValueAbsoluteMinFontSize);
        ScheduleSingleLineFit(text, StatValueMinFontScale, StatValueAbsoluteMinFontSize, false);
    }

    internal static void FitConstrainedSingleLine(GuiLabel label, float minFontScale = TitleMinFontScale,
        float absoluteMin = TitleAbsoluteMinFontSize)
    {
        FitConstrainedSingleLine(label?.TMP_Text, minFontScale, absoluteMin);
    }

    internal static void FitSubclassPreview(ArchetypesPreviewModal modal, bool resetScroll = false)
    {
        if (!modal)
        {
            return;
        }

        var layout = modal.GetComponent<SubclassPreviewLayoutState>() ??
                     modal.gameObject.AddComponent<SubclassPreviewLayoutState>();
        layout.Bind(modal);
        if (resetScroll)
        {
            layout.ResetScroll();
        }
    }

    internal static void RestoreSubclassPreview(ArchetypesPreviewModal modal)
    {
        if (modal)
        {
            modal.GetComponent<SubclassPreviewLayoutState>()?.Release();
        }
    }

    internal static void FitSettingsTabs(SettingsPanel panel)
    {
        if (!panel || !panel.tabTogglesContainer)
        {
            return;
        }

        var layout = panel.GetComponent<SettingsTabsLayoutState>() ??
                     panel.gameObject.AddComponent<SettingsTabsLayoutState>();
        layout.Schedule(panel);
    }

    internal static void FitMultiplayerRoomColumns(JoinGameSubpanel panel)
    {
        if (!panel || !panel.onlineRoomsScrollview || !panel.onlineRoomsTable)
        {
            return;
        }

        var layout = panel.GetComponent<MultiplayerRoomColumnsLayoutState>() ??
                     panel.gameObject.AddComponent<MultiplayerRoomColumnsLayoutState>();
        layout.Schedule(panel);
    }

    internal static void FitSettingItemCaption(SettingItem item)
    {
        if (item is SettingKeyMappingItem keyMapping)
        {
            FitSettingKeyMapping(keyMapping);
            return;
        }

        ScheduleSettingCaption(item, item?.TitleLabel);
    }

    internal static void FitSettingKeyMapping(SettingKeyMappingItem item)
    {
        if (!item || !item.TitleLabel?.TMP_Text || item.bindingBoxes.Length == 0 || !item.orSeparator)
        {
            return;
        }

        var layout = item.GetComponent<SettingKeyMappingLayoutState>() ??
                     item.gameObject.AddComponent<SettingKeyMappingLayoutState>();
        layout.Schedule(item);
    }

    internal static void FitSettingChoiceCaption(SettingRadioChoice choice)
    {
        ScheduleSettingCaption(choice, choice?.titleLabel);

        if (choice && choice.GetComponentInParent<SettingRadioListItem>() is { } owner)
        {
            FitSettingItemCaption(owner);
        }
    }

    private static void ScheduleSettingCaption(GuiBehaviour row, GuiLabel label)
    {
        if (!row || !label || !label.TMP_Text)
        {
            return;
        }

        var layout = row.GetComponent<SettingCaptionLayoutState>() ??
                     row.gameObject.AddComponent<SettingCaptionLayoutState>();
        layout.Schedule(row, label.TMP_Text);
    }

    internal static void FitConstrainedSingleLine(TMP_Text text, float minFontScale = TitleMinFontScale,
        float absoluteMin = TitleAbsoluteMinFontSize)
    {
        if (!text ||
            !text.gameObject.activeInHierarchy)
        {
            return;
        }

        ApplyConstrainedSingleLineFit(text, minFontScale, absoluteMin);

        ScheduleSingleLineFit(text, minFontScale, absoluteMin, false);
    }

    internal static Rect GetWorldRect(RectTransform rectTransform)
    {
        if (!rectTransform)
        {
            return default;
        }

        var corners = new Vector3[4];

        rectTransform.GetWorldCorners(corners);
        var xMin = Mathf.Min(corners[0].x, corners[1].x, corners[2].x, corners[3].x);
        var yMin = Mathf.Min(corners[0].y, corners[1].y, corners[2].y, corners[3].y);
        var xMax = Mathf.Max(corners[0].x, corners[1].x, corners[2].x, corners[3].x);
        var yMax = Mathf.Max(corners[0].y, corners[1].y, corners[2].y, corners[3].y);

        return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
    }

    internal static Rect GetWorldTextBounds(TMP_Text text)
    {
        if (!text)
        {
            return default;
        }

        text.ForceMeshUpdate();

        var bounds = text.textBounds;
        var min = bounds.min;
        var max = bounds.max;
        var bottomLeft = text.transform.TransformPoint(min.x, min.y, 0);
        var topLeft = text.transform.TransformPoint(min.x, max.y, 0);
        var bottomRight = text.transform.TransformPoint(max.x, min.y, 0);
        var topRight = text.transform.TransformPoint(max.x, max.y, 0);
        var xMin = Mathf.Min(bottomLeft.x, topLeft.x, bottomRight.x, topRight.x);
        var xMax = Mathf.Max(bottomLeft.x, topLeft.x, bottomRight.x, topRight.x);
        var yMin = Mathf.Min(bottomLeft.y, topLeft.y, bottomRight.y, topRight.y);
        var yMax = Mathf.Max(bottomLeft.y, topLeft.y, bottomRight.y, topRight.y);

        return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
    }

    internal static void FitSideLabel(GuiLabel label)
    {
        if (!label)
        {
            return;
        }

        FitSideLabel(label.TMP_Text);
    }

    internal static void FitCardTitle(GuiLabel label, float minFontScale = TitleMinFontScale,
        float absoluteMin = TitleAbsoluteMinFontSize, int maxVisibleLines = 2)
    {
        if (!label)
        {
            return;
        }

        FitCardTitle(label.TMP_Text, minFontScale, absoluteMin, maxVisibleLines);
    }

    internal static void FitSingleLine(TMP_Text text, float minFontScale = TitleMinFontScale,
        float absoluteMin = TitleAbsoluteMinFontSize)
    {
        if (!text)
        {
            return;
        }

        ApplySingleLineFit(text, minFontScale, absoluteMin);
        ScheduleSingleLineFit(text, minFontScale, absoluteMin, true);
    }

    private static void ApplySingleLineFit(TMP_Text text, float minFontScale, float absoluteMin)
    {
        if (!text)
        {
            return;
        }

        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();

        state.Capture(text);

        if (!TryGetFontSizeBounds(text, state, minFontScale, absoluteMin, out var maxFontSize, out var minFontSize))
        {
            return;
        }

        // Native TMP preferred-height autosizing can leave fallback-font submeshes uninitialized.
        // Measure explicitly and keep the chosen size fixed, as the card-title fitter does.
        var fontSize = TryGetTextContentSize(text, out var availableSize)
            ? Mathf.Clamp(GetSingleLineFontSize(text, availableSize, maxFontSize), minFontSize, maxFontSize)
            : maxFontSize;

        ApplyCardTextFit(text, 1, false, fontSize, state);
    }

    private static void ScheduleSingleLineFit(
        TMP_Text text,
        float minFontScale,
        float absoluteMin,
        bool constrainHeight)
    {
        var deferredFit = text.GetComponent<DeferredSingleLineFit>() ??
                          text.gameObject.AddComponent<DeferredSingleLineFit>();

        deferredFit.Schedule(text, minFontScale, absoluteMin, constrainHeight);
    }

    private static void FitSideLabel(TMP_Text text)
    {
        if (!text)
        {
            return;
        }

        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();

        state.Capture(text);

        var sourceText = state.GetSideLabelSourceText(text.text);
        var useVerticalCjk = ShouldUseCjkSideLabel(sourceText);

        if (!useVerticalCjk)
        {
            RestoreSideLabelText(text, state, sourceText);
            FitSingleLine(text);
            return;
        }

        var formattedText = BuildVerticalText(sourceText, text.font, out var textElementCount);

        if (!TryGetFontSizeBounds(
                text,
                state,
                SideLabelMinFontScale,
                SideLabelAbsoluteMinFontSize,
                out var maxFontSize,
                out var minFontSize))
        {
            RestoreSideLabelText(text, state, sourceText);
            FitSingleLine(text);
            return;
        }

        if (!TryGetTextContentSize(text, out var sourceSize))
        {
            RestoreSideLabelText(text, state, sourceText);
            FitSingleLine(text);
            return;
        }

        var availableSize = GetEffectiveSideLabelSize(text, sourceSize);
        var proxy = state.GetOrCreateSideLabelProxy(text);

        if (!proxy)
        {
            RestoreSideLabelText(text, state, sourceText);
            FitSingleLine(text);
            return;
        }

        PrepareSideLabelProxy(
            text,
            proxy,
            formattedText,
            Math.Max(1, textElementCount),
            maxFontSize,
            minFontSize,
            availableSize);

        if (!DoesSideLabelFit(proxy, availableSize, minFontSize, textElementCount, out _))
        {
            RestoreSideLabelText(text, state, sourceText);
            FitSingleLine(text);
            return;
        }

        text.enabled = false;
        proxy.enabled = true;
        proxy.gameObject.SetActive(true);
        proxy.SetLayoutDirty();
        proxy.SetVerticesDirty();
        state.RememberSideLabelText(sourceText, sourceText);
    }

    internal static void FitCardTitle(TMP_Text text, float minFontScale = TitleMinFontScale,
        float absoluteMin = TitleAbsoluteMinFontSize, int maxVisibleLines = 2)
    {
        if (!text)
        {
            return;
        }

        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();

        state.Capture(text);

        if (!TryGetFontSizeBounds(text, state, minFontScale, absoluteMin, out var maxFontSize, out var minFontSize))
        {
            return;
        }

        if (!TryGetTextContentSize(text, out var availableSize))
        {
            ApplyCardTextFit(text, 1, false, maxFontSize, state);
            return;
        }

        var useCjkCompactSpacing = ShouldUseCjkCompactLineSpacing(text);
        maxVisibleLines = Math.Max(1, maxVisibleLines);
        var fitKind = maxVisibleLines == 2 ? nameof(FitCardTitle) : $"{nameof(FitCardTitle)}:{maxVisibleLines}";

        if (state.HasFitSignature(
                fitKind,
                text,
                availableSize,
                minFontScale,
                absoluteMin,
                useCjkCompactSpacing))
        {
            return;
        }

        var singleLineFontSize = GetSingleLineFontSize(text, availableSize, maxFontSize);

        if (singleLineFontSize >= minFontSize)
        {
            ApplyCardTextFit(text, 1, false, Mathf.Min(maxFontSize, singleLineFontSize), state);
            state.RememberFitSignature(
                fitKind,
                text,
                availableSize,
                minFontScale,
                absoluteMin,
                useCjkCompactSpacing);
            return;
        }

        ApplyCardTextFit(text, maxVisibleLines, true,
            GetWrappedFontSize(text, availableSize, maxFontSize, minFontSize, maxVisibleLines, state), state);
        state.RememberFitSignature(
            fitKind,
            text,
            availableSize,
            minFontScale,
            absoluteMin,
            useCjkCompactSpacing);
    }

    private static float GetSelectionPreviewTitleHeight(GuiLabel label, float width)
    {
        var text = label.TMP_Text;
        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
        state.Capture(text);
        var preview = text.GetComponent<SelectionPreviewTitleState>() ?? text.gameObject.AddComponent<SelectionPreviewTitleState>();
        preview.Capture(text);
        var preferredFontSize = Mathf.Max(18f, state.OriginalFontSizeMax);
        var size = MeasureTitleGlyphs(text, preferredFontSize, true, Mathf.Max(1f, width - 4f), state, out _);
        return Mathf.Max(44f, Mathf.Ceil(size.y) + 12f);
    }

    private static void FitSelectionPreviewTitle(GuiLabel label, float width, float height, float maximumImageHeight)
    {
        var text = label.TMP_Text;
        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
        state.Capture(text);
        var preview = text.GetComponent<SelectionPreviewTitleState>() ?? text.gameObject.AddComponent<SelectionPreviewTitleState>();
        preview.Capture(text);
        var preferredFontSize = Mathf.Max(18f, state.OriginalFontSizeMax);
        var rect = text.rectTransform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 1f);
        var slot = label.GetComponentInParent<BaseSelectionSlot>();
        var parent = rect.parent as RectTransform;
        if (slot && parent)
        {
            // Native disk cards can put the label and medallion in different
            // containers. Position the title from the actual image bottom rather
            // than assuming the label parent's lower anchor is the image edge.
            var image = slot.SlotImage.rectTransform;
            var card = slot.GetComponent<RectTransform>();
            if (TryGetDescendantLocalMatrix(image, card, out var imageToCard) &&
                TryGetDescendantLocalMatrix(parent, card, out var parentToCard) &&
                Mathf.Abs(parentToCard.determinant) > 0.0001f)
            {
                var center = imageToCard.MultiplyPoint3x4(image.rect.center);
                // The native Show animation starts with a zero-scale main panel.
                // Exclude that shared ancestor from both coordinate conversions.
                // Reserve the maximum focus extent to keep the name baseline stable.
                var bottom = parentToCard.inverse.MultiplyPoint3x4(
                    new Vector3(center.x, center.y - maximumImageHeight * 0.5f));
                rect.anchoredPosition = new Vector2(bottom.x - parent.rect.center.x, bottom.y - parent.rect.yMin - 5f);
            }
        }
        rect.sizeDelta = new Vector2(width, height);
        // These preview cards reserve the complete localized title height. Keep the
        // native typeface at a readable size rather than shrinking names to one line.
        ApplyCardTextFit(text, int.MaxValue, true, preferredFontSize, state);
        text.fontSizeMax = preferredFontSize;
    }

    private static void RestoreSelectionPreviewTitle(GuiLabel label)
    {
        label?.TMP_Text.GetComponent<SelectionPreviewTitleState>()?.Restore();
    }

    internal static bool TryGetDescendantLocalMatrix(Transform descendant, Transform ancestor, out Matrix4x4 matrix)
    {
        matrix = Matrix4x4.identity;
        for (var current = descendant; current; current = current.parent)
        {
            if (current == ancestor)
            {
                return true;
            }
            matrix = Matrix4x4.TRS(current.localPosition, current.localRotation, current.localScale) * matrix;
        }
        return false;
    }

    internal static bool TryGetDescendantLocalBounds(RectTransform descendant, Transform ancestor, out Rect bounds)
    {
        bounds = default;
        if (!TryGetDescendantLocalMatrix(descendant, ancestor, out var matrix))
        {
            return false;
        }
        var rect = descendant.rect;
        var min = Vector2.positiveInfinity;
        var max = Vector2.negativeInfinity;
        for (var corner = 0; corner < 4; corner++)
        {
            var point = (Vector2)matrix.MultiplyPoint3x4(new Vector3(
                (corner & 1) == 0 ? rect.xMin : rect.xMax, (corner & 2) == 0 ? rect.yMin : rect.yMax));
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
        bounds = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        return true;
    }

    internal static T FindAncestorComponent<T>(Component owner) where T : Component
    {
        for (var ancestor = owner ? owner.transform : null; ancestor; ancestor = ancestor.parent)
        {
            if (ancestor.GetComponent<T>() is { } component)
            {
                return component;
            }
        }

        return null;
    }

    internal static void FitCharacterEditionButton(GuiButtonSetup setup)
    {
        if (!setup || !setup.basicLabel?.TMP_Text || !setup.horizontalLayout ||
            FindAncestorComponent<GuiPanel>(setup) is not CharacterEditionScreen)
        {
            return;
        }

        var text = setup.basicLabel.TMP_Text;
        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
        state.Capture(text);
        var size = MeasureTitleGlyphs(text, state.OriginalFontSizeMax, false, 0f, state, out _);
        var rect = setup.transform as RectTransform;
        var captionWidth = Mathf.Ceil(size.x + 8f);
        var captionElement = text.GetComponent<LayoutElement>() ?? text.gameObject.AddComponent<LayoutElement>();
        captionElement.minWidth = captionWidth;
        var width = Mathf.Max(setup.basicWidth, captionWidth + setup.horizontalLayout.padding.horizontal);
        rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        if (setup.GetComponent<LayoutElement>() is { } element)
        {
            element.minWidth = width;
        }

        // Native control-scheme changes restore basicWidth after applying the label style.
        // Rebuild the same layout after reserving the localized caption's full width.
        LayoutRebuilder.ForceRebuildLayoutImmediate(rect);
        FitCardTitle(text, 0.9f, 12f, 1);
    }

    internal static void FitButtonCaption(Button button, TMP_Text text)
    {
        if (!button || !text)
        {
            return;
        }

        text.enableWordWrapping = false;
        text.maxVisibleLines = 1;
        text.autoSizeTextContainer = false;

        // Let native fitters size dynamic frames from their caption. Fixed frames
        // instead share their existing space between the caption and input hints.
        if (text.transform.parent == button.transform &&
            button.GetComponent<HorizontalLayoutGroup>() is { } group)
        {
            var element = text.GetComponent<LayoutElement>() ?? text.gameObject.AddComponent<LayoutElement>();
            if (button.GetComponent<ContentSizeFitter>() is { enabled: true } buttonFitter &&
                buttonFitter.horizontalFit != ContentSizeFitter.FitMode.Unconstrained &&
                (Gui.GamepadActive || button.GetComponent<GuiButtonSetup>() is not { basicWidth: > 0f }))
            {
                // Gamepad frames are sized by their native fitter. Excluding the caption
                // makes the frame collapse to the input-hint padding alone. Keep its
                // natural one-line width in both the minimum and preferred layout size.
                element.ignoreLayout = false;
                var width = Mathf.Ceil(text.GetPreferredValues(text.text, float.PositiveInfinity,
                    float.PositiveInfinity).x + 4f);
                element.minWidth = width;
                element.preferredWidth = width;
                LayoutRebuilder.MarkLayoutForRebuild(button.transform as RectTransform);
                return;
            }

            var left = 0f;
            var right = 0f;
            var afterCaption = false;
            foreach (Transform sibling in button.transform)
            {
                if (sibling == text.transform)
                {
                    afterCaption = true;
                    continue;
                }

                if (!sibling.gameObject.activeSelf || sibling is not RectTransform siblingRect ||
                    sibling.GetComponent<LayoutElement>() is { ignoreLayout: true })
                {
                    continue;
                }

                var width = Mathf.Max(siblingRect.rect.width, LayoutUtility.GetPreferredWidth(siblingRect));
                if (afterCaption)
                {
                    right += width + group.spacing;
                }
                else
                {
                    left += width + group.spacing;
                }
            }

            if (text.GetComponent<ContentSizeFitter>() is { } fitter)
            {
                fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            }

            element.ignoreLayout = true;
            element.minWidth = element.preferredWidth = -1f;
            var rect = text.rectTransform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(left + 2f, 0f);
            rect.offsetMax = new Vector2(-right - 2f, 0f);
        }

        // Keep the native 14-point caption whenever it fits. A small horizontal fit
        // can accommodate longer translations without reducing it to a HUD stat size.
        FitConstrainedSingleLine(text, 0.85f, 12f);
    }

    internal static void FitItemMenuButtons(ItemMenuModal modal)
    {
        if (!modal)
        {
            return;
        }

        foreach (var button in modal.registeredButtons.Where(button => button && button.titleLabel?.TMP_Text))
        {
            var layout = button.GetComponent<ItemMenuButtonLayoutState>() ??
                         button.gameObject.AddComponent<ItemMenuButtonLayoutState>();
            layout.Apply(button);
        }
    }

    private sealed class ItemMenuButtonLayoutState : MonoBehaviour
    {
        private const float CaptionPadding = 4f;
        private RectTransform _row;
        private TMP_Text _text;
        private TextFitState _fit;
        private LayoutElement _element;
        private float _nativeHeight;
        private float _nativeSizeDeltaY;
        private float _labelHeightInset;
        private float _minimumHeight;
        private float _preferredHeight;
        private float _flexibleHeight;
        private bool _elementEnabled;
        private bool _autoSize;
        private bool _wrap;
        private bool _sizeContainer;
        private float _fontSize;
        private float _fontMin;
        private float _fontMax;
        private int _maxLines;
        private TextOverflowModes _overflow;
        private TextAlignmentOptions _alignment;
        private Vector4 _margin;

        internal void Apply(ItemMenuButton button)
        {
            if (!_row)
            {
                _row = button.GetComponent<RectTransform>();
                _text = button.titleLabel.TMP_Text;
                _nativeHeight = _row.rect.height;
                _nativeSizeDeltaY = _row.sizeDelta.y;
                _labelHeightInset = Mathf.Max(0f, _nativeHeight - _text.rectTransform.rect.height);
                _element = button.GetComponent<LayoutElement>();
                _elementEnabled = _element && _element.enabled;
                _element = _element ? _element : button.gameObject.AddComponent<LayoutElement>();
                _minimumHeight = _element.minHeight;
                _preferredHeight = _element.preferredHeight;
                _flexibleHeight = _element.flexibleHeight;
                _autoSize = _text.enableAutoSizing;
                _wrap = _text.enableWordWrapping;
                _sizeContainer = _text.autoSizeTextContainer;
                _fontSize = _text.fontSize;
                _fontMin = _text.fontSizeMin;
                _fontMax = _text.fontSizeMax;
                _maxLines = _text.maxVisibleLines;
                _overflow = _text.overflowMode;
                _alignment = _text.alignment;
                _margin = _text.margin;
                _fit = _text.GetComponent<TextFitState>() ?? _text.gameObject.AddComponent<TextFitState>();
                _fit.Capture(_text);
            }

            Restore();
            _text.margin = _margin + Vector4.one * CaptionPadding;
            var width = _text.rectTransform.rect.width - _text.margin.x - _text.margin.z;
            if (width <= 0f)
            {
                Restore();
                return;
            }

            var fontSize = _fit.OriginalFontSizeMax;
            var glyphs = MeasureTitleGlyphs(_text, fontSize, true, width, _fit, out var lines, false);
            var height = Mathf.Max(_nativeHeight,
                Mathf.Ceil(glyphs.y + _text.margin.y + _text.margin.w + _labelHeightInset));

            // The native table does not control child height. Reserve both the row's
            // actual rectangle and its preferred size before the modal rebuilds it.
            _row.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            _element.enabled = true;
            _element.minHeight = _element.preferredHeight = height;
            _element.flexibleHeight = 0f;
            _text.enableAutoSizing = false;
            _text.autoSizeTextContainer = false;
            _text.enableWordWrapping = true;
            _text.maxVisibleLines = int.MaxValue;
            _text.overflowMode = TextOverflowModes.Overflow;
            _text.fontSize = fontSize;
            _text.alignment = lines > 1 ? TextAlignmentOptions.Center : _alignment;
            _text.lineSpacing = _fit.OriginalLineSpacing;
            _text.SetLayoutDirty();
            _text.SetVerticesDirty();
        }

        private void OnDisable()
        {
            Restore();
        }

        private void Restore()
        {
            if (!_row || !_text)
            {
                return;
            }

            _row.sizeDelta = new Vector2(_row.sizeDelta.x, _nativeSizeDeltaY);
            if (_element)
            {
                _element.enabled = _elementEnabled;
                _element.minHeight = _minimumHeight;
                _element.preferredHeight = _preferredHeight;
                _element.flexibleHeight = _flexibleHeight;
            }
            _text.enableAutoSizing = _autoSize;
            _text.enableWordWrapping = _wrap;
            _text.autoSizeTextContainer = _sizeContainer;
            _text.fontSize = _fontSize;
            _text.fontSizeMin = _fontMin;
            _text.fontSizeMax = _fontMax;
            _text.maxVisibleLines = _maxLines;
            _text.overflowMode = _overflow;
            _text.alignment = _alignment;
            _text.margin = _margin;
            _text.lineSpacing = _fit.OriginalLineSpacing;
        }
    }

    internal static void RebuildCharacterEditionStageList(RectTransform list)
    {
        var screen = FindAncestorComponent<CharacterEditionScreen>(list);
        if (!screen || screen.stageDiskList != list)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(list);
            return;
        }

        var state = screen.GetComponent<CharacterEditionProgressState>() ??
                    screen.gameObject.AddComponent<CharacterEditionProgressState>();
        var owns = state.Begin(screen, list);
        try
        {
            if (owns)
            {
                state.Prepare();
            }

            // Keep the native rebuild before its current-marker/animation calculation.
            LayoutRebuilder.ForceRebuildLayoutImmediate(list);
            if (owns)
            {
                state.FitLines();
            }
        }
        finally
        {
            if (owns)
            {
                state.End();
            }
        }
    }

    private sealed class CharacterEditionProgressState : MonoBehaviour
    {
        private const float Gap = 4f;
        private sealed class Cell
        {
            internal StageDisk Disk;
            internal TMP_Text Text;
            internal TextFitState Fit;
            internal Vector2 Minimum;
            internal float SingleLine, Width, TooltipWidth, NativeLineWidth, NativeLineOverlap, OwnedLineWidth;
            internal int Version = -1;
            internal RectTransform Rect, Line;
        }

        private readonly List<StageDisk> _disks = [];
        private readonly List<GuiButtonSetup> _buttons = [];
        private readonly List<Cell> _cells = [];
        private readonly List<Rect> _blocks = [];
        private readonly Vector3[] _corners = new Vector3[4];
        private CharacterEditionScreen _screen;
        private RectTransform _list, _parent;
        private HorizontalLayoutGroup _group;
        private float _nativeSpacing, _nativeX, _ownedSpacing, _ownedX;
        private bool _captured, _busy, _prepared;

        internal bool IsPreparing => _busy;

        internal bool Begin(CharacterEditionScreen screen, RectTransform list)
        {
            if (_busy || list.parent is not RectTransform parent)
            {
                return false;
            }

            var group = list.GetComponent<HorizontalLayoutGroup>();
            var fitter = list.GetComponent<ContentSizeFitter>();
            if (!group || !fitter || group.childControlWidth || !group.enabled ||
                !fitter.enabled || fitter.horizontalFit != ContentSizeFitter.FitMode.MinSize ||
                group.childAlignment != TextAnchor.MiddleCenter || group.childScaleWidth)
            {
                RestoreOwnedLayout();
                return false;
            }

            _screen = screen;
            _list = list;
            _parent = parent;
            _group = group;
            if (!_captured)
            {
                _nativeSpacing = _ownedSpacing = group.spacing;
                _nativeX = _ownedX = list.anchoredPosition.x;
                _captured = true;
            }
            else
            {
                // A native/other-owner style reset supersedes only our last owned value.
                if (Mathf.Abs(group.spacing - _ownedSpacing) > 0.01f) _nativeSpacing = group.spacing;
                if (Mathf.Abs(list.anchoredPosition.x - _ownedX) > 0.01f) _nativeX = list.anchoredPosition.x;
            }

            _busy = true;
            _prepared = false;
            return true;
        }

        private Rect Bounds(RectTransform rect)
        {
            rect.GetWorldCorners(_corners);
            var first = _parent.InverseTransformPoint(_corners[0]);
            var min = new Vector2(first.x, first.y);
            var max = min;
            for (var index = 1; index < _corners.Length; index++)
            {
                var point = _parent.InverseTransformPoint(_corners[index]);
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }

            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        internal void Prepare()
        {
            _list.GetComponentsInChildren(false, _disks);
            for (var index = _disks.Count - 1; index >= 0; index--)
            {
                if (_disks[index].transform.parent != _list) _disks.RemoveAt(index);
            }

            _disks.Sort((a, b) => a.transform.GetSiblingIndex().CompareTo(b.transform.GetSiblingIndex()));
            for (var index = _cells.Count - 1; index >= 0; index--)
            {
                if (!_cells[index].Disk || !_disks.Contains(_cells[index].Disk))
                {
                    RestoreLine(_cells[index]);
                    _cells.RemoveAt(index);
                }
            }

            if (_disks.Count == 0) { RestoreOwnedLayout(); return; }
            var scale = _parent.InverseTransformVector(_list.TransformVector(Vector3.right)).x;
            if (scale <= 0.0001f) { RestoreOwnedLayout(); return; }
            var captionBand = new Rect();
            var firstCaption = true;
            foreach (var disk in _disks)
            {
                var text = disk.caption?.TMP_Text;
                if (!text) { RestoreOwnedLayout(); return; }
                Cell cell = null;
                foreach (var existing in _cells)
                {
                    if (existing.Disk == disk) { cell = existing; break; }
                }
                if (cell == null)
                {
                    var tooltip = disk.GetComponentInChildren<GuiTooltip>(true);
                    var line = disk.Line ? (RectTransform)disk.Line.transform : null;
                    cell = new Cell { Disk = disk, Text = text, Rect = (RectTransform)disk.transform,
                        Line = line, NativeLineWidth = line ? line.rect.width : 0f,
                        NativeLineOverlap = line ? line.rect.width - _nativeSpacing : 0f,
                        OwnedLineWidth = line ? line.rect.width : 0f,
                        TooltipWidth = tooltip ? ((RectTransform)tooltip.transform).rect.width : 0f };
                    _cells.Add(cell);
                }

                cell.Fit = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
                cell.Fit.Capture(text);
                if (cell.Text != text || cell.Version != cell.Fit.StageCaptionVersion || text.havePropertiesChanged)
                {
                    cell.Text = text;
                    cell.Minimum = GetReadableTitleMinimumSize(text, 0.7f, 12f, out cell.SingleLine);
                }

                cell.Width = cell.Rect.rect.width;
                if (cell.Width <= 0f || cell.Minimum.x <= 0f || float.IsNaN(cell.Minimum.x) ||
                    float.IsInfinity(cell.Minimum.x) || float.IsNaN(cell.SingleLine) ||
                    float.IsInfinity(cell.SingleLine)) { RestoreOwnedLayout(); return; }
                var band = Bounds(text.rectTransform);
                if (firstCaption) { captionBand = band; firstCaption = false; }
                else captionBand = Rect.MinMaxRect(Mathf.Min(captionBand.xMin, band.xMin),
                    Mathf.Min(captionBand.yMin, band.yMin), Mathf.Max(captionBand.xMax, band.xMax),
                    Mathf.Max(captionBand.yMax, band.yMax));
            }

            _cells.Sort((a, b) => a.Disk.transform.GetSiblingIndex().CompareTo(b.Disk.transform.GetSiblingIndex()));
            var screen = Bounds(_screen.RectTransform);
            var left = screen.xMin + Gap * scale;
            var right = screen.xMax - Gap * scale;
            _blocks.Clear();
            _screen.GetComponentsInChildren(false, _buttons);
            foreach (var button in _buttons)
            {
                if (!button.basicLabel || FindAncestorComponent<GuiPanel>(button) != _screen) continue;
                var bounds = Bounds((RectTransform)button.transform);
                if (bounds.yMax <= captionBand.yMin || bounds.yMin >= captionBand.yMax) continue;
                if (bounds.xMax > left && bounds.xMin < right)
                    _blocks.Add(Rect.MinMaxRect(Mathf.Max(left, bounds.xMin - Gap * scale), 0f,
                        Mathf.Min(right, bounds.xMax + Gap * scale), 1f));
            }

            _blocks.Sort((a, b) => a.xMin.CompareTo(b.xMin));
            var bestLeft = left;
            var bestRight = left;
            var cursor = left;
            foreach (var block in _blocks)
            {
                if (block.xMin - cursor > bestRight - bestLeft) { bestLeft = cursor; bestRight = block.xMin; }
                cursor = Mathf.Max(cursor, block.xMax);
            }
            if (right - cursor > bestRight - bestLeft) { bestLeft = cursor; bestRight = right; }
            if (bestRight <= bestLeft) { RestoreOwnedLayout(); return; }

            var totalWidth = _cells.Sum(value => value.Width);
            var first = _cells[0];
            var last = _cells[_cells.Count - 1];
            var minimumPitch = _cells.Max(value => Mathf.Max(value.Minimum.x + 4f + Gap * 2f,
                Mathf.Max(value.TooltipWidth, value.Width)));
            var smallestPair = _cells.Count == 1 ? first.Width : float.PositiveInfinity;
            for (var index = 1; index < _cells.Count; index++)
                smallestPair = Mathf.Min(smallestPair, (_cells[index - 1].Width + _cells[index].Width) * 0.5f);
            var minimumSpacing = Mathf.Max(0f, minimumPitch - smallestPair);
            var firstInset = Mathf.Max(first.Width * 0.5f, (first.SingleLine + 4f) * 0.5f + Gap);
            var lastInset = Mathf.Max(last.Width * 0.5f, (last.SingleLine + 4f) * 0.5f + Gap);
            var centerWidths = totalWidth - (first.Width + last.Width) * 0.5f;
            var available = (bestRight - bestLeft) / scale;
            var wantedSpacing = Mathf.Max(_nativeSpacing, minimumSpacing);
            var spacing = _cells.Count == 1 ? _nativeSpacing : Mathf.Min(wantedSpacing,
                (available - firstInset - lastInset - centerWidths) / (_cells.Count - 1));
            if (_cells.Count > 1 && spacing < minimumSpacing)
            {
                firstInset = Mathf.Max(first.Width * 0.5f, (first.Minimum.x + 4f) * 0.5f + Gap);
                lastInset = Mathf.Max(last.Width * 0.5f, (last.Minimum.x + 4f) * 0.5f + Gap);
                spacing = Mathf.Min(wantedSpacing,
                    (available - firstInset - lastInset - centerWidths) / (_cells.Count - 1));
            }

            // An impossible allocation keeps the native layout and remains visible to QA.
            if ((_cells.Count > 1 && spacing < minimumSpacing) || firstInset + lastInset > available)
            {
                RestoreOwnedLayout();
                return;
            }
            var width = _group.padding.horizontal + totalWidth + (_cells.Count - 1) * spacing;
            var firstCenter = -width * _list.pivot.x + _group.padding.left + first.Width * 0.5f;
            var lastCenter = width * (1f - _list.pivot.x) - _group.padding.right - last.Width * 0.5f;
            var originMin = bestLeft + (firstInset - firstCenter) * scale;
            var originMax = bestRight - (lastInset + lastCenter) * scale;
            var anchorReference = _list.localPosition.x - _list.anchoredPosition.x;
            var targetX = Mathf.Clamp(anchorReference + _nativeX, originMin, originMax) - anchorReference;
            if (Mathf.Abs(_group.spacing - spacing) > 0.01f) _group.spacing = spacing;
            var position = _list.anchoredPosition;
            if (Mathf.Abs(position.x - targetX) > 0.01f) { position.x = targetX; _list.anchoredPosition = position; }
            _ownedSpacing = spacing;
            _ownedX = targetX;
            _prepared = true;
        }

        internal void FitLines()
        {
            if (!_prepared) return;
            for (var index = 0; index + 1 < _cells.Count; index++)
            {
                var current = _cells[index];
                if (!current.Line) continue;
                var next = _cells[index + 1].Rect;
                var nextLeft = current.Rect.InverseTransformPoint(next.TransformPoint(new Vector3(next.rect.xMin, 0f))).x;
                var width = nextLeft - current.Rect.rect.xMax + current.NativeLineOverlap;
                if (Mathf.Abs(current.Line.rect.width - width) > 0.01f)
                    current.Line.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, Mathf.Max(0f, width));
                current.OwnedLineWidth = Mathf.Max(0f, width);
            }
        }

        internal void End() => _busy = false;

        internal void RememberCaptionFits()
        {
            if (!_prepared) return;
            foreach (var cell in _cells) cell.Version = cell.Fit.StageCaptionVersion;
            _prepared = false;
        }

        private static void RestoreLine(Cell cell)
        {
            if (cell.Line && Mathf.Abs(cell.Line.rect.width - cell.OwnedLineWidth) <= 0.01f)
                cell.Line.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, cell.NativeLineWidth);
        }

        private void RestoreOwnedLayout()
        {
            if (_captured && _group && Mathf.Abs(_group.spacing - _ownedSpacing) <= 0.01f)
                _group.spacing = _nativeSpacing;
            if (_captured && _list && Mathf.Abs(_list.anchoredPosition.x - _ownedX) <= 0.01f)
            {
                var position = _list.anchoredPosition;
                position.x = _nativeX;
                _list.anchoredPosition = position;
            }
            foreach (var cell in _cells) RestoreLine(cell);
            _cells.Clear();
            _prepared = false;
        }

        private void OnDisable() { RestoreOwnedLayout(); _busy = false; }
    }

    [ThreadStatic] private static StageDisk _bindingStageDisk;

    internal static void BindCharacterEditionStageDisk(StageDisk disk, string caption, StageDisk.Status status,
        string description)
    {
        var previous = _bindingStageDisk;
        _bindingStageDisk = disk;
        try
        {
            disk.Bind(caption, status, description);
        }
        finally
        {
            _bindingStageDisk = previous;
        }
    }

    internal static void FitCharacterEditionProgressBar(CharacterEditionScreen screen)
    {
        if (!screen || !screen.stageDiskList)
        {
            return;
        }

        var layout = screen.GetComponent<CharacterEditionProgressState>();
        if (layout && layout.IsPreparing)
        {
            return;
        }

        FitStageCaptions(screen, screen.stageDiskList, null);
        layout?.RememberCaptionFits();
    }

    internal static void FitCharacterEditionStageCaption(StageDisk disk)
    {
        // The edition screen fits its captions after native binding has placed every disk.
        if (disk && disk != _bindingStageDisk && disk.caption?.TMP_Text &&
            disk.transform.parent is RectTransform parent &&
            FindAncestorComponent<CharacterEditionScreen>(disk) is { } screen)
        {
            FitStageCaptions(screen, parent, disk);
        }
    }

    private static void FitStageCaptions(CharacterEditionScreen screen, RectTransform parent, StageDisk target)
    {
        var corners = new Vector3[4];
        var screenInterval = HorizontalInterval(screen.RectTransform);
        var buttons = screen.GetComponentsInChildren<GuiButtonSetup>(false)
            .Where(button => button.basicLabel && FindAncestorComponent<GuiPanel>(button) == screen)
            .Select(button => HorizontalInterval((RectTransform)button.transform)).ToArray();
        var disks = parent.GetComponentsInChildren<StageDisk>(false)
            .Where(disk => disk.transform.parent == parent)
            .Select(disk => (Disk: disk, Center: parent.InverseTransformPoint(disk.transform.position).x)).ToArray();

        if (target)
        {
            Fit(target, parent.InverseTransformPoint(target.transform.position).x);
            return;
        }

        foreach (var (disk, center) in disks)
        {
            Fit(disk, center);
        }

        (float Left, float Right) HorizontalInterval(RectTransform rect)
        {
            rect.GetWorldCorners(corners);
            return (parent.InverseTransformPoint(corners[0]).x, parent.InverseTransformPoint(corners[2]).x);
        }

        void Fit(StageDisk disk, float center)
        {
            if (!disk.caption?.TMP_Text)
            {
                return;
            }

            var (left, right) = screenInterval;
            foreach (var (buttonLeft, buttonRight) in buttons)
            {
                if (buttonRight <= center) left = Mathf.Max(left, buttonRight + 4f);
                else if (buttonLeft >= center) right = Mathf.Min(right, buttonLeft - 4f);
            }

            // Captions can extend beyond the disk list. Reserve the space between
            // adjacent disk centers and the screen or footer button at each edge.
            foreach (var (_, siblingCenter) in disks)
            {
                var midpoint = (center + siblingCenter) * 0.5f;
                if (siblingCenter < center) left = Mathf.Max(left, midpoint);
                else if (siblingCenter > center) right = Mathf.Min(right, midpoint);
            }

            FitStageCaption(disk.caption.TMP_Text, parent, center, left, right);
        }
    }

    private static void FitStageCaption(TMP_Text text, RectTransform parent, float center, float left, float right)
    {
        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
        state.Capture(text);
        if (state.HasStageCaptionFit(text, parent, center, left, right))
        {
            return;
        }

        // Edge captions can have asymmetric room beside a footer button. Use the
        // whole slot, shifting only when centering above the disk would leave it.
        var size = MeasureTitleGlyphs(text, state.OriginalFontSizeMax, false, 0f, state, out _);
        var width = Mathf.Min(Mathf.Ceil(size.x + 8f), Mathf.Max(1f, right - left - 8f));
        var captionCenter = Mathf.Clamp(center, left + width * 0.5f + 4f, right - width * 0.5f - 4f);
        var minimum = Mathf.Min(state.OriginalFontSizeMax, Mathf.Max(12f, state.OriginalFontSizeMax * 0.7f));
        var minimumSize = MeasureTitleGlyphs(text, minimum, false, 0f, state, out _);
        var lines = minimumSize.x + 4f <= width + PreferredSizeTolerance ? 1 : 2;
        var height = size.y;
        if (lines > 1)
        {
            height = Mathf.Max(height, MeasureTitleGlyphs(text, minimum, true, width, state, out _).y);
        }

        text.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
        var currentCenter = parent.InverseTransformPoint(
            text.rectTransform.TransformPoint(text.rectTransform.rect.center)).x;
        var movement = parent.TransformVector(new Vector3(captionCenter - currentCenter, 0f, 0f));
        text.rectTransform.anchoredPosition +=
            (Vector2)text.rectTransform.parent.InverseTransformVector(movement);
        text.rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
            Mathf.Max(state.OriginalRectHeight, Mathf.Ceil(height + 4f)));
        FitCharacterCaption(text, lines);
        state.RememberStageCaptionFit(text, parent, center, left, right, lines);
    }

    internal static void FitCharacterStageToggleCaption(GuiLabel label)
    {
        if (!label?.TMP_Text || label.transform.parent is not RectTransform container ||
            label.TMP_Text.rectTransform.parent != container)
        {
            return;
        }

        Toggle toggle = null;
        for (var i = 0; i < container.childCount; i++)
        {
            var child = container.GetChild(i);
            if (child.TryGetComponent<GuiLabel>(out var caption) && caption != label)
            {
                return;
            }

            if (!child.TryGetComponent<Toggle>(out var candidate))
            {
                continue;
            }

            if (toggle)
            {
                return;
            }

            toggle = candidate;
        }

        if (!toggle?.targetGraphic || !FindAncestorComponent<CharacterStagePanel>(label))
        {
            return;
        }

        // Native checkbox captions are siblings of the clickable graphic. Keep that
        // target intact and use the remaining control width before fitting wrapped ink.
        var text = label.TMP_Text;
        var rect = text.rectTransform;
        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
        state.Capture(text);

        if (container.parent is RectTransform allocation && allocation.childCount == 1 &&
            Mathf.Approximately(container.pivot.x, 0.5f))
        {
            // A dedicated control group can be wider than its fixed-size native toggle.
            // Its right-anchored checkbox follows the control without changing the hitbox.
            var minimum = container.InverseTransformPoint(allocation.TransformPoint(allocation.rect.xMin, 0f, 0f)).x;
            var maximum = container.InverseTransformPoint(allocation.TransformPoint(allocation.rect.xMax, 0f, 0f)).x;
            var width = 2f * Mathf.Min(container.rect.center.x - minimum, maximum - container.rect.center.x);
            if (width > 0f && !Mathf.Approximately(width, container.rect.width))
            {
                container.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            }
        }

        var left = container.InverseTransformPoint(rect.TransformPoint(rect.rect.xMin, 0f, 0f)).x;
        var right = container.rect.xMax - 4f;
        var corners = new Vector3[4];
        toggle.targetGraphic.rectTransform.GetWorldCorners(corners);
        var checkboxLeft = container.InverseTransformPoint(corners[0]).x;
        if (checkboxLeft > left)
        {
            right = Mathf.Min(right, checkboxLeft - 6f);
        }

        if (right > left)
        {
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, right - left);
            if (!TryGetFontSizeBounds(text, state, 0.7f, 12f, out _, out var minimum) ||
                !TryGetTextContentSize(text, out var available))
            {
                return;
            }

            var wrapped = MeasureTitleGlyphs(text, minimum, true, available.x, state, out var lines);
            if ((lines > 2 || wrapped.x + 4f > available.x || wrapped.y + 4f > available.y) &&
                left > container.rect.xMin + 4f)
            {
                // Reclaim excess caption inset only when two readable rows need it.
                var inset = container.rect.xMin + 4f;
                rect.anchoredPosition += new Vector2(inset - left, 0f);
                rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, right - inset);
                TryGetTextContentSize(text, out available);
                wrapped = MeasureTitleGlyphs(text, minimum, true, available.x, state, out lines);
            }

            var singleLine = MeasureTitleGlyphs(text, minimum, false, 0f, state, out _);
            var visibleLines = singleLine.x + 4f <= available.x && singleLine.y + 4f <= available.y
                ? 1
                : lines <= 2 && wrapped.x + 4f <= available.x && wrapped.y + 4f <= available.y ? 2 : 3;
            FitCharacterCaption(text, visibleLines);
        }
    }

    private static void FitCharacterCaption(TMP_Text text, int maxVisibleLines)
    {
        // Midline uses glyph extents rather than font ascenders. Preserve horizontal alignment.
        const int horizontalAlignmentMask = 0xff;
        text.alignment = (TextAlignmentOptions)(((int)text.alignment & horizontalAlignmentMask) |
                                               ((int)TextAlignmentOptions.MidlineLeft & ~horizontalAlignmentMask));
        FitReadableTitle(text, 0.7f, 12f, maxVisibleLines);
    }

    internal static Vector2 GetReadableTitleMinimumSize(TMP_Text text, float minFontScale, float absoluteMin,
        out float singleLineWidth)
    {
        singleLineWidth = 0f;
        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
        state.Capture(text);
        if (!TryGetFontSizeBounds(text, state, minFontScale, absoluteMin, out var maximum, out var minimum))
        {
            return Vector2.zero;
        }

        var minimumLine = MeasureTitleGlyphs(text, minimum, false, 0f, state, out _);
        var maximumLine = MeasureTitleGlyphs(text, maximum, false, 0f, state, out _);
        singleLineWidth = minimumLine.x + 4f;
        var low = minimumLine.x * 0.5f;
        var high = singleLineWidth;

        // Long words may need more than half the one-line width. Measure the actual
        // localized wrapping rather than assuming that a two-line limit preserves every glyph.
        for (var iteration = 0; iteration < CardFitSearchIterations; iteration++)
        {
            var width = (low + high) * 0.5f;
            var glyphs = MeasureTitleGlyphs(text, minimum, true, width, state, out var lines);
            if (lines <= 2 && glyphs.x + 4f <= width)
            {
                high = width;
            }
            else
            {
                low = width;
            }
        }

        // Fallback-font glyphs and their outline can exceed TMP's preferred line
        // height. Reserve padding around both rows instead of clipping their ink.
        return new Vector2(Mathf.Ceil(high + 2f), Mathf.Ceil(maximumLine.y * 2.5f + 8f));
    }

    internal static void FitReadableTitle(TMP_Text text, float minFontScale, float absoluteMin,
        int maxVisibleLines = 2)
    {
        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
        state.Capture(text);
        if (!TryGetFontSizeBounds(text, state, minFontScale, absoluteMin, out var maximum, out var minimum) ||
            !TryGetTextContentSize(text, out var available))
        {
            return;
        }

        var compactSpacing = ShouldUseCjkCompactLineSpacing(text);
        maxVisibleLines = Math.Max(1, maxVisibleLines);
        var fitKind = $"{nameof(FitReadableTitle)}:{maxVisibleLines}";
        if (state.HasFitSignature(fitKind, text, available, minFontScale, absoluteMin, compactSpacing))
        {
            return;
        }

        var singleLine = MeasureTitleGlyphs(text, maximum, false, 0f, state, out var unwrappedLines);
        var wrap = singleLine.x + 4f > available.x || singleLine.y + 4f > available.y;
        var fontSize = maximum;
        if (wrap)
        {
            var low = minimum;
            var high = maximum;
            for (var iteration = 0; iteration < CardFitSearchIterations; iteration++)
            {
                var candidate = (low + high) * 0.5f;
                var glyphs = MeasureTitleGlyphs(text, candidate, true, available.x, state, out var lines);
                if (lines <= maxVisibleLines && glyphs.x + 4f <= available.x && glyphs.y + 4f <= available.y)
                {
                    low = candidate;
                }
                else
                {
                    high = candidate;
                }
            }

            fontSize = low;
        }

        ApplyCardTextFit(text, wrap ? maxVisibleLines : Math.Max(1, unwrappedLines), wrap, fontSize, state);
        // The line limit guides fitting. TMP otherwise silently hides explicit
        // newlines or fallback rows without reporting truncated text.
        text.maxVisibleLines = int.MaxValue;
        text.overflowMode = TextOverflowModes.Overflow;
        text.ForceMeshUpdate(true);
        state.RememberFitSignature(fitKind, text, available, minFontScale, absoluteMin, compactSpacing);
    }

    internal static void PrepareFlexibleTitle(TMP_Text text)
    {
        if (!text) return;
        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
        state.Capture(text);
        // Flexible rows measure their text before assigning a width. A reused
        // selection caption must not carry its fitted size into that measurement.
        text.enableAutoSizing = false;
        text.fontSize = state.OriginalFontSizeMax;
        text.enableWordWrapping = false;
        text.maxVisibleLines = int.MaxValue;
        text.overflowMode = TextOverflowModes.Overflow;
        text.lineSpacing = state.OriginalLineSpacing;
    }

    internal static void FitCharacterPlateRace(CharacterPlateDetailed plate)
    {
        var text = plate.raceLabel?.TMP_Text;
        var portrait = plate.PortraitGroup ? plate.PortraitGroup : plate.portraitBack;
        if (!portrait && plate.portraitImage) portrait = plate.portraitImage.rectTransform;
        if (!text || !portrait || text.rectTransform.parent is not RectTransform parent) return;

        var rect = text.rectTransform;
        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
        state.Capture(text);
        var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(parent, rect);
        var portraitBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(parent, portrait);
        var padding = Mathf.Max(6f, state.OriginalFontSizeMax * 0.4f);
        var left = Mathf.Min(portraitBounds.max.x + padding, bounds.max.x - state.OriginalFontSizeMax * 2f);
        var offset = rect.offsetMin;
        offset.x += left - bounds.min.x;

        // The native race label spans the portrait and one line. Allocate the
        // details column and stop above the next native heading, in every plate.
        var bottom = bounds.max.y - Mathf.Max(state.OriginalRectHeight, state.OriginalFontSizeMax * 3f + 4f);
        foreach (var label in plate.GetComponentsInChildren<GuiLabel>(true))
        {
            if (label == plate.raceLabel || !label.gameObject.activeInHierarchy || !label.TMP_Text) continue;
            var other = RectTransformUtility.CalculateRelativeRectTransformBounds(parent, label.RectTransform);
            if (other.max.x > left && other.min.x < bounds.max.x &&
                other.max.y < bounds.max.y - state.OriginalRectHeight)
                bottom = Mathf.Max(bottom, other.max.y + padding);
        }

        var height = Mathf.Max(state.OriginalRectHeight, bounds.max.y - bottom);
        offset.y -= height - rect.rect.height;
        rect.offsetMin = offset;
        var margin = text.margin;
        margin.z = Mathf.Max(2f, margin.z);
        text.margin = margin;
        text.alignment = TextAlignmentOptions.TopRight;
        FitReadableTitle(text, 0.7f, 10f, 2);
    }

    private static Vector2 MeasureTitleGlyphs(TMP_Text text, float fontSize, bool wrap, float width,
        TextFitState state, out int lines, bool compactSpacing = true)
    {
        var rect = text.rectTransform;
        var size = rect.sizeDelta;
        var previousFontSize = text.fontSize;
        var autoSizing = text.enableAutoSizing;
        var wrapping = text.enableWordWrapping;
        var visibleLines = text.maxVisibleLines;
        var overflow = text.overflowMode;
        var spacing = text.lineSpacing;
        var container = text.autoSizeTextContainer;
        try
        {
            text.enableAutoSizing = false;
            text.autoSizeTextContainer = false;
            text.enableWordWrapping = wrap;
            text.maxVisibleLines = int.MaxValue;
            text.overflowMode = TextOverflowModes.Overflow;
            text.fontSize = fontSize;
            ApplyCjkLineSpacing(text, wrap && compactSpacing, state);
            var margin = text.margin;
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
                (wrap ? width : Mathf.Max(1f, text.preferredWidth) * 2f) + margin.x + margin.z);
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
                Mathf.Max(rect.rect.height, fontSize * Math.Max(1, text.text.Length) * 3f));
            text.ForceMeshUpdate(true);
            lines = text.textInfo.lineCount;
            return text.textBounds.size;
        }
        finally
        {
            rect.sizeDelta = size;
            text.fontSize = previousFontSize;
            text.enableAutoSizing = autoSizing;
            text.enableWordWrapping = wrapping;
            text.maxVisibleLines = visibleLines;
            text.overflowMode = overflow;
            text.lineSpacing = spacing;
            text.autoSizeTextContainer = container;
        }
    }

    internal static void RestoreActionItemIcon(Image icon)
    {
        if (icon)
        {
            icon.GetComponent<ActionItemIconLayoutState>()?.Restore();
        }
    }

    internal static void FitActionItemIcon(Image icon, Image largeImage)
    {
        RestoreActionItemIcon(icon);

        if (!icon || !largeImage || !Sprites.IsCustomSprite(icon.sprite) ||
            !icon.sprite.name.StartsWith("_CE_Action", StringComparison.Ordinal))
        {
            return;
        }

        var form = icon.GetComponentInParent<CharacterActionItemForm>();
        var item = form ? form.GetComponentInParent<CharacterActionItem>() : null;
        var allocation = largeImage.rectTransform;

        if (!item || item.smallItemForm != form || icon.transform.parent != allocation.parent ||
            allocation.rect.width <= 0f || allocation.rect.height <= 0f)
        {
            return;
        }

        // Small forms already reserve a larger image area above their caption.
        // Use that native allocation for detailed custom glyphs, preserving the
        // original ordinary-icon layout for native sprites and pooled rebinds.
        var state = icon.GetComponent<ActionItemIconLayoutState>() ??
                    icon.gameObject.AddComponent<ActionItemIconLayoutState>();
        state.Capture(icon.rectTransform);
        state.Apply(allocation);
    }

    private sealed class ActionItemIconLayoutState : MonoBehaviour
    {
        private RectTransform _rect;
        private Vector2 _anchorMin;
        private Vector2 _anchorMax;
        private Vector2 _pivot;
        private Vector2 _size;
        private Vector3 _position;

        internal void Capture(RectTransform rect)
        {
            if (_rect)
            {
                return;
            }

            _rect = rect;
            _anchorMin = rect.anchorMin;
            _anchorMax = rect.anchorMax;
            _pivot = rect.pivot;
            _size = rect.sizeDelta;
            _position = rect.anchoredPosition3D;
        }

        internal void Apply(RectTransform allocation)
        {
            _rect.anchorMin = allocation.anchorMin;
            _rect.anchorMax = allocation.anchorMax;
            _rect.pivot = allocation.pivot;
            _rect.sizeDelta = allocation.sizeDelta;
            _rect.anchoredPosition3D = allocation.anchoredPosition3D;
        }

        internal void Restore()
        {
            if (!_rect)
            {
                return;
            }

            _rect.anchorMin = _anchorMin;
            _rect.anchorMax = _anchorMax;
            _rect.pivot = _pivot;
            _rect.sizeDelta = _size;
            _rect.anchoredPosition3D = _position;
        }
    }

    internal static void FitActionItemCaption(CharacterActionItemForm form)
    {
        if (!CanFitActionItemCaption(form))
        {
            return;
        }

        ApplyActionItemCaptionFit(form);
        ScheduleActionItemCaptionFit(form);
    }

    private static bool CanFitActionItemCaption(CharacterActionItemForm form)
    {
        return form &&
               form.captionLabel?.tmpText != null &&
               form.captionLabel.tmpText.gameObject.activeInHierarchy &&
               form.captionLabel.tmpText.rectTransform;
    }

    private static void ApplyActionItemCaptionFit(CharacterActionItemForm form)
    {
        if (!CanFitActionItemCaption(form))
        {
            return;
        }

        var text = form.captionLabel.tmpText;

        FitActionCaption(text);
        text.alignment = TextAlignmentOptions.Bottom;
    }

    private static void ScheduleActionItemCaptionFit(CharacterActionItemForm form)
    {
        if (!form.gameObject.activeInHierarchy)
        {
            return;
        }

        var runner = form.GetComponent<DeferredActionItemCaptionFit>() ??
                     form.gameObject.AddComponent<DeferredActionItemCaptionFit>();

        runner.Schedule(form);
    }

    private static void FitActionCaption(TMP_Text text)
    {
        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();

        state.Capture(text);

        if (!TryGetFontSizeBounds(
                text,
                state,
                ActionCaptionMinFontScale,
                ActionCaptionAbsoluteMinFontSize,
                out var maxFontSize,
                out var minFontSize))
        {
            return;
        }

        if (!TryGetTextContentSize(text, out var availableSize))
        {
            ApplyActionCaptionBaseStyle(text, state);
            return;
        }

        // Forms are reused and their TMP layout can be reset without changing the text or rectangle.
        // Recalculate instead of trusting the card-title fit signature.
        ApplyActionCaptionBaseStyle(text, state);

        var fontSize = Mathf.Clamp(GetSingleLineFontSize(text, availableSize, maxFontSize), minFontSize, maxFontSize);

        ApplyCardTextFit(text, 1, false, fontSize, state);
    }

    private static void ApplyActionCaptionBaseStyle(TMP_Text text, TextFitState state)
    {
        text.enableAutoSizing = false;
        text.enableWordWrapping = false;
        text.maxVisibleLines = 1;
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.autoSizeTextContainer = false;
        text.fontSizeMax = state.OriginalFontSizeMax;
        ApplyCjkLineSpacing(text, false, state);
        text.SetLayoutDirty();
        text.SetVerticesDirty();
    }

    private static void RestoreSideLabelText(TMP_Text text, TextFitState state, string sourceText)
    {
        state.HideSideLabelProxy();
        text.enabled = state.OriginalEnabled;
        text.text = sourceText;
        text.rectTransform.localRotation = state.OriginalLocalRotation;
        text.alignment = state.OriginalAlignment;
        text.lineSpacing = state.OriginalLineSpacing;
        state.RememberSideLabelText(sourceText, sourceText);
    }

    private static bool ShouldUseCjkSideLabel(string text)
    {
        return Main.Settings.FixAsianLanguagesTextWrap &&
               TranslatorContext.HasCJKChar(text) &&
               !ContainsRichText(text);
    }

    private static bool ContainsRichText(string text)
    {
        return !string.IsNullOrEmpty(text) &&
               text.IndexOf('<') >= 0 &&
               text.IndexOf('>') >= 0;
    }

    private static bool DoesSideLabelFit(
        TMP_Text text,
        Vector2 availableSize,
        float fontSize,
        int maxVisibleLines,
        out Vector2 preferredSize)
    {
        preferredSize = GetPreferredSize(
            text,
            fontSize,
            false,
            Math.Max(1, maxVisibleLines),
            CjkSideLabelLineSpacing,
            availableSize.x);

        return preferredSize.x <= availableSize.x + PreferredSizeTolerance &&
               preferredSize.y <= availableSize.y + PreferredSizeTolerance;
    }

    private static Vector2 GetEffectiveSideLabelSize(TMP_Text text, Vector2 sourceSize)
    {
        if (!IsSideLabelRotated(text))
        {
            return sourceSize;
        }

        return new Vector2(sourceSize.y, sourceSize.x);
    }

    private static bool IsSideLabelRotated(TMP_Text text)
    {
        if (!text.rectTransform)
        {
            return false;
        }

        var z = Mathf.Repeat(text.rectTransform.localEulerAngles.z, 180f);

        return Mathf.Abs(z - 90f) <= 1f;
    }

    private static void PrepareSideLabelProxy(
        TMP_Text source,
        TMP_Text proxy,
        string formattedText,
        int maxVisibleLines,
        float maxFontSize,
        float minFontSize,
        Vector2 availableSize)
    {
        proxy.gameObject.SetActive(true);
        proxy.enabled = false;

        var proxyRect = proxy.rectTransform;

        proxyRect.anchorMin = new Vector2(0.5f, 0.5f);
        proxyRect.anchorMax = new Vector2(0.5f, 0.5f);
        proxyRect.pivot = new Vector2(0.5f, 0.5f);
        proxyRect.anchoredPosition = Vector2.zero;
        proxyRect.sizeDelta = availableSize;
        proxyRect.localScale = Vector3.one;
        proxyRect.localRotation = source.rectTransform
            ? Quaternion.Inverse(source.rectTransform.localRotation)
            : Quaternion.identity;

        CopySideLabelProxyStyle(source, proxy);

        proxy.text = formattedText;
        proxy.alignment = TextAlignmentOptions.Center;
        proxy.enableAutoSizing = true;
        proxy.enableWordWrapping = false;
        proxy.maxVisibleLines = maxVisibleLines;
        proxy.overflowMode = TextOverflowModes.Ellipsis;
        proxy.autoSizeTextContainer = false;
        proxy.fontSizeMax = maxFontSize;
        proxy.fontSizeMin = minFontSize;
        proxy.lineSpacing = CjkSideLabelLineSpacing;
    }

    private static void CopySideLabelProxyStyle(TMP_Text source, TMP_Text proxy)
    {
        proxy.font = source.font;
        proxy.fontSharedMaterial = source.fontSharedMaterial;
        proxy.spriteAsset = source.spriteAsset;
        proxy.color = source.color;
        proxy.fontSize = source.fontSize;
        proxy.fontStyle = source.fontStyle;
        proxy.characterSpacing = source.characterSpacing;
        proxy.wordSpacing = source.wordSpacing;
        proxy.paragraphSpacing = source.paragraphSpacing;
        proxy.margin = Vector4.zero;
        proxy.raycastTarget = false;
        proxy.richText = false;
    }

    private static string BuildVerticalText(string text, TMP_FontAsset font, out int textElementCount)
    {
        textElementCount = 0;

        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length * 2);
        var enumerator = StringInfo.GetTextElementEnumerator(text);

        while (enumerator.MoveNext())
        {
            var textElement = enumerator.GetTextElement();
            var verticalTextElement = GetVerticalTextElement(font, textElement);

            if (textElementCount > 0)
            {
                builder.Append('\n');
            }

            builder.Append(verticalTextElement);
            textElementCount++;
        }

        return builder.ToString();
    }

    private static string GetVerticalTextElement(TMP_FontAsset font, string textElement)
    {
        var fontKey = font ? font.GetInstanceID() : 0;

        if (!VerticalGlyphCache.TryGetValue(fontKey, out var fontCache))
        {
            fontCache = new Dictionary<string, string>(StringComparer.Ordinal);
            VerticalGlyphCache.Add(fontKey, fontCache);
        }

        if (fontCache.TryGetValue(textElement, out var cachedTextElement))
        {
            return cachedTextElement;
        }

        var verticalTextElement = ResolveVerticalTextElement(font, textElement);

        fontCache.Add(textElement, verticalTextElement);

        return verticalTextElement;
    }

    private static string ResolveVerticalTextElement(TMP_FontAsset font, string textElement)
    {
        if (string.IsNullOrEmpty(textElement) ||
            !VerticalGlyphRules.TryGetValue(textElement, out var rule))
        {
            return textElement;
        }

        foreach (var candidate in rule.PreferredCandidates)
        {
            if (HasTextElement(font, candidate))
            {
                return candidate;
            }
        }

        return rule.ForcedFallback ?? textElement;
    }

    private static bool HasTextElement(TMP_FontAsset font, string textElement)
    {
        if (!font ||
            string.IsNullOrEmpty(textElement))
        {
            return true;
        }

        var enumerator = StringInfo.GetTextElementEnumerator(textElement);

        if (!enumerator.MoveNext())
        {
            return false;
        }

        var firstElement = enumerator.GetTextElement();

        return !enumerator.MoveNext() &&
               firstElement.Length == 1 &&
               font.HasCharacter(firstElement[0]);
    }

    private static bool TryGetFontSizeBounds(
        TMP_Text text,
        TextFitState state,
        float minFontScale,
        float absoluteMin,
        out float maxFontSize,
        out float minFontSize)
    {
        maxFontSize = state is { OriginalFontSizeMax: > 0f }
            ? state.OriginalFontSizeMax
            : text.enableAutoSizing && text.fontSizeMax > 0f
            ? text.fontSizeMax
            : text.fontSize;
        minFontSize = 0f;

        if (maxFontSize <= 0f)
        {
            return false;
        }

        minFontSize = Mathf.Min(maxFontSize, Mathf.Max(absoluteMin, maxFontSize * minFontScale));

        return true;
    }

    private static void ApplyCardTextFit(
        TMP_Text text,
        int maxVisibleLines,
        bool enableWordWrapping,
        float fontSize,
        TextFitState state)
    {
        text.enableAutoSizing = false;
        text.enableWordWrapping = enableWordWrapping;
        text.maxVisibleLines = maxVisibleLines;
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.autoSizeTextContainer = false;
        text.fontSize = fontSize;
        text.fontSizeMax = state.OriginalFontSizeMax;
        text.fontSizeMin = fontSize;
        ApplyCjkLineSpacing(text, maxVisibleLines > 1 && enableWordWrapping, state);
        text.SetLayoutDirty();
        text.SetVerticesDirty();
    }

    private static bool TryGetTextContentSize(TMP_Text text, out Vector2 availableSize)
    {
        availableSize = default;

        if (!text.rectTransform)
        {
            return false;
        }

        var rect = text.rectTransform.rect;
        var margin = text.margin;

        availableSize = new Vector2(rect.width - margin.x - margin.z, rect.height - margin.y - margin.w);

        return availableSize.x > 0f && availableSize.y > 0f;
    }

    private static float GetSingleLineFontSize(TMP_Text text, Vector2 availableSize, float maxFontSize)
    {
        if (string.IsNullOrEmpty(text.text))
        {
            return maxFontSize;
        }

        var preferredSize = GetPreferredSize(
            text,
            maxFontSize,
            false,
            1,
            GetOriginalLineSpacing(text),
            float.PositiveInfinity);

        var widthFontSize = preferredSize.x > 0f
            ? maxFontSize * availableSize.x / preferredSize.x
            : maxFontSize;
        var heightFontSize = preferredSize.y > 0f
            ? maxFontSize * availableSize.y / preferredSize.y
            : maxFontSize;

        return Mathf.Min(maxFontSize, widthFontSize, heightFontSize);
    }

    private static void ApplyConstrainedSingleLineFit(
        TMP_Text text,
        float minFontScale,
        float absoluteMin)
    {
        if (!text)
        {
            return;
        }

        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();

        state.Capture(text);

        if (!TryGetFontSizeBounds(
                text,
                state,
                minFontScale,
                absoluteMin,
                out var maxFontSize,
                out var minFontSize))
        {
            return;
        }

        if (!TryGetTextContentSize(text, out var availableSize) ||
            string.IsNullOrEmpty(text.text))
        {
            ApplyConstrainedSingleLineStyle(text, maxFontSize, state);

            return;
        }

        var preferredSize = GetPreferredSize(
            text,
            maxFontSize,
            false,
            1,
            state.OriginalLineSpacing,
            float.PositiveInfinity);
        var widthFontSize = preferredSize.x > 0f
            ? maxFontSize * availableSize.x / preferredSize.x
            : maxFontSize;

        // These labels sit on deliberately shallow one-line plates. TMP's regular
        // auto-sizing also fits the font's line metrics to that height, which shrinks
        // even short captions. Only reduce the original size when the actual text is
        // wider than the plate.
        ApplyConstrainedSingleLineStyle(
            text,
            Mathf.Clamp(widthFontSize, minFontSize, maxFontSize),
            state);
    }

    private static void ApplyConstrainedSingleLineStyle(
        TMP_Text text,
        float fontSize,
        TextFitState state)
    {
        text.enableAutoSizing = false;
        text.enableWordWrapping = false;
        text.maxVisibleLines = state.OriginalMaxVisibleLines;
        // The HUD plates are shallower than the font's normal line metrics. Preserve
        // their original vertical overflow policy so a short caption is not clipped or
        // ellipsized merely because only horizontal fitting was requested.
        text.overflowMode = state.OriginalOverflowMode;
        text.autoSizeTextContainer = false;
        text.fontSize = fontSize;
        text.fontSizeMax = state.OriginalFontSizeMax;
        text.fontSizeMin = fontSize;
        ApplyCjkLineSpacing(text, false, state);
        text.SetLayoutDirty();
        text.SetVerticesDirty();
    }

    private static float GetWrappedFontSize(
        TMP_Text text,
        Vector2 availableSize,
        float maxFontSize,
        float minFontSize,
        int maxVisibleLines,
        TextFitState state)
    {
        if (!DoesWrappedTextFit(text, availableSize, minFontSize, maxVisibleLines, state))
        {
            return minFontSize;
        }

        var low = minFontSize;
        var high = maxFontSize;

        for (var i = 0; i < CardFitSearchIterations; i++)
        {
            var mid = (low + high) * 0.5f;

            if (DoesWrappedTextFit(text, availableSize, mid, maxVisibleLines, state))
            {
                low = mid;
            }
            else
            {
                high = mid;
            }
        }

        return low;
    }

    private static bool DoesWrappedTextFit(
        TMP_Text text, Vector2 availableSize, float fontSize, int maxVisibleLines, TextFitState state)
    {
        var preferredSize = GetPreferredSize(
            text,
            fontSize,
            true,
            maxVisibleLines,
            ShouldUseCjkCompactLineSpacing(text) ? CjkTwoLineSpacing : state.OriginalLineSpacing,
            availableSize.x);

        // This TMP version sums automatic wrapped-line widths in preferred.x.
        // The wrapping width is already supplied to its layout calculation; use
        // the complete wrapped height to choose the font size.
        return preferredSize.y <= availableSize.y + PreferredSizeTolerance;
    }

    private static Vector2 GetPreferredSize(
        TMP_Text text,
        float fontSize,
        bool enableWordWrapping,
        int maxVisibleLines,
        float lineSpacing,
        float width)
    {
        var previousAutoSizing = text.enableAutoSizing;
        var previousFontSize = text.fontSize;
        var previousLineSpacing = text.lineSpacing;
        var previousMaxVisibleLines = text.maxVisibleLines;
        var previousWordWrapping = text.enableWordWrapping;

        try
        {
            text.enableAutoSizing = false;
            text.enableWordWrapping = enableWordWrapping;
            text.maxVisibleLines = maxVisibleLines;
            text.fontSize = fontSize;
            text.lineSpacing = lineSpacing;

            return text.GetPreferredValues(text.text, width, float.PositiveInfinity);
        }
        finally
        {
            text.enableAutoSizing = previousAutoSizing;
            text.enableWordWrapping = previousWordWrapping;
            text.maxVisibleLines = previousMaxVisibleLines;
            text.fontSize = previousFontSize;
            text.lineSpacing = previousLineSpacing;
        }
    }

    private static float GetOriginalLineSpacing(TMP_Text text)
    {
        var state = text.GetComponent<TextFitState>();

        return state ? state.OriginalLineSpacing : text.lineSpacing;
    }

    private static void ApplyCjkLineSpacing(TMP_Text text, bool allowCompactSpacing, TextFitState state)
    {
        var compactSpacing = allowCompactSpacing && ShouldUseCjkCompactLineSpacing(text);

        text.lineSpacing = compactSpacing
            ? CjkTwoLineSpacing
            : state?.OriginalLineSpacing ?? text.lineSpacing;
    }

    private static bool ShouldUseCjkCompactLineSpacing(TMP_Text text)
    {
        return Main.Settings.FixAsianLanguagesTextWrap && TranslatorContext.HasCJKChar(text.text);
    }

    private static void EnsureSpellLevelBodyCache()
    {
        var languageCode = LocalizationManager.CurrentLanguageCode ?? string.Empty;

        if (string.Equals(SpellLevelBodyLanguageCode, languageCode, StringComparison.Ordinal))
        {
            return;
        }

        SpellLevelBodyLanguageCode = languageCode;

        for (var level = 1; level <= MaxSpellLevel; level++)
        {
            var titleTerm = $"Rules/&SpellLevel{level}FormatTitle";
            var titleLabel = Gui.Localize(titleTerm);

            SpellLevelTitleLabels[level] = IsMissingLocalization(titleLabel, titleTerm)
                ? null
                : titleLabel;

            var bodyTerm = $"Tooltip/&SpellLevel{level}BodyText";
            var bodyLabel = Gui.Localize(bodyTerm);

            SpellLevelBodyLabels[level] = IsMissingLocalization(bodyLabel, bodyTerm)
                ? BuildFallbackSpellLevelBodyLabel(level, SpellLevelTitleLabels[level])
                : bodyLabel;
        }
    }

    private static bool IsMissingLocalization(string value, string term)
    {
        return string.IsNullOrWhiteSpace(value) ||
               string.Equals(value, term, StringComparison.Ordinal);
    }

    private static string BuildFallbackSpellLevelBodyLabel(int level, string titleLabel)
    {
        var numericLevel = level.ToString(CultureInfo.InvariantCulture);

        if (string.IsNullOrEmpty(titleLabel))
        {
            return numericLevel;
        }

        foreach (var (roman, romanLevel) in SpellLevelTokens)
        {
            if (romanLevel != level || !ContainsWholeAsciiToken(titleLabel, roman))
            {
                continue;
            }

            var replaced = ReplaceWholeAsciiToken(titleLabel, roman, numericLevel);

            if (!string.Equals(replaced, titleLabel, StringComparison.Ordinal))
            {
                return replaced;
            }
        }

        return titleLabel.IndexOf(numericLevel, StringComparison.Ordinal) >= 0
            ? titleLabel
            : numericLevel;
    }

    private static bool ContainsWholeAsciiToken(string text, string token)
    {
        var index = 0;

        while (index < text.Length)
        {
            var found = text.IndexOf(token, index, StringComparison.Ordinal);

            if (found < 0)
            {
                return false;
            }

            if (IsWholeAsciiToken(text, found, token.Length))
            {
                return true;
            }

            index = found + token.Length;
        }

        return false;
    }

    private static string ReplaceWholeAsciiToken(string text, string token, string replacement)
    {
        var index = 0;
        StringBuilder builder = null;

        while (index < text.Length)
        {
            var found = text.IndexOf(token, index, StringComparison.Ordinal);

            if (found < 0)
            {
                if (builder != null)
                {
                    builder.Append(text, index, text.Length - index);
                }

                break;
            }

            if (!IsWholeAsciiToken(text, found, token.Length))
            {
                if (builder != null)
                {
                    builder.Append(text, index, found + token.Length - index);
                }

                index = found + token.Length;
                continue;
            }

            // Search can skip embedded matches before the first whole token; retain that prefix.
            builder ??= new StringBuilder(text.Length + replacement.Length).Append(text, 0, index);
            builder.Append(text, index, found - index);
            builder.Append(replacement);
            index = found + token.Length;
        }

        return builder?.ToString() ?? text;
    }

    private static bool IsWholeAsciiToken(string text, int index, int length)
    {
        var previous = index - 1;
        var next = index + length;

        return (previous < 0 || !IsAsciiLetterOrDigit(text[previous])) &&
               (next >= text.Length || !IsAsciiLetterOrDigit(text[next]));
    }

    private static bool IsAsciiLetterOrDigit(char character)
    {
        return character >= 'A' && character <= 'Z' ||
               character >= 'a' && character <= 'z' ||
               character >= '0' && character <= '9';
    }

    internal static void KeepSpellBoxTextInside(SpellBox spellBox)
    {
        if (!spellBox)
        {
            return;
        }

        if (IsCanvasRebuildInProgress())
        {
            ScheduleSpellBoxTextFit(spellBox);
            return;
        }

        ApplySpellBoxTextFit(spellBox);
    }

    private static void ApplySpellBoxTextFit(SpellBox spellBox)
    {
        if (!spellBox)
        {
            return;
        }

        var layout = spellBox.GetComponent<SpellBoxLayoutState>() ??
                     spellBox.gameObject.AddComponent<SpellBoxLayoutState>();
        layout.Apply(spellBox);
        FitSpellBoxSourceTitle(spellBox);
    }

    internal static void BeginSpellBoxGridLayout(SpellsByLevelGroup group)
    {
        GetSpellBoxGridLayout(group.spellsTable, group)?.Begin();
    }

    internal static void EndSpellBoxGridLayout(SpellsByLevelGroup group)
    {
        GetSpellBoxGridLayout(group.spellsTable, group)?.End();
    }

    internal static void RestoreSpellBoxLayout(SpellBox box)
    {
        box.GetComponent<SpellBoxLayoutState>()?.Restore();
    }

    private static SpellBoxGridLayoutState GetSpellBoxGridLayout(Transform parent, SpellsByLevelGroup group = null)
    {
        var grid = parent ? parent.GetComponent<GridLayoutGroup>() : null;
        if (!grid)
        {
            return null;
        }

        var state = grid.GetComponent<SpellBoxGridLayoutState>() ??
                    grid.gameObject.AddComponent<SpellBoxGridLayoutState>();
        for (var ancestor = parent; ancestor && !group; ancestor = ancestor.parent)
        {
            group = ancestor.GetComponent<SpellsByLevelGroup>();
        }

        state.Capture(grid, group);
        return state;
    }

    private sealed class SpellBoxLayoutState : MonoBehaviour
    {
        private bool _captured;
        private float _titleHeight;
        private Vector2 _imageOffsetMin;
        private Vector2 _imageOffsetMax;
        private Vector2 _backgroundOffsetMin;
        private Vector2 _backgroundOffsetMax;
        private float _backgroundParentHeight;
        private bool _preserveAspect;
        private string _text;
        private float _height;
        private bool _activeSelf;
        private SpellBox _box;
        private SpellBoxGridLayoutState _grid;
        private float _nativeCardHeight;
        private float _nativeImageHeight;
        private float _minimumImageHeight;
        private readonly List<(RectTransform Transform, Vector2 Position, Graphic[] Graphics)> _statusGroups = [];
        private readonly Vector3[] _corners = new Vector3[4];

        internal float RequiredHeight { get; private set; }

        internal void Apply(SpellBox box)
        {
            var text = box.titleLabel?.TMP_Text;
            var image = box.spellImage;
            if (!text)
            {
                return;
            }

            if (!box.titleGroup || !box.titleTransform || !image)
            {
                var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
                state.Capture(text);
                ApplyCardTextFit(text, int.MaxValue, true, state.OriginalFontSizeMax, state);
                text.overflowMode = TextOverflowModes.Overflow;
                return;
            }

            var imageRect = image.rectTransform;
            _box = box;
            _activeSelf = box.gameObject.activeSelf;
            if (!_grid)
            {
                _grid = GetSpellBoxGridLayout(box.transform.parent);
            }
            if (!_captured)
            {
                _titleHeight = SpellBox.TitleGroupMinHeight;
                _imageOffsetMin = imageRect.offsetMin;
                _imageOffsetMax = imageRect.offsetMax;
                _preserveAspect = image.preserveAspect;
                if (box.titleBackground)
                {
                    var background = box.titleBackground.rectTransform;
                    _backgroundOffsetMin = background.offsetMin;
                    _backgroundOffsetMax = background.offsetMax;
                    _backgroundParentHeight = ((RectTransform)background.parent).rect.height;
                }

                _nativeCardHeight = _grid ? _grid.NativeCellHeight : box.RectTransform.rect.height;
                _nativeImageHeight = Mathf.Max(1f, _imageOffsetMax.y - _imageOffsetMin.y +
                    imageRect.parent.GetComponent<RectTransform>().rect.height *
                    (imageRect.anchorMax.y - imageRect.anchorMin.y));
                CaptureStatusGroup(box.preparationGroup);
                CaptureStatusGroup(box.selectecToLearnGroup);
                CaptureStatusGroup(box.availableToLearnGroup);
                CaptureStatusGroup(box.ritualGroup);
                CaptureStatusGroup(box.unlearnedGroup);
                _minimumImageHeight = Mathf.Max(_minimumImageHeight, _nativeImageHeight);
                _captured = true;
            }

            // Native Refresh keeps the non-hovered title background at one row,
            // while allowing its text to grow over the icon. Reserve the complete
            // title at its native font size, then move the icon with the background.
            var fitState = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
            fitState.Capture(text);
            var availableSize = new Vector2(text.rectTransform.rect.width, 0f);
            var cjkSpacing = ShouldUseCjkCompactLineSpacing(text);
            var measurementChanged = _text == null || !fitState.HasFitSignature(nameof(KeepSpellBoxTextInside),
                text, availableSize, 1f, 0f, cjkSpacing);
            if (measurementChanged)
            {
                ApplyCardTextFit(text, int.MaxValue, true, fitState.OriginalFontSizeMax, fitState);
                text.overflowMode = TextOverflowModes.Overflow;
                text.ForceMeshUpdate(true);
                _height = Mathf.Max(Mathf.Ceil(text.textBounds.size.y) + 8f, _titleHeight);
                RequiredHeight = _nativeCardHeight + _height - _titleHeight +
                                 _minimumImageHeight - _nativeImageHeight;
                _text = text.text;
                fitState.RememberFitSignature(nameof(KeepSpellBoxTextInside), text, availableSize, 1f, 0f,
                    cjkSpacing);
            }

            if (_grid && measurementChanged)
            {
                _grid.Refresh();
            }

            ApplyGeometry(_grid ? _grid.CellHeight : RequiredHeight);
        }

        internal void ApplyGeometry(float cardHeight)
        {
            if (!_captured || !_box)
            {
                return;
            }

            _box.RectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, cardHeight);
            var image = _box.spellImage;
            var imageRect = image.rectTransform;
            var cardGrowth = cardHeight - _nativeCardHeight;
            // A grid row shares one cell height. Align its artwork without stretching
            // short-title images or shrinking long-title images to fit that cell.
            var headerHeight = Mathf.Max(_height,
                _titleHeight + cardGrowth - (_minimumImageHeight - _nativeImageHeight));
            _box.titleGroup.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, headerHeight);
            _box.titleTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, headerHeight);
            var titleGrowth = headerHeight - _titleHeight;
            if (_box.titleBackground)
            {
                var background = _box.titleBackground.rectTransform;
                var parentGrowth = ((RectTransform)background.parent).rect.height - _backgroundParentHeight;
                // Keep the native background's overscan inside the title mask while
                // extending its visible plate with the complete shared header.
                background.offsetMin = _backgroundOffsetMin + Vector2.up *
                    (parentGrowth * (1f - background.anchorMin.y) - titleGrowth);
                background.offsetMax = _backgroundOffsetMax + Vector2.up *
                    (parentGrowth * (1f - background.anchorMax.y));
            }

            imageRect.offsetMin = _imageOffsetMin + Vector2.down * (cardGrowth * imageRect.anchorMin.y);
            imageRect.offsetMax = _imageOffsetMax + Vector2.up *
                (cardGrowth * (1f - imageRect.anchorMax.y) - titleGrowth);
            image.preserveAspect = _preserveAspect;
            FitStatusGroups(imageRect, Mathf.Abs(cardGrowth) <= PreferredSizeTolerance &&
                Mathf.Abs(titleGrowth) <= PreferredSizeTolerance);
        }

        private void CaptureStatusGroup(RectTransform group)
        {
            if (!group)
            {
                return;
            }

            var graphics = group.GetComponentsInChildren<Graphic>(true);
            _statusGroups.Add((group, group.anchoredPosition, graphics));
            var minimum = float.PositiveInfinity;
            var maximum = float.NegativeInfinity;
            foreach (var graphic in graphics)
            {
                if (!graphic)
                {
                    continue;
                }

                GetVerticalBounds(graphic.rectTransform, out var low, out var high);
                minimum = Mathf.Min(minimum, low);
                maximum = Mathf.Max(maximum, high);
            }

            if (!float.IsPositiveInfinity(minimum))
            {
                // Reserve every native status state before binding, including states
                // that become visible after the inactive card is first shown.
                _minimumImageHeight = Mathf.Max(_minimumImageHeight, maximum - minimum);
            }
        }

        private void FitStatusGroups(RectTransform image, bool restoreOnly)
        {
            GetVerticalBounds(image, out var imageMin, out var imageMax);
            foreach (var (transform, position, graphics) in _statusGroups)
            {
                if (!transform)
                {
                    continue;
                }

                transform.anchoredPosition = position;
                if (restoreOnly || !transform.gameObject.activeSelf)
                {
                    continue;
                }

                var minimum = float.PositiveInfinity;
                var maximum = float.NegativeInfinity;
                foreach (var graphic in graphics)
                {
                    if (!graphic || !graphic.enabled)
                    {
                        continue;
                    }

                    var active = true;
                    for (var ancestor = graphic.transform; ancestor && ancestor != transform; ancestor = ancestor.parent)
                    {
                        if (!ancestor.gameObject.activeSelf)
                        {
                            active = false;
                            break;
                        }
                    }

                    if (!active)
                    {
                        continue;
                    }

                    GetVerticalBounds(graphic.rectTransform, out var low, out var high);
                    minimum = Mathf.Min(minimum, low);
                    maximum = Mathf.Max(maximum, high);
                }

                if (float.IsPositiveInfinity(minimum))
                {
                    continue;
                }

                // Native status icons are siblings of the artwork. Keep their original size,
                // but move any icon that the expanded title would otherwise cover into the artwork.
                var lowerOffset = imageMin - minimum;
                var upperOffset = imageMax - maximum;
                var offset = lowerOffset <= upperOffset ? Mathf.Clamp(0f, lowerOffset, upperOffset) : upperOffset;
                if (Mathf.Abs(offset) <= PreferredSizeTolerance)
                {
                    continue;
                }

                var movement = _box.RectTransform.TransformVector(new Vector3(0f, offset, 0f));
                var shift = transform.parent.InverseTransformVector(movement);
                transform.anchoredPosition = position + new Vector2(shift.x, shift.y);
            }
        }

        private void GetVerticalBounds(RectTransform rect, out float minimum, out float maximum)
        {
            rect.GetWorldCorners(_corners);
            minimum = float.PositiveInfinity;
            maximum = float.NegativeInfinity;
            foreach (var corner in _corners)
            {
                var height = _box.RectTransform.InverseTransformPoint(corner).y;
                minimum = Mathf.Min(minimum, height);
                maximum = Mathf.Max(maximum, height);
            }
        }

        internal void Restore()
        {
            if (!_captured)
            {
                return;
            }

            _height = _titleHeight;
            RequiredHeight = _nativeCardHeight;
            _text = null;
            ApplyGeometry(_nativeCardHeight);
            _grid?.Refresh();
        }

        private void OnEnable()
        {
            var membershipChanged = _activeSelf != gameObject.activeSelf;
            _activeSelf = gameObject.activeSelf;
            if (_captured && _box && _text != null)
            {
                KeepSpellBoxTextInside(_box);
            }

            if (membershipChanged)
            {
                _grid?.Refresh();
            }
        }

        private void OnDisable()
        {
            // A hidden parent retains the same cards; its grid refreshes once on Show.
            // Only individually hidden cards change membership in the shared layout.
            if (_activeSelf == gameObject.activeSelf)
            {
                return;
            }

            _activeSelf = gameObject.activeSelf;
            _grid?.Refresh();
        }

        private void OnTransformParentChanged()
        {
            Restore();
            _grid = null;
        }
    }

    private sealed class SpellBoxGridLayoutState : MonoBehaviour
    {
        private GridLayoutGroup _grid;
        private SpellsByLevelGroup _group;
        private Vector2 _nativeCellSize;
        private int _nativeColumns;
        private float _nativeTableWidth;
        private float _nativeGroupWidth;
        private bool _binding;
        private bool _refreshing;

        internal float NativeCellHeight => _nativeCellSize.y;
        internal float CellHeight => _grid.cellSize.y;

        internal void Capture(GridLayoutGroup grid, SpellsByLevelGroup group)
        {
            if (_grid)
            {
                if (!_group && group)
                {
                    _group = group;
                    _nativeGroupWidth = group.RectTransform.rect.width;
                }

                return;
            }

            _grid = grid;
            _group = group;
            _nativeCellSize = grid.cellSize;
            CaptureBoundSize();
        }

        private void CaptureBoundSize()
        {
            _nativeColumns = _grid.constraintCount;
            _nativeTableWidth = ((RectTransform)_grid.transform).rect.width;
            _nativeGroupWidth = _group ? _group.RectTransform.rect.width : _nativeTableWidth;
        }

        internal void Begin()
        {
            RestoreNativeSize();
            _binding = true;
        }

        internal void End()
        {
            CaptureBoundSize();
            _binding = false;
            Refresh();
        }

        internal void Refresh()
        {
            if (_binding || _refreshing || !_grid || !_grid.gameObject.activeSelf)
            {
                return;
            }

            var height = _nativeCellSize.y;
            var count = 0;
            foreach (Transform child in _grid.transform)
            {
                if (!child.gameObject.activeSelf || !child.GetComponent<SpellBox>())
                {
                    continue;
                }

                count++;
                var layout = child.GetComponent<SpellBoxLayoutState>();
                if (layout)
                {
                    height = Mathf.Max(height, layout.RequiredHeight);
                }
            }

            var columns = _nativeColumns;
            // These native tables have a fixed height and scroll horizontally.
            // Fit rows to that height instead of letting taller cards escape the viewport.
            if (_group && _grid.constraint == GridLayoutGroup.Constraint.FixedColumnCount &&
                height > _nativeCellSize.y + PreferredSizeTolerance)
            {
                var available = ((RectTransform)_grid.transform).rect.height - _grid.padding.vertical;
                var rows = Mathf.Max(1, Mathf.FloorToInt((available + _grid.spacing.y) / (height + _grid.spacing.y)));
                columns = Mathf.Max(columns, Mathf.CeilToInt(count / (float)rows));
            }

            if (Mathf.Abs(_grid.cellSize.y - height) <= PreferredSizeTolerance &&
                _grid.constraintCount == columns)
            {
                return;
            }

            _refreshing = true;
            try
            {
                _grid.cellSize = new Vector2(_nativeCellSize.x, height);
                _grid.constraintCount = columns;
                var table = (RectTransform)_grid.transform;
                var expanded = height > _nativeCellSize.y + PreferredSizeTolerance;
                var width = expanded ? Mathf.Max(_nativeTableWidth,
                    _grid.padding.horizontal + columns * _grid.cellSize.x +
                    Mathf.Max(0, columns - 1) * _grid.spacing.x) : _nativeTableWidth;
                table.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
                if (_group)
                {
                    _group.RectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
                        expanded ? Mathf.Max(_nativeGroupWidth, width) : _nativeGroupWidth);
                }

                foreach (Transform child in _grid.transform)
                {
                    if (child.gameObject.activeSelf)
                    {
                        child.GetComponent<SpellBoxLayoutState>()?.ApplyGeometry(height);
                    }
                }

                LayoutRebuilder.ForceRebuildLayoutImmediate(table);
                RefreshScrollWidth();
            }
            finally
            {
                _refreshing = false;
            }
        }

        private void RefreshScrollWidth()
        {
            var table = _group ? _group.transform.parent as RectTransform : null;
            var layout = table ? table.GetComponent<HorizontalLayoutGroup>() : null;
            if (!layout || !table.gameObject.activeSelf)
            {
                return;
            }

            var fitter = table.GetComponent<ContentSizeFitter>();
            if (!fitter || fitter.horizontalFit == ContentSizeFitter.FitMode.Unconstrained)
            {
                var totalWidth = 0f;
                var lastWidth = 0f;
                foreach (Transform child in table)
                {
                    if (!child.gameObject.activeSelf || !child.GetComponent<SpellsByLevelGroup>())
                    {
                        continue;
                    }

                    lastWidth = ((RectTransform)child).rect.width + layout.spacing;
                    totalWidth += lastWidth;
                }

                var scroll = table.GetComponentInParent<ScrollRect>();
                totalWidth += scroll ? ((RectTransform)scroll.transform).rect.width - lastWidth :
                    layout.padding.horizontal - layout.spacing;
                table.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, Mathf.Max(0f, totalWidth));
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(table);
        }

        private void RestoreNativeSize()
        {
            if (!_grid)
            {
                return;
            }

            _grid.cellSize = _nativeCellSize;
            _grid.constraintCount = _nativeColumns;
            ((RectTransform)_grid.transform).SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, _nativeTableWidth);
            if (_group)
            {
                _group.RectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, _nativeGroupWidth);
            }
        }

        private void OnEnable()
        {
            Refresh();
        }

        private void OnDisable()
        {
            _binding = false;
        }
    }

    private static void FitSpellBoxSourceTitle(SpellBox spellBox)
    {
        var label = spellBox.autoPreparedTitle;
        var text = label?.TMP_Text;
        var group = spellBox.autoPreparedGroup;
        var card = spellBox.transform as RectTransform;

        if (!text || !group || !card)
        {
            FitSingleLine(label, TagMinFontScale, TagAbsoluteMinFontSize);
            return;
        }

        // Ordinary spells have no acquisition-source badge. Native Bind/Refresh
        // still calls this helper, but hidden or empty badges need no layout pass.
        if (!group.gameObject.activeSelf || string.IsNullOrEmpty(text.text))
        {
            return;
        }

        var layout = group.GetComponent<HorizontalLayoutGroup>();
        var extraWidth = layout ? layout.padding.horizontal :
            Mathf.Max(0f, group.rect.width - text.rectTransform.rect.width);

        if (layout)
        {
            var childCount = 0;

            foreach (Transform child in group)
            {
                if (!child.gameObject.activeSelf || child is not RectTransform childRect ||
                    child.GetComponent<LayoutElement>() is { ignoreLayout: true })
                {
                    continue;
                }

                childCount++;

                if (childRect != text.rectTransform)
                {
                    extraWidth += Mathf.Max(0f, LayoutUtility.GetPreferredWidth(childRect));
                }
            }

            extraWidth += Mathf.Max(0, childCount - 1) * layout.spacing;
        }
        var availableWidth = card.rect.width - extraWidth;

        if (availableWidth <= 0f)
        {
            return;
        }

        var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
        state.Capture(text);

        var compactSpacing = ShouldUseCjkCompactLineSpacing(text);
        if (state.HasFitSignature(nameof(FitSpellBoxSourceTitle), text,
                new Vector2(availableWidth, group.rect.height), TagMinFontScale, TagAbsoluteMinFontSize,
                compactSpacing))
        {
            return;
        }

        var preferredSize = GetPreferredSize(text, state.OriginalFontSizeMax, false, 1,
            state.OriginalLineSpacing, float.PositiveInfinity);
        var layoutElement = text.GetComponent<LayoutElement>() ?? text.gameObject.AddComponent<LayoutElement>();

        // Bound the native content-size fitter before fitting text; otherwise long source names grow past the card.
        layoutElement.minWidth = Mathf.Min(layoutElement.minWidth, availableWidth);
        layoutElement.preferredWidth = Mathf.Min(preferredSize.x + text.margin.x + text.margin.z, availableWidth);

        var wrappedSize = GetPreferredSize(text, state.OriginalFontSizeMax, true, 2,
            state.OriginalLineSpacing, availableWidth);
        var originalHeight = Mathf.Max(state.OriginalRectHeight, state.OriginalFontSizeMax);
        layoutElement.preferredHeight = Mathf.Clamp(wrappedSize.y + text.margin.y + text.margin.w,
            originalHeight, originalHeight * 2f);

        if (layout)
        {
            layout.childControlHeight = true;
        }

        if (group.GetComponent<ContentSizeFitter>() is { } fitter)
        {
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(group);
        FitCardTitle(label, TagMinFontScale, TagAbsoluteMinFontSize);
        state.RememberFitSignature(nameof(FitSpellBoxSourceTitle), text,
            new Vector2(availableWidth, group.rect.height), TagMinFontScale, TagAbsoluteMinFontSize,
            compactSpacing);
    }

    private static void ScheduleSpellBoxTextFit(SpellBox spellBox)
    {
        if (!spellBox.gameObject.activeInHierarchy)
        {
            ApplySpellBoxTextFit(spellBox);
            return;
        }

        var runner = spellBox.GetComponent<DeferredSpellBoxTextFit>() ??
                     spellBox.gameObject.AddComponent<DeferredSpellBoxTextFit>();

        runner.Schedule(spellBox);
    }

    private static bool IsCanvasRebuildInProgress()
    {
        return CanvasUpdateRegistry.IsRebuildingLayout() || CanvasUpdateRegistry.IsRebuildingGraphics();
    }

    internal static void FitCharacterStatBox(CharacterStatBox box)
    {
        if (!box)
        {
            return;
        }

        FitSingleLine(box.titleLabel, StatTitleMinFontScale, StatTitleAbsoluteMinFontSize);
        FitSingleLine(box.ValueLabel, StatValueMinFontScale, StatValueAbsoluteMinFontSize);
    }

    internal static void KeepCharacterStatsPanelTextInside(CharacterStatsPanel panel)
    {
        if (!panel)
        {
            return;
        }

        FitCharacterStatBox(panel.armorClassBox);
        FitCharacterStatBox(panel.initiativeBox);
        FitCharacterStatBox(panel.moveBox);
        FitCharacterStatBox(panel.proficiencyBox);
        FitCharacterStatBox(panel.hitPointBox);
        FitCharacterStatBox(panel.hitDiceBox);
        FitSingleLine(panel.healthLabel, StatValueMinFontScale, StatValueAbsoluteMinFontSize);
        FitSingleLine(panel.maxHealthLabel, StatValueMinFontScale, StatValueAbsoluteMinFontSize);
    }

    private sealed class VerticalGlyphRule
    {
        internal VerticalGlyphRule(string[] preferredCandidates, string forcedFallback = null)
        {
            PreferredCandidates = preferredCandidates;
            ForcedFallback = forcedFallback;
        }

        internal string ForcedFallback { get; }

        internal string[] PreferredCandidates { get; }
    }

    private sealed class SettingKeyMappingLayoutState : MonoBehaviour
    {
        private readonly List<(TMP_Text Text, string Value, TMP_FontAsset Font, bool Active)> _texts = [];
        private SettingKeyMappingItem _row;
        private RectTransform _table;
        private TMP_Text _separator;
        private LayoutElement _element;
        private float _rowHeight;
        private float _boxHeight;
        private float _captionHeight;
        private float _boxWidth;
        private float _leftInset;
        private float _rightInset;
        private float _verticalInset;
        private float _gap;
        private float _minimumHeight;
        private float _preferredHeight;
        private float _lastWidth = -1f;
        private bool _lastSecondary;
        private bool _dirty;
        private int _deferredFrames;

        internal void Schedule(SettingKeyMappingItem row)
        {
            _row = row;
            _dirty = true;
            _deferredFrames = DeferredSingleLineFitFrames;
        }

        private void LateUpdate()
        {
            if (!_row || !_row.gameObject.activeInHierarchy || IsCanvasRebuildInProgress())
            {
                return;
            }

            if (_deferredFrames > 0)
            {
                _deferredFrames--;
                return;
            }

            var rect = _row.RectTransform;
            var width = rect.rect.width;
            var secondary = _row.bindingBoxes.Length > 1 && _row.bindingBoxes[1].gameObject.activeSelf;
            if (width <= 0f || !_dirty && !HasChanged(width, secondary))
            {
                return;
            }

            if (!_table)
            {
                var caption = _row.TitleLabel.RectTransform;
                _table = _row.bindingBoxes[0].parent as RectTransform;
                _separator = _row.orSeparator.GetComponent<TMP_Text>();
                if (!_table || !_separator)
                {
                    return;
                }

                _rowHeight = rect.rect.height;
                _boxHeight = _row.bindingBoxes[0].rect.height;
                _boxWidth = _row.bindingBoxes[0].rect.width;
                _captionHeight = caption.rect.height;
                var captionLeft = rect.InverseTransformPoint(caption.TransformPoint(caption.rect.min)).x;
                var tableRight = rect.InverseTransformPoint(_table.TransformPoint(_table.rect.max)).x;
                _leftInset = Mathf.Max(0f, captionLeft - rect.rect.xMin);
                _rightInset = Mathf.Max(0f, rect.rect.xMax - tableRight);
                _verticalInset = Mathf.Max(0f, (_rowHeight - Mathf.Max(_captionHeight, _boxHeight)) / 2f);
                var group = _table.GetComponent<HorizontalLayoutGroup>();
                _gap = group ? Mathf.Max(0f, group.spacing) : 10f;
                if (group)
                {
                    group.enabled = false;
                }

                if (_table.GetComponent<ContentSizeFitter>() is { } fitter)
                {
                    fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
                    fitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;
                }

                _element = _row.GetComponent<LayoutElement>() ?? _row.gameObject.AddComponent<LayoutElement>();
                _minimumHeight = _element.minHeight;
                _preferredHeight = _element.preferredHeight;
                AddText(_row.TitleLabel.TMP_Text);
                AddText(_separator);
                foreach (var label in _row.bindingLabels)
                {
                    AddText(label.TMP_Text);
                }

                foreach (var label in _row.unboundLabels)
                {
                    AddText(label.TMP_Text);
                }
            }

            var title = _row.TitleLabel.TMP_Text;
            Prepare(title, true);
            Prepare(_separator, false);
            var separatorWidth = Mathf.Ceil(_separator.GetPreferredValues(_separator.text).x + 2f);
            var count = secondary ? 2 : 1;
            var widths = new float[count];
            var controlsWidth = secondary ? separatorWidth + _gap * 2f : 0f;
            for (var i = 0; i < count; i++)
            {
                var text = BindingText(i);
                Prepare(text, false);
                widths[i] = Mathf.Max(_boxWidth, Mathf.Ceil(text.GetPreferredValues(text.text).x + 12f));
                controlsWidth += widths[i];
            }

            var innerWidth = Mathf.Max(1f, width - _leftInset - _rightInset);
            var captionWidth = innerWidth - controlsWidth - _gap * 2f;
            // Reserve a readable caption column. Long chords get the full row below
            // it instead of spilling into the separator or shrinking the font.
            var nativeControlsWidth = _boxWidth * count + (secondary ? separatorWidth + _gap * 2f : 0f);
            var stacked = captionWidth < innerWidth * 0.3f ||
                          controlsWidth > nativeControlsWidth + PreferredSizeTolerance &&
                          title.GetPreferredValues(title.text).x > captionWidth;
            if (stacked)
            {
                captionWidth = innerWidth;
            }

            if (controlsWidth > innerWidth)
            {
                var available = Mathf.Max(1f, innerWidth - (secondary ? separatorWidth + _gap * 2f : 0f));
                var total = controlsWidth - (secondary ? separatorWidth + _gap * 2f : 0f);
                for (var i = 0; i < count; i++)
                {
                    widths[i] *= available / total;
                }

                controlsWidth = innerWidth;
            }

            var controlsHeight = _boxHeight;
            for (var i = 0; i < count; i++)
            {
                var text = BindingText(i);
                Prepare(text, true);
                var preferred = GetPreferredSize(text, text.fontSize, true, int.MaxValue, text.lineSpacing,
                    Mathf.Max(1f, widths[i] - 12f));
                controlsHeight = Mathf.Max(controlsHeight, Mathf.Ceil(preferred.y + 4f));
            }

            controlsHeight = Mathf.Max(controlsHeight, _separator.GetPreferredValues(_separator.text).y);
            var captionSize = GetPreferredSize(title, title.fontSize, true, int.MaxValue, title.lineSpacing,
                captionWidth);
            var captionHeight = Mathf.Max(_captionHeight, Mathf.Ceil(captionSize.y));
            var contentHeight = stacked ? captionHeight + _gap + controlsHeight :
                Mathf.Max(captionHeight, controlsHeight);
            var height = Mathf.Max(_rowHeight, contentHeight + _verticalInset * 2f);
            _element.minHeight = Mathf.Max(_minimumHeight, height);
            _element.preferredHeight = Mathf.Max(_preferredHeight, height);
            rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            Place(title.rectTransform, _leftInset,
                stacked ? _verticalInset + controlsHeight + _gap : (height - captionHeight) / 2f,
                captionWidth, captionHeight);
            Place(_table, stacked ? _leftInset : width - _rightInset - controlsWidth,
                stacked ? _verticalInset : (height - controlsHeight) / 2f, controlsWidth, controlsHeight);
            Place(_row.bindingBoxes[0], 0f, 0f, widths[0], controlsHeight);
            if (secondary)
            {
                Place(_row.orSeparator, widths[0] + _gap, 0f, separatorWidth, controlsHeight);
                Place(_row.bindingBoxes[1], widths[0] + separatorWidth + _gap * 2f, 0f,
                    widths[1], controlsHeight);
            }

            _lastWidth = width;
            _lastSecondary = secondary;
            for (var i = 0; i < _texts.Count; i++)
            {
                var text = _texts[i].Text;
                _texts[i] = (text, text.text, text.font, text.isActiveAndEnabled);
            }

            _dirty = false;
            if (rect.parent is RectTransform settingsTable)
            {
                LayoutRebuilder.MarkLayoutForRebuild(settingsTable);
            }
        }

        private TMP_Text BindingText(int index)
        {
            return _row.bindingLabels[index].gameObject.activeSelf
                ? _row.bindingLabels[index].TMP_Text
                : _row.unboundLabels[index].TMP_Text;
        }

        private void AddText(TMP_Text text)
        {
            Prepare(text, true);
            _texts.Add((text, null, null, false));
        }

        private bool HasChanged(float width, bool secondary)
        {
            if (Mathf.Abs(width - _lastWidth) >= PreferredSizeTolerance || secondary != _lastSecondary)
            {
                return true;
            }

            foreach (var (text, value, font, active) in _texts)
            {
                if (text.text != value || text.font != font || text.isActiveAndEnabled != active)
                {
                    return true;
                }
            }

            return false;
        }

        private static void Prepare(TMP_Text text, bool wrap)
        {
            var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
            state.Capture(text);
            text.enableAutoSizing = false;
            text.fontSize = state.OriginalFontSizeMax;
            text.enableWordWrapping = wrap;
            text.maxVisibleCharacters = int.MaxValue;
            text.maxVisibleLines = int.MaxValue;
            text.overflowMode = TextOverflowModes.Overflow;
            text.lineSpacing = state.OriginalLineSpacing;
        }

        private static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.zero;
            rect.anchoredPosition = new Vector2(x, y);
            rect.sizeDelta = new Vector2(width, height);
        }
    }

    private sealed class SettingCaptionLayoutState : MonoBehaviour
    {
        private GuiBehaviour _row;
        private TMP_Text _text;
        private TextFitState _textState;
        private LayoutElement _element;
        private float _rowHeight;
        private float _captionHeight;
        private float _minimumHeight;
        private float _preferredHeight;
        private RectTransform _radioTable;
        private float _radioTableHeight;
        private float _extraHeight;
        private float _lastWidth = -1f;
        private string _lastText;
        private TMP_FontAsset _lastFont;
        private bool _dirty;
        private int _deferredFrames;

        internal void Schedule(GuiBehaviour row, TMP_Text text)
        {
            _row = row;
            _text = text;
            _dirty = true;
            // Native derived Bind methods and the parent layout finish after ApplyText.
            _deferredFrames = DeferredSingleLineFitFrames;
        }

        private void Invalidate()
        {
            _dirty = true;
        }

        private void LateUpdate()
        {
            if (!_row || !_text || !_row.gameObject.activeInHierarchy ||
                (!_text.isActiveAndEnabled && _row is not SettingRadioListItem) || IsCanvasRebuildInProgress())
            {
                return;
            }

            if (_deferredFrames > 0)
            {
                _deferredFrames--;
                return;
            }

            var caption = _text.rectTransform;
            var width = caption.rect.width;
            if (width <= 0f || string.IsNullOrEmpty(_text.text) ||
                !_dirty && Mathf.Abs(width - _lastWidth) < PreferredSizeTolerance &&
                _lastText == _text.text && _lastFont == _text.font)
            {
                return;
            }

            if (!_textState)
            {
                _textState = _text.GetComponent<TextFitState>() ?? _text.gameObject.AddComponent<TextFitState>();
                _textState.Capture(_text);
                _rowHeight = _row.RectTransform.rect.height;
                _captionHeight = caption.rect.height;
                _element = _row.GetComponent<LayoutElement>() ?? _row.gameObject.AddComponent<LayoutElement>();
                _minimumHeight = _element.minHeight;
                _preferredHeight = _element.preferredHeight;
                if (_row is SettingRadioListItem owner)
                {
                    _radioTable = owner.togglesTable;
                    _radioTableHeight = _radioTable ? _radioTable.rect.height : 0f;
                }
            }

            _text.enableAutoSizing = false;
            _text.fontSize = _textState.OriginalFontSizeMax;
            _text.enableWordWrapping = true;
            _text.maxVisibleLines = int.MaxValue;
            _text.maxVisibleCharacters = int.MaxValue;
            _text.overflowMode = TextOverflowModes.Overflow;
            _text.lineSpacing = _textState.OriginalLineSpacing;

            var preferred = _text.isActiveAndEnabled
                ? GetPreferredSize(_text, _text.fontSize, true, int.MaxValue, _text.lineSpacing, width)
                : Vector2.zero;
            var captionHeight = Mathf.Max(_captionHeight,
                Mathf.Ceil(preferred.y + _text.margin.y + _text.margin.w));
            var rowHeight = _rowHeight;
            var radioTableHeight = _radioTableHeight;
            var extraHeight = captionHeight - _captionHeight;
            var choicesExtraHeight = 0f;
            if (_row is SettingRadioListItem radio && radio.settingTypeRadioListAttribute != null)
            {
                rowHeight = radio.settingTypeRadioListAttribute.DisplayHeader
                    ? radio.expandedHeight
                    : radio.regularHeight;

                if (_radioTable)
                {
                    // A pooled radio can change its native header mode on Bind.
                    // Stretched tables follow that base height; fixed tables do not.
                    radioTableHeight += (rowHeight - _rowHeight) *
                                        (_radioTable.anchorMax.y - _radioTable.anchorMin.y);
                }

                if (_radioTable)
                {
                    foreach (Transform child in _radioTable)
                    {
                        if (child.gameObject.activeSelf &&
                            child.GetComponent<SettingCaptionLayoutState>() is { } choiceLayout &&
                            choiceLayout._text && choiceLayout._text.isActiveAndEnabled)
                        {
                            choicesExtraHeight = Mathf.Max(choicesExtraHeight, choiceLayout._extraHeight);
                        }
                    }
                }

                // Captions and radio choices occupy parallel columns. Preserve their
                // native insets and reserve the height required by the taller column.
                extraHeight = Mathf.Max(extraHeight, choicesExtraHeight);
            }

            rowHeight += extraHeight;
            _element.minHeight = Mathf.Max(_minimumHeight, rowHeight);
            _element.preferredHeight = Mathf.Max(_preferredHeight, rowHeight);
            _row.RectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, rowHeight);
            if (_radioTable)
            {
                // Resize the parent first: a vertically stretched table must not
                // receive the same extra height twice when the row subsequently grows.
                _radioTable.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical,
                    radioTableHeight + choicesExtraHeight);
                LayoutRebuilder.MarkLayoutForRebuild(_radioTable);
            }

            // Keep the native caption width: controls already occupy the remaining column.
            caption.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, captionHeight);
            LayoutRebuilder.MarkLayoutForRebuild(_row.RectTransform);
            if (_row.RectTransform.parent is RectTransform table)
            {
                LayoutRebuilder.MarkLayoutForRebuild(table);
            }

            _lastWidth = width;
            _lastText = _text.text;
            _lastFont = _text.font;
            _extraHeight = extraHeight;
            _dirty = false;

            if (_row is SettingRadioChoice &&
                _row.GetComponentInParent<SettingRadioListItem>() is { } radioOwner)
            {
                radioOwner.GetComponent<SettingCaptionLayoutState>()?.Invalidate();
            }
        }
    }

    private sealed class MultiplayerRoomColumnsLayoutState : MonoBehaviour
    {
        private const float ColumnGap = 12f;
        private readonly List<RoomHeaderColumn> _columns = [];
        private readonly List<RectTransform> _columnRects = [];
        private JoinGameSubpanel _panel;
        private RectTransform _header;
        private HorizontalLayoutGroup _headerLayout;
        private RectOffset _headerPadding;
        private RectTransform _scroll;
        private float _nativeWidth;
        private float _nativeHeight;
        private Vector2 _scrollOffsetMax;
        private float _lastWidth;
        private int _lastRows;
        private string _lastLanguage;
        private bool _dirty;
        private float[] _columnWidths;
        private float[] _minimumWidths;
        private float[] _preferredWidths;

        internal void Schedule(JoinGameSubpanel panel)
        {
            _panel = panel;
            _dirty = true;
        }

        private bool Initialize()
        {
            _scroll = (RectTransform)_panel.onlineRoomsScrollview.transform;

            // ApplyText can run before the native hierarchy has a usable size.
            // Capture its baseline only after layout, and retry while it is incomplete.
            foreach (Transform child in _scroll.parent)
            {
                if (child == _scroll || child is not RectTransform candidate || candidate.rect.width <= 0f)
                {
                    continue;
                }

                var labels = new List<GuiLabel>();
                foreach (Transform title in candidate)
                {
                    if (title.GetComponent<GuiLabel>() is { TMP_Text: { } text } label && text)
                    {
                        labels.Add(label);
                    }
                }

                if (labels.Count < 3)
                {
                    continue;
                }

                _header = candidate;
                _headerLayout = candidate.GetComponent<HorizontalLayoutGroup>();
                if (_headerLayout)
                {
                    _headerPadding = new RectOffset(_headerLayout.padding.left, _headerLayout.padding.right,
                        _headerLayout.padding.top, _headerLayout.padding.bottom);
                }
                var roomPrefab = _panel.onlineRoomPrefab
                    ? _panel.onlineRoomPrefab.GetComponent<RectTransform>()
                    : null;
                var tablePadding = _panel.onlineRoomsTable.GetComponent<LayoutGroup>()?.padding.horizontal ?? 0;
                // Fixed row cells keep their prefab width even when the menu initially
                // opens at a narrower size. Use the same baseline for header and rows.
                _nativeWidth = Mathf.Max(candidate.rect.width, roomPrefab ? roomPrefab.rect.width + tablePadding : 0f);
                _nativeHeight = candidate.rect.height;
                _scrollOffsetMax = _scroll.offsetMax;
                foreach (var label in labels)
                {
                    _columns.Add(new RoomHeaderColumn(label.TMP_Text));
                }

                _columns.Sort((left, right) => left.NativeLeft.CompareTo(right.NativeLeft));
                var roomLine = _panel.onlineRoomPrefab ? _panel.onlineRoomPrefab.GetComponent<OnlineRoomLine>() : null;
                for (var index = 0; index < _columns.Count; index++)
                {
                    var column = _columns[index];
                    column.MinimumControlWidth = GetRoomControlWidth(roomLine, index);
                    _columnRects.Add(column.Rect);
                }
                _columnWidths = new float[_columns.Count];
                _minimumWidths = new float[_columns.Count];
                _preferredWidths = new float[_columns.Count];
                return true;
            }

            return false;
        }

        private void OnEnable()
        {
            _dirty = true;
        }

        private void LateUpdate()
        {
            if (!_panel || !gameObject.activeInHierarchy || (!_header && !Initialize()))
            {
                return;
            }

            var width = _header.rect.width;
            var language = LocalizationManager.CurrentLanguageCode;
            var rows = _panel.onlineRoomsTable.childCount;
            var changed = _dirty || Mathf.Abs(width - _lastWidth) >= PreferredSizeTolerance ||
                          _lastLanguage != language || _lastRows != rows;
            foreach (var column in _columns)
            {
                changed |= column.Text.text != column.LastText || column.Text.font != column.LastFont;
            }

            if (!changed || width <= 0f)
            {
                return;
            }

            var scale = Mathf.Min(1f, width / _nativeWidth);
            if (_headerLayout)
            {
                // Header and data cells share the measured column boundaries. Native
                // fixed-width child placement must not overwrite those boundaries.
                _headerLayout.enabled = false;
            }
            var gap = ColumnGap * scale;
            var left = _columns[0].NativeLeft * scale;
            var rightPadding = _headerLayout ? _headerPadding.right * scale : gap;
            FitColumnWidths(Mathf.Max(1f, width - left - rightPadding - gap * (_columns.Count - 1)), scale);
            var height = _nativeHeight;
            for (var index = 0; index < _columns.Count; index++)
            {
                var column = _columns[index];
                column.Rect.SetInsetAndSizeFromParentEdge(RectTransform.Edge.Left, left,
                    _columnWidths[index]);
                left += _columnWidths[index] + gap;
                var text = column.Text;
                text.enableAutoSizing = false;
                text.autoSizeTextContainer = false;
                text.enableWordWrapping = true;
                text.maxVisibleLines = int.MaxValue;
                text.overflowMode = TextOverflowModes.Truncate;
                text.alignment = TextAlignmentOptions.TopLeft;
                text.fontSize = column.NativeFontSize;
                var contentWidth = Mathf.Max(1f, column.Rect.rect.width - text.margin.x - text.margin.z);
                var preferred = GetPreferredSize(text, column.NativeFontSize, true, int.MaxValue,
                    column.NativeLineSpacing, contentWidth);
                height = Mathf.Max(height, Mathf.Ceil(preferred.y + text.margin.y + text.margin.w + 2f));
                column.LastText = text.text;
                column.LastFont = text.font;
            }

            _header.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
            foreach (var column in _columns)
            {
                column.Rect.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
                column.Text.SetLayoutDirty();
                column.Text.SetVerticesDirty();
            }

            // Reserve the complete wrapped header without moving the search controls
            // or reducing row hit areas. Always derive this from the native offset.
            _scroll.offsetMax = _scrollOffsetMax - new Vector2(0f, height - _nativeHeight);
            // The table positions newly bound rows during the canvas layout pass.
            // Resolve that placement before converting header edges into row coordinates.
            LayoutRebuilder.ForceRebuildLayoutImmediate(_panel.onlineRoomsTable);
            foreach (var line in _panel.onlineRoomsTable.GetComponentsInChildren<OnlineRoomLine>(true))
            {
                var row = line.GetComponent<MultiplayerRoomRowLayoutState>() ??
                          line.gameObject.AddComponent<MultiplayerRoomRowLayoutState>();
                row.Apply(line, _columnRects);
            }

            _lastWidth = width;
            _lastRows = rows;
            _lastLanguage = language;
            _dirty = false;
        }

        private void FitColumnWidths(float available, float scale)
        {
            var minimum = 0f;
            foreach (var column in _columns)
            {
                var preferred = GetPreferredSize(column.Text, column.NativeFontSize, false, 1,
                    column.NativeLineSpacing, float.PositiveInfinity);
                column.SingleLineWidth = preferred.x + column.Text.margin.x + column.Text.margin.z + 4f;
                column.SingleLineHeight = preferred.y;
                minimum += Mathf.Max(column.MinimumControlWidth, column.SingleLineWidth);
            }

            var wrap = minimum > available;
            minimum = 0f;
            var extra = 0f;
            for (var index = 0; index < _columns.Count; index++)
            {
                var column = _columns[index];
                var captionWidth = wrap ? GetTwoLineWidth(column) : column.SingleLineWidth;
                _minimumWidths[index] = Mathf.Max(column.MinimumControlWidth, captionWidth);
                _preferredWidths[index] = Mathf.Max(_minimumWidths[index], column.NativeWidth * scale);
                minimum += _minimumWidths[index];
                extra += _preferredWidths[index] - _minimumWidths[index];
            }

            for (var index = 0; index < _columns.Count; index++)
            {
                // Give each complete caption priority, then return surplus width to
                // the native large text columns instead of leaving it unused there.
                _columnWidths[index] = minimum > available
                    ? Mathf.Max(1f, _minimumWidths[index] * available / minimum)
                    : _minimumWidths[index] + (available - minimum) *
                      (extra > 0f ? (_preferredWidths[index] - _minimumWidths[index]) / extra : 1f / _columns.Count);
            }
        }

        private static float GetTwoLineWidth(RoomHeaderColumn column)
        {
            var margin = column.Text.margin.x + column.Text.margin.z;
            var low = 1f;
            var high = Mathf.Max(1f, column.SingleLineWidth - margin);
            for (var iteration = 0; iteration < CardFitSearchIterations; iteration++)
            {
                var middle = (low + high) * 0.5f;
                var size = GetPreferredSize(column.Text, column.NativeFontSize, true, int.MaxValue,
                    column.NativeLineSpacing, middle);
                if (size.y <= column.SingleLineHeight * 2f + 2f)
                {
                    high = middle;
                }
                else
                {
                    low = middle;
                }
            }

            return high + margin + 4f;
        }

        private static float GetRoomControlWidth(OnlineRoomLine line, int index)
        {
            if (!line)
            {
                return 1f;
            }

            return index switch
            {
                1 => Mathf.Max(line.typeNewImage.rectTransform.rect.width, line.typeSavedImage.rectTransform.rect.width),
                2 => ((RectTransform)line.crossplayToggle.transform).rect.width,
                3 => Mathf.Max(line.lockedImage.rectTransform.rect.width, line.unlockedImage.rectTransform.rect.width),
                _ => 1f
            };
        }

        private sealed class RoomHeaderColumn(TMP_Text text)
        {
            internal TMP_Text Text { get; } = text;
            internal RectTransform Rect { get; } = text.rectTransform;
            internal float NativeLeft { get; } =
                ((RectTransform)text.rectTransform.parent).InverseTransformPoint(
                    text.rectTransform.TransformPoint(text.rectTransform.rect.min)).x -
                ((RectTransform)text.rectTransform.parent).rect.xMin;
            internal float NativeFontSize { get; } = text.fontSize;
            internal float NativeLineSpacing { get; } = text.lineSpacing;
            internal float NativeWidth { get; } = text.rectTransform.rect.width;
            internal float MinimumControlWidth { get; set; }
            internal float SingleLineWidth { get; set; }
            internal float SingleLineHeight { get; set; }
            internal string LastText { get; set; }
            internal TMP_FontAsset LastFont { get; set; }
        }
    }

    private sealed class MultiplayerRoomRowLayoutState : MonoBehaviour
    {
        private readonly List<(RectTransform Rect, float Width, int Index, bool Stretch)> _columns = [];
        private readonly List<(TMP_Text Text, Vector4 Margin)> _textMargins = [];
        private HorizontalLayoutGroup _layout;

        internal void Apply(OnlineRoomLine line, IReadOnlyList<RectTransform> headers)
        {
            if (_columns.Count == 0)
            {
                _layout = line.GetComponent<HorizontalLayoutGroup>();
                if (!_layout)
                {
                    return;
                }

                AddColumn(line.sessionNameLabel.RectTransform, 0, true);
                AddColumn(line.typeNewImage.rectTransform, 1, false);
                AddColumn(line.typeSavedImage.rectTransform, 1, false);
                AddColumn((RectTransform)line.crossplayToggle.transform, 2, false);
                AddColumn(line.lockedImage.rectTransform, 3, false);
                AddColumn(line.unlockedImage.rectTransform, 3, false);
                AddColumn(line.playersLabel.RectTransform, 4, true);
                AddColumn(line.campaignLabel.RectTransform, 5, true);
            }

            _layout.enabled = false;
            // Only horizontal placement is custom. Preserve the native vertical
            // alignment even when a row is fitted before its first canvas layout.
            _layout.CalculateLayoutInputHorizontal();
            _layout.CalculateLayoutInputVertical();
            _layout.SetLayoutVertical();
            foreach (var (rect, width, index, stretch) in _columns)
            {
                if (index >= headers.Count)
                {
                    continue;
                }

                var header = headers[index];
                var parent = (RectTransform)rect.parent;
                var left = parent.InverseTransformPoint(header.TransformPoint(header.rect.xMin, 0, 0)).x - parent.rect.xMin;
                var right = parent.InverseTransformPoint(header.TransformPoint(header.rect.xMax, 0, 0)).x - parent.rect.xMin;
                rect.SetInsetAndSizeFromParentEdge(RectTransform.Edge.Left, left,
                    stretch ? Mathf.Max(1f, right - left) : width);
            }

            // TMP measures glyph advances, but fallback glyphs can extend beyond
            // them. Keep a small inset inside the shared data-column boundaries.
            foreach (var (text, margin) in _textMargins)
            {
                text.margin = new Vector4(margin.x + 2f, margin.y, margin.z + 2f, margin.w);
            }

            FitConstrainedSingleLine(line.sessionNameLabel, TagMinFontScale, TagAbsoluteMinFontSize);
            FitConstrainedSingleLine(line.playersLabel, StatValueMinFontScale, StatValueAbsoluteMinFontSize);
            FitConstrainedSingleLine(line.campaignLabel, TagMinFontScale, TagAbsoluteMinFontSize);
            LayoutRebuilder.ForceRebuildLayoutImmediate(line.RectTransform);

            return;

            void AddColumn(RectTransform rect, int index, bool stretch)
            {
                _columns.Add((rect, rect.rect.width, index, stretch));
                if (stretch && rect.GetComponent<TMP_Text>() is { } text)
                {
                    _textMargins.Add((text, text.margin));
                }
            }
        }
    }

    private sealed class SettingsTabsLayoutState : MonoBehaviour
    {
        private readonly List<(SettingsTabToggle Tab, float Width)> _tabs = [];
        private SettingsPanel _panel;
        private ScrollRect _scroll;
        private HorizontalLayoutGroup _layout;
        private float _originalSpacing;
        private float _lastWidth;
        private int _lastPadding;
        private string _lastLanguage;
        private bool _lastGamepad;
        private bool _dirty;

        internal void Schedule(SettingsPanel panel)
        {
            if (!_panel)
            {
                _panel = panel;
                _scroll = panel.tabTogglesContainer.GetComponentInParent<ScrollRect>();
                _layout = panel.tabTogglesContainer.GetComponent<HorizontalLayoutGroup>();
                _originalSpacing = _layout ? _layout.spacing : 0f;
            }

            _dirty = true;
        }

        private void LateUpdate()
        {
            if (!_panel || !_panel.Visible || !_scroll || !_layout)
            {
                return;
            }

            // The native viewport follows the content fitter. The scroll view itself
            // retains the panel's available width, including after a language change.
            var viewport = (RectTransform)_scroll.transform;
            var wrapper = _layout.transform.parent.GetComponent<HorizontalLayoutGroup>();
            var padding = _layout.padding.horizontal + (wrapper ? wrapper.padding.horizontal : 0);
            var width = viewport.rect.width - padding;
            var language = LocalizationManager.CurrentLanguageCode;

            if (width <= 0f || (!_dirty && Mathf.Abs(width - _lastWidth) < PreferredSizeTolerance &&
                                padding == _lastPadding && _lastLanguage == language &&
                                _lastGamepad == Gui.GamepadActive))
            {
                return;
            }

            _dirty = false;
            _lastWidth = width;
            _lastPadding = padding;
            _lastLanguage = language;
            _lastGamepad = Gui.GamepadActive;
            _tabs.Clear();
            var totalWidth = 0f;

            foreach (var tab in _panel.tabToggles.Values)
            {
                if (!tab || !tab.gameObject.activeSelf || !tab.title?.TMP_Text)
                {
                    continue;
                }

                var text = tab.title.TMP_Text;
                var state = text.GetComponent<TextFitState>() ?? text.gameObject.AddComponent<TextFitState>();
                state.Capture(text);
                text.enableAutoSizing = false;
                text.fontSize = state.OriginalFontSizeMax;
                var preferredWidth = Mathf.Max(1f, text.GetPreferredValues(text.text).x);
                _tabs.Add((tab, preferredWidth));
                totalWidth += preferredWidth;
            }

            if (_tabs.Count == 0)
            {
                return;
            }

            // The native content fitter sizes the strip from all localized titles, but
            // leaves its fixed gaps unchanged when that strip exceeds the scroll viewport.
            var gaps = _tabs.Count - 1;
            _layout.spacing = gaps > 0
                ? Mathf.Clamp((width - totalWidth) / gaps, Mathf.Max(0f, _originalSpacing * 0.25f),
                    Mathf.Max(0f, _originalSpacing))
                : _originalSpacing;
            var scale = Mathf.Min(1f, Mathf.Max(0f, width - gaps * _layout.spacing) / totalWidth);

            foreach (var (tab, preferredWidth) in _tabs)
            {
                var tabWidth = preferredWidth * scale;
                tab.RectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, tabWidth);
                tab.selectionBar.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, tabWidth);
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(_panel.tabTogglesContainer);

            foreach (var (tab, _) in _tabs)
            {
                ApplyConstrainedSingleLineFit(tab.title.TMP_Text, TagMinFontScale, TagAbsoluteMinFontSize);
            }

            if (_scroll.content)
            {
                LayoutRebuilder.ForceRebuildLayoutImmediate(_scroll.content);
            }

            _scroll.horizontalNormalizedPosition = 0f;
        }
    }

    private sealed class SubclassPreviewLayoutState : MonoBehaviour
    {
        private ArchetypesPreviewModal _modal;
        private GridLayoutGroup _grid;
        private RectTransform _table;
        private RectTransform _viewport;
        private ScrollRect _scroll;
        private RectTransform _features;
        private RectTransform _panel;
        private RectTransform _canvas;
        private RectTransform[] _closeControls;
        private LayoutElement _viewportLayout;
        private LayoutElement _featuresLayout;
        private float _nativeFeatureHeight;
        private float _nativeContentHeight;
        private float _panelOverhead;
        private float _nativePanelWidth;
        private Vector2 _nativePanelPosition;
        private float _controlsAbovePanel;
        private float _controlsBelowPanel;
        private Vector2 _nativeCell;
        private Vector2 _nativeSpacing;
        private float _nativeHeight;
        private int _lastSignature;
        private int _frames;
        private GameObject _lastSelected;
        private bool _applying;
        private BaseSelectionSlot[] _slots = [];
        private Vector2 _focusExtent;

        internal void Bind(ArchetypesPreviewModal modal)
        {
            if (!_modal)
            {
                _modal = modal;
                _panel = modal.panel.RectTransform;
                // Bind adds the cards before the native layout pass. An empty
                // pooled grid can still report only its padding height at this point.
                LayoutRebuilder.ForceRebuildLayoutImmediate(_panel);
                _table = modal.subclassesTable;
                _grid = _table.GetComponent<GridLayoutGroup>();
                _nativeCell = _grid.cellSize;
                _nativeSpacing = _grid.spacing;
                var nativePadding = _grid.padding;
                _grid.padding = new RectOffset(Mathf.Max(12, nativePadding.left), Mathf.Max(24, nativePadding.right),
                    Mathf.Max(8, nativePadding.top), Mathf.Max(8, nativePadding.bottom));
                var nativeTableHeight = _table.rect.height;
                _nativeHeight = _nativeCell.y + nativePadding.vertical;
                _features = modal.featuresScrollRect.GetComponent<RectTransform>();
                _nativeFeatureHeight = _features.rect.height;
                _nativeContentHeight = _nativeHeight + _nativeFeatureHeight;
                _nativePanelWidth = _panel.rect.width;
                _nativePanelPosition = _panel.anchoredPosition;
                _panelOverhead = Mathf.Max(0f, _panel.rect.height - nativeTableHeight - _nativeFeatureHeight);
                // The native close bar is anchored below the main panel and ignores
                // its layout group. It still belongs to the modal's usable envelope.
                _closeControls = modal.GetComponentsInChildren<Button>(true)
                    .Where(button => Enumerable.Range(0, button.onClick.GetPersistentEventCount())
                        .Any(index => button.onClick.GetPersistentMethodName(index) == "OnCloseCb"))
                    .Select(button => button.GetComponent<RectTransform>()).ToArray();
                foreach (var control in _closeControls)
                {
                    if (UiTextHelpers.TryGetDescendantLocalBounds(control, _panel, out var bounds))
                    {
                        _controlsAbovePanel = Mathf.Max(_controlsAbovePanel, bounds.yMax - _panel.rect.yMax);
                        _controlsBelowPanel = Mathf.Max(_controlsBelowPanel, _panel.rect.yMin - bounds.yMin);
                    }
                }
                _featuresLayout = _features.GetComponent<LayoutElement>() ?? _features.gameObject.AddComponent<LayoutElement>();
                CreateViewport();
            }

            _slots = _table.GetComponentsInChildren<BaseSelectionSlot>(false);
            var scale = _slots.SelectMany(slot => slot.GetComponentsInChildren<GuiModifierScale>(true))
                .Select(modifier => Mathf.Max(1f, modifier.StartScale, modifier.EndScale)).DefaultIfEmpty(1f).Max();
            _focusExtent = _nativeCell * ((scale - 1f) * 0.5f);
            var padding = _grid.padding;
            padding.left = Mathf.Max(padding.left, Mathf.CeilToInt(_focusExtent.x + 8f));
            padding.right = Mathf.Max(padding.right, Mathf.CeilToInt(_focusExtent.x + 20f));
            padding.top = Mathf.Max(padding.top, Mathf.CeilToInt(_focusExtent.y + 8f));
            padding.bottom = Mathf.Max(padding.bottom, Mathf.CeilToInt(_focusExtent.y + 8f));
            _grid.padding = padding;
            // Additional title height belongs below each disk. A vertically centered
            // native grid would move the disks down by half that reserved height.
            _grid.childAlignment = (TextAnchor)((int)_grid.childAlignment % 3);
            _frames = 3;
            Apply();
        }

        internal void Release()
        {
            foreach (var slot in _table.GetComponentsInChildren<BaseSelectionSlot>(true))
            {
                if (slot)
                {
                    UiTextHelpers.RestoreSelectionPreviewTitle(slot.SlotTitle);
                }
            }
            _slots = [];
            _frames = 0;
            _lastSignature = 0;
            _lastSelected = null;
            _panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, _nativePanelWidth);
            _panel.anchoredPosition = _nativePanelPosition;
        }

        internal void ResetScroll()
        {
            // Like the native feature pane, start at the top after Show. Bounds
            // calculated during the zero-scale animation cannot define scroll state.
            _scroll.StopMovement();
            _scroll.normalizedPosition = new Vector2(0f, 1f);
            _lastSelected = null;
        }

        private void CreateViewport()
        {
            _viewport = (RectTransform)new GameObject("SubclassesViewport", typeof(RectTransform), typeof(Image),
                typeof(RectMask2D), typeof(ScrollRect), typeof(LayoutElement)).transform;
            _viewport.SetParent(_table.parent, false);
            _viewport.gameObject.layer = _table.gameObject.layer;
            _viewport.SetSiblingIndex(_table.GetSiblingIndex());
            _viewport.anchorMin = _table.anchorMin;
            _viewport.anchorMax = _table.anchorMax;
            _viewport.pivot = _table.pivot;
            _viewport.sizeDelta = _table.sizeDelta;
            _viewport.anchoredPosition = _table.anchoredPosition;
            _viewport.GetComponent<Image>().color = Color.clear;
            _viewportLayout = _viewport.GetComponent<LayoutElement>();
            _scroll = _viewport.GetComponent<ScrollRect>();
            _scroll.viewport = _viewport;
            _scroll.content = _table;
            _scroll.horizontal = false;
            _scroll.vertical = true;
            _scroll.inertia = false;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 40f;
            _table.SetParent(_viewport, false);
            _table.anchorMin = new Vector2(0f, 1f);
            _table.anchorMax = Vector2.one;
            _table.pivot = new Vector2(0.5f, 1f);
            _table.anchoredPosition = Vector2.zero;
            _table.sizeDelta = new Vector2(0f, _nativeHeight);
            _table.localScale = Vector3.one;
            if (_table.GetComponent<ContentSizeFitter>() is { } fitter)
            {
                fitter.verticalFit = ContentSizeFitter.FitMode.Unconstrained;
            }

            // Reuse the modal's native scrolling control so dense previews have the
            // same visible affordance as the feature list below them.
            if (_modal.featuresScrollRect.verticalScrollbar is { } scrollbar)
            {
                var copy = Instantiate(scrollbar.gameObject, _viewport, false).GetComponent<Scrollbar>();
                var rect = copy.GetComponent<RectTransform>();
                rect.anchorMin = new Vector2(1f, 0f);
                rect.anchorMax = Vector2.one;
                rect.pivot = new Vector2(1f, 0.5f);
                rect.offsetMin = new Vector2(-12f, 0f);
                rect.offsetMax = Vector2.zero;
                _scroll.verticalScrollbar = copy;
                _scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            }
        }

        private void LateUpdate()
        {
            if (!_modal || !_modal.gameObject.activeInHierarchy || _modal.Showing || _modal.Hiding || _applying)
            {
                return;
            }
            var signature = GetSignature();
            if (_lastSignature != signature)
            {
                _frames = 3;
            }
            if (_frames > 0)
            {
                Apply();
                _frames--;
                _lastSignature = GetSignature();
            }
            KeepSelectedVisible();
        }

        private int GetSignature()
        {
            unchecked
            {
                var value = _viewport.rect.size.GetHashCode();
                value = value * 31 + (_canvas ? _canvas.rect.size.GetHashCode() : 0);
                foreach (var slot in _slots)
                {
                    var text = slot.SlotTitle.TMP_Text;
                    value = value * 31 + (text.text?.GetHashCode() ?? 0);
                    value = value * 31 + text.fontSize.GetHashCode();
                    value = value * 31 + text.rectTransform.rect.size.GetHashCode();
                    value = value * 31 + text.maxVisibleLines;
                    value = value * 31 + text.enableWordWrapping.GetHashCode();
                    value = value * 31 + (int)text.overflowMode;
                    value = value * 31 + text.lineSpacing.GetHashCode();
                    value = value * 31 + (text.font ? text.font.GetInstanceID() : 0);
                }
                return value;
            }
        }

        private void Apply()
        {
            if (_applying || !_table || !_table.gameObject.activeInHierarchy)
            {
                return;
            }
            var slots = _slots;
            if (slots.Length == 0)
            {
                return;
            }
            _applying = true;
            try
            {
                var hasCanvas = FloatingPanelBounds.TryGetCanvasLocalBounds(_viewport, out _, out _canvas);
                _panel.anchoredPosition = _nativePanelPosition;
                if (hasCanvas)
                {
                    _panel.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal,
                        Mathf.Min(_nativePanelWidth, Mathf.Max(1f, _canvas.rect.width - 24f)));
                    LayoutRebuilder.ForceRebuildLayoutImmediate(_panel);
                }
                var width = _viewport.rect.width - _grid.padding.horizontal;
                var columns = Mathf.Min(slots.Length > 10 ? 6 : 5,
                    Mathf.Max(1, Mathf.FloorToInt((width + 12f) / (_nativeCell.x + 12f))));
                var spacing = columns > 1 ? Mathf.Min(_nativeSpacing.x,
                    Mathf.Max(12f, (width - columns * _nativeCell.x) / (columns - 1))) : _nativeSpacing.x;
                // Titles extend beyond their medallion. Reserve both clip edges and
                // the native scrollbar, including grids that fill their entire width.
                var edgePadding = Mathf.Min(_grid.padding.left, _grid.padding.right - 12f);
                var titleWidth = Mathf.Min(_nativeCell.x + spacing - 10f,
                    _nativeCell.x + Mathf.Max(0f, edgePadding - 2f) * 2f);
                var titleHeight = slots.Max(slot => UiTextHelpers.GetSelectionPreviewTitleHeight(slot.SlotTitle, titleWidth));
                _grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
                _grid.constraintCount = columns;
                _grid.cellSize = _nativeCell;
                _grid.spacing = new Vector2(spacing, Mathf.Max(_nativeSpacing.y, titleHeight + 10f + _focusExtent.y * 2f));
                var rows = Mathf.CeilToInt(slots.Length / (float)columns);
                var singleRowHeight = _grid.padding.vertical + _nativeCell.y + titleHeight + 5f + _focusExtent.y;
                var height = singleRowHeight + Mathf.Max(0, rows - 1) * (_nativeCell.y + _grid.spacing.y);
                // Reserve feature-reading space. Larger subclass catalogs scroll at
                // their full card size instead of scaling every name and icon down.
                var available = _nativeContentHeight;
                if (hasCanvas)
                {
                    available = Mathf.Min(available, Mathf.Max(1f, _canvas.rect.height - 24f - _panelOverhead -
                        _controlsAbovePanel - _controlsBelowPanel));
                }
                // Empty native grids can temporarily collapse to their padding height.
                // Preserve the original total budget, but give a complete measured row
                // priority over the preferred feature-reading height within that budget.
                var featureReserve = Mathf.Min(180f, _nativeFeatureHeight,
                    Mathf.Max(0f, available - singleRowHeight));
                var viewportHeight = Mathf.Min(Mathf.Max(Mathf.Min(_nativeHeight, available), height),
                    Mathf.Max(1f, available - featureReserve));
                var featureHeight = Mathf.Min(_nativeFeatureHeight, available - viewportHeight);
                _viewportLayout.minHeight = _viewportLayout.preferredHeight = viewportHeight;
                _viewportLayout.flexibleHeight = 0f;
                _featuresLayout.minHeight = _featuresLayout.preferredHeight = featureHeight;
                _featuresLayout.flexibleHeight = 0f;
                _viewport.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, viewportHeight);
                _features.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, featureHeight);
                _table.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, height);
                foreach (var slot in slots)
                {
                    UiTextHelpers.FitSelectionPreviewTitle(slot.SlotTitle, titleWidth, titleHeight,
                        _nativeCell.y + _focusExtent.y * 2f);
                }
                LayoutRebuilder.ForceRebuildLayoutImmediate(_modal.panel.RectTransform);
                LayoutRebuilder.ForceRebuildLayoutImmediate(_table);
                KeepPanelControlsVisible();
                _scroll.vertical = height > viewportHeight + 0.5f;
                if (!_scroll.vertical)
                {
                    _table.anchoredPosition = Vector2.zero;
                }
                _lastSelected = null;
            }
            finally
            {
                _applying = false;
            }
        }

        private void KeepPanelControlsVisible()
        {
            // Screen-space bounds are meaningful only after the native scale animation.
            // OnEndShow schedules the final layout even if early retry frames expired.
            if (_modal.Showing || _modal.Hiding || Mathf.Abs(_panel.lossyScale.x) < 0.0001f ||
                Mathf.Abs(_panel.lossyScale.y) < 0.0001f ||
                !FloatingPanelBounds.TryGetCanvasLocalBounds(_panel, out var bounds, out var canvas))
            {
                return;
            }
            foreach (var control in _closeControls)
            {
                if (control.gameObject.activeInHierarchy &&
                    FloatingPanelBounds.TryGetCanvasLocalBounds(control, out var controlBounds, out _))
                {
                    bounds = Rect.MinMaxRect(Mathf.Min(bounds.xMin, controlBounds.xMin),
                        Mathf.Min(bounds.yMin, controlBounds.yMin), Mathf.Max(bounds.xMax, controlBounds.xMax),
                        Mathf.Max(bounds.yMax, controlBounds.yMax));
                }
            }
            FloatingPanelBounds.ApplyCanvasLocalDelta(_panel, canvas,
                FloatingPanelBounds.GetCanvasLocalDelta(bounds, canvas, 12f));
        }

        private void KeepSelectedVisible()
        {
            var selected = EventSystem.current ? EventSystem.current.currentSelectedGameObject : null;
            if (_lastSelected == selected)
            {
                return;
            }
            _lastSelected = selected;
            if (!selected || !selected.activeInHierarchy || !selected.transform.IsChildOf(_table))
            {
                return;
            }
            var slot = selected.GetComponentInParent<BaseSelectionSlot>();
            if (!slot)
            {
                return;
            }
            var corners = new Vector3[4];
            slot.SlotImage.rectTransform.GetWorldCorners(corners);
            var top = _viewport.InverseTransformPoint(corners[1]).y;
            slot.SlotTitle.TMP_Text.rectTransform.GetWorldCorners(corners);
            var bottom = _viewport.InverseTransformPoint(corners[0]).y;
            var delta = top > _viewport.rect.yMax ? _viewport.rect.yMax - top :
                bottom < _viewport.rect.yMin ? _viewport.rect.yMin - bottom : 0f;
            if (Mathf.Abs(delta) > 0.5f)
            {
                var position = _table.anchoredPosition;
                position.y = Mathf.Clamp(position.y + delta, 0f, Mathf.Max(0f, _table.rect.height - _viewport.rect.height));
                _table.anchoredPosition = position;
            }
        }

        private void OnDisable()
        {
            _lastSelected = null;
            if (_table)
            {
                _table.anchoredPosition = Vector2.zero;
            }
        }
    }

    private sealed class SelectionPreviewTitleState : MonoBehaviour
    {
        private TMP_Text _text;
        private Vector2 _anchorMin;
        private Vector2 _anchorMax;
        private Vector2 _pivot;
        private Vector2 _size;
        private Vector3 _position;
        private float _fontSize;
        private float _fontMin;
        private float _fontMax;
        private float _spacing;
        private int _lines;
        private bool _auto;
        private bool _wrap;
        private bool _container;
        private TextOverflowModes _overflow;

        internal void Capture(TMP_Text text)
        {
            if (_text)
            {
                return;
            }
            _text = text;
            var rect = text.rectTransform;
            _anchorMin = rect.anchorMin;
            _anchorMax = rect.anchorMax;
            _pivot = rect.pivot;
            _size = rect.sizeDelta;
            _position = rect.anchoredPosition3D;
            _fontSize = text.fontSize;
            _fontMin = text.fontSizeMin;
            _fontMax = text.fontSizeMax;
            _spacing = text.lineSpacing;
            _lines = text.maxVisibleLines;
            _auto = text.enableAutoSizing;
            _wrap = text.enableWordWrapping;
            _container = text.autoSizeTextContainer;
            _overflow = text.overflowMode;
        }

        internal void Restore()
        {
            if (!_text)
            {
                return;
            }
            var rect = _text.rectTransform;
            rect.anchorMin = _anchorMin;
            rect.anchorMax = _anchorMax;
            rect.pivot = _pivot;
            rect.sizeDelta = _size;
            rect.anchoredPosition3D = _position;
            _text.fontSize = _fontSize;
            _text.fontSizeMin = _fontMin;
            _text.fontSizeMax = _fontMax;
            _text.lineSpacing = _spacing;
            _text.maxVisibleLines = _lines;
            _text.enableAutoSizing = _auto;
            _text.enableWordWrapping = _wrap;
            _text.autoSizeTextContainer = _container;
            _text.overflowMode = _overflow;
            _text.SetLayoutDirty();
            _text.SetVerticesDirty();
            _text = null;
        }
    }

    private sealed class TextFitState : MonoBehaviour
    {
        internal float OriginalFontSizeMax { get; private set; }
        internal float OriginalLineSpacing { get; private set; }
        internal float OriginalRectHeight { get; private set; }
        internal int StageCaptionVersion { get; private set; }
        internal int OriginalMaxVisibleLines { get; private set; }
        internal TextOverflowModes OriginalOverflowMode { get; private set; }
        internal Quaternion OriginalLocalRotation { get; private set; }
        internal TextAlignmentOptions OriginalAlignment { get; private set; }
        internal bool OriginalEnabled { get; private set; }

        private bool Captured { get; set; }
        private Vector2 LastAvailableSize { get; set; }
        private float LastAbsoluteMin { get; set; }
        private bool LastCjkCompactSpacing { get; set; }
        private TMP_FontAsset LastFont { get; set; }
        private Vector4 LastMargin { get; set; }
        private FontStyles LastFontStyle { get; set; }
        private TextAlignmentOptions LastAlignment { get; set; }
        private float LastCharacterSpacing { get; set; }
        private float LastWordSpacing { get; set; }
        private float LastMaxFontSize { get; set; }
        private float LastMinFontScale { get; set; }
        private float LastRenderedFontSize { get; set; }
        private int LastRenderedLines { get; set; }
        private bool LastRenderedWrapping { get; set; }
        private TextOverflowModes LastRenderedOverflow { get; set; }
        private float LastRenderedSpacing { get; set; }
        private string LastMode { get; set; }
        private string LastText { get; set; }
        private RectTransform LastStageCaptionParent { get; set; }
        private Vector3 LastStageCaptionSlot { get; set; }
        private float LastStageCaptionCenter { get; set; }
        private int LastStageCaptionLines { get; set; }
        private Material LastStageCaptionMaterial { get; set; }
        private TMP_SpriteAsset LastStageCaptionSpriteAsset { get; set; }
        private FontWeight LastStageCaptionFontWeight { get; set; }
        private bool LastStageCaptionKerning { get; set; }
        private bool LastStageCaptionRichText { get; set; }
        private bool LastStageCaptionRightToLeft { get; set; }
        private string LastSideLabelFormattedText { get; set; }
        private string LastSideLabelSourceText { get; set; }
        private TMP_Text SideLabelProxy { get; set; }

        internal void Capture(TMP_Text text)
        {
            if (Captured)
            {
                return;
            }

            OriginalFontSizeMax = text.enableAutoSizing && text.fontSizeMax > 0f
                ? text.fontSizeMax
                : text.fontSize;
            OriginalLineSpacing = text.lineSpacing;
            OriginalRectHeight = text.rectTransform ? text.rectTransform.rect.height : 0f;
            OriginalMaxVisibleLines = text.maxVisibleLines;
            OriginalOverflowMode = text.overflowMode;
            OriginalLocalRotation = text.rectTransform
                ? text.rectTransform.localRotation
                : Quaternion.identity;
            OriginalAlignment = text.alignment;
            OriginalEnabled = text.enabled;
            Captured = true;
        }

        internal TMP_Text GetOrCreateSideLabelProxy(TMP_Text source)
        {
            if (SideLabelProxy)
            {
                return SideLabelProxy;
            }

            if (!source || !source.rectTransform)
            {
                return null;
            }

            var gameObject = new GameObject(SideLabelProxyName, typeof(RectTransform), typeof(TextMeshProUGUI))
            {
                layer = source.gameObject.layer
            };

            gameObject.transform.SetParent(source.rectTransform, false);

            SideLabelProxy = gameObject.GetComponent<TextMeshProUGUI>();
            SideLabelProxy.enabled = false;
            SideLabelProxy.raycastTarget = false;
            SideLabelProxy.gameObject.SetActive(false);

            return SideLabelProxy;
        }

        internal void HideSideLabelProxy()
        {
            if (!SideLabelProxy)
            {
                return;
            }

            SideLabelProxy.enabled = false;
            SideLabelProxy.gameObject.SetActive(false);
        }

        internal string GetSideLabelSourceText(string currentText)
        {
            return string.Equals(currentText, LastSideLabelFormattedText, StringComparison.Ordinal)
                ? LastSideLabelSourceText
                : currentText;
        }

        internal void RememberSideLabelText(string sourceText, string formattedText)
        {
            LastSideLabelSourceText = sourceText;
            LastSideLabelFormattedText = formattedText;
        }

        internal bool HasStageCaptionFit(TMP_Text text, RectTransform parent, float center, float left,
            float right)
        {
            // RefreshStageDisks and label styling can revisit the same fitted caption
            // within one stage change. Recheck the current allocation and TMP state
            // before rebuilding glyph meshes for an unchanged result.
            return LastStageCaptionParent == parent && LastStageCaptionLines > 0 &&
                   !text.havePropertiesChanged &&
                   (LastStageCaptionSlot - new Vector3(center, left, right)).sqrMagnitude <= 0.0001f &&
                   Mathf.Abs(LastStageCaptionCenter - parent.InverseTransformPoint(
                       text.rectTransform.TransformPoint(text.rectTransform.rect.center)).x) <= 0.01f &&
                   LastStageCaptionMaterial == text.fontSharedMaterial &&
                   LastStageCaptionSpriteAsset == text.spriteAsset &&
                   LastStageCaptionFontWeight == text.fontWeight &&
                   LastStageCaptionKerning == text.enableKerning &&
                   LastStageCaptionRichText == text.richText &&
                   LastStageCaptionRightToLeft == text.isRightToLeftText &&
                   TryGetTextContentSize(text, out var available) &&
                   HasFitSignature($"{nameof(FitReadableTitle)}:{LastStageCaptionLines}", text, available,
                       0.7f, 12f, ShouldUseCjkCompactLineSpacing(text));
        }

        internal void RememberStageCaptionFit(TMP_Text text, RectTransform parent, float center, float left,
            float right, int lines)
        {
            StageCaptionVersion++;
            LastStageCaptionParent = parent;
            LastStageCaptionSlot = new Vector3(center, left, right);
            LastStageCaptionCenter = parent.InverseTransformPoint(
                text.rectTransform.TransformPoint(text.rectTransform.rect.center)).x;
            LastStageCaptionLines = lines;
            LastStageCaptionMaterial = text.fontSharedMaterial;
            LastStageCaptionSpriteAsset = text.spriteAsset;
            LastStageCaptionFontWeight = text.fontWeight;
            LastStageCaptionKerning = text.enableKerning;
            LastStageCaptionRichText = text.richText;
            LastStageCaptionRightToLeft = text.isRightToLeftText;
        }

        internal bool HasFitSignature(
            string mode,
            TMP_Text text,
            Vector2 availableSize,
            float minFontScale,
            float absoluteMin,
            bool cjkCompactSpacing)
        {
            return string.Equals(LastMode, mode, StringComparison.Ordinal) &&
                   string.Equals(LastText, text.text, StringComparison.Ordinal) &&
                   LastFont == text.font &&
                   (LastMargin - text.margin).sqrMagnitude <= 0.01f &&
                   LastFontStyle == text.fontStyle && LastAlignment == text.alignment &&
                   Mathf.Abs(LastCharacterSpacing - text.characterSpacing) <= 0.01f &&
                   Mathf.Abs(LastWordSpacing - text.wordSpacing) <= 0.01f &&
                   Mathf.Abs(LastMaxFontSize - OriginalFontSizeMax) <= 0.01f &&
                   Mathf.Abs(LastMinFontScale - minFontScale) <= 0.001f &&
                   Mathf.Abs(LastAbsoluteMin - absoluteMin) <= 0.01f &&
                   LastCjkCompactSpacing == cjkCompactSpacing &&
                   !text.enableAutoSizing &&
                   Mathf.Abs(text.fontSize - LastRenderedFontSize) <= 0.01f &&
                   text.maxVisibleLines == LastRenderedLines &&
                   text.enableWordWrapping == LastRenderedWrapping &&
                   text.overflowMode == LastRenderedOverflow &&
                   Mathf.Abs(text.lineSpacing - LastRenderedSpacing) <= 0.01f &&
                   (LastAvailableSize - availableSize).sqrMagnitude <= PreferredSizeTolerance * PreferredSizeTolerance;
        }

        internal void RememberFitSignature(
            string mode,
            TMP_Text text,
            Vector2 availableSize,
            float minFontScale,
            float absoluteMin,
            bool cjkCompactSpacing)
        {
            LastMode = mode;
            LastText = text.text;
            LastFont = text.font;
            LastMargin = text.margin;
            LastFontStyle = text.fontStyle;
            LastAlignment = text.alignment;
            LastCharacterSpacing = text.characterSpacing;
            LastWordSpacing = text.wordSpacing;
            LastMaxFontSize = OriginalFontSizeMax;
            LastMinFontScale = minFontScale;
            LastAbsoluteMin = absoluteMin;
            LastCjkCompactSpacing = cjkCompactSpacing;
            LastAvailableSize = availableSize;
            LastRenderedFontSize = text.fontSize;
            LastRenderedLines = text.maxVisibleLines;
            LastRenderedWrapping = text.enableWordWrapping;
            LastRenderedOverflow = text.overflowMode;
            LastRenderedSpacing = text.lineSpacing;
        }
    }

    private sealed class DeferredActionItemCaptionFit : MonoBehaviour
    {
        private Coroutine Coroutine { get; set; }

        private CharacterActionItemForm Form { get; set; }

        internal void Schedule(CharacterActionItemForm form)
        {
            Form = form;

            if (Coroutine != null)
            {
                return;
            }

            Coroutine = StartCoroutine(ApplyLater());
        }

        private IEnumerator ApplyLater()
        {
            for (var i = 0; i < DeferredActionItemCaptionFitFrames; i++)
            {
                yield return null;
                ApplyActionItemCaptionFit(Form);
            }

            Coroutine = null;
        }

        private void OnDisable()
        {
            if (Coroutine == null)
            {
                return;
            }

            StopCoroutine(Coroutine);
            Coroutine = null;
        }
    }

    private sealed class DeferredSingleLineFit : MonoBehaviour
    {
        private float AbsoluteMin { get; set; }

        private bool ConstrainHeight { get; set; }

        private Coroutine Coroutine { get; set; }

        private TMP_Text Text { get; set; }

        private float MinFontScale { get; set; }

        internal void Schedule(TMP_Text text, float minFontScale, float absoluteMin, bool constrainHeight)
        {
            Text = text;
            MinFontScale = minFontScale;
            AbsoluteMin = absoluteMin;
            ConstrainHeight = constrainHeight;
            OnEnable();
        }

        private IEnumerator ApplyLater()
        {
            for (var i = 0; i < DeferredSingleLineFitFrames; i++)
            {
                yield return null;

                if (!Text || !Text.enabled)
                {
                    continue;
                }

                if (ConstrainHeight)
                {
                    ApplySingleLineFit(Text, MinFontScale, AbsoluteMin);
                }
                else
                {
                    ApplyConstrainedSingleLineFit(Text, MinFontScale, AbsoluteMin);
                }
            }

            Coroutine = null;
        }

        private void OnEnable()
        {
            if (Text && gameObject.activeInHierarchy && Coroutine == null)
            {
                Coroutine = StartCoroutine(ApplyLater());
            }
        }

        private void OnDisable()
        {
            if (Coroutine == null)
            {
                return;
            }

            StopCoroutine(Coroutine);
            Coroutine = null;
        }
    }

    private sealed class DeferredSpellBoxTextFit : MonoBehaviour
    {
        private Coroutine Coroutine { get; set; }

        private SpellBox SpellBox { get; set; }

        internal void Schedule(SpellBox spellBox)
        {
            SpellBox = spellBox;

            if (Coroutine != null)
            {
                StopCoroutine(Coroutine);
            }

            Coroutine = StartCoroutine(ApplyLater());
        }

        private IEnumerator ApplyLater()
        {
            for (var i = 0; i < DeferredSpellBoxFitFrames; i++)
            {
                yield return null;
                ApplySpellBoxTextFit(SpellBox);
            }

            Coroutine = null;
        }

        private void OnDisable()
        {
            if (Coroutine == null)
            {
                return;
            }

            StopCoroutine(Coroutine);
            Coroutine = null;
        }
    }
}
