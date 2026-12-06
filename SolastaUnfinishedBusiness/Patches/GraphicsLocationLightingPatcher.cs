using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GraphicsLocationLightingPatcher
{
    private const float LocalShadowStrength = 0.5f;

    private static void SoftenCharacterPointShadow(Light light)
    {
        var characterLayers = LayerDefinitions.LayerMaskCharacter | LayerDefinitions.LayerMaskExteriorCharacter;
        if (light && light.type == LightType.Point && (light.cullingMask & characterLayers) != 0 &&
            light.shadowStrength > LocalShadowStrength)
        {
            // Limit the light's occlusion so faces retain detail in deferred rendering.
            light.shadowStrength = LocalShadowStrength;
        }
    }

    [HarmonyPatch(typeof(GraphicsDefinitions), nameof(GraphicsDefinitions.SetupLights))]
    [UsedImplicitly]
    public static class SetupLights_Patch
    {
        [UsedImplicitly]
        public static void Postfix([HarmonyArgument(0)] Light[] lights)
        {
            foreach (var light in lights) SoftenCharacterPointShadow(light);
        }
    }

    [HarmonyPatch(typeof(GraphicsLightSource), nameof(GraphicsLightSource.Initialize))]
    [UsedImplicitly]
    public static class Initialize_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GraphicsLightSource __instance)
        {
            SoftenCharacterPointShadow(__instance.AffectedLight);
        }
    }

    [HarmonyPatch(typeof(GraphicsLocationPostProcessManager),
        nameof(GraphicsLocationPostProcessManager.SetCutsceneLightingFromCameraDistanceToTarget))]
    [UsedImplicitly]
    public static class SetCutsceneLightingFromCameraDistanceToTarget_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return instructions.ReplaceCalls(
                AccessTools.PropertySetter(typeof(Light), nameof(Light.shadowStrength)), 1,
                nameof(GraphicsLocationPostProcessManager.SetCutsceneLightingFromCameraDistanceToTarget),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(GraphicsLocationLightingPatcher),
                    nameof(SetCutsceneShadowStrength))));
        }
    }

    private static void SetCutsceneShadowStrength(Light light, float strength) =>
        light.shadowStrength = Mathf.Min(strength, LocalShadowStrength);
}
