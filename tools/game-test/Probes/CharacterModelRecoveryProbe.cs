using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

public static class CharacterModelRecoveryProbe
{
    private const string ModelOption = "EnableCustomFaces";
    private static readonly ManualResetEventSlim FinishPreparation = new(true);
    private static int _attempts;

    public static IEnumerator Run(Action<string> log)
    {
        var mod = AppDomain.CurrentDomain.GetAssemblies()
            .Single(assembly => assembly.GetName().Name == "SolastaUnfinishedBusiness");
        var settings = mod.GetType("SolastaUnfinishedBusiness.Models.SettingsContext", true);
        var races = mod.GetType("SolastaUnfinishedBusiness.Models.RacesContext", true);
        var updater = mod.GetType("SolastaUnfinishedBusiness.Models.UpdateContext", true);
        var preferences = AccessTools.Property(settings, "GuiModManagerInstance").GetValue(null);
        var option = AccessTools.Property(preferences.GetType(), ModelOption);
        var ready = AccessTools.Property(races, "CharacterModelsReady");
        var failed = AccessTools.Property(races, "CharacterModelPreparationFailed");
        var ownsModal = AccessTools.Method(updater, "IsCharacterModelModal");
        var read = AccessTools.Method(AccessTools.Inner(races, "CharacterModelCatalog"), "ReadBlueprint");
        var original = (bool)option.GetValue(preferences);
        var patch = new Harmony("UBRuntimeVerification.CharacterModelRecovery");

        MessageModal Dialog() => Gui.GuiService?.GetScreen<MessageModal>();
        bool RecoveryShown() => Dialog() is { } modal && modal && modal.Visible && !modal.Hiding &&
                                !modal.Showing && (bool)ownsModal.Invoke(null, new object[] { modal });
        bool ModelsFailed() => (bool)failed.GetValue(null);
        bool UsingStandard() => !(bool)option.GetValue(preferences) && (bool)ready.GetValue(null) &&
                                (!Dialog() || !Dialog().Visible);

        try
        {
            if (original) option.SetValue(preferences, false);
            var main = Gui.GuiService.GetScreen<MainMenuScreen>();
            yield return WaitFor(() => main && main.Shown, "the main menu");
            var modal = Dialog();
            yield return WaitFor(() => modal && !modal.Showing && !modal.Hiding, "the native message screen");
            if (modal.Visible)
            {
                var cancel = Field<Button>(modal, "cancelButton");
                var caption = Field<GuiLabel>(modal, "titleLabel").TMP_Text.text;
                log("INFO: startup notice: " + caption);
                if (cancel.gameObject.activeInHierarchy) Click(cancel, "the startup notice's cancel button");
                else if (modal.MessageValidated == null)
                    Click(Field<Button>(modal, "validateButton"), "the startup notice's acknowledgement");
                else throw new InvalidOperationException("A startup notice requires a separate action: " + caption);
                yield return WaitFor(() => !modal.Visible, "dismissal of the startup notice");
            }

            patch.Patch(read, prefix: new HarmonyMethod(typeof(CharacterModelRecoveryProbe), nameof(InterruptPreparation)));
            Interlocked.Exchange(ref _attempts, 0);
            FinishPreparation.Reset();
            option.SetValue(preferences, true);
            yield return WaitFor(() => RecoveryShown() && !ModelsFailed() && Volatile.Read(ref _attempts) == 1,
                "model preparation on the title screen");
            if (Field<Button>(modal, "validateButton").gameObject.activeInHierarchy)
                throw new InvalidOperationException("Retry was available during the first preparation.");
            Click(Field<Button>(modal, "cancelButton"), "Use standard models during preparation");
            FinishPreparation.Set();
            yield return WaitFor(UsingStandard, "standard models and a closed preparation dialog");
            log("PASS: title screen preparation can be cancelled through the visible standard-model button.");

            Click(Field<Toggle>(main, "settingsToggle"), "the Settings menu");
            var settingsPanel = Field<SettingsPanel>(main, "settingsPanel");
            yield return WaitFor(() => settingsPanel.Shown && !settingsPanel.Showing, "the Settings panel");
            var tabs = Field<Dictionary<string, SettingsTabToggle>>(settingsPanel, "tabToggles");
            var panels = Field<Dictionary<string, SettingsTabPanel>>(settingsPanel, "tabPanels");
            var guiTab = panels.Single(entry => entry.Value.Settings?.Any(setting => setting.PropertyName == ModelOption) == true);
            if (settingsPanel.CurrentApplicationSettingsCategory != guiTab.Key)
            {
                var category = tabs[guiTab.Key].Toggle;
                yield return WaitFor(() => category.IsInteractable(), "input on the GUI settings tab");
                Click(category, "the GUI settings tab");
            }
            yield return WaitFor(() => guiTab.Value.Shown && !guiTab.Value.Showing, "the GUI settings tab");
            var row = guiTab.Value.GetComponentsInChildren<SettingCheckboxItem>(true)
                .Single(item => item.Setting?.PropertyName == ModelOption);
            var toggle = Field<Toggle>(row, "toggle");
            ScrollTo(toggle);
            yield return null;
            Click(toggle, "the custom character models checkbox");
            yield return WaitFor(() => RecoveryShown() && ModelsFailed(), "failed model preparation in Settings");

            var previousAttempts = Volatile.Read(ref _attempts);
            FinishPreparation.Reset();
            Click(Field<Button>(modal, "validateButton"), "Retry after model preparation fails");
            yield return WaitFor(() => !ModelsFailed() && Volatile.Read(ref _attempts) == previousAttempts + 1,
                "a fresh preparation after Retry");
            FinishPreparation.Set();
            yield return WaitFor(() => RecoveryShown() && ModelsFailed(), "the retry failure");
            log("PASS: Retry starts a fresh attempt through the visible failure dialog.");

            Click(Field<Button>(modal, "cancelButton"), "Use standard models after a failed retry");
            yield return WaitFor(UsingStandard, "standard models and a closed failure dialog");
            yield return WaitFor(() => !toggle.isOn && settingsPanel.Shown, "the cleared GUI settings checkbox");
            CheckPointer(toggle, "the restored GUI settings checkbox");
            log("PASS: standard models clear the option and return input to Settings after failure.");
        }
        finally
        {
            FinishPreparation.Set();
            patch.UnpatchAll(patch.Id);
            option.SetValue(preferences, original);
        }
    }

