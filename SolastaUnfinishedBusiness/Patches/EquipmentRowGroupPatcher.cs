using System;
using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class EquipmentRowGroupPatcher
{
    [HarmonyPatch(typeof(EquipmentSelectionModal), nameof(EquipmentSelectionModal.RefreshEquipment))]
    [UsedImplicitly]
    public static class RefreshEquipment_Patch
    {
        [UsedImplicitly]
        internal static void Prefix(EquipmentSelectionModal __instance,
            out RulesetCharacterHeroPatcher.StartingEquipmentRefresh __state)
        {
            __state = null;
            if (__instance.stagePanel is not { parentScreen: CharacterCreationScreen } stage ||
                stage.currentHero is not { } hero ||
                !ReferenceEquals(stage.CharacterBuildingService?.CurrentLocalHeroCharacter, hero))
            {
                return;
            }

            __state = RulesetCharacterHeroPatcher.StartingEquipmentRefresh.Begin(hero);
        }

        [UsedImplicitly]
        internal static Exception Finalizer(RulesetCharacterHeroPatcher.StartingEquipmentRefresh __state,
            Exception __exception)
        {
            try
            {
                __state?.Complete();
            }
            catch (Exception refreshError) when (__exception != null)
            {
                return new AggregateException(__exception, refreshError);
            }

            return __exception;
        }
    }

    [HarmonyPatch(typeof(CharacterStageWithEquipmentPanel),
        nameof(CharacterStageWithEquipmentPanel.EnumerateSelectedEquipment))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class EnumerateSelectedEquipment_Patch
    {
        [UsedImplicitly]
        public static void Postfix(CharacterStageWithEquipmentPanel __instance)
        {
            EquipmentSelectionLayout.Refresh(__instance);
        }
    }

    [HarmonyPatch(typeof(EquipmentRowGroup), nameof(EquipmentRowGroup.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        [UsedImplicitly]
        public static void Postfix(EquipmentRowGroup __instance)
        {
            EquipmentSelectionLayout.Refresh(__instance);
        }
    }
}
