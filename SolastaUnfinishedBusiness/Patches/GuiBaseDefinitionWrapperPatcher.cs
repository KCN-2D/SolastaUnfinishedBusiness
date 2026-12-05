using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using UnityEngine;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GuiBaseDefinitionWrapperPatcher
{
    private sealed class SpriteBinding(object key, Sprite sprite)
    {
        internal readonly object Key = key;
        internal readonly Sprite Sprite = sprite;
    }

    private static readonly ConditionalWeakTable<Image, SpriteBinding> SpriteBindings = new();

    [HarmonyPatch(typeof(GuiBaseDefinitionWrapper), nameof(GuiBaseDefinitionWrapper.SetupSprite))]
    [UsedImplicitly]
    public static class SetupSprite_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GuiBaseDefinitionWrapper __instance, Image __0, out object __state)
        {
            __state = null;
            if (!__0) return true;

            var reference = __instance.BaseDefinition?.GuiPresentation?.SpriteReference;
            var key = reference?.RuntimeKey;
            if (__0.sprite && SpriteBindings.TryGetValue(__0, out var binding) &&
                Equals(binding.Key, key) && __0.sprite == binding.Sprite)
            {
                __0.gameObject.SetActive(true);
                return false;
            }

            SpriteBindings.Remove(__0);
            __state = key;
            return true;
        }

        [UsedImplicitly]
        public static void Postfix(Image __0, object __state)
        {
            if (__state != null && __0 && __0.sprite)
            {
                SpriteBindings.Remove(__0);
                SpriteBindings.Add(__0, new SpriteBinding(__state, __0.sprite));
            }
        }
    }

    [HarmonyPatch(typeof(GuiBaseDefinitionWrapper), nameof(GuiBaseDefinitionWrapper.ReleaseSprite))]
    [UsedImplicitly]
    public static class ReleaseSprite_Patch
    {
        [UsedImplicitly]
        public static void Prefix(Image __0)
        {
            if (__0) SpriteBindings.Remove(__0);
        }
    }

    [HarmonyPatch(typeof(GuiBaseDefinitionWrapper), nameof(GuiBaseDefinitionWrapper.Title), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Title_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GuiBaseDefinitionWrapper __instance, ref string __result)
        {
            var formattedText = __instance.BaseDefinition.GetFirstSubFeatureOfType<FormattedDefinitionText>();

            if (formattedText != null)
            {
                __result = formattedText.FormatTitle(__result);
            }
        }
    }

    [HarmonyPatch(typeof(GuiBaseDefinitionWrapper), nameof(GuiBaseDefinitionWrapper.Description), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Description_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GuiBaseDefinitionWrapper __instance, ref string __result)
        {
            var formattedText = __instance.BaseDefinition.GetFirstSubFeatureOfType<FormattedDefinitionText>();

            if (formattedText != null)
            {
                __result = formattedText.FormatDescription(__result);
            }
        }
    }
}