    public static void InterruptPreparation()
    {
        Interlocked.Increment(ref _attempts);
        // Interrupt only the resource worker. The product handles the real preparation and UI lifecycle.
        FinishPreparation.Wait(TimeSpan.FromSeconds(15));
        throw new OperationCanceledException("Controlled model preparation interruption.");
    }

    private static T Field<T>(object owner, string name) => (T)AccessTools.Field(owner.GetType(), name).GetValue(owner);

    private static IEnumerator WaitFor(Func<bool> condition, string description)
    {
        var deadline = Time.realtimeSinceStartup + 16;
        while (!condition() && Time.realtimeSinceStartup < deadline) yield return null;
        if (!condition()) throw new InvalidOperationException("Timed out waiting for " + description + ".");
    }

    private static void ScrollTo(Selectable control)
    {
        Canvas.ForceUpdateCanvases();
        var scroll = control.GetComponentInParent<ScrollRect>();
        var viewportHeight = scroll.viewport.rect.height;
        var content = scroll.content.rect;
        var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(scroll.content, control.transform);
        if (content.height > viewportHeight)
            scroll.verticalNormalizedPosition =
                Mathf.Clamp01((bounds.center.y - content.yMin - viewportHeight / 2) / (content.height - viewportHeight));
    }

    private static void Click(Selectable control, string description)
    {
        var pointer = CheckPointer(control, description);
        ExecuteEvents.Execute(control.gameObject, pointer, ExecuteEvents.pointerDownHandler);
        ExecuteEvents.Execute(control.gameObject, pointer, ExecuteEvents.pointerUpHandler);
        ExecuteEvents.Execute(control.gameObject, pointer, ExecuteEvents.pointerClickHandler);
    }

    private static PointerEventData CheckPointer(Selectable control, string description)
    {
        Canvas.ForceUpdateCanvases();
        var rect = (RectTransform)control.transform;
        var canvas = control.GetComponentInParent<Canvas>();
        var camera = canvas && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
        var point = RectTransformUtility.WorldToScreenPoint(camera, rect.TransformPoint(rect.rect.center));
        var pointer = new PointerEventData(EventSystem.current) { position = point, button = PointerEventData.InputButton.Left };
        var hits = new List<RaycastResult>();
        EventSystem.current.RaycastAll(pointer, hits);
        var hit = hits.FirstOrDefault().gameObject;
        if (!control.gameObject.activeInHierarchy || !control.IsInteractable() || !hit ||
            ExecuteEvents.GetEventHandler<IPointerClickHandler>(hit) != control.gameObject)
            throw new InvalidOperationException(description + " cannot receive the native pointer. Effective interactable=" +
                control.IsInteractable() + "; top hit=" + (hit ? hit.name : "none") + ".");
        return pointer;
    }
}
