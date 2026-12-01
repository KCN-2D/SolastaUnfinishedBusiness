using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using UnityEngine.AddressableAssets;
using BodyPart = GraphicsCharacterDefinitions.BodyPart;
using Morphotype = MorphotypeElementDefinition.ElementCategory;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GraphicsCharacterFactoryManagerPatcher
{
    private static readonly (BodyPart Part, Morphotype Category)[] OptionalMorphotypeParts =
    [
        (BodyPart.Hair, Morphotype.HairShape), (BodyPart.Beard, Morphotype.BeardShape),
        (BodyPart.Horns, Morphotype.Horns), (BodyPart.Tail, Morphotype.Tail)
    ];

    private static IEnumerable<MethodBase> CharacterRootCreationMethods()
    {
        foreach (var name in new[]
                 {
                     "CreateGraphicsCharacterHero", "CreateGraphicsCharacterEffectProxy",
                     "CreateGraphicsCharacterClassicMonster", "CreateGraphicsCharacterHumanoidMonster",
                     "RefreshGraphicsCharacterClassicMonsterAsync"
                 })
            yield return AccessTools.Method(typeof(GraphicsCharacterFactoryManager), name);
    }

    [HarmonyPatch]
    [UsedImplicitly]
    public static class CreateGraphicsCharacter_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<MethodBase> TargetMethods() => CharacterRootCreationMethods()
            .Append(AccessTools.Method(typeof(GraphicsCharacterFactoryManager), "RefreshFromInventoryAsync"));

        [UsedImplicitly]
        public static void Postfix(GraphicsCharacterFactoryManager __instance, object[] __args, ref IEnumerator __result)
        {
            __result = RacesContext.PrepareCharacterModelCreation(__instance, __result,
                __args[0] is int requestId ? requestId : -1, __args[0] as GraphicsCharacter,
                __args[0] is int ? __args[2] as RulesetCharacter : null);
        }
    }

    [HarmonyPatch]
    [UsedImplicitly]
    public static class LoadCharacterResources_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<MethodBase> TargetMethods() => CharacterRootCreationMethods()
            .Append(AccessTools.Method(typeof(GraphicsCharacterFactoryManager), "LoadAndInstantiateBodyPartsFromCollectedData"))
            .Select(AccessTools.EnumeratorMoveNext);

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var selected = AccessTools.Method(typeof(RacesContext), nameof(RacesContext.LoadCharacterModelResourceAsync));
            var wrapped = AccessTools.Method(typeof(RacesContext), nameof(RacesContext.LoadCharacterModelResource));
            foreach (var instruction in instructions)
            {
                if (instruction.operand is MethodInfo { IsGenericMethod: true } method &&
                    method.DeclaringType == typeof(Addressables) && method.Name == nameof(Addressables.LoadAssetAsync) &&
                    method.GetParameters().Length == 1 && method.GetParameters()[0].ParameterType == typeof(object))
                    instruction.operand = selected.MakeGenericMethod(method.GetGenericArguments());
                else if (instruction.operand is MethodInfo wrapper && wrapper.Name == "LoadAsset" &&
                         wrapper.DeclaringType is { IsGenericType: true } wrapperType &&
                         wrapperType.GetGenericTypeDefinition() == typeof(GraphicsCharacterFactoryManager.LoadAssetWrapper<>))
                    instruction.operand = wrapped.MakeGenericMethod(wrapperType.GetGenericArguments());
                yield return instruction;
            }
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacterFactoryManager), "LoadAndInstantiateBodyPartsFromCollectedData")]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class LoadAndInstantiateBodyPartsFromCollectedData_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GraphicsCharacterFactoryManager __instance,
            [HarmonyArgument(0)] GraphicsCharacter graphicsCharacter, ref IEnumerator __result)
        {
            __result = RacesContext.PrepareCharacterModelSources(__instance, graphicsCharacter, __result);
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacterFactoryManager), "CollectBodyPartsToLoadWherePossible_Morphotypes")]
    [UsedImplicitly]
    public static class CollectMorphotypeParts_Patch
    {
        [UsedImplicitly]
        public static void Postfix([HarmonyArgument(0)] GraphicsCharacter graphics, string[] ___shapePartsToLoad)
        {
            var actor = graphics.RulesetCharacter;
            foreach (var (part, category) in OptionalMorphotypeParts)
            {
                var address = ___shapePartsToLoad[(int)part];
                if (string.IsNullOrEmpty(address) || RacesContext.HasCharacterPartPrefab(address)) continue;
                var prefix = part switch
                {
                    BodyPart.Hair => actor.HairShapeAssetPrefix,
                    BodyPart.Beard => actor.BeardShapeAssetPrefix,
                    _ => actor.HornsTailAssetPrefix
                };
                actor.MorphotypeElements.TryGetValue(category, out var option);
                if (part == BodyPart.Beard && !string.IsNullOrEmpty(actor.ForcedBeardShape))
                    option = actor.ForcedBeardShape;
                if (address != RacesContext.OptionalMorphotypePrefab(prefix, category, option)) continue;

                // Leave saved morphotypes intact. Only the resolved optional part belongs to the factory.
                ___shapePartsToLoad[(int)part] = ResolveAvailableMorphotype(actor, category, prefix) ?? string.Empty;
            }
        }

        private static string ResolveAvailableMorphotype(RulesetCharacter actor, Morphotype category, string prefix)
        {
            var presentation = (actor as RulesetCharacterMonster)?.HumanoidMonsterPresentationDefinition;
            var hero = actor as RulesetCharacterHero;
            var race = hero?.RaceDefinition ?? presentation?.RaceDefinition;
            var subRace = hero?.SubRaceDefinition ?? presentation?.SubRaceDefinition;
            var service = ServiceRepository.GetService<ICharacterBuildingService>();
            if (!race || service == null) return null;

            CharacterSubclassDefinition subclass = null;
            if (hero != null)
            {
                service.GetLastAssignedClassAndLevel(hero, out var characterClass, out _);
                if (characterClass) hero.ClassesAndSubclasses.TryGetValue(characterClass, out subclass);
            }
            actor.MorphotypeElements.TryGetValue(Morphotype.Origin, out var origin);
            actor.MorphotypeElements.TryGetValue(Morphotype.FaceShape, out var face);
            return service.BuildMorphotypeOptionsList(category, actor.Sex, race, subRace, origin, face,
                    subclass, hero != null)
                .Select(option => RacesContext.OptionalMorphotypePrefab(prefix, category, option))
                .FirstOrDefault(address => address != null && RacesContext.HasCharacterPartPrefab(address));
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacterFactoryManager), "InstantiateBodyPart")]
    [UsedImplicitly]
    public static class InstantiateBodyPart_Patch
    {
        [UsedImplicitly]
        public static void Prefix([HarmonyArgument(0)] GraphicsCharacter graphicsCharacter)
        {
            RacesContext.HoldAppearancePreview(graphicsCharacter);
        }

        [UsedImplicitly]
        public static void Postfix(GraphicsCharacterFactoryManager __instance,
            [HarmonyArgument(0)] GraphicsCharacter graphicsCharacter,
            [HarmonyArgument(1)] GameObject source,
            [HarmonyArgument(2)] GraphicsCharacterDefinitions.BodyPart bodyPart,
            [HarmonyArgument(3)] bool shape)
        {
            RacesContext.BindCharacterPartParameters(__instance, graphicsCharacter, source, bodyPart, shape);
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacterFactoryManager), nameof(GraphicsCharacterFactoryManager.DestroyBodyPart))]
    [UsedImplicitly]
    public static class DestroyBodyPart_Patch
    {
        [UsedImplicitly]
        public static void Prefix([HarmonyArgument(0)] GraphicsCharacter graphicsCharacter,
            [HarmonyArgument(1)] GraphicsCharacterDefinitions.BodyPart bodyPart,
            [HarmonyArgument(2)] bool shape)
        {
            RacesContext.ReleaseCharacterPart(graphicsCharacter, bodyPart, shape);
        }

        [UsedImplicitly]
        public static void Postfix([HarmonyArgument(0)] GraphicsCharacter graphicsCharacter)
        {
            RacesContext.SynchronizeCharacterPartMaterials(graphicsCharacter);
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacterFactoryManager), "DestroyGraphicsCharacter")]
    [UsedImplicitly]
    public static class DestroyGraphicsCharacter_Patch
    {
        [UsedImplicitly]
        public static void Prefix([HarmonyArgument(0)] int requestId,
            Dictionary<int, GraphicsCharacter> ___characterPerRequestId)
        {
            if (!___characterPerRequestId.TryGetValue(requestId, out var graphics) || ReferenceEquals(graphics, null) ||
                !GnomeScavengerMutationStates.TryGetValue(graphics, out var state)) return;
            state.RefreshFailed = true;
            try { state.Suspend(); }
            catch (Exception exception)
            {
                Trace.LogException(new Exception("Failed to stop a retiring native appearance owner.", exception));
            }
            finally
            {
                try { state.Release(); }
                catch (Exception exception)
                {
                    Trace.LogException(new Exception("Failed to release a retiring native appearance owner.", exception));
                }
                finally { GnomeScavengerMutationStates.Remove(graphics); }
            }
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacterFactoryManager),
        nameof(GraphicsCharacterFactoryManager.RefreshMorphotypeParameters))]
    [UsedImplicitly]
    public static class RefreshMorphotypeParameters_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            [HarmonyArgument(0)] GraphicsCharacter graphicsCharacter,
            [HarmonyArgument(1)] MorphotypeElementDefinition.ElementCategory category,
            out (object Owner, bool Preview) __state)
        {
            __state = default;
            if (category != MorphotypeElementDefinition.ElementCategory.Musculature) return true;
            if (RacesContext.TryPreviewBodyShape(graphicsCharacter))
            {
                __state.Preview = true;
                return false;
            }
            __state.Owner = BeginGnomeScavengerRefresh(graphicsCharacter);
            return RacesContext.PrepareNativeBodyRest(graphicsCharacter) && RacesContext.ApplyBodyShape(graphicsCharacter);
        }

        [UsedImplicitly]
        public static void Postfix([HarmonyArgument(0)] GraphicsCharacter graphicsCharacter,
            [HarmonyArgument(1)] MorphotypeElementDefinition.ElementCategory category, (object Owner, bool Preview) __state)
        {
            if (__state.Preview) return;
            if (category == MorphotypeElementDefinition.ElementCategory.Musculature)
            {
                RacesContext.SyncNativeBodyRest(graphicsCharacter);
            }
            RefreshNativeFallbackHairColor(graphicsCharacter, category);
            RacesContext.RefreshCharacterModelMaterials(graphicsCharacter, category);
        }

        [UsedImplicitly]
        public static Exception Finalizer((object Owner, bool Preview) __state, Exception __exception)
        {
            try { EndGnomeScavengerRefresh(__state.Owner, __exception != null); }
            catch (Exception exception)
            {
                __exception = __exception == null ? exception : new AggregateException(__exception, exception);
            }
            return __exception;
        }

        private static void RefreshNativeFallbackHairColor(GraphicsCharacter graphics,
            MorphotypeElementDefinition.ElementCategory category)
        {
            if (category != MorphotypeElementDefinition.ElementCategory.HairColor || !graphics ||
                graphics.CharacterType == GraphicsCharacterDefinitions.CharacterType.ActionChainGhost ||
                graphics?.RulesetCharacter is not RulesetCharacterHero hero ||
                !hero.MorphotypeElements.TryGetValue(category, out var selected))
            {
                return;
            }

            var definition = DatabaseRepository.GetDatabase<MorphotypeElementDefinition>().GetElement(selected, false);
            var parts = graphics.ShapeMaterialsPerBodySlot;
            if (definition == null || parts == null)
            {
                return;
            }

            var color = Shader.PropertyToID("_Color");
            var main = Shader.PropertyToID("_MainTex");
            var metallic = Shader.PropertyToID("_Metallic");
            foreach (var part in new[] { GraphicsCharacterDefinitions.BodyPart.Hair, GraphicsCharacterDefinitions.BodyPart.Beard })
            {
                var index = (int)part;
                if (index >= parts.Length || parts[index] == null)
                {
                    continue;
                }

                foreach (var material in parts[index])
                {
                    // Native instancing owns each material. Its shader-name test omits
                    // untextured Standard LOD placeholders from the native dye sets.
                    // Keep textured surfaces, metallic ornaments and native dye owners.
                    if (!material || graphics.HairMaterials.Contains(material) || graphics.BeardMaterials.Contains(material) ||
                        !material.shader || material.shader.name != "Standard" || !material.HasProperty(color) ||
                        !material.HasProperty(main) || material.GetTexture(main) ||
                        !material.HasProperty(metallic) || material.GetFloat(metallic) != 0f)
                    {
                        continue;
                    }

                    material.SetColor(color, definition.MainColor);
                }
            }
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacterFactoryManager), "CullingGroupEventChanged")]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CullingGroupEventChanged_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var codes = instructions.ToList();
            var lookup = AccessTools.Method(typeof(GraphicsCharacterFactoryManager), "TryGetGraphicsCharacter",
                [typeof(int), typeof(int), typeof(GraphicsCharacter).MakeByRefType()]);
            var calls = codes.Select((code, index) => (code, index)).Where(item => item.code.Calls(lookup)).ToArray();
            var locals = __originalMethod.GetMethodBody()?.LocalVariables
                .Where(local => local.LocalType == typeof(GraphicsCharacter)).ToArray();
            if (calls.Length != 1 || locals?.Length != 1)
            {
                Main.Error("Unable to track native civilian culling: the character lookup has changed.");
                return codes;
            }

            // Reuse the actor resolved by the native lookup; do not scan the factory again
            // for every visibility event. The original result and culling behaviour are preserved.
            codes.InsertRange(calls[0].index + 1,
            [
                new CodeInstruction(OpCodes.Ldloc, locals[0].LocalIndex),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call,
                    AccessTools.Method(typeof(CullingGroupEventChanged_Patch), nameof(TrackCivilianVisibility)))
            ]);
            return codes;
        }

        private static bool TrackCivilianVisibility(bool found, GraphicsCharacter character,
            GraphicsCharacterFactoryManager factory, CullingGroupEvent evt)
        {
            if (found && character.EnableShadowCulling && factory.HideSimpleCharactersWithCullingGroups &&
                character.CharacterType == GraphicsCharacterDefinitions.CharacterType.Simple &&
                (evt.hasBecomeVisible || evt.hasBecomeInvisible))
            {
                CivilianAnimationContext.SetCivilianCullingVisibility(character, evt.isVisible);
            }

            return found;
        }
    }

    private static readonly MethodInfo GetAttackAnimationFromWeaponDefinition =
        AccessTools.Method(
            typeof(GraphicsCharacter),
            "GetAttackAnimationFromWeaponDefinition",
            [
                typeof(WeaponTypeDefinition),
                typeof(bool),
                typeof(ActionModifier),
                typeof(bool).MakeByRefType()
            ]);

    private static readonly MethodInfo RefreshAllMorphotypeParameters =
        AccessTools.Method(
            typeof(GraphicsCharacterFactoryManager),
            "RefreshAllMorphotypeParameters",
            [typeof(GraphicsCharacter)]);

    private const string ScavengerIntegratedHairPrefix =
        "Dwarf_Female_Muscular_Hair_A_LOD";
    private const string GnomeScavengerHoodHeadBoneName =
        "Bip001 Head";
    private const string GnomeScavengerHoodHeadProxyName =
        "UB_GnomeScavengerHoodHeadScale";
    private const float GnomeScavengerHoodScale = 1.2f;
    private static readonly HoodFit DefaultGnomeHoodFit = new(Vector3.zero, Vector3.one * GnomeScavengerHoodScale);
    private static readonly ConditionalWeakTable<Mesh, ConditionalWeakTable<Mesh, HoodFit>> GnomeHoodFits = new();

    private static readonly ConditionalWeakTable<
        GraphicsCharacterMonster,
        InventoryAppearanceFinalizationState> InventoryAppearanceFinalizationStates = new();
    private static readonly ConditionalWeakTable<
        GraphicsCharacter,
        GnomeScavengerMutationState> GnomeScavengerMutationStates = new();

    internal static int GetInventoryAppearanceFinalizationGeneration(
        GraphicsCharacterMonster graphicsCharacter)
    {
        return graphicsCharacter != null &&
               InventoryAppearanceFinalizationStates.TryGetValue(
                   graphicsCharacter,
                   out var state)
            ? state.Generation
            : 0;
    }

    internal static bool TryGetInventoryAppearanceFinalizationResult(
        GraphicsCharacterMonster graphicsCharacter,
        int previousGeneration,
        out bool succeeded)
    {
        succeeded = false;

        if (graphicsCharacter == null ||
            !InventoryAppearanceFinalizationStates.TryGetValue(
                graphicsCharacter,
                out var state) ||
            state.Generation <= previousGeneration)
        {
            return false;
        }

        succeeded = state.Succeeded;

        return true;
    }

    internal static bool ApplySimulacrumWeaponStance(
        GraphicsCharacterMonster graphicsCharacter)
    {
        if (graphicsCharacter?.RulesetCharacterMonster is not
                RulesetCharacterSimulacrum duplicate ||
            !SimulacrumBehavior.CanUseHumanoidEquipment(duplicate))
        {
            return false;
        }

        var animationTag = AnimationDefinitions.WeaponTypes[0];
        var oneHandedVersatile = false;
        var slotName = EquipmentDefinitions.SlotTypeMainHand;

        if (!TryGetEquippedWeapon(
                duplicate,
                slotName,
                out var equippedWeapon,
                out var weaponType))
        {
            slotName = EquipmentDefinitions.SlotTypeOffHand;
            TryGetEquippedWeapon(
                duplicate,
                slotName,
                out equippedWeapon,
                out weaponType);
        }

        if (equippedWeapon != null && weaponType != null)
        {
            animationTag = weaponType.AnimationTag;
            oneHandedVersatile = IsVersatileWeaponUsedInOneHand(
                duplicate,
                equippedWeapon,
                slotName);

            if (oneHandedVersatile &&
                AnimationDefinitions.VersatileWeaponTypesTable.TryGetValue(
                    animationTag,
                    out var oneHandedAnimationTag))
            {
                animationTag = oneHandedAnimationTag;
            }
        }

        graphicsCharacter.WeaponType = animationTag;

        return true;
    }

    private static bool TryGetGnomeHero(
        GraphicsCharacter graphicsCharacter,
        out RulesetCharacterHero hero)
    {
        hero = graphicsCharacter?.RulesetCharacter as RulesetCharacterHero;

        return hero != null &&
            hero.RaceDefinition ==
            SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterRaceDefinitions.Gnome;
    }

    private static bool IsScavengerOutfit(ItemDefinition itemDefinition)
    {
        return itemDefinition ==
               SolastaUnfinishedBusiness.Api.DatabaseHelper.ItemDefinitions.ClothesScavenger_A ||
               itemDefinition ==
               SolastaUnfinishedBusiness.Api.DatabaseHelper.ItemDefinitions.ClothesScavenger_B;
    }

    private static bool TryGetGnomeScavengerHero(
        GraphicsCharacter graphicsCharacter,
        out RulesetCharacterHero hero)
    {
        return TryGetGnomeHero(graphicsCharacter, out hero) &&
               IsScavengerOutfit(hero
                   .GetItemInSlot(EquipmentDefinitions.SlotTypeTorso)
                   ?.ItemDefinition);
    }

    private static SkinnedMeshRenderer[] GetBodyPartRenderers(
        SkinnedMeshRenderer[][] renderersBySlot,
        GraphicsCharacterDefinitions.BodyPart bodyPart)
    {
        var index = (int)bodyPart;

        return renderersBySlot != null &&
               renderersBySlot.Length > index &&
               renderersBySlot[index] != null
            ? renderersBySlot[index]
            : [];
    }

    private static void ApplyGnomeScavengerAppearance(
        GraphicsCharacter graphicsCharacter,
        RulesetCharacterHero hero)
    {
        var mutationState = GnomeScavengerMutationStates.GetValue(
            graphicsCharacter,
            owner => new GnomeScavengerMutationState(owner));
        var hoods = GetActiveScavengerHoodRenderers(graphicsCharacter, hero.Sex).ToArray();
        var fit = FitScavengerHoodToHead(graphicsCharacter, hoods);
        var hasFittedHood = false;
        foreach (var renderer in hoods)
        {
            hasFittedHood |= TryFitGnomeScavengerHood(renderer, mutationState, fit);
        }

        if (!hasFittedHood) return;

        // A fitted hood replaces the selected hair and the outfit's integrated fallback hair.
        var hair = GetBodyPartRenderers(graphicsCharacter.ShapeSkinnedMeshRenderersPerBodySlot,
                GraphicsCharacterDefinitions.BodyPart.Hair)
            .Concat(GetScavengerHoodPartRenderers(graphicsCharacter, hero.Sex).Where(IsScavengerIntegratedHair));
        foreach (var renderer in hair)
        {
            if (!renderer || renderer.forceRenderingOff) continue;
            mutationState.Remember(renderer);
            renderer.forceRenderingOff = true;
        }
    }

    private static IEnumerable<SkinnedMeshRenderer> GetActiveScavengerHoodRenderers(GraphicsCharacter graphics,
        RuleDefinitions.CreatureSex sex) => GetScavengerHoodPartRenderers(graphics, sex)
        .Where(renderer => renderer && !renderer.forceRenderingOff && IsScavengerHoodRenderer(renderer));

    private static SkinnedMeshRenderer[] GetScavengerHoodPartRenderers(GraphicsCharacter graphics,
        RuleDefinitions.CreatureSex sex)
    {
        var part = sex == RuleDefinitions.CreatureSex.Female
            ? GraphicsCharacterDefinitions.BodyPart.Body : GraphicsCharacterDefinitions.BodyPart.Helmet;
        return GetBodyPartRenderers(graphics.ArmorSkinnedMeshRenderersPerBodySlot, part);
    }

    private static object BeginGnomeScavengerRefresh(GraphicsCharacter graphics)
    {
        if (!graphics) return null;
        if (!GnomeScavengerMutationStates.TryGetValue(graphics, out var state))
        {
            if (!TryGetGnomeScavengerHero(graphics, out _)) return null;
            state = GnomeScavengerMutationStates.GetValue(graphics, owner => new GnomeScavengerMutationState(owner));
        }
        if (state.RefreshDepth == 0)
        {
            RacesContext.BeginCharacterModelCreation(graphics);
            state.RefreshActor = graphics.RulesetCharacter;
            state.RefreshFailed = false;
            try { state.Suspend(); }
            catch
            {
                RacesContext.EndCharacterModelCreation(
                    ServiceRepository.GetService<IGraphicsCharacterFactoryService>() as GraphicsCharacterFactoryManager,
                    graphics, state.RefreshActor, false);
                throw;
            }
        }
        state.RefreshDepth++;
        return state;
    }

    private static void EndGnomeScavengerRefresh(object value, bool failed)
    {
        if (value is not GnomeScavengerMutationState state) return;
        var outer = false;
        var completed = false;
        try
        {
            if (state.RefreshDepth <= 0) throw new InvalidOperationException("A Gnome Scavenger appearance refresh lost its mutation scope.");
            state.RefreshFailed |= failed;
            if (state.RefreshDepth > 1) { state.RefreshDepth--; return; }
            outer = true;
            if (state.Owner && !state.RefreshFailed && TryGetGnomeScavengerHero(state.Owner, out _))
                state.Complete(() =>
                {
                    if (TryGetGnomeScavengerHero(state.Owner, out var hero)) ApplyGnomeScavengerAppearance(state.Owner, hero);
                });
            else
            {
                if (state.Owner && !state.RefreshFailed)
                {
                    state.Complete(state.RestoreMutations);
                    state.ReleaseHoodBones();
                }
                else state.Abort();
                if (!state.Owner || !state.RefreshFailed) GnomeScavengerMutationStates.Remove(state.Owner);
            }
            completed = !state.RefreshFailed;
        }
        catch (Exception exception)
        {
            state.RefreshFailed = true;
            try { state.Abort(); }
            catch (Exception cleanup) { exception = new AggregateException(exception, cleanup); }
            Trace.LogException(new Exception("Failed to finish a Gnome Scavenger appearance refresh.", exception));
        }
        finally
        {
            if (outer)
            {
                try
                {
                    // Keep the outer mutation depth while the native body owner
                    // drains, so nested morph callbacks join this same scope.
                    RacesContext.EndCharacterModelCreation(
                        ServiceRepository.GetService<IGraphicsCharacterFactoryService>() as GraphicsCharacterFactoryManager,
                        state.Owner, state.RefreshActor, completed);
                }
                finally { state.RefreshDepth = 0; state.RefreshActor = null; }
            }
        }
    }

    private static bool IsScavengerIntegratedHair(
        SkinnedMeshRenderer renderer)
    {
        return renderer?.name?.StartsWith(
                   ScavengerIntegratedHairPrefix,
                   StringComparison.Ordinal) == true ||
               renderer?.sharedMesh?.name?.StartsWith(
                   ScavengerIntegratedHairPrefix,
                   StringComparison.Ordinal) == true ||
               ((ContainsOrdinalIgnoreCase(renderer?.name, "_Hair_") ||
                 ContainsOrdinalIgnoreCase(renderer?.sharedMesh?.name, "_Hair_")) &&
                (renderer?.sharedMaterials ?? [])
                .Where(material => material)
                .Any(material =>
                    ContainsOrdinalIgnoreCase(
                        material.name,
                        "Scavenger_Hair")));
    }

    private static bool IsScavengerHoodRenderer(
        SkinnedMeshRenderer renderer)
    {
        if (!renderer || IsScavengerIntegratedHair(renderer))
        {
            return false;
        }

        return ContainsOrdinalIgnoreCase(renderer.name, "Scavenger") ||
               ContainsOrdinalIgnoreCase(
                   renderer.sharedMesh?.name,
                   "Scavenger") ||
               (renderer.sharedMaterials ?? [])
               .Where(material => material)
               .Any(material =>
                   ContainsOrdinalIgnoreCase(material.name, "Scavenger") &&
                   !ContainsOrdinalIgnoreCase(material.name, "Scavenger_Hair"));
    }

    private static bool ContainsOrdinalIgnoreCase(string value, string expected)
    {
        return !string.IsNullOrEmpty(value) &&
               value.IndexOf(expected, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static bool TryFitGnomeScavengerHood(
        SkinnedMeshRenderer renderer,
        GnomeScavengerMutationState mutationState,
        HoodFit fit)
    {
        if (!renderer || !renderer.sharedMesh)
        {
            return false;
        }

        var bones = renderer.bones;

        if (bones is not { Length: > 0 })
        {
            return false;
        }

        var headBoneIndices = Enumerable.Range(0, bones.Length)
            .Where(index =>
                IsHeadBone(bones[index]))
            .ToArray();

        if (headBoneIndices.Length == 0)
        {
            return false;
        }

        var mutation = mutationState.Remember(renderer);

        foreach (var headBoneIndex in headBoneIndices)
        {
            var headBone = bones[headBoneIndex];
            var proxy = mutationState.HoodBone(headBone, fit);
            RacesContext.BindNativeBodyDerivedBone(mutationState.Owner, renderer, headBone, proxy,
                fit.Transform);
            mutation.RememberBone(headBone, proxy);
            bones[headBoneIndex] = proxy;
        }

        renderer.bones = bones;

        var localBounds = renderer.localBounds;

        localBounds.extents *= Mathf.Max(fit.Scale.x, Mathf.Max(fit.Scale.y, fit.Scale.z));
        renderer.localBounds = localBounds;
        return true;
    }

    private static bool IsHeadBone(Transform bone) => bone &&
        (bone.name == GnomeScavengerHoodHeadBoneName || bone.name.EndsWith(" Head", StringComparison.Ordinal));

    private static HoodFit FitScavengerHoodToHead(GraphicsCharacter graphics, SkinnedMeshRenderer[] hoods)
    {
        var hood = FindHeadSurface(hoods);
        if (!hood.Mesh || hood.Up == Vector3.zero) return DefaultGnomeHoodFit;

        var head = FindHeadSurface(GetBodyPartRenderers(graphics.ShapeSkinnedMeshRenderersPerBodySlot,
            GraphicsCharacterDefinitions.BodyPart.Head));
        if (!head.Mesh) return DefaultGnomeHoodFit;

        // Use the same fit for every hood LOD and keep the visible face opening
        // from the source mesh. Only directions that meet cloth enter the fit.
        return GnomeHoodFits.GetValue(hood.Mesh, static _ => new ConditionalWeakTable<Mesh, HoodFit>())
            .GetValue(head.Mesh, _ => HoodFit.Measure(head.Mesh, head.BindPose, hood.Mesh, hood.BindPose, hood.Up));

        static (Mesh Mesh, Matrix4x4 BindPose, Vector3 Up) FindHeadSurface(IEnumerable<SkinnedMeshRenderer> renderers)
        {
            foreach (var renderer in renderers.Where(renderer => renderer && renderer.sharedMesh)
                         .OrderByDescending(renderer => renderer.sharedMesh.vertexCount))
            {
                var mesh = renderer.sharedMesh;
                var bones = renderer.bones;
                var headIndex = Array.FindIndex(bones, IsHeadBone);
                var poses = mesh.bindposes;
                if (headIndex < 0 || headIndex >= poses.Length) continue;

                var head = bones[headIndex];
                var parentIndex = Array.IndexOf(bones, head.parent);
                var bind = poses[headIndex];
                var up = parentIndex >= 0 && parentIndex < poses.Length
                    ? -bind.MultiplyPoint3x4(poses[parentIndex].inverse.GetColumn(3))
                    : Quaternion.Inverse(head.localRotation) * head.localPosition;
                return (mesh, bind, up.normalized);
            }
            return default;
        }
    }

    private sealed class HoodFit(Vector3 offset, Vector3 scale)
    {
        internal readonly Vector3 Offset = offset, Scale = scale;
        internal readonly Matrix4x4 Transform = Matrix4x4.TRS(offset, Quaternion.identity, scale);

        private readonly struct ClothTriangle(Vector3 origin, Vector3 firstEdge, Vector3 secondEdge)
        {
            internal readonly Vector3 Origin = origin, FirstEdge = firstEdge, SecondEdge = secondEdge;
        }

        internal static HoodFit Measure(Mesh head, Matrix4x4 headBind, Mesh hood, Matrix4x4 hoodBind, Vector3 up)
        {
            const float clothClearance = .006f;
            var skull = RacesContext.ReadNativeRestMesh(head,
                readable => Array.ConvertAll(readable.vertices, headBind.MultiplyPoint3x4));
            if (skull.Length == 0) return DefaultGnomeHoodFit;
            var bounds = new Bounds(skull[0], Vector3.zero);
            foreach (var point in skull) bounds.Encapsulate(point);

            var center = bounds.center;
            var rays = new Dictionary<Vector3Int, Vector3>();
            foreach (var point in skull)
            {
                var radial = point - center;
                if (radial.sqrMagnitude <= 1e-8f || Vector3.Dot(radial, up) < 0f) continue;
                var direction = Vector3Int.RoundToInt(radial.normalized * 7f);
                if (!rays.TryGetValue(direction, out var previous) || radial.sqrMagnitude > previous.sqrMagnitude)
                    rays[direction] = radial;
            }

            var (cloth, indices) = RacesContext.ReadNativeRestMesh(hood, readable =>
                (Array.ConvertAll(readable.vertices,
                    point => hoodBind.MultiplyPoint3x4(point) * GnomeScavengerHoodScale - center),
                    readable.triangles));
            var triangles = new List<ClothTriangle>();
            var crownRadius = (bounds.extents.magnitude + clothClearance) * 1.4f;
            var crownRadiusSquared = crownRadius * crownRadius;
            for (var index = 0; index < indices.Length; index += 3)
            {
                var first = cloth[indices[index]];
                var second = cloth[indices[index + 1]];
                var third = cloth[indices[index + 2]];
                if (Mathf.Min(first.sqrMagnitude, Mathf.Min(second.sqrMagnitude, third.sqrMagnitude)) >
                    crownRadiusSquared) continue;
                triangles.Add(new ClothTriangle(first, second - first, third - first));
            }

            var adjustment = Vector3.one;
            for (var pass = 0; pass < 4; pass++)
            {
                var inverse = new Vector3(1f / adjustment.x, 1f / adjustment.y, 1f / adjustment.z);
                var growth = Vector3.one;
                foreach (var radial in rays.Values)
                {
                    var distance = radial.magnitude;
                    var direction = radial / distance;
                    var shell = ClothRadius(triangles, Vector3.Scale(direction, inverse));
                    // Ignore incidental intersections with clothing near the
                    // center of the head, such as a collar behind an open rim.
                    if (shell < .65f * distance || shell >= distance + clothClearance) continue;

                    var axis = Mathf.Abs(direction.x) > Mathf.Abs(direction.y) ? 0 : 1;
                    if (Mathf.Abs(direction.z) > Mathf.Abs(direction[axis])) axis = 2;
                    var expand = 1f + ((distance + clothClearance) / shell - 1f) / Mathf.Abs(direction[axis]);
                    growth[axis] = Mathf.Max(growth[axis], expand);
                }
                if (growth == Vector3.one) break;
                adjustment = Vector3.Min(Vector3.Scale(adjustment, growth), Vector3.one * 1.45f);
            }

            return new HoodFit(center - Vector3.Scale(center, adjustment), adjustment * GnomeScavengerHoodScale);
        }

        private static float ClothRadius(List<ClothTriangle> triangles, Vector3 direction)
        {
            var radius = 0f;
            foreach (var triangle in triangles)
            {
                var cross = Vector3.Cross(direction, triangle.SecondEdge);
                var determinant = Vector3.Dot(triangle.FirstEdge, cross);
                if (Mathf.Abs(determinant) <= 1e-8f) continue;
                var relative = -triangle.Origin;
                var u = Vector3.Dot(relative, cross) / determinant;
                if (u < 0f || u > 1f) continue;
                var offsetCross = Vector3.Cross(relative, triangle.FirstEdge);
                var v = Vector3.Dot(direction, offsetCross) / determinant;
                if (v < 0f || u + v > 1f) continue;
                radius = Mathf.Max(radius, Vector3.Dot(triangle.SecondEdge, offsetCross) / determinant);
            }
            return radius;
        }
    }

    private sealed class GnomeScavengerMutationState(GraphicsCharacter owner)
    {
        internal readonly GraphicsCharacter Owner = owner;
        internal int RefreshDepth;
        internal bool RefreshFailed;
        internal RulesetCharacter RefreshActor;
        private CustomModels.SkinMeshSource.SourceGraph nativeOwner;
        private readonly List<GnomeScavengerRendererMutation> mutations = [];
        private readonly Dictionary<(Transform Head, Matrix4x4 Fit), Transform> hoodBones = [];

        internal Transform HoodBone(Transform head, HoodFit fit)
        {
            var key = (head, fit.Transform);
            if (hoodBones.TryGetValue(key, out var proxy) && proxy) return proxy;

            // A proxy is a declared rest frame of native cloth. Keep the frame
            // immutable and reuse it when a previously selected face returns.
            proxy = new GameObject($"{GnomeScavengerHoodHeadProxyName}_{hoodBones.Count}").transform;
            proxy.SetParent(head, false);
            proxy.localPosition = fit.Offset;
            proxy.localRotation = Quaternion.identity;
            proxy.localScale = fit.Scale;
            hoodBones[key] = proxy;
            return proxy;
        }

        internal void ReleaseHoodBones()
        {
            foreach (var bone in hoodBones.Values)
                if (bone) UnityEngine.Object.Destroy(bone.gameObject);
            hoodBones.Clear();
        }

        internal GnomeScavengerRendererMutation Remember(SkinnedMeshRenderer renderer)
        {
            if (!renderer) return null;
            var previous = mutations.FirstOrDefault(mutation => ReferenceEquals(mutation.Renderer, renderer));
            if (previous != null) return previous;
            var mutation = new GnomeScavengerRendererMutation(renderer);
            mutations.Add(mutation);
            return mutation;
        }

        internal void Suspend()
        {
            if (nativeOwner != null)
            {
                nativeOwner.RestoreWithNativeOwner(false, RestoreMutations);
                return;
            }
            var renderers = mutations.Select(mutation => mutation.Renderer).Where(renderer => renderer).ToList();
            if (TryGetGnomeScavengerHero(Owner, out var hero))
            {
                renderers.AddRange(GetActiveScavengerHoodRenderers(Owner, hero.Sex));
            }
            nativeOwner = RacesContext.SuspendBodyShapeWithNativeOwner(Owner, renderers, RestoreMutations);
        }
        internal void Complete(Action apply)
        {
            if (nativeOwner != null) nativeOwner.RestoreWithNativeOwner(true, apply);
            else apply();
            nativeOwner = null;
        }
        internal void Abort()
        {
            // Preserve a stopped graph for a later owner-controlled retry while
            // this actor is alive. Its native source may still reference a proxy.
            if (nativeOwner != null) nativeOwner.RestoreWithNativeOwner(false, RestoreMutations);
            else RestoreMutations();
            if (!Owner) { nativeOwner?.Restore(false); nativeOwner = null; }
        }
        internal void Release()
        {
            try { nativeOwner?.Restore(false); }
            finally
            {
                nativeOwner = null;
                RestoreMutations();
                ReleaseHoodBones();
            }
        }
        internal void RestoreMutations()
        {
            foreach (var mutation in mutations)
            {
                mutation.Restore();
            }

            mutations.Clear();
        }
    }

    private sealed class GnomeScavengerRendererMutation
    {
        private readonly Dictionary<Transform, Transform> originalBonesByProxy = [];
        private readonly Bounds originalLocalBounds;
        private readonly bool originalForceRenderingOff;

        internal GnomeScavengerRendererMutation(SkinnedMeshRenderer renderer)
        {
            Renderer = renderer;
            originalLocalBounds = renderer.localBounds;
            originalForceRenderingOff = renderer.forceRenderingOff;
        }

        internal void RememberBone(Transform original, Transform proxy)
        {
            if (!original || !proxy || proxy.parent != original ||
                originalBonesByProxy.TryGetValue(proxy, out var previous) && previous != original)
                throw new InvalidOperationException("An appearance mutation has no unique owned bone replacement.");
            originalBonesByProxy[proxy] = original;
        }

        internal SkinnedMeshRenderer Renderer { get; }

        internal void Restore()
        {
            if (!Renderer)
            {
                return;
            }

            Renderer.forceRenderingOff = originalForceRenderingOff;
            Renderer.localBounds = originalLocalBounds;

            if (originalBonesByProxy.Count != 0)
            {
                var bones = Renderer.bones;
                var changed = false;
                for (var index = 0; index < bones.Length; index++)
                    if (bones[index] && originalBonesByProxy.TryGetValue(bones[index], out var original))
                    {
                        bones[index] = original;
                        changed = true;
                    }
                if (changed) Renderer.bones = bones;
            }
        }
    }

    private static bool TryGetEquippedWeapon(
        RulesetCharacterSimulacrum duplicate,
        string slotName,
        out ItemDefinition itemDefinition,
        out WeaponTypeDefinition weaponType)
    {
        itemDefinition = null;
        weaponType = null;

        if (duplicate?.CharacterInventory?.InventorySlotsByName.TryGetValue(
                slotName,
                out var slot) != true ||
            slot.EquipedItem?.ItemDefinition is not
            {
                IsWeapon: true,
                WeaponDescription: { WeaponTypeDefinition: { } equippedWeaponType }
            } equippedWeapon)
        {
            return false;
        }

        itemDefinition = equippedWeapon;
        weaponType = equippedWeaponType;

        return true;
    }

    [HarmonyPatch(typeof(GraphicsCharacterMonster), "CheckHasWeapon")]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CheckHasWeapon_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(GraphicsCharacterMonster __instance)
        {
            return !ApplySimulacrumWeaponStance(__instance);
        }
    }

    [HarmonyPatch(
        typeof(GraphicsCharacterMonster),
        nameof(GraphicsCharacterMonster.GetAttackAnimationData))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetAttackAnimationData_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            GraphicsCharacterMonster __instance,
            [HarmonyArgument(0)] RulesetAttackMode attackMode,
            [HarmonyArgument(1)] ActionModifier attackModifier,
            [HarmonyArgument(2)] ref bool isThrown,
            [HarmonyArgument(3)] ref bool leftHand,
            [HarmonyArgument(4)] ref bool isMultiattack,
            [HarmonyArgument(5)] ref int randomMonkAttackId,
            ref string __result)
        {
            if (__instance?.RulesetCharacterMonster is not
                    RulesetCharacterSimulacrum duplicate ||
                attackMode?.SourceDefinition is not ItemDefinition
                {
                    IsWeapon: true,
                    WeaponDescription: { WeaponTypeDefinition: { } weaponType }
                })
            {
                return true;
            }

            try
            {
                var oneHandedVersatile = IsVersatileWeaponUsedInOneHand(
                    duplicate,
                    (ItemDefinition)attackMode.SourceDefinition,
                    attackMode.SlotName);
                object[] invocationArguments =
                [
                    weaponType,
                    oneHandedVersatile,
                    attackModifier,
                    isThrown
                ];

                __result = (string)GetAttackAnimationFromWeaponDefinition.Invoke(
                    __instance,
                    invocationArguments);
                isThrown = (bool)invocationArguments[3];
                leftHand = !weaponType.IsBow &&
                           attackMode.SlotName == EquipmentDefinitions.SlotTypeOffHand;
                isMultiattack = false;
                randomMonkAttackId = 0;

                return false;
            }
            catch (Exception exception)
            {
                var rootException =
                    exception is TargetInvocationException { InnerException: { } inner }
                        ? inner
                        : exception;

                Trace.LogException(
                    new Exception(
                        "Failed to resolve a Simulacrum weapon animation.",
                        rootException));

                return true;
            }
        }
    }

    private static bool IsVersatileWeaponUsedInOneHand(
        RulesetCharacterSimulacrum duplicate,
        ItemDefinition itemDefinition,
        string slotName)
    {
        if (duplicate?.CharacterInventory == null ||
            itemDefinition?.WeaponDescription?.WeaponTags.Contains(
                TagsDefinitions.WeaponTagVersatile) != true)
        {
            return false;
        }

        var oppositeSlotName =
            slotName == EquipmentDefinitions.SlotTypeOffHand
                ? EquipmentDefinitions.SlotTypeMainHand
                : EquipmentDefinitions.SlotTypeOffHand;

        // A weapon in the off-hand slot is necessarily used one-handed, even when
        // the main hand is empty. A main-hand versatile weapon switches to its
        // one-handed animation only when the opposite hand is occupied.
        return slotName == EquipmentDefinitions.SlotTypeOffHand ||
               duplicate.CharacterInventory.InventorySlotsByName.TryGetValue(
                   oppositeSlotName,
                   out var oppositeSlot) &&
               oppositeSlot.EquipedItem != null;
    }

    [HarmonyPatch(
        typeof(GraphicsCharacterFactoryManager),
        nameof(GraphicsCharacterFactoryManager.InstantiateBodyPartsForMonsterAsync),
        typeof(GraphicsCharacterMonster),
        typeof(bool))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class InstantiateBodyPartsForMonsterAsync_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            GraphicsCharacterFactoryManager __instance,
            GraphicsCharacterMonster __0,
            bool __1,
            ref IEnumerator __result)
        {
            if (__0?.RulesetCharacterMonster is not RulesetCharacterSimulacrum duplicate ||
                !SimulacrumBehavior.UsesInventoryAppearance(duplicate))
            {
                return true;
            }

            // Native body-part loading mutates the monster asset-prefix fields to the
            // selected morphotype-expanded names. Those expanded names are not valid
            // namespaces for a later inventory preview request. Restore the canonical
            // race/subrace/sex prefixes before every world or preview render.
            SimulacrumBehavior.PrepareInventoryAppearance(duplicate);

            __result = __instance.InstantiateBodyPartsFromInventoryAsync(__0, __1);

            return false;
        }
    }

    [HarmonyPatch(typeof(GraphicsCharacterFactoryManager), nameof(GraphicsCharacterFactoryManager.CreateGraphicsCharacterRequest))]
    [UsedImplicitly]
    public static class CreateGraphicsCharacterRequest_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            [HarmonyArgument(1)] RulesetCharacter character,
            [HarmonyArgument(3)] ref Action<GraphicsCharacter> created)
        {
            if (character is not RulesetCharacterMonster monster ||
                monster.MonsterDefinition.GetFirstSubFeatureOfType<CustomModels.MonsterModel>() == null)
            {
                return;
            }

            var native = created;
            created = graphics =>
            {
                if (graphics is GraphicsCharacterMonster monsterGraphics)
                {
                    CustomModels.ApplyMonsterModel(monsterGraphics);
                }
                native?.Invoke(graphics);
            };
        }
    }

    [HarmonyPatch(
        typeof(GraphicsCharacterFactoryManager),
        nameof(GraphicsCharacterFactoryManager.RefreshGraphicsCharacter),
        typeof(GraphicsCharacterMonster),
        typeof(Action))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshGraphicsCharacterMonster_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            GraphicsCharacterFactoryManager __instance,
            [HarmonyArgument(0)] GraphicsCharacterMonster graphicsCharacter,
            [HarmonyArgument(1)] ref Action refreshed)
        {
            if (graphicsCharacter?.RulesetCharacterMonster?.MonsterDefinition
                    .GetFirstSubFeatureOfType<CustomModels.MonsterModel>() != null)
            {
                var callback = refreshed;
                refreshed = () =>
                {
                    CustomModels.ApplyMonsterModel(graphicsCharacter);
                    callback?.Invoke();
                };
                return;
            }
            if (graphicsCharacter?.RulesetCharacterMonster is not
                    RulesetCharacterSimulacrum duplicate ||
                !SimulacrumBehavior.UsesInventoryAppearance(duplicate))
            {
                return;
            }

            var nativeCallback = refreshed;

            refreshed = () =>
            {
                var succeeded = false;

                try
                {
                    succeeded = FinalizeInventoryAppearance(__instance, graphicsCharacter);
                }
                catch (Exception exception)
                {
                    Trace.LogException(
                        new Exception(
                            "Failed to finalize a Simulacrum inventory appearance.",
                            exception));
                }
                finally
                {
                    var state = InventoryAppearanceFinalizationStates.GetValue(
                        graphicsCharacter,
                        _ => new InventoryAppearanceFinalizationState());

                    state.Generation++;
                    state.Succeeded = succeeded;
                    nativeCallback?.Invoke();
                }
            };
        }
    }

    private static bool FinalizeInventoryAppearance(
        GraphicsCharacterFactoryManager graphicsFactory,
        GraphicsCharacterMonster graphicsCharacter)
    {
        var succeeded = true;

        // The native monster refresh stops after ApplyLayer/RefreshRenderers, while its
        // initial humanoid creation also performs these three finalization steps. The
        // inventory body-part substitution above needs the same tail so newly created
        // hands and forearms receive the Simulacrum's morphotype colors.
        TryFinalize("update-lods", graphicsCharacter.UpdateLods);
        TryFinalize(
            "setup-after-equipment",
            () =>
            {
                graphicsCharacter.SetupAfterEquipment();
                SimulacrumBehavior.ApplyInventoryAppearanceClassAnimation(graphicsCharacter);
            });
        TryFinalize(
            "refresh-morphotypes",
            () =>
            {
                if (RefreshAllMorphotypeParameters == null)
                {
                    throw new MissingMethodException(
                        typeof(GraphicsCharacterFactoryManager).FullName,
                        "RefreshAllMorphotypeParameters");
                }

                RefreshAllMorphotypeParameters.Invoke(
                    graphicsFactory,
                    [graphicsCharacter]);
            });
        return succeeded;

        void TryFinalize(string stage, Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                var rootException =
                    exception is TargetInvocationException { InnerException: { } inner }
                        ? inner
                        : exception;

                succeeded = false;
                Trace.LogException(
                    new Exception(
                        $"Failed to finalize a Simulacrum inventory appearance ({stage}).",
                        rootException));
            }
        }
    }

    private sealed class InventoryAppearanceFinalizationState
    {
        internal int Generation { get; set; }
        internal bool Succeeded { get; set; }
    }

    [HarmonyPatch(typeof(GraphicsCharacterFactoryManager),
        nameof(GraphicsCharacterFactoryManager.InstantiateWieldedItemAsNeeded))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class InstantiateWieldedItemAsNeeded_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GraphicsCharacter graphicsCharacter,
            RulesetItem rulesetItem,
            string slotName)
        {
            CustomModels.ApplyWieldedItemPresentation(graphicsCharacter, rulesetItem, slotName);

            //PATCH: Support for custom scaling of equipped items.
            //Used to scale reach weapons and hand crossbows
            var feature = CustomModels.GetWieldedItemFeature<CustomScale>(rulesetItem.ItemDefinition);

            if (feature == null ||
                !graphicsCharacter.WieldedInstantiatedItems.TryGetValue(slotName, out var itemObject) ||
                !itemObject)
            {
                return;
            }

            var itemTransform = itemObject.transform;
            var scale = itemTransform.localScale;

            scale.x *= feature.X;
            scale.y *= feature.Y;
            scale.z *= feature.Z;
            itemTransform.localScale = scale;
        }
    }

    [HarmonyPatch(
        typeof(GraphicsCharacterFactoryManager),
        "RefreshAllMorphotypeParameters",
        typeof(GraphicsCharacter))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshAllMorphotypeParameters_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            [HarmonyArgument(0)] GraphicsCharacter graphicsCharacter,
            out (object Models, object Appearance) __state)
        {
            __state = (RacesContext.BeginCharacterModelMaterialRefresh(graphicsCharacter), null);
            __state.Appearance = BeginGnomeScavengerRefresh(graphicsCharacter);
        }

        [UsedImplicitly]
        public static Exception Finalizer((object Models, object Appearance) __state, Exception __exception)
        {
            try { EndGnomeScavengerRefresh(__state.Appearance, __exception != null); }
            catch (Exception exception)
            {
                __exception = __exception == null ? exception : new AggregateException(__exception, exception);
            }
            try { RacesContext.EndCharacterModelMaterialRefresh(__state.Models, __exception != null); }
            catch (Exception exception)
            {
                __exception = __exception == null ? exception : new AggregateException(__exception, exception);
            }
            return __exception;
        }
    }

#if false
    [HarmonyPatch(typeof(GraphicsCharacterFactoryManager),
        nameof(GraphicsCharacterFactoryManager.CollectBodyPartsToLoadWherePossible_Morphotypes))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CollectBodyPartsToLoadWherePossible_Morphotypes_Patch
    {
        [UsedImplicitly]
        public static void Postfix(GraphicsCharacterFactoryManager __instance)
        {
            //PATCH: support for horns on all races
            var searchTermFemale = "_Female_" + MorphotypeElementDefinition.ElementCategory.Horns;
            var searchTermMale = "_Male_" + MorphotypeElementDefinition.ElementCategory.Horns;

            for (var i = 0; i < __instance.shapePartsToLoad.Length; i++)
            {
                var pos = __instance.shapePartsToLoad[i].IndexOf(searchTermFemale, StringComparison.InvariantCulture);

                if (pos > 0)
                {
                    var raceName = __instance.shapePartsToLoad[i].Substring(0, pos);
                    var newPartName = __instance.shapePartsToLoad[i].Replace(raceName, "Dragonborn");

                    __instance.shapePartsToLoad[i] = newPartName;
                }

                pos = __instance.shapePartsToLoad[i].IndexOf(searchTermMale, StringComparison.InvariantCulture);

                // ReSharper disable once InvertIf
                if (pos > 0)
                {
                    var raceName = __instance.shapePartsToLoad[i].Substring(0, pos);
                    var newPartName = __instance.shapePartsToLoad[i].Replace(raceName, "Dragonborn");

                    __instance.shapePartsToLoad[i] = newPartName;
                }
            }
        }
    }
#endif
}
