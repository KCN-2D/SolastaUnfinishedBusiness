using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using JetBrains.Annotations;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Builders.Features;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Races;
using SolastaUnfinishedBusiness.Validators;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.AddressableAssets.ResourceLocators;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.UI;
using BodyPart = GraphicsCharacterDefinitions.BodyPart;
using Stopwatch = System.Diagnostics.Stopwatch;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionSenses;

namespace SolastaUnfinishedBusiness.Models;

internal static partial class RacesContext
{
    private const int SpeciesBaseWalkSpeed2024 = 6;

    private static readonly FeatureDefinitionAbilityCheckAffinity AbilityCheckAffinityDarknessPerceptive =
        FeatureDefinitionAbilityCheckAffinityBuilder
            .Create("AbilityCheckAffinityDarknessPerceptive")
            .SetGuiPresentation(Category.Feature)
            .BuildAndSetAffinityGroups(CharacterAbilityCheckAffinity.Advantage,
                abilityProficiencyPairs: (AttributeDefinitions.Wisdom, SkillDefinitions.Perception))
            .AddCustomSubFeatures(ValidatorsCharacter.IsUnlitOrDarkness)
            .AddToDB();

    internal static Dictionary<CharacterRaceDefinition, float> RaceScaleMap { get; } = [];
    internal static HashSet<CharacterRaceDefinition> Races { get; private set; } = [];
    internal static HashSet<CharacterRaceDefinition> Subraces { get; private set; } = [];

    private static readonly Dictionary<RacePresentation, bool> OriginalBodyShapeCategories = [];
    private static readonly (BodyPart Receiver, BodyPart Donor)[] SkinJoints =
    [
        (BodyPart.Head, BodyPart.Body),
        (BodyPart.Forearms, BodyPart.Body),
        (BodyPart.Hands, BodyPart.Forearms),
        (BodyPart.Feet, BodyPart.Body)
    ];
    private static readonly MethodInfo BindCharacterCustomizationElements =
        AccessTools.Method(typeof(CharacterStageIdentityDefinitionPanel), "BindCharacterCustomizationElements");
    private static readonly AccessTools.FieldRef<CharacterStagePanel, RulesetCharacterHero> IdentityHero =
        AccessTools.FieldRefAccess<CharacterStagePanel, RulesetCharacterHero>("currentHero");
    private static readonly FieldInfo IdentitySelectedOptions =
        AccessTools.Field(typeof(CharacterStageIdentityDefinitionPanel), "selectedOptionsByPart");
    private static readonly FieldInfo IdentityCustomizationOptions =
        AccessTools.Field(typeof(CharacterStageIdentityDefinitionPanel), "customizationOptionsBySelectedOrigin");
    private static readonly FieldInfo CharacterLodGroupField =
        AccessTools.Field(typeof(GraphicsCharacter), "sharedLodGroup");
    private static readonly AccessTools.FieldRef<RacePresentation, MorphotypeElementDefinition.ElementCategory[]>
        BodyShapeCategories = AccessTools.FieldRefAccess<RacePresentation,
            MorphotypeElementDefinition.ElementCategory[]>("availableMorphotypeCategories");

    internal static void Load()
    {
        _bodyShapesUnloading = false;
        _characterModelsUnloading = false;
        if (_characterModelCatalog == null) _characterModelCatalogAttempted = false;
        Morphotypes.Load();
        LoadBodyShapeFields();
        _ = CustomModels.SkinMeshSource.StartNativeMetadataPreparation()
            .ContinueWith(failed => _ = failed.Exception, TaskContinuationOptions.OnlyOnFaulted);

        LoadRace(RaceBattlebornBuilder.RaceBattleborn);
        LoadRace(RaceBolgrifBuilder.RaceBolgrif);
        LoadRace(RaceFairyBuilder.RaceFairy);
        LoadRace(RaceImpBuilder.RaceImp);
        LoadRace(RaceKoboldBuilder.RaceKobold);
        LoadRace(RaceMalakhBuilder.RaceMalakh);
        LoadRace(RaceOligathBuilder.RaceOligath);
        LoadRace(RaceWendigoBuilder.RaceWendigo);
        LoadRace(RaceWildlingBuilder.RaceWildling);
        LoadRace(RaceWyrmkinBuilder.RaceWyrmkin);
        LoadRace(RaceLizardfolkBuilder.RaceLizardfolk);
        LoadRace(RaceOniBuilder.RaceOni);

        _ = RaceTieflingBuilder.RaceTiefling;

        LoadSubrace(RaceTieflingBuilder.RaceTieflingDevilTongue);
        LoadSubrace(RaceTieflingBuilder.RaceTieflingFeral);
        LoadSubrace(RaceTieflingBuilder.RaceTieflingMephistopheles);
        LoadSubrace(RaceTieflingBuilder.RaceTieflingZariel);

        _ = RaceHalfElfBuilder.RaceHalfElfVariant;

        LoadSubrace(RaceHalfElfBuilder.RaceHalfElfHighVariant);
        LoadSubrace(RaceHalfElfBuilder.RaceHalfElfSylvanVariant);
        LoadSubrace(RaceHalfElfBuilder.RaceHalfElfDarkVariant);

        LoadSubrace(SubraceDarkelfBuilder.SubraceDarkelf);
        LoadSubrace(SubraceGrayDwarfBuilder.SubraceGrayDwarf);
        LoadSubrace(SubraceIronbornDwarfBuilder.SubraceIronbornDwarf);
        LoadSubrace(SubraceObsidianDwarfBuilder.SubraceObsidianDwarf);
        LoadSubrace(SubraceShadarKaiBuilder.SubraceShadarKai);

        // sorting
        Races = Races.OrderBy(x => x.FormatTitle()).ToHashSet();
        Subraces = Subraces.OrderBy(x => x.FormatTitle()).ToHashSet();

        // settings paring
        foreach (var name in Main.Settings.RaceEnabled
                     .Where(name => Races.All(x => x.Name != name))
                     .ToArray())
        {
            Main.Settings.RaceEnabled.Remove(name);
        }

        foreach (var name in Main.Settings.SubraceEnabled
                     .Where(name => Subraces.All(x => x.Name != name))
                     .ToArray())
        {
            Main.Settings.SubraceEnabled.Remove(name);
        }

        DatabaseRepository.GetDatabase<CharacterRaceDefinition>()
            .Do(x => x.FeatureUnlocks.Sort(Sorting.CompareFeatureUnlock));

        // final bootstrap
        LoadVision();
        SwitchDarknessPerceptive();
        SwitchDragonbornElementalBreathUsages();
        FlexibleBackgroundsContext.Load();
        FlexibleBackgroundsContext.SwitchFlexibleBackgrounds();
        FlexibleRacesContext.SwitchFlexibleRaces();
        SwitchBodyShapeSetting(false);
    }

    internal static void SwitchBodyShapeSetting(bool refreshViews = true)
    {
        var enabled = SettingsContext.GuiModManagerInstance.EnableAllRaceBodyShapes;
        const MorphotypeElementDefinition.ElementCategory category =
            MorphotypeElementDefinition.ElementCategory.Musculature;

        foreach (var race in DatabaseRepository.GetDatabase<CharacterRaceDefinition>())
        {
            var presentation = race.RacePresentation;
            if (presentation == null)
            {
                continue;
            }

            if (!OriginalBodyShapeCategories.TryGetValue(presentation, out var originallyAvailable))
            {
                originallyAvailable = presentation.IsAvailable(category);
                OriginalBodyShapeCategories.Add(presentation, originallyAvailable);
            }

            if (originallyAvailable || presentation.IsAvailable(category) == enabled)
            {
                continue;
            }

            BodyShapeCategories(presentation) = enabled
                ? [.. presentation.AvailableMorphotypeCategories, category]
                : presentation.AvailableMorphotypeCategories.Where(value => value != category).ToArray();
        }

        if (!refreshViews)
        {
            return;
        }

        // The factory owns every view of an actor, including creation and inventory previews.
        // No ruleset appearance values are rewritten when the setting changes.
        var factory = ServiceRepository.GetService<IGraphicsCharacterFactoryService>();
        if (factory != null)
        {
            foreach (var graphics in factory.GraphicsCharacters.ToArray())
            {
                RefreshCharacterModels(graphics);
                RefreshBodyShape(graphics);
            }
        }

        foreach (var panel in Resources.FindObjectsOfTypeAll<CharacterStageIdentityDefinitionPanel>())
        {
            var hero = IdentityHero(panel);
            if (panel.gameObject.activeInHierarchy && panel.Visible && hero?.RaceDefinition != null &&
                ReferenceEquals(panel.CharacterBuildingService?.CurrentLocalHeroCharacter, hero) &&
                IdentitySelectedOptions.GetValue(panel) is Dictionary<MorphotypeElementDefinition.ElementCategory, int>
                    selectedOptions && selectedOptions.ContainsKey(MorphotypeElementDefinition.ElementCategory.Origin) &&
                IdentityCustomizationOptions.GetValue(panel) is System.Collections.IDictionary { Count: > 0 })
            {
                // Refresh commits all current controls back into the hero. Rebinding the
                // modifiers only changes visibility and keeps those appearance values intact.
                BindCharacterCustomizationElements.Invoke(panel, null);
            }
        }
    }

    internal static void RefreshBodyShape(GraphicsCharacter graphics)
    {
        if (!_bodyShapesUnloading && graphics && graphics.RulesetCharacter != null && graphics.Animator &&
            graphics.GetComponent<CharacterModelPresentation>() is not
                ({ IsInitializing: true } or { IsPreparingAppearanceFit: true }))
        {
            ServiceRepository.GetService<IGraphicsCharacterFactoryService>()?
                .RefreshMorphotypeParameters(graphics, MorphotypeElementDefinition.ElementCategory.Musculature);
        }
    }

    internal static void ReleaseBodyShape(GraphicsCharacter graphics)
    {
        if (graphics) graphics.GetComponent<BodyShapePresentation>()?.Release(false);
    }

    internal static CustomModels.SkinMeshSource.SourceGraph SuspendBodyShapeWithNativeOwner(
        GraphicsCharacter graphics, IEnumerable<SkinnedMeshRenderer> renderers, Action restoreOwner)
    {
        if (!graphics) { restoreOwner(); return null; }
        var body = graphics.GetComponent<BodyShapePresentation>();
        if (body && body.TrySuspendNativeOwner(restoreOwner, out var retained)) return retained;
        // A natively initialized part can precede its first body overlay. Use
        // the same owner transaction with unchanged source meshes in that case.
        var live = CharacterModelRenderers(graphics);
        var targets = renderers.Where(renderer => renderer && live.Contains(renderer)).Distinct().ToArray();
        if (targets.Length == 0) { restoreOwner(); return null; }
        var sources = CustomModels.SkinMeshSource.Capture(graphics, targets) ??
            throw new InvalidOperationException("A native presentation mutation has no complete source binding.");
        if (!sources.Values.Any(source => source.ClothOwner)) { restoreOwner(); return null; }
        var graph = CustomModels.SkinMeshSource.PrepareMeshes(graphics,
            sources.ToDictionary(pair => pair.Key, pair => (pair.Value, pair.Value.Original)));
        try
        {
            graph.Apply(false);
            graph.RestoreWithNativeOwner(false, restoreOwner);
            return graph;
        }
        catch (Exception failure)
        {
            try { graph.Restore(false); }
            catch (Exception rollback)
            { throw new AggregateException("Native presentation suspension and recovery failed.", failure, rollback); }
            throw;
        }
    }

    internal static void BindNativeBodyDerivedBone(GraphicsCharacter graphics, SkinnedMeshRenderer renderer,
        Transform parent, Transform bone, Matrix4x4 local)
    {
        if (!graphics || graphics.GetComponent<BodyShapePresentation>() is not { } owner)
            throw new InvalidOperationException("A generated native source bone has no presentation owner.");
        owner.BindDerivedBone(renderer, parent, bone, local);
    }

    private static (GraphicsCharacter Character, Slider Slider) _bodyShapePreview;

    internal static (GraphicsCharacter Character, Slider Slider) EnterBodyShapePreview(
        (GraphicsCharacter Character, Slider Slider) preview)
    {
        var previous = _bodyShapePreview;
        _bodyShapePreview = preview;
        return previous;
    }

    internal static void CommitBodyShapePreview(GraphicsCharacter graphics)
    {
        if (graphics) graphics.GetComponent<BodyShapePresentation>()?.CommitPreview();
    }

    internal static void PrepareBodyShapePreview(GraphicsCharacter graphics)
    {
        if (!_bodyShapesUnloading && graphics && UsesBodyShapeAppearance(graphics.RulesetCharacter))
        {
            var owner = graphics.GetComponent<BodyShapePresentation>() ?? graphics.gameObject.AddComponent<BodyShapePresentation>();
            owner.Bind(graphics);
            owner.EnablePreview();
        }
    }

    private readonly struct BodyShapeSelection(BodyShapeField field, float value, float defaultValue, bool supplemental)
    {
        internal readonly BodyShapeField Field = field;
        internal readonly float Value = value;
        internal readonly float DefaultValue = defaultValue;
        internal readonly bool Supplemental = supplemental;
    }

    private static bool TryGetBodyShapeSelection(GraphicsCharacter graphics, out BodyShapeSelection selection)
    {
        selection = default;
        var character = graphics?.RulesetCharacter;
        if (!UsesBodyShapeAppearance(character) || !TryGetRaceIdentity(character, out var race, out var subRace))
            return false;

        var enabled = SettingsContext.GuiModManagerInstance.EnableAllRaceBodyShapes;
        var presentation = subRace?.RacePresentation ?? race.RacePresentation;
        if (presentation == null) return false;

        var originallyAvailable = HasNativeBodyShape(presentation);
        var value = (float)presentation.DefaultMusculature;
        if ((enabled || originallyAvailable) && character.MorphotypeElementAdditionalValues.TryGetValue(
                MorphotypeElementDefinition.ElementCategory.Musculature, out var savedValue) &&
            BodyShapeFinite(savedValue)) value = Mathf.Clamp(savedValue, 0f, 100f);
        var supplemental = enabled || originallyAvailable;
        var field = supplemental ? GetBodyShapeField(character.Sex == CreatureSex.Female ? 1 : 0) : null;
        selection = new BodyShapeSelection(field, value, presentation.DefaultMusculature, supplemental);
        return true;
    }

    internal static bool TryPreviewBodyShape(GraphicsCharacter graphics) =>
        !_bodyShapesUnloading && _bodyShapePreview.Character == graphics &&
        TryGetBodyShapeSelection(graphics, out var selection) &&
        graphics.GetComponent<BodyShapePresentation>()?.TryPreview(graphics, selection, _bodyShapePreview.Slider) == true;

    internal static bool ApplyBodyShape(GraphicsCharacter graphics)
    {
        if (_bodyShapesUnloading) return true;
        if (DeferBodyShapeDuringCreation(graphics))
            return graphics.GetComponent<BodyShapePresentation>() is not { HasSources: true };
        if (!TryGetBodyShapeSelection(graphics, out var selection)) return true;
        var previous = graphics.GetComponent<BodyShapePresentation>();
        previous?.RestorePreview();
        if (previous?.TryResumeWardrobeFit(graphics, selection) == true) return false;
        if (previous?.KeepsBodyShape(graphics, selection) == true)
        {
            if (previous.IsPending || previous.NeedsPreviewPreparation)
                previous.Refresh(graphics, selection.Field, selection.Value, selection.DefaultValue, selection.Supplemental);
            return false;
        }
        if (previous?.TryReuseBodyShape(graphics, selection) != true)
        {
            ReleaseBodyShape(graphics);
            if (previous?.HasSources == true) return false;
        }
        foreach (var renderer in graphics.BlendShapeRenderers)
        {
            if (IsProtectedBodyRenderer(graphics, renderer, out var headAttachment)) continue;
            var mesh = renderer ? renderer.sharedMesh : null;
            var index = NativeBodyShapeFrame(mesh);
            if (index >= 0) SetBlendShapeWeight(renderer, index, headAttachment ? selection.DefaultValue : selection.Value);
        }
        ApplySupplementalBodyShape(graphics, selection);
        return false;
    }

    internal static bool HasPendingAppearanceFit(GraphicsCharacter graphics) => graphics &&
        (graphics.GetComponent<CharacterModelPresentation>() is { isActiveAndEnabled: true, IsPending: true } ||
         graphics.GetComponent<BodyShapePresentation>() is
             ({ isActiveAndEnabled: true, IsPending: true } or { IsWardrobeFitPending: true }));

    internal static LODGroup CompleteModelPortraitLod(GraphicsCharacter graphics) => graphics && UsesCompleteCharacterModels &&
        graphics.CharacterType == GraphicsCharacterDefinitions.CharacterType.Photo ? graphics.sharedLodGroup : null;

    private static bool HasNativeBodyShape(RacePresentation presentation) =>
        presentation != null && (!OriginalBodyShapeCategories.TryGetValue(presentation, out var available) || available);

    internal static void SyncNativeBodyRest(GraphicsCharacter graphics)
    {
        if (_bodyShapesUnloading || !graphics || graphics.RulesetCharacter == null || !graphics.Animator ||
            UsesBodyShapeAppearance(graphics.RulesetCharacter)) return;
        if (DeferBodyShapeDuringCreation(graphics)) return;
        if (graphics.GetComponent<CharacterModelPresentation>() is { IsInitializing: true }) return;
        if (graphics is not GraphicsCharacterMonster monster || !monster.HumanoidMonsterPresentationDefinition) return;
        var body = (int)GraphicsCharacterDefinitions.BodyPart.Body;
        var targets = Part(graphics.ShapeSkinnedMeshRenderersPerBodySlot)
            .Concat(Part(graphics.ArmorSkinnedMeshRenderersPerBodySlot))
            .Where(renderer => renderer && renderer.sharedMesh &&
                graphics.BlendShapeRenderers.Contains(renderer) && NativeBodyShapeFrame(renderer.sharedMesh) >= 0).ToHashSet();
        IEnumerable<SkinnedMeshRenderer> Part(SkinnedMeshRenderer[][] slots) =>
            slots != null && body < slots.Length ? slots[body] ?? [] : [];
        var sources = CustomModels.SkinMeshSource.Capture(graphics, targets);
        if (sources == null || !sources.Values.Any(source => source.ClothOwner && source.OwnerCurrent)) return;
        // NPC appearance values and physical weights remain owned by the native factory.
        var owner = graphics.GetComponent<BodyShapePresentation>() ?? graphics.gameObject.AddComponent<BodyShapePresentation>();
        if (owner.HasSources) return;
        owner.Bind(graphics);
        if (owner.isActiveAndEnabled) owner.Refresh(graphics, null, 0f, 0f, false);
    }

    internal static bool PrepareNativeBodyRest(GraphicsCharacter graphics)
    {
        if (!graphics || UsesBodyShapeAppearance(graphics.RulesetCharacter)) return true;
        ReleaseBodyShape(graphics);
        return graphics.GetComponent<BodyShapePresentation>() is not { HasSources: true };
    }

    private static bool DeferBodyShapeDuringCreation(GraphicsCharacter graphics)
    {
        if (!graphics ||
            !UsesBodyShapeAppearance(graphics.RulesetCharacter) &&
            graphics is not GraphicsCharacterMonster { HumanoidMonsterPresentationDefinition: not null }) return false;
        var owner = graphics.GetComponent<BodyShapePresentation>();
        if (!CharacterModelCreations.ContainsKey(graphics) && owner?.NativePartsRetiring(graphics) != true &&
            !HasPendingBodyShapeSources(graphics) &&
            ApplyingAppearanceEdit(graphics)?.BodyDeferredFrame != Time.frameCount) return false;
        // The factory still owns native morph weights until every renderer, virtual
        // deformer and copied collider has been rebound to the actor's skeleton.
        owner ??= graphics.gameObject.AddComponent<BodyShapePresentation>();
        owner.Bind(graphics);
        owner.DeferRefresh();
        return true;
    }

    private static bool HasPendingBodyShapeSources(GraphicsCharacter graphics) =>
        graphics.GetComponent<CharacterModelPresentation>() is { isActiveAndEnabled: true } model &&
        (model.IsPreparingAppearanceFit || UsesCompleteCharacterModels && model.HasPendingSourceRefresh);

    internal static void BeginCharacterModelCreation(GraphicsCharacter graphics)
    {
        if (!graphics) return;
        CharacterModelCreations.TryGetValue(graphics, out var state);
        CharacterModelCreations[graphics] = (state.Count + 1, state.Failed);
    }

    internal static bool EndCharacterModelCreation(GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics,
        RulesetCharacter actor, bool completed)
    {
        if (ReferenceEquals(graphics, null)) return completed;
        if (!CharacterModelCreations.TryGetValue(graphics, out var state) || state.Count <= 0)
        {
            CharacterModelCreations.Remove(graphics);
            if (graphics) graphics.GetComponent<BodyShapePresentation>()?.Release(false);
            ReportBodyShapeError("creation-owner", new InvalidOperationException("A native appearance creation scope lost its ownership depth."));
            return false;
        }
        var failed = state.Failed || !completed;
        if (state.Count > 1) { CharacterModelCreations[graphics] = (state.Count - 1, failed); return !failed; }
        CharacterModelCreations.Remove(graphics);
        if (!graphics) return false;
        var current = !failed && factory && !_characterModelsUnloading && !_bodyShapesUnloading &&
                      ReferenceEquals(actor, graphics.RulesetCharacter) && !factory.IsAbortingGraphicsCharacter(graphics);
        if (current && IsSupersededAppearancePreview(graphics)) return !failed;
        if (current)
        {
            if (SelectedGroomFace(actor) is { } face)
                foreach (var (renderer, _) in GroomRenderers(graphics.ShapeSkinnedMeshRenderersPerBodySlot))
                    if (NativeGroomFaceFits.TryGetValue(renderer, out var fit)) fit.Apply(renderer, face);
            if (UsesCompleteCharacterModels) RefreshCharacterModels(graphics);
        }

        var owner = graphics.GetComponent<BodyShapePresentation>();
        if (owner?.IsPending != true) return !failed;
        if (current) RefreshBodyShape(graphics);
        else owner.Release(false);
        return !failed;
    }

    private static bool UsesBodyShapeAppearance(RulesetCharacter character) => character is RulesetCharacterHero ||
        character is RulesetCharacterSimulacrum duplicate && SimulacrumBehavior.UsesInventoryAppearance(duplicate);

    private static bool UsesCharacterModelPresentation(GraphicsCharacter graphics) =>
        SettingsContext.GuiModManagerInstance.EnableCustomFaces ||
        SettingsContext.GuiModManagerInstance.EnableAllRaceBodyShapes && UsesBodyShapeAppearance(graphics?.RulesetCharacter);

    private static bool UsesCompleteCharacterModels =>
        SettingsContext.GuiModManagerInstance.EnableCustomFaces && _characterModelCatalog?.UsesCompleteParts == true;

    internal static bool UsesNpcModelPortrait(RulesetCharacterMonster monster) =>
        monster?.MonsterDefinition != null && SettingsContext.GuiModManagerInstance.EnableCustomFaces &&
        (monster.HumanoidMonsterPresentationDefinition || UsesCompleteCharacterModels &&
            _characterModelCatalog.TryGetRootPrefab(CharacterModelRootKey(monster), out _));

    private static CharacterModelCatalog CharacterModelMeshCatalog =>
        SettingsContext.GuiModManagerInstance.EnableCustomFaces && !UsesCompleteCharacterModels
            ? _characterModelCatalog
            : null;

    private const string BodyVolumePositive = "UB_BodyVolumePositive";
    private const string BodyVolumeNegative = "UB_BodyVolumeNegative";
    private const string BodyShapeGeometryKeyPrefix = "body-shape:";
    private const string YouthfulFace = "UB_YouthfulFace";
    private const string ElderlyFace = "UB_ElderlyFace";
    // The factory registers native body renderers by blend-shape count and drives
    // their first frame. Asset-qualified frame names use the same native contract.
    private static int NativeBodyShapeFrame(Mesh mesh) => mesh && mesh.blendShapeCount > 0 &&
        mesh.GetBlendShapeName(0) is not BodyVolumePositive and not BodyVolumeNegative and not YouthfulFace and not ElderlyFace
            ? 0
            : -1;
    private static void SetBlendShapeWeight(SkinnedMeshRenderer renderer, int index, float weight)
    {
        // The idle upkeep can recover a replaced weight without dirtying the
        // skinned renderer on every frame while its body remains stationary.
        if (renderer.GetBlendShapeWeight(index) != weight) renderer.SetBlendShapeWeight(index, weight);
    }
    private static readonly ConditionalWeakTable<Mesh, BodyShapeRest> BodyShapeRestCache = new();
    private static readonly BodyShapeField[] BodyShapeFields = new BodyShapeField[2];
    private static readonly HashSet<string> BodyShapeErrors = [];
    private static readonly HashSet<BodyShapePresentation> BodyShapeOwners = [];
    private static bool _bodyShapesUnloading;

    internal static void UnloadBodyShapes()
    {
        _bodyShapesUnloading = true;
        _nativeRestProxy?.Destroy();
        _nativeRestProxy = null;
        foreach (var owner in BodyShapeOwners.ToArray()) owner.Release(Main.IsApplicationQuitting);
        UnloadCharacterModels();
        const MorphotypeElementDefinition.ElementCategory category = MorphotypeElementDefinition.ElementCategory.Musculature;
        foreach (var original in OriginalBodyShapeCategories)
        {
            if (original.Key.IsAvailable(category) == original.Value) continue;
            BodyShapeCategories(original.Key) = original.Value
                ? [.. original.Key.AvailableMorphotypeCategories, category]
                : original.Key.AvailableMorphotypeCategories.Where(value => value != category).ToArray();
        }
    }
    private static readonly ConditionalWeakTable<Mesh, string> CharacterModelFingerprints = new();
    private static readonly ConditionalWeakTable<Texture, string> CharacterModelTextureFingerprints = new();
    private static readonly HashSet<CharacterModelPresentation> CharacterModelOwners = [];
    private static readonly Dictionary<GraphicsCharacter, (int Count, bool Failed)> CharacterModelCreations = [];
    private static readonly Dictionary<GraphicsCharacter, (LODGroup Group, LOD[] Levels, Dictionary<Renderer, bool> Hidden)>
        CharacterModelLodStates = [];
    private static readonly HashSet<string> CharacterModelErrors = [];
    private static CharacterModelCatalog _characterModelCatalog;
    private static readonly HashSet<CharacterModelResourceLease> CharacterModelResourceOwners = [];
    private static bool _characterModelsUnloading, _characterModelCatalogAttempted, _characterModelRefreshPending;
    private sealed class CharacterModelBlueprint(string digest, JObject template, CharacterModelManifest resources, string directory)
    {
        internal readonly string Digest = digest;
        internal readonly JObject Template = template;
        internal readonly CharacterModelManifest Resources = resources;
        internal readonly string Directory = directory;
    }
    private static CharacterModelBlueprint _characterModelBlueprint;
    private static Task<CharacterModelBlueprint> _characterModelPreparation, _characterModelPreparationWorker;
    private static CancellationTokenSource _characterModelPreparationCancellation;
    [ThreadStatic] private static CancellationToken _characterModelReadCancellation;
    private static int _characterModelPreparationGeneration;
    private static bool _characterModelPreparationStarted;

    internal static bool CharacterModelsReady => !SettingsContext.GuiModManagerInstance.EnableCustomFaces ||
        !_characterModelsUnloading && _characterModelCatalog is { IsRetiring: false };

    internal static bool CharacterModelPreparationFailed => !CharacterModelsReady &&
        _characterModelCatalogAttempted && _characterModelPreparation == null;

    internal static string CharacterModelPreparationStatus => UpdateContext.CharacterModelsDownloading &&
                                                            UpdateContext.CharacterModelsDownloadProgress < 100
        ? Gui.Format("ModUi/&CharacterModelsDownloadProgress", UpdateContext.CharacterModelsDownloadProgress.ToString())
        : Gui.Localize(CharacterModelPreparationFailed
            ? "ModUi/&CharacterModelsUnavailable"
            : "ModUi/&CharacterModelsPreparing");

    internal static void RetryCharacterModels()
    {
        if (CharacterModelsReady) return;
        CancelCharacterModelCatalogPreparation();
        _characterModelCatalogAttempted = false;
        PrepareCharacterModelCatalog();
    }

    internal static IEnumerator WaitForCharacterModels(IEnumerator action)
    {
        try
        {
            if (!CharacterModelsReady) PrepareCharacterModelCatalog();
            while (!_characterModelsUnloading && !Main.IsApplicationQuitting && !CharacterModelsReady)
                yield return null;
            if (_characterModelsUnloading || Main.IsApplicationQuitting) yield break;
            while (action.MoveNext()) yield return action.Current;
        }
        finally { (action as IDisposable)?.Dispose(); }
    }

    internal static void StartCharacterModelCatalogPreparation()
    {
        if (_characterModelsUnloading || !SettingsContext.GuiModManagerInstance.EnableCustomFaces ||
            _characterModelCatalog != null || _characterModelPreparation != null || _characterModelCatalogAttempted) return;

        _characterModelCatalogAttempted = true;
        var generation = _characterModelPreparationGeneration;
        var cancellation = new CancellationTokenSource();
        _characterModelPreparationCancellation = cancellation;
        var previous = _characterModelBlueprint;
        var directory = System.IO.Path.Combine(Main.ModFolder, "BlenderModels", "CharacterModels");
        CharacterModelBlueprint Read()
        {
            if (generation != Volatile.Read(ref _characterModelPreparationGeneration)) return null;
            _characterModelReadCancellation = cancellation.Token;
            try
            {
                return CharacterModelCatalog.ReadBlueprint(directory, previous);
            }
            finally { _characterModelReadCancellation = default; }
        }
        _characterModelPreparation = _characterModelPreparationWorker == null
            ? Task.Run(Read)
            : _characterModelPreparationWorker.ContinueWith(previousWorker =>
            {
                _ = previousWorker.Exception;
                return Read();
            }, TaskScheduler.Default);
        _characterModelPreparationWorker = _characterModelPreparation;
    }

    private static void PrepareCharacterModelCatalog()
    {
        if (_characterModelsUnloading || !SettingsContext.GuiModManagerInstance.EnableCustomFaces ||
            _characterModelCatalog != null) return;
        StartCharacterModelCatalogPreparation();
        if (_characterModelPreparation != null && !_characterModelPreparationStarted &&
            ServiceRepository.GetService<IGraphicsCharacterFactoryService>() is MonoBehaviour factory)
        {
            _characterModelPreparationStarted = true;
            factory.StartCoroutine(CompleteCharacterModelCatalog(_characterModelPreparation,
                _characterModelPreparationGeneration));
        }
    }

    private static IEnumerator CompleteCharacterModelCatalog(Task<CharacterModelBlueprint> preparation, int generation)
    {
        bool Current() => generation == _characterModelPreparationGeneration && !_characterModelsUnloading &&
                          SettingsContext.GuiModManagerInstance.EnableCustomFaces;
        try
        {
            while (!preparation.IsCompleted)
            {
                if (!Current()) yield break;
                yield return null;
            }
            if (!Current()) yield break;
            try
            {
                var blueprint = preparation.GetAwaiter().GetResult();
                _characterModelCatalog = CharacterModelCatalog.FromBlueprint(
                    System.IO.Path.Combine(Main.ModFolder, "BlenderModels", "CharacterModels"), blueprint);
                _characterModelBlueprint = blueprint;
                if (_characterModelCatalog.UsesCompleteParts) SwitchCharacterModels();
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { ReportCharacterModelError("catalog", exception); }
        }
        finally
        {
            if (generation == _characterModelPreparationGeneration)
            {
                _characterModelPreparation = null;
                _characterModelPreparationStarted = false;
                _characterModelPreparationCancellation?.Dispose();
                _characterModelPreparationCancellation = null;
            }
            _ = preparation.ContinueWith(failed => _ = failed.Exception, TaskContinuationOptions.OnlyOnFaulted);
        }
        if (Current()) RefreshPendingCharacterModels();
    }

    private static void CancelCharacterModelCatalogPreparation(bool unloading = false)
    {
        UpdateContext.CancelCharacterModelDownload();
        var cancellation = _characterModelPreparationCancellation;
        _characterModelPreparationCancellation = null;
        cancellation?.Cancel();
        if (cancellation != null)
        {
            if (_characterModelPreparationWorker == null || _characterModelPreparationWorker.IsCompleted) cancellation.Dispose();
            else _ = _characterModelPreparationWorker.ContinueWith(_ => cancellation.Dispose());
        }
        _characterModelPreparationGeneration++;
        if (_characterModelPreparation != null)
            _ = _characterModelPreparation.ContinueWith(failed => _ = failed.Exception,
                TaskContinuationOptions.OnlyOnFaulted);
        _characterModelPreparation = null;
        _characterModelPreparationStarted = false;
        if (!unloading) return;
        _characterModelBlueprint = null;
        _characterModelPreparationWorker = null;
    }

    private static bool DeferCharacterModelRefresh => LoadingContext.IsLoadInProgress &&
        ServiceRepository.GetService<IGameLocationService>()?.LocationIsReady != true;

    internal static void RefreshPendingCharacterModels()
    {
        if (!_characterModelRefreshPending || _characterModelsUnloading || _bodyShapesUnloading ||
            DeferCharacterModelRefresh) return;
        if (_characterModelPreparation != null && _characterModelCatalog == null) return;
        _characterModelRefreshPending = false;
        foreach (var owner in CharacterModelOwners.ToArray())
        {
            if (owner) owner.RefreshPending();
            else CharacterModelOwners.Remove(owner);
        }
        foreach (var owner in BodyShapeOwners.ToArray())
        {
            if (owner) owner.RefreshPending();
            else BodyShapeOwners.Remove(owner);
        }
        SynchronizeCharacterModelRefreshPending();
    }

    private static void SynchronizeCharacterModelRefreshPending() =>
        _characterModelRefreshPending = CharacterModelOwners.Any(owner => owner && owner.IsPending) ||
                                        BodyShapeOwners.Any(owner => owner && owner.IsPending);

    internal static void SwitchCharacterModels()
    {
        if (_characterModelsUnloading) return;
        if (!SettingsContext.GuiModManagerInstance.EnableCustomFaces)
            foreach (var graphics in CharacterModelLodStates.Keys.ToArray()) RestoreCharacterModelLods(graphics);
        CharacterModelTextureReadback.SetEnabled(SettingsContext.GuiModManagerInstance.EnableCustomFaces);
        if (_characterModelCatalog == null) _characterModelCatalogAttempted = false;
        if (SettingsContext.GuiModManagerInstance.EnableCustomFaces) PrepareCharacterModelCatalog();
        else CancelCharacterModelCatalogPreparation();
        var factory = ServiceRepository.GetService<IGraphicsCharacterFactoryService>();
        if (factory != null)
            foreach (var graphics in factory.GraphicsCharacters.ToArray())
            {
                if (graphics && CharacterModelCreations.ContainsKey(graphics)) continue;
                if (_characterModelCatalog?.UsesCompleteParts == true && graphics && graphics.Renderers?.Any() == true)
                    RefreshNativeCharacterModel(factory, graphics);
                else RefreshCharacterModels(graphics);
            }
        if (!SettingsContext.GuiModManagerInstance.EnableCustomFaces) ReleaseUnusedCharacterModelCatalog();
        PortraitsContext.RefreshNpcPortraits();
    }

    private static void RefreshNativeCharacterModel(IGraphicsCharacterFactoryService factory, GraphicsCharacter graphics)
    {
        if (graphics is GraphicsCharacterHero hero) factory.RefreshGraphicsCharacter(hero, false);
        else if (graphics is GraphicsCharacterMonster monster) factory.RefreshGraphicsCharacter(monster, null);
    }

    private static void ReleaseUnusedCharacterModelCatalog()
    {
        if (_characterModelCatalog is { HasPreparedSources: false } catalog &&
            (_characterModelsUnloading || catalog.IsRetiring || !SettingsContext.GuiModManagerInstance.EnableCustomFaces) &&
            !catalog.HasLiveSourceOwners && !catalog.HasPackOwners &&
            !CharacterModelOwners.Any(owner => owner && owner.HasCatalogSources))
        {
            catalog.Dispose();
            _characterModelCatalog = null;
            _characterModelCatalogAttempted = false;
            CharacterModelPresentation.ClearUnusedDerivedData();
            if (!_characterModelsUnloading && SettingsContext.GuiModManagerInstance.EnableCustomFaces)
                PrepareCharacterModelCatalog();
        }
    }

    private static readonly ConditionalWeakTable<RulesetCharacter, AppearanceEdit> AppearanceEdits = new();

    private sealed class AppearanceEdit(CharacterViewport viewport, GraphicsCharacterHero preview)
    {
        internal readonly CharacterViewport Viewport = viewport;
        internal readonly GraphicsCharacterHero Preview = preview;
        internal int SelectionFrame;
        internal int Revision;
        internal int FaceRevision;
        internal int ApplyingRevision;
        internal int PublishedRevision;
        internal int BodyDeferredFrame = -1;
        internal bool SelectedFace;
        internal bool SelectionQueued;
        internal bool ApplyingFace;
        internal bool Running;
        internal bool Applying;
        internal bool Cancelled;
        private Camera _previewCamera;
        private RenderTexture _previewTarget;
        private RenderTexture _stagingTarget;
        private Animator _animator;
        private RuntimeAnimatorController _controller;
        private Avatar _avatar;
        private AnimatorStateInfo _animation;

        internal void PreserveAnimation()
        {
            var animator = Preview.Animator;
            if (_animator || !animator || !animator.isInitialized || animator.layerCount == 0 ||
                animator.IsInTransition(0)) return;

            var animation = animator.GetCurrentAnimatorStateInfo(0);
            if (animation.length <= 0f || animation.fullPathHash == 0 || !BodyShapeFinite(animation.normalizedTime)) return;

            _animator = animator;
            _controller = animator.runtimeAnimatorController;
            _avatar = animator.avatar;
            _animation = animation;
        }

        internal void HoldFrame()
        {
            if (_stagingTarget || !Viewport || Viewport.GraphicsCharacter != Preview) return;
            var camera = Viewport.portraitCamera;
            var target = Viewport.renderTexture;
            if (!camera || !camera.isActiveAndEnabled || !target || !target.IsCreated() ||
                camera.targetTexture != target || !Viewport.rawImage || Viewport.rawImage.texture != target) return;

            // Keep the previous frame on screen while the same camera still
            // evaluates visibility and lets the new cloth and animation settle.
            var descriptor = target.descriptor;
            if (descriptor.width % 2 == 0 && descriptor.height % 2 == 0)
            {
                descriptor.width /= 2;
                descriptor.height /= 2;
            }
            _stagingTarget = RenderTexture.GetTemporary(descriptor);
            _previewCamera = camera;
            _previewTarget = target;
            camera.targetTexture = _stagingTarget;
        }

        internal void RestoreAnimation()
        {
            PreserveAnimation();
            var animator = _animator;
            if (!animator || Preview.Animator != animator || !animator.isActiveAndEnabled || !animator.isInitialized ||
                animator.avatar != _avatar || animator.layerCount == 0 || animator.IsInTransition(0)) return;

            var current = animator.GetCurrentAnimatorStateInfo(0);
            if (current.fullPathHash == 0 || current.length <= 0f || !BodyShapeFinite(current.normalizedTime)) return;
            var controller = animator.runtimeAnimatorController;
            if (controller != _controller && current.fullPathHash == _animation.fullPathHash &&
                current.tagHash == _animation.tagHash && current.loop == _animation.loop &&
                current.normalizedTime + 0.001f < _animation.normalizedTime)
            {
                // A face can bring its own portrait controller. Keep the idle
                // phase when the new controller uses the same state on this rig.
                animator.Play(_animation.fullPathHash, 0, _animation.normalizedTime);
                animator.Update(0f);
                current = animator.GetCurrentAnimatorStateInfo(0);
            }
            _controller = controller;
            _animation = current;
        }

        internal void ReleaseFrame()
        {
            if (_stagingTarget)
            {
                if (_previewCamera && _previewCamera.targetTexture == _stagingTarget)
                    _previewCamera.targetTexture = Viewport && Viewport.renderTexture
                        ? Viewport.renderTexture
                        : _previewTarget;
                RenderTexture.ReleaseTemporary(_stagingTarget);
            }
            _previewCamera = null;
            _previewTarget = null;
            _stagingTarget = null;
            _animator = null;
            _controller = null;
        }
    }

    internal static bool IsFaceOrGroomShape(MorphotypeElementDefinition.ElementCategory category) =>
        category is MorphotypeElementDefinition.ElementCategory.FaceShape or
            MorphotypeElementDefinition.ElementCategory.HairShape or MorphotypeElementDefinition.ElementCategory.BeardShape;

    internal static void NoteAppearanceEdit(RulesetCharacter character, CharacterViewport viewport,
        MorphotypeElementDefinition.ElementCategory category)
    {
        if (character == null || !viewport ||
            viewport.GraphicsCharacter is not GraphicsCharacterHero preview || !preview ||
            !ReferenceEquals(preview.RulesetCharacter, character)) return;

        if (!AppearanceEdits.TryGetValue(character, out var edit) || edit.Preview != preview)
        {
            if (edit != null) EndAppearanceEdit(character, edit);
            AppearanceEdits.Add(character, edit = new AppearanceEdit(viewport, preview));
        }
        edit.SelectionFrame = Time.frameCount;
        edit.SelectedFace = category == MorphotypeElementDefinition.ElementCategory.FaceShape;
        edit.SelectionQueued = false;
    }

    internal static bool QueueAppearanceEdit(GraphicsCharacterFactoryManager factory, GraphicsCharacterHero preview)
    {
        var character = preview.RulesetCharacter;
        if (character == null || !AppearanceEdits.TryGetValue(character, out var edit) ||
            edit.Preview != preview || edit.SelectionFrame != Time.frameCount) return false;

        edit.SelectionQueued = true;
        edit.Revision++;
        if (edit.SelectedFace) edit.FaceRevision = edit.Revision;
        if (edit.Running) return true;
        edit.Running = true;
        factory.StartCoroutine(ApplyAppearanceEdits(factory, character, edit));
        return true;
    }

    private static IEnumerator ApplyAppearanceEdits(GraphicsCharacterFactoryManager factory, RulesetCharacter character,
        AppearanceEdit edit)
    {
        var preview = edit.Preview;
        bool Current() => !edit.Cancelled && !_characterModelsUnloading && factory && preview &&
            edit.Viewport && edit.Viewport.isActiveAndEnabled && edit.Viewport.GraphicsCharacter == preview &&
            ReferenceEquals(preview.RulesetCharacter, character) && !factory.IsAbortingGraphicsCharacter(preview);
        bool NativePending() => CharacterModelCreations.ContainsKey(preview) ||
            factory.pendingRefreshRequests.Contains(factory.GetGraphicsCharacterRequestId(preview));
        try
        {
            // Native skips refresh requests while this actor is busy. Preserve
            // the last requested selection and submit it when that owner exits.
            while (Current())
            {
                while (Current() && NativePending()) yield return null;
                if (!Current()) yield break;

                var revision = edit.Revision;
                edit.Applying = true;
                edit.ApplyingRevision = revision;
                edit.ApplyingFace = edit.FaceRevision > edit.PublishedRevision;
                edit.PreserveAnimation();
                factory.RefreshGraphicsCharacter(preview, false);
                while (Current() && edit.Revision == revision && (NativePending() || HasPendingAppearanceFit(preview)))
                {
                    yield return null;
                }
                if (!Current()) yield break;
                if (edit.Revision != revision) continue;

                edit.RestoreAnimation();
                yield break;
            }
        }
        finally { EndAppearanceEdit(character, edit); }
    }

    private static void EndAppearanceEdit(RulesetCharacter character, AppearanceEdit edit)
    {
        edit.Cancelled = true;
        edit.ReleaseFrame();
        if (AppearanceEdits.TryGetValue(character, out var current) && ReferenceEquals(current, edit))
            AppearanceEdits.Remove(character);
    }

    internal static void CancelAppearanceEdit(CharacterViewport viewport)
    {
        var actor = viewport.GraphicsCharacter?.RulesetCharacter;
        if (actor != null && AppearanceEdits.TryGetValue(actor, out var edit) && edit.Viewport == viewport)
            EndAppearanceEdit(actor, edit);
    }

    internal static bool ShouldDelayAppearancePortrait(RulesetCharacter character)
    {
        if (character == null || !AppearanceEdits.TryGetValue(character, out var edit)) return false;
        // Let the viewport finish its native part swap before assembling a
        // second actor for the portrait.
        if (edit.SelectionQueued && edit.Running && edit.Preview && edit.ApplyingFace &&
            edit.ApplyingRevision == edit.Revision)
            return edit.SelectionFrame == Time.frameCount || CharacterModelCreations.ContainsKey(edit.Preview);
        if (edit.SelectionFrame == Time.frameCount) return true;
        if (!edit.Running || !edit.Preview) return false;
        return edit.ApplyingFace ||
            edit.Preview.GetComponent<CharacterModelPresentation>() is not { WaitingForGroomGeometry: true };
    }

    private static AppearanceEdit ApplyingAppearanceEdit(GraphicsCharacter graphics) =>
        graphics is GraphicsCharacterHero hero && hero.RulesetCharacter is { } actor &&
        AppearanceEdits.TryGetValue(actor, out var edit) && edit.Preview == hero && edit.Applying
            ? edit
            : null;

    private static bool IsFaceEditPortrait(GraphicsCharacter graphics) =>
        graphics.CharacterType == GraphicsCharacterDefinitions.CharacterType.Photo &&
        graphics.RulesetCharacter is { } actor && AppearanceEdits.TryGetValue(actor, out var edit) && edit.ApplyingFace;

    private static bool UsesStagedAppearanceFit(GraphicsCharacter graphics) =>
        ApplyingAppearanceEdit(graphics) != null || UsesCompleteCharacterModels &&
        (IsFaceEditPortrait(graphics) || graphics is GraphicsCharacterHero &&
            graphics.CharacterType is (GraphicsCharacterDefinitions.CharacterType.Inventory or
                GraphicsCharacterDefinitions.CharacterType.ActiveCharacter or GraphicsCharacterDefinitions.CharacterType.Photo) &&
            ReferenceEquals(graphics.RulesetCharacter,
                ServiceRepository.GetService<ICharacterBuildingService>()?.CurrentLocalHeroCharacter));

    private static bool IsSupersededAppearancePreview(GraphicsCharacter graphics) =>
        ApplyingAppearanceEdit(graphics) is { } edit && edit.Revision != edit.ApplyingRevision;

    internal static void HoldAppearancePreview(GraphicsCharacter graphics) =>
        ApplyingAppearanceEdit(graphics)?.HoldFrame();

    internal static void RestoreAppearanceAnimation(GraphicsCharacterHero graphics) =>
        ApplyingAppearanceEdit(graphics)?.RestoreAnimation();

    internal static void RefreshCharacterModels(GraphicsCharacter graphics)
    {
        if (_characterModelsUnloading || !graphics || graphics.RulesetCharacter == null) return;
        var owner = graphics.GetComponent<CharacterModelPresentation>();
        try
        {
            if (!UsesCharacterModelPresentation(graphics))
            {
                if (owner && (owner.HasSources || owner.IsPending)) owner.Release(false, owner.HasSources);
                return;
            }
            HashSet<SkinnedMeshRenderer> jointRenderers = null;
            if (UsesCompleteCharacterModels)
            {
                var lease = graphics.GetComponent<CharacterModelResourceLease>() ??
                    graphics.gameObject.AddComponent<CharacterModelResourceLease>();
                lease.Bind(graphics, _characterModelCatalog);
                lease.Synchronize();
                if (CharacterModelCreations.ContainsKey(graphics)) return;
                jointRenderers = CompleteCharacterModelRenderers(graphics);
                if (jointRenderers.Count == 0)
                {
                    if (owner && (owner.HasSources || owner.IsPending)) owner.Release(false, owner.HasSources);
                    return;
                }
            }
            owner ??= graphics.gameObject.AddComponent<CharacterModelPresentation>();
            owner.Bind(graphics);
            if (!owner.isActiveAndEnabled || owner.IsInitializing) return;
            // Native loading creates presentations before sectors and culling decide
            // which ones remain active. Resolve their custom sources at that boundary.
            if (DeferCharacterModelRefresh)
            {
                owner.DeferRefresh();
                return;
            }
            if (SettingsContext.GuiModManagerInstance.EnableCustomFaces &&
                (_characterModelCatalog == null || _characterModelCatalog.IsRetiring))
            {
                PrepareCharacterModelCatalog();
                if (_characterModelPreparation != null || _characterModelCatalog?.IsRetiring == true)
                {
                    owner.DeferRefresh();
                    return;
                }
            }
            owner.Refresh(graphics, CharacterModelMeshCatalog, jointRenderers);
        }
        catch (Exception exception) { ReportCharacterModelError("refresh", exception); }
    }

    private static float FaceAgeProgress(float age) => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(20f, 100f, age));

    internal static void RefreshCharacterModelMaterials(GraphicsCharacter graphics, MorphotypeElementDefinition.ElementCategory category)
    {
        if (_characterModelsUnloading || !graphics || !SettingsContext.GuiModManagerInstance.EnableCustomFaces) return;
        try
        {
            var lease = graphics.GetComponent<CharacterModelResourceLease>();
            if (category == MorphotypeElementDefinition.ElementCategory.Skin)
                lease?.RefreshBodySkinTint();
            var presentation = graphics.GetComponent<CharacterModelPresentation>();
            if (category == MorphotypeElementDefinition.ElementCategory.Age)
            {
                lease?.ApplySkinNormalStrength();
                presentation?.RefreshFaceAge();
            }
            if (category is MorphotypeElementDefinition.ElementCategory.Age or MorphotypeElementDefinition.ElementCategory.HairColor)
                lease?.RefreshGroomAge();
            presentation?.RefreshMaterials();
        }
        catch (Exception exception) { ReportCharacterModelError("materials", exception); }
    }

    internal static void RefreshCharacterModelLods(GraphicsCharacter graphics)
    {
        RestoreCharacterModelLods(graphics);
        if (_characterModelsUnloading || !graphics || !SettingsContext.GuiModManagerInstance.EnableCustomFaces ||
            _characterModelCatalog?.UsesCompleteParts != true) return;
        if (!UsesBodyShapeAppearance(graphics.RulesetCharacter))
        {
            var shapes = graphics.ShapeObjectPerBodySlot;
            var head = (int)GraphicsCharacterDefinitions.BodyPart.Head;
            if (shapes == null || head >= shapes.Length ||
                !_characterModelCatalog.TryGetResource(shapes[head].Key, out var resource) ||
                resource.AssetType != typeof(GameObject)) return;
        }
        var group = CharacterLodGroupField?.GetValue(graphics) as LODGroup;
        var lods = group ? group.GetLODs() : [];
        if (lods.Length >= 3 && lods[1].renderers.Length != 0)
        {
            var retained = new HashSet<Renderer>(lods.Take(2).SelectMany(lod => lod.renderers));
            var hidden = lods.Skip(2).SelectMany(lod => lod.renderers).Where(renderer => renderer && !retained.Contains(renderer))
                .Distinct().ToDictionary(renderer => renderer, renderer => renderer.forceRenderingOff);
            CharacterModelLodStates.Add(graphics, (group, (LOD[])lods.Clone(), hidden));
            // Removed renderers would draw independently. Use the complete actor's
            // second level at distance so the attached parts share its cuts.
            foreach (var renderer in hidden.Keys) renderer.forceRenderingOff = true;
            for (var index = 2; index < lods.Length; index++) lods[index].renderers = lods[1].renderers;
            group.SetLODs(lods);
        }
        RefreshCharacterModels(graphics);
    }

    internal static void RestoreCharacterModelLods(GraphicsCharacter graphics)
    {
        if (ReferenceEquals(graphics, null) || !CharacterModelLodStates.TryGetValue(graphics, out var state)) return;
        CharacterModelLodStates.Remove(graphics);
        foreach (var pair in state.Hidden)
            if (pair.Key && pair.Key.forceRenderingOff) pair.Key.forceRenderingOff = pair.Value;
        if (state.Group && !Main.IsApplicationQuitting) state.Group.SetLODs(state.Levels);
    }

    internal static void BindCharacterPartParameters(GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics,
        GameObject source, GraphicsCharacterDefinitions.BodyPart part, bool shape)
    {
        if (!factory || !graphics) return;
        var index = (int)part;
        var instances = shape ? graphics.ShapeInstancePerBodySlot : graphics.ArmorInstancePerBodySlot;
        if (instances == null || index < 0 || index >= instances.Length || !instances[index]) return;
        if (source && shape && (part is BodyPart.Hair or BodyPart.Beard) &&
            SelectedGroomFace(graphics.RulesetCharacter) is { } face)
            BindNativeGroomFace(graphics, source, part, face);
        if (!_bodyShapesUnloading &&
            (UsesBodyShapeAppearance(graphics.RulesetCharacter) ||
             graphics is GraphicsCharacterMonster { HumanoidMonsterPresentationDefinition: not null }))
        {
            // Native Destroy completes after this callback. Retain this part's
            // actual consumers while the request still owns its temporary flag.
            var owner = graphics.GetComponent<BodyShapePresentation>() ?? graphics.gameObject.AddComponent<BodyShapePresentation>();
            owner.Bind(graphics);
            if (graphics.DestroyClothSimulation || factory.forceDestroyClothes)
            {
                var components = CustomModels.SkinMeshSource.NativePartClothConsumers(instances[index]);
                if (components.Length != 0) owner.RetireNativePart(instances[index], components);
            }
            else if (!IsBodyIdentityPart(part) || part == GraphicsCharacterDefinitions.BodyPart.Head ||
                     CustomModels.SkinMeshSource.NativePartClothConsumers(instances[index]).Length != 0)
                owner.BindNativePart(source, instances[index]);
        }
        if (_characterModelCatalog?.UsesCompleteParts != true) return;
        var keys = shape ? factory.shapePartsToLoad : factory.armorPartsToLoad;
        if (index >= keys.Length) return;
        _characterModelCatalog.BindPartParameters(graphics, keys[index], instances[index], part, shape);
    }

    internal static object BeginCharacterModelMaterialRefresh(GraphicsCharacter graphics)
    {
        if (_characterModelsUnloading || !graphics || graphics.RulesetCharacter == null ||
            !SettingsContext.GuiModManagerInstance.EnableCustomFaces ||
            _characterModelCatalog?.UsesCompleteParts == true) return null;
        var owner = graphics.GetComponent<CharacterModelPresentation>() ??
            graphics.gameObject.AddComponent<CharacterModelPresentation>();
        owner.Bind(graphics);
        owner.BeginMaterialRefresh();
        return owner;
    }

    internal static void EndCharacterModelMaterialRefresh(object state, bool failed)
    {
        try { if (state is CharacterModelPresentation owner && owner) owner.EndMaterialRefresh(failed); }
        catch (Exception exception) { ReportCharacterModelError("materials-finalize", exception); }
    }

    internal static object SuspendCharacterModels(GraphicsCharacter graphics)
    {
        if (!graphics) return null;
        ReleaseBodyShape(graphics);
        var owner = graphics.GetComponent<CharacterModelPresentation>();
        if (!owner && UsesCompleteCharacterModels) return null;
        if (!owner && !_characterModelsUnloading && graphics.RulesetCharacter != null &&
            UsesCharacterModelPresentation(graphics))
        {
            owner = graphics.gameObject.AddComponent<CharacterModelPresentation>();
            owner.Bind(graphics);
        }
        if (!owner) return null;
        owner.Suspend();
        return owner;
    }

    internal static void ResumeCharacterModels(GraphicsCharacter graphics, object state, bool failed)
    {
        try
        {
            if (state is CharacterModelPresentation owner && owner) owner.Resume(failed);
            else if (!failed) RefreshCharacterModels(graphics);
            if (!failed) RefreshBodyShape(graphics);
        }
        catch (Exception exception) { ReportCharacterModelError("resume", exception); }
        finally { if (state is CharacterModelPresentation owner && owner && !owner.IsInitializing && !owner.IsPending) owner.ReleasePreparedSources(); }
    }

    internal static void ReleaseCharacterModels(GraphicsCharacter graphics)
    {
        if (!graphics) return;
        try
        {
            graphics.GetComponent<BodyShapePresentation>()?.ReleaseForRetirement();
            RestoreCharacterModelLods(graphics);
            graphics.GetComponent<CharacterModelPresentation>()?.Release(false, false);
        }
        catch (Exception exception) { ReportCharacterModelError("release", exception); throw; }
        graphics.GetComponent<CharacterModelResourceLease>()?.Release();
    }

    internal static void ReleaseCharacterPart(GraphicsCharacter graphics,
        GraphicsCharacterDefinitions.BodyPart part, bool shape)
    {
        if (!graphics) return;
        var slots = shape ? graphics.ShapeInstancePerBodySlot : graphics.ArmorInstancePerBodySlot;
        var index = (int)part;
        if (slots == null || index < 0 || index >= slots.Length)
            throw new InvalidOperationException("A retiring character part has no native slot owner.");
        var instance = slots[index];
        var renderers = shape ? graphics.ShapeSkinnedMeshRenderersPerBodySlot : graphics.ArmorSkinnedMeshRenderersPerBodySlot;
        var colliders = AccessTools.Property(typeof(GraphicsCharacter),
            shape ? "ShapeCapsuleCollidersPerBodySlot" : "ArmorCapsuleCollidersPerBodySlot")?.GetValue(graphics) as Array;
        var materials = shape ? graphics.ShapeMaterialsPerBodySlot : graphics.ArmorMaterialsPerBodySlot;
        if (renderers == null || index >= renderers.Length || colliders == null || index >= colliders.Length ||
            materials == null || index >= materials.Length)
            throw new InvalidOperationException("A retiring character part has incomplete native component slots.");
        // Native retirement also destroys copied colliders and materials that may
        // live outside the part's hierarchy. Use the actual slot write set.
        var components = (renderers[index] ?? []).Cast<Component>()
            .Concat((colliders.GetValue(index) as IEnumerable)?.Cast<Component>() ?? [])
            .Where(component => component).ToArray();
        var materialTargets = materials[index] ?? [];
        if (!instance && components.Length == 0 && materialTargets.Length == 0) return;
        HoldAppearancePreview(graphics);
        var body = graphics.GetComponent<BodyShapePresentation>();
        var model = graphics.GetComponent<CharacterModelPresentation>();
        model?.RetireSourceSnapshots(instance, components);
        var lower = model?.DependsOnPart(instance, components, materialTargets) == true;
        // Return the upper overlay before its lower model source. An exception
        // aborts native DestroyBodyPart and the factory's replacement request.
        body?.ReleasePart(instance, components, materialTargets, lower);
        RestoreCharacterModelLods(graphics);
        if (lower) model.Release(false, false);
        // The actor's complete-part lease remains live through native retirement.
        // EndLoad/Synchronize prune sources only after the factory updates its slots.
    }

    internal static void SynchronizeCharacterPartMaterials(GraphicsCharacter graphics)
    {
        if (graphics) graphics.GetComponent<CharacterModelResourceLease>()?.SynchronizeMaterials();
    }

    private static void UnloadCharacterModels()
    {
        _characterModelsUnloading = true;
        foreach (var graphics in CharacterModelLodStates.Keys.ToArray()) RestoreCharacterModelLods(graphics);
        CharacterModelTextureReadback.SetEnabled(false);
        _characterModelCatalog?.Retire();
        CancelCharacterModelCatalogPreparation(true);
        _characterModelRefreshPending = false;
        foreach (var owner in CharacterModelOwners.ToArray())
        {
            try { owner.Release(Main.IsApplicationQuitting, false); }
            catch (Exception exception) { ReportCharacterModelError("unload-restore", exception); }
        }
        var factory = ServiceRepository.GetService<IGraphicsCharacterFactoryService>();
        foreach (var lease in CharacterModelResourceOwners.ToArray())
        {
            if (!lease) { CharacterModelResourceOwners.Remove(lease); continue; }
            if (!Main.IsApplicationQuitting && factory != null && lease.Graphics && lease.Graphics.RulesetCharacter != null)
                RefreshNativeCharacterModel(factory, lease.Graphics);
            else lease.Release();
        }
        if (CharacterModelOwners.Any(owner => owner && owner.HasSources))
        {
            ReportCharacterModelError("unload", new InvalidOperationException("Custom character model sources are still owned by a renderer."));
            return;
        }
        ReleaseUnusedCharacterModelCatalog();
    }

    private static void ReportCharacterModelError(string stage, Exception exception)
    {
        var text = stage + ": " + exception;
        if (CharacterModelErrors.Add(text)) Main.Error("Unable to apply a custom character model (" + text + ").");
    }

    internal static string CharacterModelFingerprint(Mesh source) => CharacterModelFingerprints.GetValue(source,
        static mesh => CharacterModelCurrentFingerprint(mesh));

    internal static string CharacterModelCurrentFingerprint(Mesh source) => CharacterModelMeshData.Capture(source, false).Fingerprint();

    private sealed class CharacterModelMeshPacketLimit : Exception { }

    private sealed class CharacterModelMeshData : IDisposable
    {
        private const int MaximumSnapshotBufferVertices = 384 * 1024;
        private const int MaximumSnapshotBuffers = 128;
        private static readonly List<Frame> SnapshotBuffers = [];
        private static int _snapshotBufferVertices;

        internal sealed class Uv(int channel, int dimension, Vector4[] values)
        { internal readonly int Channel = channel, Dimension = dimension; internal readonly Vector4[] Values = values; }
        internal sealed class Frame(int count) : IDisposable
        {
            private const int MaximumRetainedVertices = 65536;
            private const int MaximumRetainedFrames = 8;

            [ThreadStatic] private static List<Frame> _available;
            [ThreadStatic] private static int _retainedVertices;

            internal float Weight;
            internal readonly Vector3[] Positions = new Vector3[count], Normals = new Vector3[count], Tangents = new Vector3[count];

            internal static Frame Rent(int vertexCount, bool clear = false)
            {
                if (_available != null)
                    for (var index = _available.Count - 1; index >= 0; index--)
                    {
                        var frame = _available[index];
                        if (frame.Positions.Length != vertexCount) continue;
                        _available.RemoveAt(index);
                        _retainedVertices -= vertexCount;
                        if (clear)
                        {
                            Array.Clear(frame.Positions, 0, vertexCount);
                            Array.Clear(frame.Normals, 0, vertexCount);
                            Array.Clear(frame.Tangents, 0, vertexCount);
                        }
                        return frame;
                    }
                return new Frame(vertexCount);
            }

            public void Dispose()
            {
                var vertexCount = Positions.Length;
                if (vertexCount > MaximumRetainedVertices) return;
                _available ??= [];
                while (_available.Count >= MaximumRetainedFrames ||
                       _retainedVertices + vertexCount > MaximumRetainedVertices)
                {
                    _retainedVertices -= _available[0].Positions.Length;
                    _available.RemoveAt(0);
                }
                _available.Add(this);
                _retainedVertices += vertexCount;
            }
        }
        internal sealed class Shape(string name, int frameCount, IEnumerable<Frame> frames)
        { internal readonly string Name = name; internal readonly int FrameCount = frameCount; internal readonly IEnumerable<Frame> Frames = frames; }
        internal readonly int VertexCount, IndexFormat, ShapeCount, OwnerThread;
        internal readonly bool Snapshot;
        internal readonly Vector3[] Positions, Normals;
        internal readonly Vector4[] Tangents;
        internal readonly Color[] Colors;
        internal readonly Matrix4x4[] Poses;
        internal readonly BoneWeight[] Weights;
        internal readonly int[][] SubmeshIndices;
        internal readonly Uv[] Uvs;
        internal readonly IEnumerable<Shape> Shapes;
        private List<Frame> _snapshotFrames;
        private long _bytes;

        private CharacterModelMeshData(Mesh source, Mesh readable, bool snapshot, long maximumBytes)
        {
            VertexCount = source.vertexCount; IndexFormat = (int)source.indexFormat;
            ShapeCount = source.blendShapeCount; OwnerThread = Thread.CurrentThread.ManagedThreadId; Snapshot = snapshot;
            Positions = readable.vertices; Normals = readable.normals; Tangents = readable.tangents; Colors = readable.colors;
            if (Positions.Length != VertexCount || Normals.Length != VertexCount ||
                Tangents.Length != 0 && Tangents.Length != VertexCount || Colors.Length != 0 && Colors.Length != VertexCount)
                throw new InvalidOperationException("A native character model rest channel is incomplete.");
            Poses = source.bindposes; Weights = source.boneWeights;
            _bytes = 1024L + 12L * (Positions.Length + Normals.Length) + 16L * (Tangents.Length + Colors.Length) +
                     64L * Poses.Length + 32L * Weights.Length;
            Budget(maximumBytes);
            SubmeshIndices = new int[readable.subMeshCount][];
            for (var index = 0; index < SubmeshIndices.Length; index++)
            { SubmeshIndices[index] = readable.GetIndices(index); _bytes += 4L * SubmeshIndices[index].Length; Budget(maximumBytes); }
            var uvs = new List<Uv>();
            var values = new List<Vector4>();
            for (var channel = 0; channel < 8; channel++)
            {
                readable.GetUVs(channel, values);
                if (values.Count == 0) continue;
                var dimension = readable.GetVertexAttributeDimension((UnityEngine.Rendering.VertexAttribute)
                    ((int)UnityEngine.Rendering.VertexAttribute.TexCoord0 + channel));
                if (values.Count != VertexCount || dimension < 1 || dimension > 4)
                    throw new InvalidOperationException("A native character model UV channel is incomplete.");
                uvs.Add(new Uv(channel, dimension, values.ToArray())); _bytes += 16L * values.Count; Budget(maximumBytes);
            }
            Uvs = uvs.ToArray();
            var shapes = ReadShapes(source, snapshot, maximumBytes);
            try { Shapes = snapshot ? shapes.ToArray() : shapes; }
            catch { Dispose(); throw; }
        }
        internal static CharacterModelMeshData Capture(Mesh source, bool snapshot, long maximumBytes = long.MaxValue) =>
            ReadNativeRestMesh(source, readable => new CharacterModelMeshData(source, readable, snapshot, maximumBytes));
        private void Budget(long maximumBytes)
        { if (_bytes > maximumBytes) throw new CharacterModelMeshPacketLimit(); }
        private IEnumerable<Shape> ReadShapes(Mesh source, bool snapshot, long maximumBytes)
        {
            using var reusable = !snapshot && ShapeCount > 0 ? Frame.Rent(VertexCount) : null;
            for (var shape = 0; shape < ShapeCount; shape++)
            {
                if (Thread.CurrentThread.ManagedThreadId != OwnerThread)
                    throw new InvalidOperationException("A native character mesh channel was read outside its owner thread.");
                var name = source.GetBlendShapeName(shape); var frameCount = source.GetBlendShapeFrameCount(shape);
                _bytes += 128L + 2L * (name?.Length ?? 0); Budget(maximumBytes);
                var frames = ReadFrames(source, shape, frameCount, snapshot, reusable, maximumBytes);
                yield return new Shape(name, frameCount, snapshot ? frames.ToArray() : frames);
            }
        }
        private IEnumerable<Frame> ReadFrames(Mesh source, int shape, int count, bool snapshot, Frame reusable, long maximumBytes)
        {
            for (var frame = 0; frame < count; frame++)
            {
                if (Thread.CurrentThread.ManagedThreadId != OwnerThread)
                    throw new InvalidOperationException("A native character mesh frame was read outside its owner thread.");
                if (snapshot) { _bytes += 128L + 36L * VertexCount; Budget(maximumBytes); }
                var value = snapshot ? RentSnapshotFrame() : reusable;
                source.GetBlendShapeFrameVertices(shape, frame, value.Positions, value.Normals, value.Tangents);
                value.Weight = source.GetBlendShapeFrameWeight(shape, frame);
                yield return value;
            }
        }

        private Frame RentSnapshotFrame()
        {
            Frame frame = null;
            // Capture runs on the mesh owner thread. The hashing worker returns the buffers.
            lock (SnapshotBuffers)
                for (var index = SnapshotBuffers.Count - 1; index >= 0; index--)
                {
                    var available = SnapshotBuffers[index];
                    if (available.Positions.Length != VertexCount) continue;
                    frame = available;
                    SnapshotBuffers.RemoveAt(index);
                    _snapshotBufferVertices -= VertexCount;
                    break;
                }
            frame ??= new Frame(VertexCount);
            (_snapshotFrames ??= []).Add(frame);
            return frame;
        }

        public void Dispose()
        {
            if (_snapshotFrames == null) return;
            lock (SnapshotBuffers)
                foreach (var frame in _snapshotFrames)
                {
                    var vertices = frame.Positions.Length;
                    if (vertices > MaximumSnapshotBufferVertices) continue;
                    while (SnapshotBuffers.Count >= MaximumSnapshotBuffers ||
                           _snapshotBufferVertices + vertices > MaximumSnapshotBufferVertices)
                    {
                        _snapshotBufferVertices -= SnapshotBuffers[0].Positions.Length;
                        SnapshotBuffers.RemoveAt(0);
                    }
                    SnapshotBuffers.Add(frame);
                    _snapshotBufferVertices += vertices;
                }
            _snapshotFrames = null;
        }

        internal string Fingerprint(Func<bool> cancelled = null)
        {
            if (!Snapshot && Thread.CurrentThread.ManagedThreadId != OwnerThread)
                throw new InvalidOperationException("A live native character mesh reader was sent to a fingerprint worker.");
            CheckCancellation(cancelled);
            using var sha = CustomModels.CreateAssetSha256();
            using var hashing = new CustomModels.FingerprintHashStream(sha);
            using var writer = new CustomModels.FingerprintWriter(hashing);
            writer.Write("Solasta.MeshSource.1"); writer.Write(VertexCount); writer.Write(IndexFormat);
            CharacterModelWriteVectors(writer, Positions, cancelled);
            CharacterModelWriteVectors(writer, Normals, cancelled);
            CharacterModelWriteVectors(writer, Tangents, cancelled);
            writer.Write(checked(Colors.Length * 4));
            foreach (var value in Colors)
            {
                CharacterModelWriteFloat(writer, value.r); CharacterModelWriteFloat(writer, value.g);
                CharacterModelWriteFloat(writer, value.b); CharacterModelWriteFloat(writer, value.a);
            }
            var poses = Poses;
            writer.Write(checked(poses.Length * 16));
            foreach (var matrix in poses)
                for (var index = 0; index < 16; index++) CharacterModelWriteFloat(writer, matrix[index]);
            var weights = Weights;
            writer.Write(checked(weights.Length * 4));
            foreach (var weight in weights)
            {
                CharacterModelWriteFloat(writer, weight.weight0); CharacterModelWriteFloat(writer, weight.weight1);
                CharacterModelWriteFloat(writer, weight.weight2); CharacterModelWriteFloat(writer, weight.weight3);
            }
            writer.Write(checked(weights.Length * 4));
            foreach (var weight in weights)
            {
                writer.Write(weight.boneIndex0); writer.Write(weight.boneIndex1);
                writer.Write(weight.boneIndex2); writer.Write(weight.boneIndex3);
            }
            writer.Write(SubmeshIndices.Length);
            foreach(var indices in SubmeshIndices) CharacterModelWriteInts(writer, indices);
            var uvChannels = Uvs;
            writer.Write(uvChannels.Length);
            foreach (var uv in uvChannels)
            {
                if (uv.Values.Length != VertexCount || uv.Dimension < 1 || uv.Dimension > 4)
                    throw new InvalidOperationException("A native character model UV channel is incomplete.");
                writer.Write(uv.Channel); writer.Write(uv.Dimension); writer.Write(checked(VertexCount * uv.Dimension));
                foreach (var value in uv.Values)
                    for (var component = 0; component < uv.Dimension; component++) CharacterModelWriteFloat(writer, value[component]);
            }
            writer.Write(ShapeCount);
            foreach(var shape in Shapes)
            {
                CheckCancellation(cancelled);
                writer.Write(shape.Name); writer.Write(shape.FrameCount);
                foreach(var frame in shape.Frames)
                {
                    CheckCancellation(cancelled);
                    CharacterModelWriteFloat(writer, frame.Weight);
                    CharacterModelWriteVectors(writer, frame.Positions, cancelled);
                    CharacterModelWriteVectors(writer, frame.Normals, cancelled);
                    CharacterModelWriteVectors(writer, frame.Tangents, cancelled);
                }
            }
            writer.Flush();
            sha.TransformFinalBlock([], 0, 0);
            return BitConverter.ToString(sha.Hash).Replace("-", "").ToLowerInvariant();

        }
    }

    private static void CheckCancellation(Func<bool> cancelled)
    { if (cancelled != null && cancelled()) throw new OperationCanceledException("A character model source request was superseded."); }

    private static class CharacterModelMeshPreparation
    {
        private const long MaximumPacketBytes = 32L * 1024 * 1024;
        private static int _busy;
        private sealed class Pending(CharacterModelMeshData data)
        {
            internal CharacterModelMeshData Data = data;
            internal volatile bool Cancelled;
        }
        private static Task<string> Queue(Pending pending) => Task.Run(() =>
        {
            try
            {
                using var data = pending.Data;
                return data.Fingerprint(() => pending.Cancelled);
            }
            finally { pending.Data = null; Interlocked.Exchange(ref _busy, 0); }
        });
        internal static IEnumerator Prepare(Mesh source, Func<bool> current, Action onFailure = null)
        {
            if (!source || !current() || CharacterModelFingerprints.TryGetValue(source, out _)) yield break;
            while (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            { if (!current()) yield break; yield return null; }
            Pending pending = null;
            var workerOwns = false;
            try
            {
                if (!current()) yield break;
                try { pending = new Pending(CharacterModelMeshData.Capture(source, true, MaximumPacketBytes)); }
                catch (CharacterModelMeshPacketLimit) { yield break; }
                catch (Exception exception) { onFailure?.Invoke(); ReportCharacterModelError("mesh-prefetch", exception); yield break; }
                if (!current()) yield break;
                Task<string> job;
                try { job = Queue(pending); workerOwns = true; }
                catch (Exception exception) { onFailure?.Invoke(); ReportCharacterModelError("mesh-prefetch", exception); yield break; }
                while (!job.IsCompleted)
                {
                    if (!current())
                    {
                        pending.Cancelled = true;
                        _ = job.ContinueWith(failed => _ = failed.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        yield break;
                    }
                    yield return null;
                }
                if (job.IsFaulted)
                { if (!pending.Cancelled) { onFailure?.Invoke(); ReportCharacterModelError("mesh-prefetch", job.Exception); } yield break; }
                if (!current() || !source) yield break;
                if (CharacterModelFingerprints.GetValue(source, _ => job.Result) != job.Result)
                { onFailure?.Invoke(); ReportCharacterModelError("mesh-prefetch", new InvalidOperationException("A native mesh changed during content verification.")); }
            }
            finally
            {
                if (pending != null) pending.Cancelled = true;
                if (!workerOwns)
                {
                    try { pending?.Data?.Dispose(); }
                    finally { Interlocked.Exchange(ref _busy, 0); }
                }
            }
        }
    }

    private static void CharacterModelWriteFloat(System.IO.BinaryWriter writer, float value)
    {
        if (!BodyShapeFinite(value)) throw new InvalidOperationException("A native character model source contains nonfinite data.");
        writer.Write(value == 0f ? 0f : value);
    }
    private static unsafe void CharacterModelWriteVectors(CustomModels.FingerprintWriter writer, Vector3[] values,
        Func<bool> cancelled)
    {
        writer.Write(checked(values.Length * 3));
        if (sizeof(Vector3) != 12) throw new InvalidOperationException("A native Vector3 has an incompatible packed layout.");
        fixed (Vector3* data = values) CharacterModelWriteVectorBytes(writer, (float*)data, values.Length, 3, cancelled);
    }
    private static unsafe void CharacterModelWriteVectors(CustomModels.FingerprintWriter writer, Vector4[] values,
        Func<bool> cancelled)
    {
        writer.Write(checked(values.Length * 4));
        if (sizeof(Vector4) != 16) throw new InvalidOperationException("A native Vector4 has an incompatible packed layout.");
        fixed (Vector4* data = values) CharacterModelWriteVectorBytes(writer, (float*)data, values.Length, 4, cancelled);
    }
    private static unsafe void CharacterModelWriteVectorBytes(CustomModels.FingerprintWriter writer, float* values,
        int vertices, int dimension, Func<bool> cancelled)
    {
        if (!BitConverter.IsLittleEndian)
        {
            for (var vertex = 0; vertex < vertices; vertex++)
            {
                if ((vertex & 255) == 0) CheckCancellation(cancelled);
                for (var axis = 0; axis < dimension; axis++) CharacterModelWriteFloat(writer, values[vertex * dimension + axis]);
            }
            return;
        }
        for (var first = 0; first < vertices; first += 256)
        {
            CheckCancellation(cancelled);
            writer.WriteMeshVectorComponents((uint*)(values + first * dimension), Math.Min(256, vertices - first) * dimension);
        }
    }
    private static void CharacterModelWriteInts(CustomModels.FingerprintWriter writer, int[] values)
    {
        writer.Write(values?.Length ?? 0);
        if (values == null) return;
        if (BitConverter.IsLittleEndian)
        {
            writer.WritePackedArray(values);
            return;
        }
        foreach (var value in values) writer.Write(value);
    }

    private static string CharacterModelTextureFingerprint(Texture source) => CharacterModelTextureFingerprints.GetValue(source,
        static texture =>
        {
            var rgba = ReadCharacterModelLinearPixels(texture, texture.width, texture.height);
            return CustomModels.TextureRgba32LinearFingerprint(texture.width, texture.height, rgba, rgba.Length);
        });

    private static byte[] ReadCharacterModelLinearPixels(Texture texture, int width, int height)
    {
        var previous = RenderTexture.active;
        var srgbWrite = GL.sRGBWrite;
        RenderTexture target = null;
        Texture2D copy = null;
        try
        {
            target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            GL.sRGBWrite = false;
            Graphics.Blit(texture, target);
            RenderTexture.active = target;
            copy = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
            copy.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            var rgba = copy.GetRawTextureData();
            if (rgba.Length != checked(width * height * 4))
                throw new InvalidOperationException("A native character model texture did not yield RGBA32 linear pixels.");
            return rgba;
        }
        finally
        {
            GL.sRGBWrite = srgbWrite;
            RenderTexture.active = previous;
            if (target) RenderTexture.ReleaseTemporary(target);
            if (copy) UnityEngine.Object.Destroy(copy);
        }
    }

    internal static IEnumerator PrepareCharacterModelSources(GraphicsCharacterFactoryManager factory,
        GraphicsCharacter graphics, IEnumerator native)
    {
        var prepared = false;
        var completed = false;
        GraphicsCharacter retained = null;
        RulesetCharacter actor = null;
        CharacterModelCatalog.PreparedSources preparation = null;
        CharacterModelResourceLease resourceLease = null;
        bool Current() => !_characterModelsUnloading && SettingsContext.GuiModManagerInstance.EnableCustomFaces &&
                          factory && graphics && ReferenceEquals(actor, graphics.RulesetCharacter) &&
                          !factory.IsAbortingGraphicsCharacter(graphics);
        try
        {
            actor = graphics ? graphics.RulesetCharacter : null;
            if (!factory) yield break;
            if (graphics) { BeginCharacterModelCreation(graphics); retained = graphics; }
            if (Current())
            {
                PrepareCharacterModelCatalog();
                while (Current() && !CharacterModelsReady) yield return null;
                if (_characterModelsUnloading || !factory || !graphics ||
                    !ReferenceEquals(actor, graphics.RulesetCharacter) || factory.IsAbortingGraphicsCharacter(graphics))
                    yield break;
                if (Current() && _characterModelCatalog?.UsesCompleteParts == true)
                {
                    var catalog = _characterModelCatalog;
                    using var sourceLease = catalog.PrepareSources();
                    resourceLease = graphics.GetComponent<CharacterModelResourceLease>() ??
                        graphics.gameObject.AddComponent<CharacterModelResourceLease>();
                    resourceLease.Bind(graphics, catalog);
                    resourceLease.BeginLoad();
                    bool PartCurrent() => Current() && ReferenceEquals(catalog, _characterModelCatalog) && !catalog.IsRetiring;
                    yield return catalog.PrepareCompleteParts(factory, PartCurrent);
                    if (_characterModelsUnloading || !factory || !graphics ||
                        !ReferenceEquals(actor, graphics.RulesetCharacter) || factory.IsAbortingGraphicsCharacter(graphics)) yield break;
                    while (native.MoveNext())
                    {
                        resourceLease.Synchronize(factory);
                        yield return native.Current;
                    }
                    completed = true;
                    yield break;
                }
            }
            while (native.MoveNext())
            {
                var value = native.Current;
                yield return value;
                // Native code has one null wait after its addressable loads complete,
                // while old parts and the loaded prefab source handles are still owned.
                if (value != null || prepared) continue;
                prepared = true;
                actor = graphics ? graphics.RulesetCharacter : null;
                if (!Current()) continue;
                // Retry the superseded generation before native prefab handles are released.
                while (Current())
                {
                    CharacterModelTextureReadback.SetEnabled(true);
                    PrepareCharacterModelCatalog();
                    while (Current() && (_characterModelCatalog == null || _characterModelCatalog.IsRetiring))
                    {
                        PrepareCharacterModelCatalog();
                        if (_characterModelPreparation == null && _characterModelCatalog?.IsRetiring != true) break;
                        yield return null;
                    }
                    if (!Current() || _characterModelCatalog == null || _characterModelCatalog.IsRetiring) break;
                    var catalog = _characterModelCatalog;
                    var generation = _characterModelPreparationGeneration;
                    bool SourceCurrent() => Current() && generation == _characterModelPreparationGeneration &&
                                            ReferenceEquals(catalog, _characterModelCatalog) && !catalog.IsRetiring &&
                                            (preparation == null || preparation.SourcesCurrent(factory, graphics, true));
                    preparation = catalog.PrepareSources();
                    preparation.CaptureSources(factory, graphics, true);
                    yield return ObserveCharacterModelPreparation(PrepareCharacterModelAssets(factory, graphics,
                        preparation, SourceCurrent, true), () => preparation.Failed = true);
                    if (SourceCurrent()) break;
                    preparation.Dispose();
                    preparation = null;
                }
            }
            if (preparation is { Completed: true, Failed: false } && Current() && preparation.SourcesCurrent(factory, graphics, false) &&
                ReferenceEquals(preparation.Catalog, _characterModelCatalog) && !_characterModelCatalog.IsRetiring)
            {
                var owner = graphics.GetComponent<CharacterModelPresentation>() ?? graphics.gameObject.AddComponent<CharacterModelPresentation>();
                owner.Bind(graphics); owner.PrepareSources(preparation); preparation = null;
            }
            completed = true;
        }
        finally
        {
            var released = false;
            try
            {
                try { (native as IDisposable)?.Dispose(); }
                finally
                {
                    try
                    {
                        if (resourceLease) resourceLease.EndLoad();
                        else if (graphics) graphics.GetComponent<CharacterModelResourceLease>()?.Synchronize();
                    }
                    finally { preparation?.Dispose(); }
                }
                released = true;
            }
            finally
            {
                if (!ReferenceEquals(retained, null)) EndCharacterModelCreation(factory, retained, actor, completed && released);
            }
        }
    }

    internal static IEnumerator PrepareCharacterModelCreation(GraphicsCharacterFactoryManager factory, IEnumerator native,
        int requestId, GraphicsCharacter existing, RulesetCharacter requested)
    {
        GraphicsCharacter created = null;
        RulesetCharacter actor = null;
        CharacterModelCatalog.PreparedSources rootPreparation = null;
        var generation = _characterModelPreparationGeneration;
        var completed = false;
        void RetainCreation()
        {
            if (!ReferenceEquals(created, null)) return;
            var graphics = existing;
            if (!graphics && requestId >= 0) factory.characterPerRequestId.TryGetValue(requestId, out graphics);
            if (!graphics) return;
            created = graphics;
            actor = graphics.RulesetCharacter;
            BeginCharacterModelCreation(created);
        }
        try
        {
            if (!_characterModelsUnloading && SettingsContext.GuiModManagerInstance.EnableCustomFaces)
            {
                PrepareCharacterModelCatalog();
                while (factory && !_characterModelsUnloading && SettingsContext.GuiModManagerInstance.EnableCustomFaces &&
                       !CharacterModelsReady &&
                       (requestId < 0 || !factory.pendingAbortRequests.Contains(requestId)) &&
                       (!existing || !factory.IsAbortingGraphicsCharacter(existing))) yield return null;
            }
            if (!factory || _characterModelsUnloading) yield break;
            if (existing && factory.IsAbortingGraphicsCharacter(existing)) yield break;
            if (requested != null && SettingsContext.GuiModManagerInstance.EnableCustomFaces &&
                _characterModelCatalog is { UsesCompleteParts: true, IsRetiring: false } catalog &&
                catalog.TryGetRootPrefab(CharacterModelRootKey(requested), out var root))
            {
                rootPreparation = catalog.PrepareSources();
                // Native root creation releases the prefab object, so the actual load must use an
                // Addressables-tracked handle after its file verification has completed.
                while (factory && !_characterModelsUnloading && SettingsContext.GuiModManagerInstance.EnableCustomFaces &&
                       ReferenceEquals(catalog, _characterModelCatalog) && !catalog.IsRetiring &&
                       !factory.pendingAbortRequests.Contains(requestId) && !catalog.VerifyRootPrefab(root))
                    yield return null;
            }
            if (!factory || _characterModelsUnloading) yield break;
            if (requestId >= 0 && factory.pendingAbortRequests.Contains(requestId) &&
                !factory.characterPerRequestId.ContainsKey(requestId))
            {
                factory.pendingBeforeDestroyedCallbacks.Remove(requestId);
                factory.FastDestroyGraphicsCharacter(requestId, default, null, default);
                yield break;
            }
            generation = _characterModelPreparationGeneration;
            RetainCreation();
            while (native.MoveNext())
            {
                RetainCreation();
                yield return native.Current;
            }
            completed = true;
        }
        finally
        {
            var released = false;
            try
            {
                try { (native as IDisposable)?.Dispose(); }
                finally { rootPreparation?.Dispose(); }
                released = true;
            }
            finally
            {
                completed = EndCharacterModelCreation(factory, created, actor, completed && released);
            }
        }
        if (completed && generation != _characterModelPreparationGeneration && factory && created &&
            !_characterModelsUnloading && !CharacterModelCreations.ContainsKey(created) &&
            !factory.IsAbortingGraphicsCharacter(created)) RefreshNativeCharacterModel(factory, created);
    }

    private static object CharacterModelRootKey(RulesetCharacter actor)
    {
        if (actor is RulesetCharacterMonster { HumanoidMonsterPresentationDefinition: null } monster)
            return monster.GetPrefabReference();
        if (actor is RulesetCharacterEffectProxy proxy) return proxy.EffectProxyDefinition.PrefabReference;
        var prefix = actor.BodyAssetPrefix;
        return prefix + "_Shape/Prefabs/" + prefix + ".prefab";
    }

    private static object NativeCharacterModelResource(object key)
    {
        const string prefix = "UB/CharacterResources/";
        return key is string text && text.StartsWith(prefix, StringComparison.Ordinal) ? text.Substring(prefix.Length) : key;
    }

    internal static string OptionalMorphotypeAssetPrefix(MorphotypeElementDefinition.ElementCategory category,
        CharacterRaceDefinition race, CharacterRaceDefinition subRace, CreatureSex sex)
    {
        if (!race) return null;
        return category switch
        {
            MorphotypeElementDefinition.ElementCategory.HairShape =>
                GraphicsCharacterDefinitions.GetHairShapeAssetPrefix(race, subRace, sex),
            MorphotypeElementDefinition.ElementCategory.BeardShape =>
                GraphicsCharacterDefinitions.GetBeardShapeAssetPrefix(race, subRace, sex),
            MorphotypeElementDefinition.ElementCategory.Horns or MorphotypeElementDefinition.ElementCategory.Tail =>
                GraphicsCharacterDefinitions.GetHornsTailAssetPrefix(race, subRace, sex),
            _ => null
        };
    }

    internal static string OptionalMorphotypePrefab(string prefix,
        MorphotypeElementDefinition.ElementCategory category, string option)
    {
        if (string.IsNullOrEmpty(prefix) || string.IsNullOrEmpty(option) || option == category + "_None") return null;
        var name = prefix + "_" + option;
        return name + "/Prefabs/" + name + ".prefab";
    }

    internal static bool HasCharacterPartPrefab(string key)
    {
        return Addressables.ResourceLocators.Any(locator =>
            locator.Locate(NativeCharacterModelResource(key), typeof(GameObject), out var locations) && locations.Count > 0);
    }

    internal static bool NativeClothMeshPoolingEnabled => Patches.RenderMeshDeformerPatcher.RuntimeMeshLifetime_Patch.Enabled;
    private static readonly Dictionary<Mesh, CharacterModelCatalog> CharacterModelClothMeshOwners = [];

    internal static Mesh AcquireCharacterModelClothMesh(Mesh source) =>
        NativeClothMeshPoolingEnabled && !_characterModelsUnloading && SettingsContext.GuiModManagerInstance.EnableCustomFaces &&
        _characterModelCatalog?.TryAcquireClothMesh(source, out var mesh) == true ? mesh : UnityEngine.Object.Instantiate(source);

    internal static void ReleaseCharacterModelClothMesh(UnityEngine.Object value)
    {
        if (value is Mesh mesh && CharacterModelClothMeshOwners.TryGetValue(mesh, out var catalog)) catalog.ReturnClothMesh(mesh);
        else UnityEngine.Object.Destroy(value);
    }

    internal static void SetCharacterModelClothBindPoses(Mesh mesh, Matrix4x4[] poses)
    {
        if (CharacterModelClothMeshOwners.ContainsKey(mesh) && SameBindPoses(mesh.bindposes, poses)) return;
        mesh.bindposes = poses;

        static bool SameBindPoses(Matrix4x4[] current, Matrix4x4[] requested)
        {
            if (current.Length != requested.Length) return false;
            for (var index = 0; index < current.Length; index++)
            {
                var currentPose = current[index];
                var requestedPose = requested[index];
                for (var component = 0; component < 16; component++)
                    if (currentPose[component] != requestedPose[component]) return false;
            }
            return true;
        }
    }

    private static CharacterModelCatalog CharacterModelLoadingCatalog =>
        !_characterModelsUnloading && SettingsContext.GuiModManagerInstance.EnableCustomFaces &&
        _characterModelCatalog is { UsesCompleteParts: true } catalog ? catalog : null;

    internal static bool TryLoadCatalogCharacterModelResourceAsync<T>(object key, out AsyncOperationHandle<T> handle)
        where T : UnityEngine.Object
    {
        var catalog = CharacterModelLoadingCatalog;
        if (catalog == null || !catalog.TryGetResource(key, out var resource))
        {
            handle = default;
            return false;
        }

        handle = catalog.LoadResourceAsync<T>(resource);
        return true;
    }

    internal static AsyncOperationHandle<T> LoadCharacterModelResourceAsync<T>(object key) where T : UnityEngine.Object
    {
        if (TryLoadCatalogCharacterModelResourceAsync<T>(key, out var handle)) return handle;
        if (typeof(T) == typeof(GameObject) && key is AssetReference && CharacterModelLoadingCatalog is { } catalog &&
            catalog.TryGetRootPrefab(key, out var root) && catalog.VerifyRootPrefab(root))
            return catalog.LoadResourceAsync<T>(root);
        return Addressables.LoadAssetAsync<T>(NativeCharacterModelResource(key));
    }

    internal static void LoadCharacterModelResource<T>(ref GraphicsCharacterFactoryManager.LoadAssetWrapper<T> source)
        where T : UnityEngine.Object
    {
        if (TryLoadCatalogCharacterModelResourceAsync<T>(source.Key, out var handle))
            source.Handle = handle;
        else if (!Equals(NativeCharacterModelResource(source.Key), source.Key))
            source.Handle = Addressables.LoadAssetAsync<T>(NativeCharacterModelResource(source.Key));
        else source.LoadAsset();
    }

    private static IEnumerator PrepareCharacterModelAssets(GraphicsCharacterFactoryManager factory,
        GraphicsCharacter graphics, CharacterModelCatalog.PreparedSources preparation, Func<bool> current, bool includePending)
    {
        if (!current()) yield break;
        // The live route owns only this actor's retained sources. Factory pending maps
        // belong to its in-flight native request and must never be borrowed by another actor.
        preparation.RetainNativeSources(factory, graphics, includePending);
        var meshes = new HashSet<Mesh>();
        var materials = new HashSet<Material>();
        var parts = new HashSet<GameObject>();
        foreach (var prefab in CharacterModelPartSources(factory, graphics, includePending).Where(part => part))
        {
            parts.Add(prefab);
            var skins = CustomModels.SkinMeshSource.CapturePrefab(prefab,
                prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(renderer => renderer.sharedMesh));
            if (skins != null) foreach (var skin in skins.Values) if (skin.Original) meshes.Add(skin.Original);
            foreach (var material in prefab.GetComponentsInChildren<Renderer>(true).SelectMany(renderer => renderer.sharedMaterials))
                if (material) materials.Add(material);
        }
        if (includePending)
            foreach (var source in factory.customArmorMaterialLoadOperations.Values)
                if (source.IsDone && source.Status == UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded && source.Result)
                    materials.Add(source.Result);
        foreach (var source in graphics.CustomArmorMaterialPerBodySlot ?? [])
            if (source.Value) materials.Add(source.Value);
        foreach (var mesh in meshes)
        {
            if (!current()) break;
            if (CharacterModelFingerprints.TryGetValue(mesh, out _)) continue;
            yield return CharacterModelMeshPreparation.Prepare(mesh, current, () => preparation.Failed = true);
        }
        foreach (var mesh in meshes)
        {
            if (!current()) break;
            var fingerprint = CharacterModelFingerprint(mesh);
            yield return ObserveCharacterModelPreparation(preparation.Catalog.PrepareMesh(mesh, fingerprint, preparation, current), () => preparation.Failed = true);
        }
        var bodyTextures = preparation.Catalog.HasBodyTextureConditions ? CharacterModelBodyTextureSources(factory, graphics, includePending).ToHashSet() : [];
        var nativeTextures = CharacterModelNativeTextureSources(factory, graphics, includePending);
        if (SystemInfo.supportsAsyncGPUReadback && current())
        {
            var textures = materials.SelectMany(preparation.Catalog.NativeTextureSources).Concat(bodyTextures)
                .Concat(nativeTextures.Values.SelectMany(values => values)).ToHashSet();
            foreach (var texture in textures)
            {
                if (!current()) break;
                if (CharacterModelTextureFingerprints.TryGetValue(texture, out _)) continue;
                yield return CharacterModelTextureReadback.Read(texture, current, () => preparation.Failed = true);
            }
        }
        yield return ObserveCharacterModelPreparation(preparation.Catalog.PrepareMaterialTextures(parts, bodyTextures, preparation, current, nativeTextures), () => preparation.Failed = true);
        yield return ObserveCharacterModelPreparation(preparation.Catalog.PrepareJointMeshes(factory, graphics, parts, preparation, current, includePending), () => preparation.Failed = true);
        // Prepare the immutable prefab binding while the old native parts are
        // still published. No extra asynchronous wait may follow instantiation.
        if (current() && preparation.HasPacks)
        {
            preparation.RetainNativeSources(factory, graphics, includePending);
            yield return ObserveCharacterModelPreparation(PrepareCharacterModelData(parts, preparation, current), () => preparation.Failed = true);
        }
        if (current() && !preparation.Failed) preparation.Completed = true;
    }

    private static IEnumerator PrepareCharacterModelData(IEnumerable<GameObject> parts,
        CharacterModelCatalog.PreparedSources preparation, Func<bool> current)
    {
        if (!current()) yield break;
        var prefabs = parts.Where(part => part).Distinct().ToArray();
        var sources = new Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource>();
        foreach (var part in prefabs)
        {
            var captured = CustomModels.SkinMeshSource.CapturePrefab(part,
                part.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(renderer => renderer.sharedMesh));
            if (captured == null) yield break;
            foreach (var pair in captured) sources[pair.Key] = pair.Value;
        }
        var changes = new Dictionary<SkinnedMeshRenderer, (CustomModels.SkinMeshSource Source, Mesh Mesh)>();
        var bindings = new Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding>();
        foreach (var pair in sources)
        {
            // Joint attachments depend on the final actor pair and retain the regular path.
            if (!pair.Value.ClothOwner || IsJointSkin(pair.Key) ||
                !CharacterModelFingerprints.TryGetValue(pair.Value.Original, out var fingerprint) ||
                !preparation.Catalog.HasPreparedBinding(fingerprint)) continue;
            var authored = preparation.Catalog.Mesh(pair.Value.Original, fingerprint, preparation.Packs, out _);
            var binding = preparation.Catalog.Binding(pair.Value.Original, fingerprint);
            if (authored == pair.Value.Original || binding == null || binding.BoundaryOverrides != null) continue;
            changes.Add(pair.Key, (pair.Value, authored)); bindings.Add(pair.Key, binding);
        }
        if (changes.Count == 0) yield break;
        yield return CustomModels.SkinMeshSource.PrepareNativeBindings(prefabs, changes, bindings,
            key => CharacterModelPresentation.RetainExistingSourceData(preparation.Derived, key),
            (key, data) => CharacterModelPresentation.RetainPreparedSourceData(preparation.Derived, key, data),
            source => preparation.Catalog.PrepareNativeFingerprint(source, current),
            preparation.Catalog.NativeDataFingerprint, current);
        foreach (var pair in changes)
        {
            if (!current()) yield break;
            if (bindings.TryGetValue(pair.Key, out var binding))
                yield return preparation.Catalog.PrepareSurfacePacket(pair.Value.Source.Original, binding, preparation, current);
        }
    }

    private static IReadOnlyDictionary<int, IReadOnlyCollection<Texture>> CharacterModelNativeTextureSources(
        GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics, bool includePending = true)
    {
        var sources = new Dictionary<int, HashSet<Texture>>();
        void Add(int id, Texture current,
            UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle<Texture> pending)
        {
            if (id == -1) return;
            if (!sources.TryGetValue(id, out var textures)) sources.Add(id, textures = []);
            if (current) textures.Add(current);
            if (includePending && pending.IsValid() && pending.IsDone &&
                pending.Status == UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded && pending.Result)
                textures.Add(pending.Result);
        }
        // These are the native parameter channels assigned after part instantiation.
        // Keep their current and pending sources while the factory owns the handles.
        Add(factory.bdMainTexId, graphics.BDMainTex.Value, factory.bdMainTexWrapper.Handle);
        Add(factory.bdNormalMapId, graphics.BDNormalMap.Value, factory.bdNormalMapWrapper.Handle);
        Add(factory.bdMetallicGlossMapId, graphics.BDMetallicGlossMap.Value, factory.bdMetallicGlossMapWrapper.Handle);
        Add(factory.scarsMainTexId, graphics.ScarsMainTex.Value, factory.scarsMainTexWrapper.Handle);
        Add(factory.scarsNormalMapId, graphics.ScarsNormalMap.Value, factory.scarsNormalMapWrapper.Handle);
        Add(factory.mainTexId, graphics.EyeMainTex.Value, factory.eyeMainTexWrapper.Handle);
        Add(factory.colorMaskId, graphics.EyeColorMask.Value, factory.eyeColorMaskWrapper.Handle);
        return sources.ToDictionary(pair => pair.Key, pair => (IReadOnlyCollection<Texture>)pair.Value);
    }

    private static GameObject CharacterModelPartSource(GraphicsCharacterDefinitions.BodyPart part,
        IReadOnlyDictionary<GraphicsCharacterDefinitions.BodyPart,
            UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle<GameObject>> pending,
        KeyValuePair<string, GameObject>[] native, bool includePending = true)
    {
        if (includePending && pending.TryGetValue(part, out var load) && load.IsValid() && load.IsDone &&
            load.Status == UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded) return load.Result;
        var index = (int)part;
        return native != null && index >= 0 && index < native.Length ? native[index].Value : null;
    }

    private static IEnumerable<GameObject> CharacterModelPartSources(GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics, bool includePending = true)
    {
        for (var index = 0; index < GraphicsCharacterDefinitions.BodyPartCount; index++)
        {
            var part = (GraphicsCharacterDefinitions.BodyPart)index;
            var shape = CharacterModelPartSource(part, factory.shapePartsLoadOperations, graphics.ShapeObjectPerBodySlot, includePending);
            var armor = CharacterModelPartSource(part, factory.armorPartsLoadOperations, graphics.ArmorObjectPerBodySlot, includePending);
            if (shape) yield return shape;
            if (armor) yield return armor;
        }
    }

    private static IEnumerable<Texture> CharacterModelBodyTextureSources(GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics, bool includePending = true)
    {
        var id = Shader.PropertyToID("_MainTex");
        for (var index = 0; index < GraphicsCharacterDefinitions.BodyPartCount; index++)
        {
            var part = (GraphicsCharacterDefinitions.BodyPart)index;
            if (part == GraphicsCharacterDefinitions.BodyPart.Head) continue;
            var shape = CharacterModelPartSource(part, factory.shapePartsLoadOperations, graphics.ShapeObjectPerBodySlot, includePending);
            var armor = CharacterModelPartSource(part, factory.armorPartsLoadOperations, graphics.ArmorObjectPerBodySlot, includePending);
            Material custom = null;
            if (includePending && factory.customArmorMaterialLoadOperations.TryGetValue(part, out var customLoad) && customLoad.IsDone &&
                customLoad.Status == UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded) custom = customLoad.Result;
            else if (graphics.CustomArmorMaterialPerBodySlot is { } customs && index < customs.Length) custom = customs[index].Value;
            foreach (var material in new[] { shape, armor }.Where(value => value)
                         .SelectMany(value => value.GetComponentsInChildren<Renderer>(true)).SelectMany(renderer => renderer.sharedMaterials).Concat([custom]))
            {
                if (!material || !material.shader || !material.shader.name.StartsWith("Lux/Human/Skin", StringComparison.Ordinal) || !material.HasProperty(id)) continue;
                var texture = material.GetTexture(id);
                if (texture && texture.dimension == UnityEngine.Rendering.TextureDimension.Tex2D) yield return texture;
            }
        }
    }

    private static IEnumerable<UnityEngine.Object> CharacterModelSourceReferences(
        GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics, bool includePending)
    {
        for (var index = 0; index < GraphicsCharacterDefinitions.BodyPartCount; index++)
        {
            var part = (GraphicsCharacterDefinitions.BodyPart)index;
            yield return CharacterModelPartSource(part, factory.shapePartsLoadOperations, graphics.ShapeObjectPerBodySlot, includePending);
            yield return CharacterModelPartSource(part, factory.armorPartsLoadOperations, graphics.ArmorObjectPerBodySlot, includePending);
            var native = graphics.CustomArmorMaterialPerBodySlot;
            var material = native != null && index < native.Length ? native[index].Value : null;
            if (includePending && factory.customArmorMaterialLoadOperations.TryGetValue(part, out var pending) && pending.IsValid() &&
                pending.IsDone && pending.Status == UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded)
                material = pending.Result;
            yield return material;
        }
        Texture Select(Texture native, UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle<Texture> pending) =>
            includePending && pending.IsValid() && pending.IsDone &&
            pending.Status == UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded ? pending.Result : native;
        yield return Select(graphics.BDMainTex.Value, factory.bdMainTexWrapper.Handle);
        yield return Select(graphics.BDNormalMap.Value, factory.bdNormalMapWrapper.Handle);
        yield return Select(graphics.BDMetallicGlossMap.Value, factory.bdMetallicGlossMapWrapper.Handle);
        yield return Select(graphics.ScarsMainTex.Value, factory.scarsMainTexWrapper.Handle);
        yield return Select(graphics.ScarsNormalMap.Value, factory.scarsNormalMapWrapper.Handle);
        yield return Select(graphics.EyeMainTex.Value, factory.eyeMainTexWrapper.Handle);
        yield return Select(graphics.EyeColorMask.Value, factory.eyeColorMaskWrapper.Handle);
    }

    private static IEnumerator ObserveCharacterModelPreparation(IEnumerator preparation, Action failed = null)
    {
        try
        {
            while (true)
            {
                bool more;
                try { more = preparation.MoveNext(); }
                catch (Exception exception) { failed?.Invoke(); ReportCharacterModelError("mesh-prefetch", exception); yield break; }
                if (!more) yield break;
                if (preparation.Current is IEnumerator nested)
                {
                    var observed = ObserveCharacterModelPreparation(nested, failed);
                    try { while (observed.MoveNext()) yield return observed.Current; }
                    finally { (observed as IDisposable)?.Dispose(); }
                }
                else yield return preparation.Current;
            }
        }
        finally { (preparation as IDisposable)?.Dispose(); }
    }

    private static class CharacterModelTextureReadback
    {
        private const int Capacity = 16 * 1024 * 1024;
        private static readonly object BufferLock = new();
        private static byte[] _buffer;
        private static bool _enabled, _leased;

        internal static void SetEnabled(bool enabled)
        {
            lock (BufferLock)
            {
                _enabled = enabled;
                if (enabled) _buffer ??= new byte[Capacity];
                else if (!_leased) _buffer = null;
            }
        }
        private static bool TryAcquire(out byte[] buffer)
        {
            lock (BufferLock)
            {
                buffer = null;
                if (!_enabled || _leased) return false;
                _buffer ??= new byte[Capacity];
                _leased = true;
                buffer = _buffer;
                return true;
            }
        }
        private static void Return(byte[] buffer)
        {
            lock (BufferLock)
            {
                if (!_leased || !ReferenceEquals(buffer, _buffer))
                    throw new InvalidOperationException("A native texture readback returned a different byte buffer.");
                _leased = false;
                if (!_enabled) _buffer = null;
            }
        }
        private sealed class Pending(byte[] buffer, int count)
        {
            internal RenderTexture Target;
            internal byte[] Buffer = buffer, Bytes;
            internal readonly int Count = count;
            internal bool Done, Cancelled, WorkerOwns;
            internal Exception Error;
            internal void ReturnBuffer()
            {
                if (Buffer == null) return;
                var returning = Buffer;
                Buffer = Bytes = null;
                Return(returning);
            }
            internal void Complete(UnityEngine.Rendering.AsyncGPUReadbackRequest request)
            {
                try
                {
                    if (Cancelled) return;
                    if (request.hasError) throw new InvalidOperationException("A native texture asynchronous readback failed.");
                    var pixels = request.GetData<byte>();
                    if (pixels.Length != Count) throw new InvalidOperationException("A native texture readback changed its RGBA32 byte count.");
                    Unity.Collections.NativeArray<byte>.Copy(pixels, 0, Buffer, 0, Count);
                    Bytes = Buffer;
                }
                catch (Exception exception) { Error = exception; }
                finally
                {
                    if (Target) RenderTexture.ReleaseTemporary(Target);
                    Target = null;
                    Done = true;
                    if (Cancelled) ReturnBuffer();
                }
            }
        }
        internal static IEnumerator Read(Texture source, Func<bool> current, Action onFailure = null)
        {
            var width = source.width; var height = source.height; var update = source.updateCount;
            var count = checked(width * height * 4);
            if (count > Capacity) yield break;
            byte[] buffer;
            while (!TryAcquire(out buffer))
            {
                if (!current()) yield break;
                yield return null;
            }
            var pending = new Pending(buffer, count);
            try
            {
                var active = RenderTexture.active;
                var write = GL.sRGBWrite;
                try
                {
                    pending.Target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                    GL.sRGBWrite = false;
                    Graphics.Blit(source, pending.Target);
                    UnityEngine.Rendering.AsyncGPUReadback.Request(pending.Target, 0, TextureFormat.RGBA32, pending.Complete);
                }
                catch (Exception exception)
                {
                    if (pending.Target) RenderTexture.ReleaseTemporary(pending.Target);
                    pending.Target = null;
                    pending.Done = true;
                    onFailure?.Invoke(); ReportCharacterModelError("texture-prefetch", exception);
                    yield break;
                }
                finally { GL.sRGBWrite = write; RenderTexture.active = active; }
                while (!pending.Done)
                {
                    if (!current()) yield break;
                    yield return null;
                }
                if (pending.Error != null)
                {
                    onFailure?.Invoke(); ReportCharacterModelError("texture-prefetch", pending.Error);
                    yield break;
                }
                if (!current() || !source || source.width != width || source.height != height || source.updateCount != update)
                    yield break;
                var bytes = pending.Bytes;
                pending.WorkerOwns = true;
                Task<string> job;
                try
                {
                    job = Task.Run(() =>
                    {
                        try { return CustomModels.TextureRgba32LinearFingerprint(width, height, bytes, count); }
                        finally { pending.ReturnBuffer(); }
                    });
                }
                catch (Exception exception)
                {
                    pending.WorkerOwns = false;
                    onFailure?.Invoke(); ReportCharacterModelError("texture-prefetch", exception);
                    yield break;
                }
                while (!job.IsCompleted)
                {
                    if (!current())
                    {
                        _ = job.ContinueWith(failed => _ = failed.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        yield break;
                    }
                    yield return null;
                }
                if (job.IsFaulted)
                {
                    onFailure?.Invoke(); ReportCharacterModelError("texture-prefetch", job.Exception);
                    yield break;
                }
                if (!current() || !source || source.width != width || source.height != height || source.updateCount != update)
                    yield break;
                if (CharacterModelTextureFingerprints.GetValue(source, _ => job.Result) != job.Result)
                { onFailure?.Invoke(); ReportCharacterModelError("texture-prefetch", new InvalidOperationException("A native texture changed during content verification.")); }
            }
            finally
            {
                pending.Cancelled = true;
                if (!pending.WorkerOwns && pending.Done) pending.ReturnBuffer();
            }
        }
    }

    [Serializable] private sealed class CharacterModelManifest
    {
        // The strict schema reader populates these declarations before asset validation.
        public int schemaVersion = 0;
        public string recipeVersion = null;
        public CharacterModelBundle[] bundles = null;
        public CharacterModelMeshAsset[] meshes = null;
        public CharacterModelMaterialAsset[] materials = null;
        public CharacterModelProperty[] textureRemaps = null;
        public CharacterModelResource[] resources = null;
        public Dictionary<string, CharacterModelMaterialProfile> renderMaterials = null;
    }
    private sealed class CharacterModelResource(string source, string asset, string kind,
        CharacterModelResourceBundle[] bundles, CharacterModelPartParameter[] parameters, Color? bodySkinColorScale)
    {
        internal readonly string Source = source, Asset = asset, Kind = kind;
        internal Type AssetType => Kind switch
        {
            "GameObject" => typeof(GameObject), "Material" => typeof(Material), "Texture" => typeof(Texture),
            "RuntimeAnimatorController" => typeof(RuntimeAnimatorController), "AnimationClip" => typeof(AnimationClip),
            "Avatar" => typeof(Avatar), "AudioClip" => typeof(AudioClip), _ => null
        };
        internal readonly CharacterModelResourceBundle[] Bundles = bundles;
        internal readonly CharacterModelPartParameter[] Parameters = parameters;
        internal readonly Color? BodySkinColorScale = bodySkinColorScale;
        internal string Key => "UB/CharacterResources/" + Source;
    }
    private sealed class CharacterModelResourceBundle(string file, string name)
    {
        internal readonly string File = file, Name = name;
    }
    private sealed class CharacterModelPartParameter(string renderer, int slot, string set)
    {
        internal readonly string Renderer = renderer, Set = set;
        internal readonly int Slot = slot;
    }
    // Managed file verification owns its read lock independently of catalog/actor life.
    private sealed class BundleVerification : IDisposable
    {
        private sealed class Result
        {
            internal Exception Error;
            internal bool Cancelled;
        }
        private readonly string _path, _expected;
        private readonly object _gate = new();
        private readonly Task<Result> _task;
        private System.IO.FileStream _readLock;
        private bool _hashFinished;
        private int _cancelled;
        internal bool Completed => _task.IsCompleted;
        internal bool Cancelled => Volatile.Read(ref _cancelled) != 0;

        internal BundleVerification(string path, string expected)
        {
            _path = System.IO.Path.GetFullPath(path); _expected = expected;
            // This delegate captures only this managed operation: no entry/catalog/actor.
            _task = Task.Run(Verify);
            _ = _task.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
        private void CheckCancellation()
        { if (Cancelled) throw new OperationCanceledException(); }
        private Result Verify()
        {
            var result = new Result(); System.IO.FileStream stream = null;
            try
            {
                CheckCancellation();
                stream = new System.IO.FileStream(_path, System.IO.FileMode.Open,
                    System.IO.FileAccess.Read, System.IO.FileShare.Read, 65536,
                    System.IO.FileOptions.SequentialScan);
                using (var hash = CustomModels.CreateAssetSha256())
                {
                    var buffer = new byte[65536];
                    while (true)
                    {
                        CheckCancellation(); var count = stream.Read(buffer, 0, buffer.Length);
                        if (count == 0) break;
                        hash.TransformBlock(buffer, 0, count, buffer, 0);
                    }
                    CheckCancellation(); hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                    var digest = BitConverter.ToString(hash.Hash).Replace("-", "").ToLowerInvariant();
                    if (!StringComparer.Ordinal.Equals(digest, _expected))
                        throw new InvalidOperationException("A custom character model pack does not match its catalog: " + _path);
                }
                lock (_gate)
                {
                    CheckCancellation();
                    _readLock = stream; stream = null;
                    // No hash/read touches the transferred stream after this point.
                    _hashFinished = true;
                }
            }
            catch (OperationCanceledException) { result.Cancelled = true; }
            catch (Exception error) { result.Error = error; }
            finally
            {
                try { stream?.Dispose(); }
                catch (Exception error) { result.Error ??= error; }
                lock (_gate)
                {
                    _hashFinished = true;
                    if (Cancelled && _readLock != null)
                    {
                        try { _readLock.Dispose(); }
                        catch (Exception error) { result.Error ??= error; }
                        _readLock = null;
                    }
                }
            }
            return result;
        }
        internal void RequireReady()
        {
            if (!Completed) throw new InvalidOperationException("A character pack is still being verified.");
            var result = _task.GetAwaiter().GetResult();
            if (Cancelled || result.Cancelled) throw new OperationCanceledException();
            if (result.Error != null)
                throw new InvalidOperationException("A character pack verification failed: " + _path, result.Error);
        }
        // Called on the Unity owner thread. The callback is never stored or queued.
        internal void Consume(Action<long> load)
        {
            RequireReady();
            lock (_gate)
            {
                CheckCancellation();
                if (_readLock == null) throw new InvalidOperationException("A verified character pack lost its read lock.");
                try { load(_readLock.Length); }
                finally { _readLock.Dispose(); _readLock = null; Interlocked.Exchange(ref _cancelled, 1); }
            }
        }
        public void Dispose()
        {
            Interlocked.Exchange(ref _cancelled, 1);
            lock (_gate)
            {
                // In-flight hashing alone owns its stream and closes it in finally.
                if (_hashFinished) { _readLock?.Dispose(); _readLock = null; }
            }
        }
    }

    [Serializable] private sealed class CharacterModelBundle
    {
        public string file = null, sha256 = null;
        [NonSerialized] internal AssetBundle Loaded;
        [NonSerialized] internal BundleVerification Verification;
        [NonSerialized] internal int Owners;
        [NonSerialized] internal List<CharacterModelMeshAsset> Meshes;
        [NonSerialized] internal List<CharacterModelProperty> Textures;
        [NonSerialized] internal List<CharacterModelMaterialProfile> Profiles;
        [NonSerialized] internal List<CharacterModelJointAsset> Joints;
        [NonSerialized] internal LinkedListNode<CharacterModelBundle> Unused;
        [NonSerialized] internal long StoredBytes, CachedBytes;
    }
    [Serializable] private sealed class CharacterModelMeshAsset
    {
        public string sourceFingerprint = null, mode = null, authoredMeshAsset = null, authoredFingerprint = null,
            bundleFile = null, bindingFile = null, bindingSha256 = null;
        public CharacterModelJointAsset[] jointAttachments;
        [NonSerialized] internal Mesh Loaded;
        [NonSerialized] internal CustomModels.SkinMeshSource.SourceGraph.NativeSurfacePacket PreparedFinishPacket;
        [NonSerialized] internal CustomModels.SkinMeshSource.SurfaceBinding LoadedBinding;
        [NonSerialized] internal CustomModels.SkinMeshSource.SurfaceBinding LoadedBaseBinding;
        [NonSerialized] internal bool LoadedBaseBindingPrepared;
        [NonSerialized] internal Mesh LoadedBaseBindingTarget;
        [NonSerialized] internal CharacterModelBindingTemplate ParsedBinding;
        [NonSerialized] internal LinkedListNode<CharacterModelMeshAsset> ParsedBindingNode;
        [NonSerialized] internal CharacterModelSurfaceLayout[] Layouts;
        [NonSerialized] internal (string BundleSha256, string Asset, string Fingerprint) VerifiedContent;
    }
    // Coupled derived surfaces remain declarations of the existing immutable mesh catalog.
    [Serializable] private sealed class CharacterModelJointAsset
    {
        public GraphicsCharacterDefinitions.BodyPart donorPart = GraphicsCharacterDefinitions.BodyPart.Body;
        public string tangentMode = "uvDerivative";
        public string bodySourceFingerprint = null, headFingerprint = null, bodyFingerprint = null, authoredFingerprint = null, bundleFile = null, authoredMeshAsset = null;
        public int[] origins = null, bodyToHead = null, donorBones = null, removedTriangles = null, uvEdges = null;
        public float[] uvFractions = null, headToBody = null;
        [NonSerialized] internal Mesh Loaded = null;
        [NonSerialized] internal string InvalidReason = null;
        [NonSerialized] internal readonly HashSet<(Mesh Head, Mesh Body)> Verified = [];
    }

    private static void ValidateCharacterModelJoint(Mesh head, Mesh body, Mesh target, CharacterModelJointAsset declaration)
    {
        if (!head || !body || !target || !head.isReadable || !target.isReadable)
            throw new InvalidOperationException("A coupled joint requires its complete readable immutable sources.");
        var h = CharacterModelMeshData.Capture(head, true); var b = CharacterModelMeshData.Capture(body, true);
        var t = CharacterModelMeshData.Capture(target, true); var n = h.VertexCount;
        var origins = declaration.origins;
        if (origins == null || origins.Length != t.VertexCount || t.VertexCount <= n ||
            origins.Take(n).Where((v, i) => v != i).Any() || declaration.headToBody?.Length != 16 ||
            declaration.bodyToHead?.Length != b.Poses.Length || declaration.donorBones == null ||
            declaration.uvEdges?.Length != 2 * (t.VertexCount - n) || declaration.uvFractions?.Length != t.VertexCount - n ||
            declaration.removedTriangles == null || h.SubmeshIndices.Length != 1 || t.SubmeshIndices.Length != 1 ||
            h.Uvs.Length != t.Uvs.Length || h.Tangents.Length != n || b.Tangents.Length != b.VertexCount ||
            t.Poses.Length != h.Poses.Length + declaration.donorBones.Length ||
            !t.Poses.Take(h.Poses.Length).SequenceEqual(h.Poses) || declaration.headToBody.Any(v => !BodyShapeFinite(v)))
            throw new InvalidOperationException("A coupled joint has incomplete source, palette, topology or UV correspondence.");
        var frame = new Matrix4x4(); for (var i = 0; i < 16; i++) frame[i] = declaration.headToBody[i];
        if (!BodyShapeFinite(frame.determinant) || frame.determinant == 0f || frame[3] != 0f || frame[7] != 0f || frame[11] != 0f || frame[15] != 1f)
            throw new InvalidOperationException("A coupled joint has an invalid common source frame.");
        var toHead = frame.inverse; var normalToHead = frame.transpose;
        for (var i = 0; i < declaration.bodyToHead.Length; i++)
        {
            var mapped = declaration.bodyToHead[i]; if (mapped == -1) continue;
            if (mapped < 0 || mapped >= t.Poses.Length || !JointPose(t.Poses[mapped], b.Poses[i] * frame))
                throw new InvalidOperationException("A coupled joint changed a native donor bind pose.");
        }
        for (var i = 0; i < declaration.donorBones.Length; i++)
            if (declaration.donorBones[i] < 0 || declaration.donorBones[i] >= b.Poses.Length ||
                declaration.bodyToHead[declaration.donorBones[i]] != h.Poses.Length + i ||
                declaration.donorBones.Take(i).Contains(declaration.donorBones[i]))
                throw new InvalidOperationException("A coupled joint changed its appended native palette order.");
        var nativeCut = new BodyShapeCut(h.Positions, h.SubmeshIndices.SelectMany(v => v).ToArray());
        var sourceCutEdges = nativeCut.Edges.Select(e => e.First < e.Second ? (e.First, e.Second) : (e.Second, e.First)).ToHashSet();
        var sourceRemoved = declaration.removedTriangles.Where(i => i >= 0 && i < h.SubmeshIndices[0].Length / 3)
            .SelectMany(i => h.SubmeshIndices[0].Skip(i * 3).Take(3)).Select(i => h.Positions[i]).ToHashSet();
        // Closed patches can consume their removed native ridge edges. One
        // source topology serves both that domain and the per-face chart proof.
        var sourceRemovedFaces = declaration.removedTriangles.ToHashSet();
        Dictionary<(int, int), List<(int Face, int A, int B)>> sourceChartEdges = null;
        int[] sourceChartGroups = null;
        void PrepareSourceChartTopology()
        {
            if (sourceChartEdges != null) return;
            var points = new Dictionary<Vector3, int>();
            sourceChartGroups = h.Positions.Select(point =>
            {
                if (!points.TryGetValue(point, out var id)) points.Add(point, id = points.Count);
                return id;
            }).ToArray();
            sourceChartEdges = [];
            var indices = h.SubmeshIndices[0];
            for (var face = 0; face < indices.Length / 3; face++)
                for (var corner = 0; corner < 3; corner++)
                {
                    var a = indices[face * 3 + corner]; var z = indices[face * 3 + (corner + 1) % 3];
                    var ga = sourceChartGroups[a]; var gz = sourceChartGroups[z]; if (ga == gz) continue;
                    var key = ga < gz ? (ga, gz) : (gz, ga);
                    if (!sourceChartEdges.TryGetValue(key, out var faces)) sourceChartEdges.Add(key, faces = []);
                    faces.Add((face, a, z));
                }
        }
        bool SameSourcePoint(int a, int z) => h.Positions[a].Equals(h.Positions[z]) && SameWeight(h.Weights[a], h.Weights[z], null) &&
            h.Shapes.All(shape => shape.Frames.All(physical => physical.Positions[a].Equals(physical.Positions[z])));
        bool OppositeSourceFaces(List<(int Face, int A, int B)> faces) => faces.Count == 2 &&
            SameSourcePoint(faces[0].A, faces[1].B) && SameSourcePoint(faces[0].B, faces[1].A);
        HashSet<(int, int)> sourceCavityUvEdges = null;
        bool IsCavityUvEdge((int, int) uvEdge)
        {
            if (sourceCavityUvEdges != null) return sourceCavityUvEdges.Contains(uvEdge);
            PrepareSourceChartTopology();
            sourceCavityUvEdges = sourceChartEdges.Values.Where(OppositeSourceFaces)
                .SelectMany(faces => faces.Where(face => sourceRemovedFaces.Contains(face.Face)))
                .Select(edge => edge.A < edge.B ? (edge.A, edge.B) : (edge.B, edge.A)).ToHashSet();
            return sourceCavityUvEdges.Contains(uvEdge);
        }
        for (var vertex = 0; vertex < origins.Length; vertex++)
        {
            var donor = origins[vertex] < 0; var source = donor ? b : h; var index = donor ? -origins[vertex] - 1 : origins[vertex];
            if (index < 0 || index >= source.VertexCount || !SameWeight(source.Weights[index], t.Weights[vertex], donor ? declaration.bodyToHead : null) ||
                !(donor ? JointVector(toHead.MultiplyPoint3x4(source.Positions[index]), t.Positions[vertex]) : source.Positions[index].Equals(t.Positions[vertex])) ||
                !(donor ? JointVector(normalToHead.MultiplyVector(source.Normals[index]).normalized, t.Normals[vertex]) : source.Normals[index].Equals(t.Normals[vertex])) ||
                !donor && !source.Tangents[index].Equals(t.Tangents[vertex]))
                throw new InvalidOperationException("A coupled joint changed a source vertex, normal or positive native influence.");
            if (h.Colors.Length != t.Colors.Length && h.Colors.Length == 0 || h.Colors.Length != 0 &&
                (t.Colors.Length != t.VertexCount || !donor && !h.Colors[index].Equals(t.Colors[vertex])))
                throw new InvalidOperationException("A coupled joint changed its native colour channel.");
            for (var channel = 0; channel < h.Uvs.Length; channel++)
            {
                var hu = h.Uvs[channel]; var tu = t.Uvs[channel];
                if (hu.Channel != tu.Channel || hu.Dimension != tu.Dimension)
                    throw new InvalidOperationException("A coupled joint changed a native UV layout.");
                if (vertex < n)
                { if (!hu.Values[vertex].Equals(tu.Values[vertex])) throw new InvalidOperationException("A coupled joint changed a native UV coordinate."); continue; }
                var row = vertex - n; var a = declaration.uvEdges[row * 2]; var z = declaration.uvEdges[row * 2 + 1]; var f = declaration.uvFractions[row];
                if (a < 0 || z < 0 || a >= n || z >= n || !BodyShapeFinite(f) || f < 0 || f > 1)
                    throw new InvalidOperationException("A coupled joint has invalid native UV edge correspondence.");
                if (donor)
                {
                    var ga = nativeCut.Groups[a]; var gz = nativeCut.Groups[z]; var edge = ga < gz ? (ga, gz) : (gz, ga);
                    var sourceUvEdge = a < z ? (a, z) : (z, a);
                    var originalCutEdge = ga >= 0 && gz >= 0 && sourceCutEdges.Contains(edge);
                    if (!(originalCutEdge || IsCavityUvEdge(sourceUvEdge)) ||
                        !sourceRemoved.Contains(h.Positions[a]) || !sourceRemoved.Contains(h.Positions[z]))
                        throw new InvalidOperationException("A coupled joint's UV donor is outside the removed native cut.");
                }
                var expected = donor ? Vector4.LerpUnclamped(hu.Values[a], hu.Values[z], f) : hu.Values[index];
                var actual = tu.Values[vertex];
                for (var component = 0; component < hu.Dimension; component++)
                {
                    var delta = actual[component] - expected[component];
                    if (component < 2 ? Mathf.Abs(delta - Mathf.Round(delta)) > 0.000002f : delta != 0f)
                        throw new InvalidOperationException("A coupled joint changed its source UV footprint.");
                }
            }
        }
        var oldTriangles = h.SubmeshIndices[0]; var removed = sourceRemovedFaces;
        if (oldTriangles.Length % 3 != 0 || declaration.removedTriangles.Length != removed.Count ||
            removed.Any(i => i < 0 || i >= oldTriangles.Length / 3))
            throw new InvalidOperationException("A coupled joint removed an invalid source triangle.");
        var retained = Enumerable.Range(0, oldTriangles.Length / 3).Where(i => !removed.Contains(i))
            .SelectMany(i => oldTriangles.Skip(i * 3).Take(3)).ToArray(); var triangles = t.SubmeshIndices[0];
        if (!triangles.Take(retained.Length).SequenceEqual(retained) || triangles.Length <= retained.Length ||
            triangles.Length % 3 != 0 || triangles.Any(i => i < 0 || i >= t.VertexCount))
            throw new InvalidOperationException("A coupled joint changed an undeclared native triangle.");
        var strip = triangles.Skip(retained.Length).ToArray();
        ValidateRemovedSourceCharts();
        var hs = h.Shapes.ToArray(); var bs = b.Shapes.ToArray(); var ts = t.Shapes.ToArray();
        if (hs.Select(s => s.Name).Distinct().Count() != hs.Length || bs.Select(s => s.Name).Distinct().Count() != bs.Length ||
            ts.Length != hs.Length + bs.Count(s => hs.All(v => v.Name != s.Name)))
            throw new InvalidOperationException("A coupled joint has ambiguous physical channel ownership.");
        var expectedNames = hs.Select(s => s.Name).Concat(bs.Where(s => hs.All(v => v.Name != s.Name)).Select(s => s.Name)).ToArray();
        for (var shape = 0; shape < ts.Length; shape++)
        {
            var targetShape = ts[shape]; var headShape = hs.SingleOrDefault(v => v.Name == targetShape.Name); var bodyShape = bs.SingleOrDefault(v => v.Name == targetShape.Name);
            var frames = targetShape.Frames.ToArray(); var originalFrames = (headShape ?? bodyShape).Frames.ToArray();
            if (targetShape.Name != expectedNames[shape] || frames.Length != originalFrames.Length ||
                !frames.Select(f => f.Weight).SequenceEqual(originalFrames.Select(f => f.Weight)) ||
                bodyShape != null && bodyShape.Frames.Any(f => !frames.Any(v => v.Weight == f.Weight)))
                throw new InvalidOperationException("A coupled joint changed the native physical frame layout.");
            foreach (var physical in frames)
            {
                var hf = headShape?.Frames.SingleOrDefault(v => v.Weight == physical.Weight);
                var bf = bodyShape?.Frames.SingleOrDefault(v => v.Weight == physical.Weight);
                var positions = new Vector3[t.VertexCount]; var normals = new Vector3[t.VertexCount];
                for (var vertex = 0; vertex < origins.Length; vertex++)
                {
                    var donor = origins[vertex] < 0; var index = donor ? -origins[vertex] - 1 : origins[vertex];
                    var dp = donor ? toHead.MultiplyVector(bf?.Positions[index] ?? Vector3.zero) : hf?.Positions[index] ?? Vector3.zero;
                    var dn = donor ? normalToHead.MultiplyVector(b.Normals[index] + (bf?.Normals[index] ?? Vector3.zero)).normalized - t.Normals[vertex] : hf?.Normals[index] ?? Vector3.zero;
                    if (!(donor ? JointVector(dp, physical.Positions[vertex]) && JointVector(dn, physical.Normals[vertex]) :
                        dp.Equals(physical.Positions[vertex]) && dn.Equals(physical.Normals[vertex]) &&
                        (hf?.Tangents[index] ?? Vector3.zero).Equals(physical.Tangents[vertex])))
                        throw new InvalidOperationException("A coupled joint changed an owned physical frame value.");
                    positions[vertex] = t.Positions[vertex] + physical.Positions[vertex]; normals[vertex] = t.Normals[vertex] + physical.Normals[vertex];
                }
                ValidateJointTangents(t, origins, strip, positions, normals, physical, h, declaration, hf);
            }
        }
        ValidateJointTangents(t, origins, strip, t.Positions, t.Normals, null, h, declaration, null);
        ValidateJointTopology(h, b, t, origins, retained.Length);
        return;

        void ValidateRemovedSourceCharts()
        {
            PrepareSourceChartTopology();
            var pointIds = sourceChartGroups; var sourceEdges = sourceChartEdges;
            var parents = removed.ToDictionary(face => face, face => face);
            int Find(int face)
            {
                while (parents[face] != face) { parents[face] = parents[parents[face]]; face = parents[face]; }
                return face;
            }
            bool SameUv(int a, int z) => h.Positions[a].Equals(h.Positions[z]) && h.Uvs.All(uv => uv.Values[a].Equals(uv.Values[z]));
            bool SameCorner(int a, int z) => SameSourcePoint(a, z) && h.Normals[a].Equals(h.Normals[z]) && h.Tangents[a].Equals(h.Tangents[z]) &&
                h.Uvs.All(uv => uv.Values[a].Equals(uv.Values[z])) && (h.Colors.Length == 0 || h.Colors[a].Equals(h.Colors[z])) &&
                h.Shapes.All(shape => shape.Frames.All(physical => physical.Normals[a].Equals(physical.Normals[z]) && physical.Tangents[a].Equals(physical.Tangents[z])));
            foreach (var faces in sourceEdges.Values.Where(faces => OppositeSourceFaces(faces) && faces.All(face => removed.Contains(face.Face))))
            {
                if (!SameUv(faces[0].A, faces[1].B) || !SameUv(faces[0].B, faces[1].A)) continue;
                var a = Find(faces[0].Face); var z = Find(faces[1].Face); if (a != z) parents[z] = a;
            }
            var rawEdges = new Dictionary<(int, int), HashSet<int>>();
            foreach (var faces in sourceEdges.Values.Where(faces => faces.Count == 1 || OppositeSourceFaces(faces)))
                foreach (var edge in faces.Where(face => removed.Contains(face.Face)))
                {
                    var key = edge.A < edge.B ? (edge.A, edge.B) : (edge.B, edge.A);
                    if (!rawEdges.TryGetValue(key, out var charts)) rawEdges.Add(key, charts = []);
                    charts.Add(Find(edge.Face));
                }
            var removedCorners = removed.SelectMany(face => oldTriangles.Skip(face * 3).Take(3).Select(vertex => (Face: face, Vertex: vertex))).ToArray();
            var cornerCharts = new Dictionary<int, HashSet<int>>();
            var retainedEdges = new HashSet<(int, int)>();
            for (var face = 0; face < retained.Length / 3; face++)
                for (var corner = 0; corner < 3; corner++)
                {
                    var a = pointIds[retained[face * 3 + corner]]; var z = pointIds[retained[face * 3 + (corner + 1) % 3]];
                    retainedEdges.Add(a < z ? (a, z) : (z, a));
                }
            for (var face = 0; face < strip.Length; face += 3)
            {
                HashSet<int> common = null;
                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = strip[face + corner]; var origin = origins[vertex]; HashSet<int> candidates;
                    if (origin >= 0)
                    {
                        if (!cornerCharts.TryGetValue(origin, out candidates))
                        {
                            candidates = removedCorners.Where(source => SameCorner(origin, source.Vertex)).Select(source => Find(source.Face)).ToHashSet();
                            cornerCharts.Add(origin, candidates);
                        }
                    }
                    else
                    {
                        var row = vertex - n; var a = declaration.uvEdges[row * 2]; var z = declaration.uvEdges[row * 2 + 1];
                        rawEdges.TryGetValue(a < z ? (a, z) : (z, a), out candidates);
                    }
                    if (candidates == null || candidates.Count == 0) throw new InvalidOperationException("A coupled joint corner has no raw removed native chart owner.");
                    if (common == null) common = new HashSet<int>(candidates); else common.IntersectWith(candidates);
                    var next = strip[face + (corner + 1) % 3];
                    if (origin < 0 || origins[next] < 0) continue;
                    var ga = pointIds[origin]; var gz = pointIds[origins[next]]; var key = ga < gz ? (ga, gz) : (gz, ga);
                    if (!retainedEdges.Contains(key)) continue;
                    var sides = sourceEdges[key]; var missing = sides.Where(source => removed.Contains(source.Face)).ToArray();
                    if (!OppositeSourceFaces(sides) || missing.Length != 1 ||
                        !(SameCorner(origin, missing[0].A) && SameCorner(origins[next], missing[0].B) ||
                          SameCorner(origin, missing[0].B) && SameCorner(origins[next], missing[0].A)))
                        throw new InvalidOperationException("A coupled joint changed the raw removed-side receiver chart at a retained boundary.");
                }
                if (common == null || common.Count != 1) throw new InvalidOperationException("A coupled joint triangle crosses ambiguous or unrelated removed native charts.");
            }
        }

        static bool SameWeight(BoneWeight source, BoneWeight target, int[] remap)
        {
            for (var slot = 0; slot < 4; slot++)
            {
                var w = BodyShapeWeight(source, slot); if (w != BodyShapeWeight(target, slot)) return false;
                if (w <= 0f) continue; var index = BodyShapeWeightIndex(source, slot);
                var mapped = remap == null ? index : remap[index];
                if (mapped < 0 || mapped != BodyShapeWeightIndex(target, slot)) return false;
            }
            return true;
        }
    }
    private static bool JointVector(Vector3 a, Vector3 b) => BodyShapeFinite(a) && BodyShapeFinite(b) && (a - b).sqrMagnitude <= 0.000002f * 0.000002f;
    private static bool JointPose(Matrix4x4 a, Matrix4x4 b) => Enumerable.Range(0, 16).All(i => BodyShapeFinite(a[i]) && BodyShapeFinite(b[i]) && Mathf.Abs(a[i] - b[i]) <= 0.000001f);

    private static bool TrySkinPaletteFrame(Transform[] receiverBones, Matrix4x4[] receiverPoses,
        Transform[] donorBones, Matrix4x4[] donorPoses, out Matrix4x4 frame, out int[] donorToReceiver,
        out int[] receiverToDonor, bool resolvePalette = true)
    {
        const float tolerance = 0.0001f;
        frame = default; donorToReceiver = []; receiverToDonor = [];
        if (receiverBones.Length < receiverPoses.Length || donorBones.Length < donorPoses.Length ||
            !FinitePoses(receiverPoses) || !FinitePoses(donorPoses)) return false;

        var receiverSlots = new Dictionary<Transform, int>(new ReferenceEqualityComparer());
        var nextReceiverSlot = new int[receiverPoses.Length];
        // Visit matching slots in index order even when a transform occurs more than once.
        for (var receiver = receiverPoses.Length - 1; receiver >= 0; receiver--)
        {
            var bone = receiverBones[receiver];
            if (!bone) continue;
            nextReceiverSlot[receiver] = receiverSlots.TryGetValue(bone, out var next) ? next : -1;
            receiverSlots[bone] = receiver;
        }

        var common = new List<(int Donor, int Receiver, int BoneGroup)>();
        var groups = new Dictionary<Transform, int>();
        for (var donor = 0; donor < donorPoses.Length; donor++)
        {
            var bone = donorBones[donor];
            if (!bone || !receiverSlots.TryGetValue(bone, out var first)) continue;
            if (!groups.TryGetValue(bone, out var group)) groups.Add(bone, group = groups.Count);
            for (var receiver = first; receiver >= 0; receiver = nextReceiverSlot[receiver])
                common.Add((donor, receiver, group));
        }
        if (common.Count == 0) return false;

        // One live transform can occupy multiple slots with distinct native bind poses.
        var matchedBones = new bool[groups.Count];
        Matrix4x4? selected = null;
        foreach (var (donor, receiver, _) in common)
        {
            if (Mathf.Abs(donorPoses[donor].determinant) < 1e-12f) continue;
            var candidate = donorPoses[donor].inverse * receiverPoses[receiver];
            if (!FinitePose(candidate) || Mathf.Abs(candidate.determinant) < 1e-12f ||
                selected is { } current && Same(current, candidate) || !MatchesEachBone(candidate)) continue;
            if (selected.HasValue) return false;
            selected = candidate;
        }
        if (!selected.HasValue) return false;
        frame = selected.Value;
        if (!resolvePalette) return true;

        donorToReceiver = Enumerable.Repeat(-1, donorPoses.Length).ToArray();
        receiverToDonor = Enumerable.Repeat(-1, receiverPoses.Length).ToArray();
        var donorErrors = Enumerable.Repeat(float.PositiveInfinity, donorPoses.Length).ToArray();
        var receiverErrors = Enumerable.Repeat(float.PositiveInfinity, receiverPoses.Length).ToArray();
        // Pairs are in donor and receiver slot order. Equal errors keep the earlier slot.
        foreach (var (donor, receiver, _) in common)
        {
            var error = Error(receiverPoses[receiver], donorPoses[donor] * frame);
            if (!(error <= tolerance)) continue;
            if (error < donorErrors[donor])
            {
                donorErrors[donor] = error;
                donorToReceiver[donor] = receiver;
            }
            if (error < receiverErrors[receiver])
            {
                receiverErrors[receiver] = error;
                receiverToDonor[receiver] = donor;
            }
        }
        return true;

        bool MatchesEachBone(Matrix4x4 candidate)
        {
            Array.Clear(matchedBones, 0, matchedBones.Length);
            var remaining = matchedBones.Length;
            foreach (var (donor, receiver, group) in common)
            {
                if (matchedBones[group] || !Same(receiverPoses[receiver], donorPoses[donor] * candidate)) continue;
                matchedBones[group] = true;
                if (--remaining == 0) return true;
            }
            return false;
        }

        static bool FinitePoses(Matrix4x4[] poses)
        {
            foreach (var pose in poses)
                if (!FinitePose(pose)) return false;
            return true;
        }

        static bool FinitePose(Matrix4x4 pose)
        {
            for (var index = 0; index < 16; index++)
                if (!BodyShapeFinite(pose[index])) return false;
            return true;
        }

        static float Error(Matrix4x4 first, Matrix4x4 second)
        {
            var maximum = float.NaN;
            for (var index = 0; index < 16; index++)
            {
                var distance = Mathf.Abs(first[index] - second[index]);
                if (distance > maximum || float.IsNaN(maximum)) maximum = distance;
            }
            return maximum;
        }

        static bool Same(Matrix4x4 first, Matrix4x4 second)
        {
            for (var index = 0; index < 16; index++)
                if (!BodyShapeFinite(first[index]) || !BodyShapeFinite(second[index]) ||
                    Mathf.Abs(first[index] - second[index]) > tolerance) return false;
            return true;
        }
    }

    private static void ValidateJointTangents(CharacterModelMeshData target, int[] origins, int[] strip,
        Vector3[] positions, Vector3[] normals, CharacterModelMeshData.Frame physical,
        CharacterModelMeshData source, CharacterModelJointAsset declaration, CharacterModelMeshData.Frame sourcePhysical)
    {
        var uv = target.Uvs.Single(v => v.Channel == 0); var ts = new Vector3[target.VertexCount]; var bs = new Vector3[target.VertexCount];
        for (var k = 0; k < strip.Length; k += 3)
        {
            var a = strip[k]; var b = strip[k + 1]; var c = strip[k + 2];
            var p1 = positions[b] - positions[a]; var p2 = positions[c] - positions[a];
            var u1 = uv.Values[b] - uv.Values[a]; var u2 = uv.Values[c] - uv.Values[a]; var det = u1.x * u2.y - u1.y * u2.x;
            if (!BodyShapeFinite(det) || Mathf.Abs(det) <= 0.00000000000001f || Vector3.Dot(Vector3.Cross(p1, p2), (normals[a] + normals[b] + normals[c]) / 3f) <= 0.000000000001f)
                throw new InvalidOperationException("A coupled joint has a singular UV or inward physical triangle.");
            var tangent = (p1 * u2.y - p2 * u1.y) / det; var bitangent = (p2 * u1.x - p1 * u2.x) / det;
            for (var corner = 0; corner < 3; corner++) { var v = strip[k + corner]; ts[v] += tangent; bs[v] += bitangent; }
        }
        for (var i = 0; i < origins.Length; i++)
        {
            if (origins[i] >= 0) continue;
            var n = normals[i].normalized; Vector3 tangent; float sign;
            if (declaration.tangentMode == "sourceUvEdge")
            {
                var row = i - source.VertexCount; var a = declaration.uvEdges[row * 2]; var z = declaration.uvEdges[row * 2 + 1];
                var f = declaration.uvFractions[row];
                var first = (Vector3)source.Tangents[a] + (sourcePhysical?.Tangents[a] ?? Vector3.zero);
                var second = (Vector3)source.Tangents[z] + (sourcePhysical?.Tangents[z] ?? Vector3.zero);
                if (!BodyShapeFinite(first) || !BodyShapeFinite(second) ||
                    source.Tangents[a].w != source.Tangents[z].w || Mathf.Abs(source.Tangents[a].w) != 1f ||
                    (first.normalized + second.normalized).sqrMagnitude <= 0.000000000001f)
                    throw new InvalidOperationException("A coupled joint has an incompatible native tangent chart edge.");
                var field = Vector3.LerpUnclamped(first, second, f);
                field -= n * Vector3.Dot(n, field);
                if (!BodyShapeFinite(field) || field.sqrMagnitude <= 0.000000000001f)
                    throw new InvalidOperationException("A coupled joint has a singular native source tangent field.");
                tangent = field.normalized; sign = source.Tangents[a].w;
            }
            else
            {
                tangent = (ts[i] - n * Vector3.Dot(ts[i], n)).normalized;
                sign = Mathf.Sign(Vector3.Dot(Vector3.Cross(n, tangent), bs[i]));
            }
            var actual = (Vector3)target.Tangents[i] + (physical?.Tangents[i] ?? Vector3.zero);
            if (!BodyShapeFinite(actual) || !BodyShapeFinite(n) || n.sqrMagnitude < 0.99f ||
                !BodyShapeFinite(tangent) || tangent.sqrMagnitude < 0.99f || Mathf.Abs(Vector3.Dot(n, actual)) > 0.0001f ||
                Mathf.Abs(actual.sqrMagnitude - 1f) > 0.0002f || (tangent - actual).sqrMagnitude > 0.0001f * 0.0001f || sign != target.Tangents[i].w)
                throw new InvalidOperationException("A coupled joint has an invalid source-derived tangent frame.");
        }
    }
    private static void ValidateJointTopology(CharacterModelMeshData head, CharacterModelMeshData body,
        CharacterModelMeshData target, int[] origins, int retainedIndexCount)
    {
        // Group by immutable source identity, not rounded target positions.
        var sourceHead = new Dictionary<Vector3, int>(); var sourceBody = new Dictionary<Vector3, int>(); var groups = new int[target.VertexCount];
        var next = 0;
        for (var i = 0; i < groups.Length; i++)
        {
            var donor = origins[i] < 0; var dictionary = donor ? sourceBody : sourceHead;
            var point = donor ? body.Positions[-origins[i] - 1] : head.Positions[origins[i]];
            if (!dictionary.TryGetValue(point, out var group)) dictionary.Add(point, group = next++);
            groups[i] = group;
        }
        var edges = new Dictionary<(int, int), List<(int, int)>>(); var indices = target.SubmeshIndices[0];
        var stripEdges = new HashSet<(int, int)>();
        for (var i = 0; i < indices.Length; i += 3)
        for (var corner = 0; corner < 3; corner++)
        {
            var a = groups[indices[i + corner]]; var b = groups[indices[i + (corner + 1) % 3]];
            if (a == b) throw new InvalidOperationException("A coupled joint has a degenerate source edge.");
            var key = a < b ? (a, b) : (b, a); if (!edges.TryGetValue(key, out var values)) edges.Add(key, values = []);
            values.Add((a, b));
            if (i >= retainedIndexCount) stripEdges.Add(key);
        }
        // The preceding source-prefix check preserves native retained topology exactly.
        // Every edge used by the new strip must still be manifold and oppositely wound.
        if (stripEdges.Any(key => edges[key].Count > 2 || edges[key].Count == 2 && edges[key][0] == edges[key][1]))
            throw new InvalidOperationException("A coupled joint has a nonmanifold or duplicated edge.");
        var cut = new BodyShapeCut(body.Positions, body.SubmeshIndices.SelectMany(v => v).ToArray());
        var expected = cut.Edges.Select(e => (cut.Points[e.First], cut.Points[e.Second])).ToArray();
        var selected = sourceBody.Keys.ToHashSet();
        var cutIndices = cut.Points.Select((point, index) => (point, index)).ToDictionary(v => v.point, v => v.index);
        if (selected.Any(point => !cutIndices.ContainsKey(point)))
            throw new InvalidOperationException("A coupled joint source is not a native body boundary.");
        var components = selected.Select(point => cut.Components[cutIndices[point]]).Distinct().ToArray();
        if (components.Length == 0 || components.Any(component => !cut.Closed[component] ||
                cut.Components.Count(value => value == component) != selected.Count(point => cut.Components[cutIndices[point]] == component)))
            throw new InvalidOperationException("A coupled joint does not copy complete native donor boundaries.");
        var donorBoundary = new HashSet<(int, int)>();
        foreach (var edge in expected.Where(e => selected.Contains(e.Item1) && selected.Contains(e.Item2)))
        {
            var a = sourceBody[edge.Item1]; var b = sourceBody[edge.Item2]; var key = a < b ? (a, b) : (b, a);
            donorBoundary.Add(key);
            if (!edges.TryGetValue(key, out var values) || values.Count != 1)
                throw new InvalidOperationException("A coupled joint does not retain its actual donor boundary.");
        }
        var nativeGroups = head.Positions.Select(point => sourceHead[point]).ToArray();
        var nativeBoundary = BodyShapeEdges(head.SubmeshIndices.SelectMany(v => v).ToArray(), nativeGroups)
            .Where(pair => pair.Value == 1).Select(pair => pair.Key).ToHashSet();
        // Original open cuts remain legal; a removed receiver cavity or dangling strip may not remain open.
        if (edges.Any(pair => pair.Value.Count == 1 && !donorBoundary.Contains(pair.Key) && !nativeBoundary.Contains(pair.Key)))
            throw new InvalidOperationException("A coupled joint leaves a new source boundary open.");
        if (selected.Count < 3 || indices.Skip(retainedIndexCount).All(i => origins[i] >= 0))
            throw new InvalidOperationException("A coupled joint has no complete donor boundary.");
    }

    private static bool JointPeriodicSamplers(SkinnedMeshRenderer renderer)
    {
        var found = false;
        foreach (var material in renderer.sharedMaterials)
        {
            if (!material || !material.shader) continue;
            for (var index = 0; index < material.shader.GetPropertyCount(); index++)
            {
                if (material.shader.GetPropertyType(index) != UnityEngine.Rendering.ShaderPropertyType.Texture) continue;
                var name = material.shader.GetPropertyName(index); var texture = material.GetTexture(name); if (!texture) continue;
                var scale = material.GetTextureScale(name); found = true;
                if (texture.wrapModeU != TextureWrapMode.Repeat || texture.wrapModeV != TextureWrapMode.Repeat ||
                    !BodyShapeFinite(scale.x) || !BodyShapeFinite(scale.y) || scale.x != Mathf.Round(scale.x) || scale.y != Mathf.Round(scale.y)) return false;
            }
        }
        return found;
    }

    [Serializable] private sealed class CharacterModelMaterialAsset
    {
        public string sourceFingerprint = null, sourceShader = null, bundleFile = null;
        public int materialSlot = 0;
        public CharacterModelProperty[] properties = null;
        public CharacterModelMaterialProfile authoredProfile = null;
        internal bool UsesTextures
        {
            get
            {
                foreach (var property in properties) if (property.kind is "texture" or "texture-remap") return true;
                return false;
            }
        }
        internal string AssetBundleFile => UsesTextures ? bundleFile : null;
        internal bool UsesBodyTexture
        {
            get
            {
                foreach (var property in properties)
                {
                    if (property.sourceBodyTextureFingerprint != null) return true;
                    foreach (var candidate in property.SourceCandidates ?? [])
                        if (candidate.sourceBodyTextureFingerprint != null) return true;
                }
                return false;
            }
        }
    }
    [Serializable] private sealed class CharacterModelMaterialProfile
    {
        public string bundleFile = null, materialAsset = null, shader = null;
        public CharacterModelSurfaceLayout layout = null;
        [NonSerialized] internal Material Loaded;
    }
    [Serializable] private sealed class CharacterModelSurfaceLayout
    {
        internal const string DefaultGroomCodec = "tile16-v1";
        internal const string FineFiberGroomCodec = "fineFiber32-v1";
        public int sourceUv = 0, groomUv = 0;
        public int[] preservedUv = null;
        public string groomCodec = DefaultGroomCodec;

        internal bool HasSupportedGroomCodec => groomCodec is DefaultGroomCodec or FineFiberGroomCodec;
        internal bool IsValidGroomCoordinate(Vector4 value)
        {
            if (!HasSupportedGroomCodec || !BodyShapeFinite(value.x) || !BodyShapeFinite(value.y) ||
                !BodyShapeFinite(value.z) || !BodyShapeFinite(value.w) || value.z < 0f || value.z != (int)value.z)
                return false;
            if (value.z <= 16f) return value.w is -1f or 1f;
            return groomCodec == FineFiberGroomCodec && value.z <= 48f &&
                   value.x is >= 0f and <= 1f && value.y is >= 0f and <= 1f &&
                   Mathf.Abs(value.w) is >= 1f and < 2f;
        }
        internal bool IsSameGroomSurface(Vector4 first, Vector4 second, Vector4 third) =>
            first.z == second.z && first.z == third.z &&
            (groomCodec != FineFiberGroomCodec || first.z <= 16f ||
             first.w == second.w && first.w == third.w);
    }
    [Serializable] private sealed class CharacterModelProperty
    {
        public string name = null, kind = null, textureAsset = null, sourceTextureFingerprint = null,
            sourceShader = null, bundleFile = null, sourceBodyTextureFingerprint = null;
        public int? sourceWidth = null, sourceHeight = null;
        public float value = 0f;
        [NonSerialized] internal Texture2D Loaded;
        [NonSerialized] internal CharacterModelProperty[] SourceCandidates;
        internal bool MatchesSourceDimensions(int width, int height) =>
            !sourceWidth.HasValue || sourceWidth.Value == width && sourceHeight.Value == height;
    }

    private sealed class CharacterModelBindingPacketLimit : Exception { }

    private sealed class CharacterModelBindingTemplate(Matrix4x4 frame,
        CustomModels.SkinMeshSource.SurfaceVertex[] vertices, int originalCount, int authoredCount, int slots)
    {
        internal readonly int OriginalCount = originalCount, AuthoredCount = authoredCount, Slots = slots;
        internal readonly long Bytes = 256L + vertices.Sum(vertex => vertex.EstimatedMemory);
        // Only the immutable format data is retained. Native tangents and boundary
        // meshes remain owned by the current mesh/actor binding, never this template.
        internal CustomModels.SkinMeshSource.SurfaceBinding Instantiate(string identity, Vector4[] tangents) =>
            new(identity, frame, tangents, (CustomModels.SkinMeshSource.SurfaceVertex[])vertices.Clone());
    }

    private sealed class CharacterModelCatalog : IDisposable, IResourceLocator
    {
        private const long MaximumParsedBindingBytes = 32L * 1024 * 1024;
        private const int MaximumParsedBindings = 24;
        private const long MaximumBindingPacketBytes = 8L * 1024 * 1024;
        private readonly LinkedList<CharacterModelMeshAsset> _parsedBindings = new();
        private long _parsedBindingBytes;
        private static int _bindingPreparationBusy;
        private const long MaximumUnusedBundleBytes = 256L * 1024 * 1024;
        private const int MaximumUnusedBundles = 24;
        private const long MaximumUnusedNativeSourceBytes = 64L * 1024 * 1024;
        private const int MaximumUnusedNativeSources = 24;
        private sealed class NativeSourceEntry
        {
            internal readonly UnityEngine.Object Source;
            internal readonly UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle Handle;
            internal readonly HashSet<UnityEngine.Object> Data;
            internal readonly Dictionary<UnityEngine.Object, long> Assets;
            internal int Owners;
            internal LinkedListNode<NativeSourceEntry> Unused;
            internal NativeSourceEntry(UnityEngine.Object source, UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle handle,
                Dictionary<UnityEngine.Object, long> assets)
            {
                Source = source; Handle = handle;
                Data = source is GameObject prefab ? CustomModels.SkinMeshSource.NativePrefabData(prefab) : [];
                Assets = Data.Count == 0 ? assets : new Dictionary<UnityEngine.Object, long>(assets);
                foreach (var data in Data) Assets[data] = CustomModels.SkinMeshSource.NativeDataMemorySize(data);
            }
        }
        private readonly Dictionary<UnityEngine.Object, NativeSourceEntry> _nativeSources = [];
        private readonly ConditionalWeakTable<UnityEngine.Object, Dictionary<UnityEngine.Object, long>> _nativeAssetSizes = new();
        private readonly Dictionary<UnityEngine.Object, string> _nativeDataFingerprints = [];
        private readonly LinkedList<NativeSourceEntry> _unusedNativeSources = new();
        private int _preparedSources, _preparedNativeSourceReferences;
        internal bool HasPreparedSources => _preparedSources != 0;
        internal bool HasLiveSourceOwners => _nativeSources.Values.Any(entry => entry.Owners != 0);
        internal bool HasPackOwners => _bundles.Values.Any(entry => entry.Owners != 0);
        internal bool IsRetiring { get; private set; }
        internal void Retire() => IsRetiring = true;
        internal sealed class PreparedSources(CharacterModelCatalog catalog) : IDisposable
        {
            internal readonly CharacterModelCatalog Catalog = catalog;
            internal readonly HashSet<string> Packs = [];
            internal readonly HashSet<UnityEngine.Object> NativeSources = [];
            internal readonly HashSet<string> Derived = new(StringComparer.Ordinal);
            internal readonly int Generation = _characterModelPreparationGeneration;
            private RulesetCharacter _actor;
            private UnityEngine.Object[] _sourceReferences;
            internal bool Completed, Failed;
            internal bool HasPacks => Packs.Count != 0;
            internal void CaptureSources(GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics, bool includePending)
            {
                _actor = graphics.RulesetCharacter;
                _sourceReferences = CharacterModelSourceReferences(factory, graphics, includePending).ToArray();
            }
            internal bool SourcesCurrent(GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics, bool includePending) =>
                factory && graphics && ReferenceEquals(_actor, graphics.RulesetCharacter) &&
                Generation == _characterModelPreparationGeneration && !Catalog.IsRetiring &&
                ReferenceEquals(Catalog, _characterModelCatalog) && _sourceReferences != null &&
                !_sourceReferences.Any(value => !ReferenceEquals(value, null) && !value) &&
                _sourceReferences.SequenceEqual(CharacterModelSourceReferences(factory, graphics, includePending));
            internal void RetainNativeSources(GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics, bool includePending = true)
            {
                var before = NativeSources.Count;
                try { Catalog.RetainNativePrefabSources(factory, graphics, NativeSources, includePending); }
                finally { Catalog._preparedNativeSourceReferences += NativeSources.Count - before; }
            }
            private bool _disposed;
            public void Dispose()
            {
                if (_disposed) return;
                CharacterModelPresentation.ReleaseSourceData(Derived);
                Catalog.ReleaseBundles(Packs);
                var before = NativeSources.Count;
                try { Catalog.ReleaseNativeSources(NativeSources); }
                finally { Catalog._preparedNativeSourceReferences -= before - NativeSources.Count; }
                if (--Catalog._preparedSources < 0) throw new InvalidOperationException("A catalog preparation has no matching source owner.");
                _disposed = true;
                ReleaseUnusedCharacterModelCatalog();
            }
        }
        internal PreparedSources PrepareSources()
        {
            if (IsRetiring) throw new InvalidOperationException("A retiring catalog cannot prepare native sources.");
            _preparedSources++;
            return new PreparedSources(this);
        }

        private readonly string _directory;
        private readonly Dictionary<string, CharacterModelBundle> _bundles;
        private readonly Dictionary<string, CharacterModelMeshAsset> _meshes;
        private readonly Dictionary<string, CharacterModelResource> _resources;
        private readonly Dictionary<string, CharacterModelResource> _rootPrefabsByAsset;
        private readonly Dictionary<string, IResourceLocation> _resourceLocations = new(StringComparer.Ordinal);
        private readonly HashSet<string> _verifiedResourceFiles = new(StringComparer.Ordinal);
        // A chooser retains bodies, materials and animation assets as well as styles.
        // Keep that working set under the byte budget without evicting at each choice.
        private const int MaximumRetainedResources = 256;
        private const long MaximumRetainedResourceBytes = 512L * 1024 * 1024;
        private sealed class RetainedResource
        {
            internal (string Source, Type Type) Key;
            internal AsyncOperationHandle Handle;
            internal Action<AsyncOperationHandle> Completed;
            internal Dictionary<UnityEngine.Object, long> Assets;
            internal LinkedListNode<RetainedResource> Node;
        }
        private readonly Dictionary<(string Source, Type Type), RetainedResource> _retainedResources = [];
        private readonly LinkedList<RetainedResource> _retainedResourceOrder = new();
        private readonly Dictionary<UnityEngine.Object, (int Owners, long Bytes)> _retainedResourceAssets = [];
        private long _retainedResourceBytes;
        private const int MaximumUnusedClothMeshes = 24;
        private const long MaximumUnusedClothMeshBytes = 256L * 1024 * 1024;
        private sealed class ClothMeshEntry(Mesh source, Mesh mesh)
        {
            internal readonly Mesh Source = source, Mesh = mesh;
            internal LinkedListNode<ClothMeshEntry> Unused;
            internal long Bytes;
        }
        private readonly Dictionary<Mesh, ClothMeshEntry> _clothMeshes = [];
        private readonly LinkedList<ClothMeshEntry> _unusedClothMeshes = new();
        private long _unusedClothMeshBytes;
        private bool _disposed;
        internal bool UsesCompleteParts { get; }

        internal bool TryAcquireClothMesh(Mesh source, out Mesh mesh)
        {
            mesh = null;
            if (_disposed || IsRetiring || !UsesCompleteParts || !source || !source.isReadable ||
                !_retainedResourceAssets.ContainsKey(source)) return false;
            TrimClothMeshes();
            var entry = _unusedClothMeshes.FirstOrDefault(candidate => ReferenceEquals(candidate.Source, source));
            if (entry != null)
            {
                _unusedClothMeshes.Remove(entry.Unused); entry.Unused = null;
                _unusedClothMeshBytes -= entry.Bytes;
                mesh = entry.Mesh;
                // Physics changes only these mutable streams. Expressions and the
                // appended identity bind pose remain owned by this runtime clone.
                BodyShapeRestCache.TryGetValue(source, out var rest);
                mesh.vertices = rest?.Vertices ?? source.vertices;
                mesh.normals = rest?.Normals ?? source.normals;
                mesh.tangents = rest?.Tangents ?? source.tangents;
                var bones = source.GetBonesPerVertex();
                if (bones.Length != 0) mesh.SetBoneWeights(bones, source.GetAllBoneWeights());
                mesh.bounds = source.bounds;
                return true;
            }
            mesh = UnityEngine.Object.Instantiate(source);
            _clothMeshes.Add(mesh, new ClothMeshEntry(source, mesh));
            CharacterModelClothMeshOwners.Add(mesh, this);
            return true;
        }
        internal void ReturnClothMesh(Mesh mesh)
        {
            if (!_clothMeshes.TryGetValue(mesh, out var entry)) return;
            if (entry.Unused != null) return;
            if (_disposed || IsRetiring || _characterModelsUnloading || !entry.Source || !mesh)
            {
                DestroyClothMesh(entry);
                return;
            }
            entry.Bytes = Math.Max(0L, UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(mesh));
            entry.Unused = _unusedClothMeshes.AddLast(entry);
            _unusedClothMeshBytes += entry.Bytes;
            TrimClothMeshes();
        }
        private void TrimClothMeshes()
        {
            foreach (var entry in _unusedClothMeshes.Where(entry => !entry.Source || !entry.Mesh).ToArray()) DestroyClothMesh(entry);
            while (_unusedClothMeshes.First is { } first &&
                   (_unusedClothMeshes.Count > MaximumUnusedClothMeshes || _unusedClothMeshBytes > MaximumUnusedClothMeshBytes))
                DestroyClothMesh(first.Value);
        }
        private void DestroyClothMesh(ClothMeshEntry entry)
        {
            if (entry.Unused != null)
            {
                _unusedClothMeshes.Remove(entry.Unused); entry.Unused = null;
                _unusedClothMeshBytes -= entry.Bytes;
            }
            _clothMeshes.Remove(entry.Mesh);
            CharacterModelClothMeshOwners.Remove(entry.Mesh);
            if (entry.Mesh) UnityEngine.Object.Destroy(entry.Mesh);
        }

        private sealed class ResourceLoadOperation<T>(CharacterModelCatalog catalog, CharacterModelResource part)
            : AsyncOperationBase<T>, IUpdateReceiver where T : UnityEngine.Object
        {
            private PreparedSources _lease;
            private AsyncOperationHandle<T> _loaded;
            private bool _watching;

            protected override void Execute()
            {
                _lease = catalog.PrepareSources();
                _watching = true;
                Addressables.ResourceManager.AddUpdateReceiver(this);
                Update(0);
            }
            public void Update(float unscaledDeltaTime)
            {
                if (!_watching) return;
                try
                {
                    if (!catalog.VerifyResourceFiles(part)) return;
                    StopWatching();
                    _loaded = catalog.LoadVerifiedResource<T>(part);
                    _loaded.Completed += Loaded;
                }
                catch (Exception exception)
                {
                    StopWatching();
                    _lease?.Dispose(); _lease = null;
                    Complete(null, false, exception.Message, false);
                }
            }
            private void Loaded(AsyncOperationHandle<T> operation)
            {
                _lease?.Dispose(); _lease = null;
                Complete(operation.Result, operation.Status == AsyncOperationStatus.Succeeded,
                    operation.OperationException?.Message, false);
            }
            private void StopWatching()
            {
                if (!_watching) return;
                _watching = false;
                Addressables.ResourceManager.RemoveUpdateReciever(this);
            }
            protected override void GetDependencies(List<AsyncOperationHandle> dependencies)
            {
                if (_loaded.IsValid()) dependencies.Add(_loaded);
            }
            protected override void Destroy()
            {
                StopWatching();
                _lease?.Dispose(); _lease = null;
                if (!_loaded.IsValid()) return;
                _loaded.Completed -= Loaded;
                Addressables.Release(_loaded); _loaded = default;
            }
        }

        internal bool TryGetResource(object key, out CharacterModelResource part)
        {
            const string prefix = "UB/CharacterResources/";
            part = null;
            if (key is not string text) return false;
            if (text.StartsWith(prefix, StringComparison.Ordinal)) text = text.Substring(prefix.Length);
            return _resources.TryGetValue(text, out part);
        }

        internal bool TryGetRootPrefab(object key, out CharacterModelResource prefab)
        {
            prefab = null;
            if (key is AssetReference reference)
            {
                if (!reference.RuntimeKeyIsValid()) return false;
                key = reference.RuntimeKey;
            }
            if (TryGetResource(key, out var direct) && direct.AssetType == typeof(GameObject))
            {
                prefab = direct;
                return true;
            }
            if (key == null) return false;
            foreach (var locator in Addressables.ResourceLocators)
            {
                if (ReferenceEquals(locator, this) ||
                    !locator.Locate(key, typeof(GameObject), out var locations)) continue;
                foreach (var location in locations)
                {
                    if ((!TryGetResource(location.PrimaryKey, out var candidate) || candidate.AssetType != typeof(GameObject)) &&
                        !_rootPrefabsByAsset.TryGetValue(location.InternalId, out candidate)) continue;
                    if (prefab != null && !ReferenceEquals(prefab, candidate)) return false;
                    prefab = candidate;
                }
            }
            return prefab != null;
        }

        internal bool VerifyRootPrefab(CharacterModelResource prefab) => VerifyResourceFiles(prefab);
        internal AsyncOperationHandle<T> LoadResourceAsync<T>(CharacterModelResource part) where T : UnityEngine.Object => VerifyResourceFiles(part)
            ? LoadVerifiedResource<T>(part)
            : Addressables.ResourceManager.StartOperation(new ResourceLoadOperation<T>(this, part), default);
        private AsyncOperationHandle<T> LoadVerifiedResource<T>(CharacterModelResource part) where T : UnityEngine.Object
        {
            if (IsRetiring) return Addressables.LoadAssetAsync<T>(part.Key);
            var key = (part.Source, typeof(T));
            if (_retainedResources.TryGetValue(key, out var retained))
            {
                if (retained.Handle.IsValid())
                {
                    _retainedResourceOrder.Remove(retained.Node);
                    _retainedResourceOrder.AddLast(retained.Node);
                    Addressables.ResourceManager.Acquire(retained.Handle);
                    return retained.Handle.Convert<T>();
                }
                ReleaseRetainedResource(retained);
            }
            var loaded = Addressables.LoadAssetAsync<T>(part.Key);
            retained = new RetainedResource { Key = key, Handle = loaded };
            retained.Node = _retainedResourceOrder.AddLast(retained);
            _retainedResources.Add(key, retained);
            // The cache owns the original reference; the factory owns its acquired reference.
            Addressables.ResourceManager.Acquire(retained.Handle);
            retained.Completed = operation =>
            {
                if (!_retainedResources.TryGetValue(key, out var current) || !ReferenceEquals(current, retained)) return;
                if (operation.Status != AsyncOperationStatus.Succeeded || operation.Result is not UnityEngine.Object source || !source)
                {
                    ReleaseRetainedResource(retained);
                    return;
                }
                retained.Assets = NativeAssetSizes(source);
                foreach (var asset in retained.Assets)
                {
                    if (_retainedResourceAssets.TryGetValue(asset.Key, out var shared))
                    {
                        var bytes = Math.Max(shared.Bytes, asset.Value);
                        _retainedResourceBytes += bytes - shared.Bytes;
                        _retainedResourceAssets[asset.Key] = (shared.Owners + 1, bytes);
                    }
                    else
                    {
                        _retainedResourceAssets.Add(asset.Key, (1, asset.Value));
                        _retainedResourceBytes += asset.Value;
                    }
                }
                TrimRetainedResources();
            };
            retained.Handle.Completed += retained.Completed;
            TrimRetainedResources();
            return loaded;
        }
        private void TrimRetainedResources()
        {
            // Count shared meshes/textures once as their cache owners enter and leave.
            // Rebuilding the entire asset union for every load made chooser work grow
            // with all previously visited styles, even when nothing was evicted.
            while (_retainedResourceOrder.First is { } first &&
                   (_retainedResources.Count > MaximumRetainedResources || _retainedResourceBytes > MaximumRetainedResourceBytes))
            {
                ReleaseRetainedResource(first.Value);
            }
        }
        private void ReleaseRetainedResource(RetainedResource retained)
        {
            _retainedResources.Remove(retained.Key);
            _retainedResourceOrder.Remove(retained.Node);
            if (retained.Assets != null)
                foreach (var asset in retained.Assets.Keys)
                {
                    var shared = _retainedResourceAssets[asset];
                    if (shared.Owners > 1) _retainedResourceAssets[asset] = (shared.Owners - 1, shared.Bytes);
                    else
                    {
                        _retainedResourceAssets.Remove(asset);
                        _retainedResourceBytes -= shared.Bytes;
                    }
                }
            if (retained.Handle.IsValid())
            {
                if (retained.Completed != null) retained.Handle.Completed -= retained.Completed;
                Addressables.Release(retained.Handle);
            }
            retained.Assets = null;
        }
        private bool VerifyResourceFiles(CharacterModelResource part)
        {
            var ready = true;
            foreach (var dependency in part.Bundles)
            {
                if (_verifiedResourceFiles.Contains(dependency.File)) continue;
                var entry = _bundles[dependency.File];
                var verification = entry.Verification;
                if (verification == null || verification.Cancelled)
                {
                    verification?.Dispose();
                    entry.Verification = verification = new BundleVerification(System.IO.Path.Combine(_directory, entry.file), entry.sha256);
                }
                if (!verification.Completed) { ready = false; continue; }
                verification.RequireReady();
                _verifiedResourceFiles.Add(dependency.File);
            }
            return ready;
        }
        public string LocatorId => "UB.CharacterModelResources";
        public IEnumerable<object> Keys => _resources.Values.Select(part => (object)part.Key);
        private readonly bool _hasJointAttachments;
        private readonly Dictionary<string, CharacterModelMaterialAsset> _materials;
        private readonly Dictionary<string, CharacterModelMaterialProfile> _renderMaterials = new(StringComparer.Ordinal);
        private readonly Dictionary<(string Shader, string Property, string Fingerprint, string Body), CharacterModelProperty> _textureRemaps = [];
        private readonly Dictionary<string, CharacterModelProperty[]> _textureProperties = new(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, CharacterModelProperty[]>> _nativeTextureProperties;
        private readonly HashSet<string> _bodyTextureFingerprints;
        internal bool HasBodyTextureConditions => _bodyTextureFingerprints.Count != 0;
        internal bool IsBodyTextureFingerprint(string fingerprint) => _bodyTextureFingerprints.Contains(fingerprint);
        private readonly LinkedList<CharacterModelBundle> _unusedBundles = new();
        private long _unusedBundleBytes;
        private CharacterModelCatalog(string directory, CharacterModelManifest manifest)
        {
            _directory = directory;
            UsesCompleteParts = manifest.schemaVersion == 3;
            _resources = (manifest.resources ?? []).ToDictionary(part => part.Source, StringComparer.Ordinal);
            _rootPrefabsByAsset = _resources.Values.Where(part => part.AssetType == typeof(GameObject))
                .GroupBy(part => part.Asset, StringComparer.Ordinal).Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
            _bodyTextureFingerprints = (manifest.textureRemaps ?? []).Concat(manifest.materials.SelectMany(material => material.properties))
                .Select(property => property.sourceBodyTextureFingerprint).Where(value => value != null).ToHashSet(StringComparer.Ordinal);
            _nativeTextureProperties = (manifest.textureRemaps ?? []).Select(property => (property.sourceShader, Property: property))
                .Concat(manifest.materials.SelectMany(material => material.properties
                    .Where(property => property.kind == "texture-remap").Select(property => (material.sourceShader, Property: property))))
                .GroupBy(row => row.sourceShader, StringComparer.Ordinal).ToDictionary(group => group.Key,
                    group => group.GroupBy(row => row.Property.name, StringComparer.Ordinal)
                        .ToDictionary(properties => properties.Key, properties => properties.Select(row => row.Property).ToArray(), StringComparer.Ordinal),
                    StringComparer.Ordinal);
            _bundles = manifest.bundles.ToDictionary(value => value.file, StringComparer.Ordinal);
            _meshes = manifest.meshes.ToDictionary(value => value.sourceFingerprint, StringComparer.Ordinal);
            _hasJointAttachments = manifest.meshes.Any(mesh => (mesh.jointAttachments ?? []).Any(joint => joint.InvalidReason == null));
            _materials = manifest.materials.ToDictionary(value => MaterialKey(value.sourceFingerprint, value.materialSlot, value.sourceShader), StringComparer.Ordinal);
            foreach (var entry in _bundles.Values)
            {
                entry.Meshes = [];
                entry.Textures = [];
                entry.Profiles = [];
                entry.Joints = [];
            }
            foreach (var material in manifest.renderMaterials ?? [])
            {
                var profile = new CharacterModelMaterialProfile
                {
                    bundleFile = material.Value.bundleFile, materialAsset = material.Value.materialAsset, shader = material.Value.shader
                };
                _renderMaterials.Add(material.Key, profile);
                _bundles[profile.bundleFile].Profiles.Add(profile);
            }
            var layouts = manifest.materials.Where(value => value.authoredProfile != null)
                .ToLookup(value => value.sourceFingerprint, value => value.authoredProfile.layout, StringComparer.Ordinal);
            foreach (var mesh in manifest.meshes)
            {
                mesh.Layouts = layouts[mesh.sourceFingerprint].ToArray();
                mesh.VerifiedContent = default;
                if (mesh.mode == "authored") _bundles[mesh.bundleFile].Meshes.Add(mesh);
                foreach (var joint in mesh.jointAttachments ?? [])
                    if (joint.InvalidReason == null && _bundles.TryGetValue(joint.bundleFile, out var owner)) owner.Joints.Add(joint);
            }
            foreach (var material in manifest.materials)
            {
                foreach (var property in material.properties)
                    if (property.kind is "texture" or "texture-remap")
                        _bundles[property.bundleFile ?? material.AssetBundleFile].Textures.Add(property);
                if (material.authoredProfile is { } profile) _bundles[profile.bundleFile].Profiles.Add(profile);
            }
            foreach (var property in manifest.textureRemaps ?? [])
            {
                _textureRemaps.Add((property.sourceShader, property.name, property.sourceTextureFingerprint, property.sourceBodyTextureFingerprint), property);
                _bundles[property.bundleFile].Textures.Add(property);
            }
            foreach (var group in (manifest.textureRemaps ?? []).GroupBy(property => property.sourceShader, StringComparer.Ordinal))
                _textureProperties.Add(group.Key, group.GroupBy(property => property.name, StringComparer.Ordinal)
                    .OrderBy(properties => properties.Key, StringComparer.Ordinal).Select(properties => new CharacterModelProperty
                    { name = properties.Key, kind = "texture-index", SourceCandidates = properties.ToArray() }).ToArray());
            foreach (var key in _materials.Keys.ToArray())
            {
                var entry = _materials[key];
                if (entry.authoredProfile == null && _textureProperties.TryGetValue(entry.sourceShader, out var selectors))
                    _materials[key] = WithSharedTextures(entry, selectors);
            }
            if (UsesCompleteParts) Addressables.AddResourceLocator(this);
        }
        private static bool IsHash(string value) => value != null && value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
        private static bool SourceDimensionsValid(CharacterModelProperty property) =>
            property.sourceWidth.HasValue == property.sourceHeight.HasValue &&
            (!property.sourceWidth.HasValue || property.kind == "texture-remap" && property.sourceWidth.Value > 0 && property.sourceHeight.Value > 0);
        private static bool IsBundleFile(string value) => !string.IsNullOrWhiteSpace(value) &&
            value.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) < 0 && System.IO.Path.GetFileName(value) == value && value is not ("." or "..");
        private static string MaterialKey(string fingerprint, int slot, string shader) => fingerprint + "|" + slot + "|" + shader;
        public bool Locate(object key, Type type, out IList<IResourceLocation> locations)
        {
            locations = null;
            if (!UsesCompleteParts || key is not string text ||
                !text.StartsWith("UB/CharacterResources/", StringComparison.Ordinal) ||
                !_resources.TryGetValue(text.Substring("UB/CharacterResources/".Length), out var part)) return false;
            if (type != null && !type.IsAssignableFrom(part.AssetType)) return false;
            if (!_resourceLocations.TryGetValue(text, out var selected))
            {
                IResourceLocation original = null;
                foreach (var locator in Addressables.ResourceLocators)
                {
                    if (ReferenceEquals(locator, this) || !locator.Locate(part.Source, part.AssetType, out var found)) continue;
                    original = found.FirstOrDefault();
                    if (original != null) break;
                }
                if (original == null || !original.HasDependencies)
                    throw new InvalidOperationException("The character part source address is unavailable: " + part.Source);
                var template = original.Dependencies.FirstOrDefault(dependency => dependency.Data is AssetBundleRequestOptions);
                if (template == null) throw new InvalidOperationException("The character part source has no bundle provider.");
                // A finished part owns its full dependency closure. The native
                // catalog supplies provider metadata, without loading its assets.
                var dependencies = part.Bundles.Select(bundle => ResourceBundleLocation(template, bundle)).ToArray();
                selected = new ResourceLocationBase(part.Key, part.Asset, original.ProviderId, part.AssetType, dependencies) { Data = original.Data };
                _resourceLocations.Add(text, selected);
            }
            locations = new[] { selected };
            return true;
        }
        private IResourceLocation ResourceBundleLocation(IResourceLocation template, CharacterModelResourceBundle bundle)
        {
            var options = (AssetBundleRequestOptions)typeof(object).GetMethod("MemberwiseClone",
                BindingFlags.Instance | BindingFlags.NonPublic).Invoke(template.Data, null);
            var entry = _bundles[bundle.File];
            var path = System.IO.Path.Combine(_directory, entry.file);
            options.BundleName = bundle.Name;
            options.Crc = 0;
            options.Hash = entry.sha256.Substring(0, 32);
            options.BundleSize = new System.IO.FileInfo(path).Length;
            return new ResourceLocationBase("UB.CharacterBundle/" + entry.file, path, template.ProviderId, template.ResourceType) { Data = options };
        }
        internal IEnumerator PrepareCompleteParts(GraphicsCharacterFactoryManager factory, Func<bool> current)
        {
            var sources = new[] { factory.shapePartsToLoad, factory.armorPartsToLoad };
            var required = sources.SelectMany(parts => parts).Select(key => TryGetResource(key, out var part) ? part : null)
                .Where(part => part != null).Distinct().ToArray();
            foreach (var part in required)
            {
                while (current() && !VerifyResourceFiles(part))
                {
                    yield return null;
                }
                if (!current()) yield break;
            }
            if (!current()) yield break;
            foreach (var parts in sources)
                for (var index = 0; index < parts.Length; index++)
                    if (TryGetResource(parts[index], out var part)) parts[index] = part.Key;
        }
        internal void BindPartParameters(GraphicsCharacter graphics, string key, GameObject instance,
            GraphicsCharacterDefinitions.BodyPart bodyPart, bool shape)
        {
            const string prefix = "UB/CharacterResources/";
            if (!UsesCompleteParts || key == null || !key.StartsWith(prefix, StringComparison.Ordinal) ||
                !_resources.TryGetValue(key.Substring(prefix.Length), out var part)) return;
            var parameters = new List<(Renderer Renderer, int Slot, HashSet<Material> Owners)>();
            foreach (var parameter in part.Parameters)
            {
                var target = parameter.Renderer.Length == 0 ? instance.transform : instance.transform.Find(parameter.Renderer);
                var renderer = target ? target.GetComponent<Renderer>() : null;
                var materials = renderer ? renderer.sharedMaterials : [];
                if (!renderer || parameter.Slot >= materials.Length || !materials[parameter.Slot])
                    throw new InvalidOperationException("A completed character part parameter has no material slot: " + part.Source);
                var owners = parameter.Set switch
                {
                    "Skin" => graphics.SkinMaterials, "Face" => graphics.FaceMaterials, "Eyes" => graphics.EyeMaterials,
                    "Groom" when shape && bodyPart == GraphicsCharacterDefinitions.BodyPart.Hair => graphics.HairMaterials,
                    "Groom" when shape && bodyPart == GraphicsCharacterDefinitions.BodyPart.Beard => graphics.BeardMaterials,
                    "Groom" => null,
                    "Armor" => graphics.ArmorMaterials,
                    _ => throw new InvalidOperationException("Unknown character part parameter set.")
                };
                parameters.Add((renderer, parameter.Slot, owners));
            }
            var face = shape && bodyPart == GraphicsCharacterDefinitions.BodyPart.Head;
            var skinScale = face ? part.BodySkinColorScale : null;
            var slots = shape ? graphics.ShapeMaterialsPerBodySlot : graphics.ArmorMaterialsPerBodySlot;
            var index = (int)bodyPart;
            var nativeMaterials = slots != null && index < slots.Length ? slots[index] ?? [] : [];
            if (parameters.Count == 0 && skinScale == null && !nativeMaterials.Any(graphics.SkinMaterials.Contains)) return;
            var lease = graphics.GetComponent<CharacterModelResourceLease>() ??
                graphics.gameObject.AddComponent<CharacterModelResourceLease>();
            lease.Bind(graphics, this);
            if (parameters.Count != 0)
            {
                lease.BindMaterials(instance, bodyPart, shape, parameters);
                foreach (var (renderer, slot, owners) in parameters)
                    if (ReferenceEquals(owners, graphics.SkinMaterials))
                        lease.BindSkinNormalStrength(renderer.sharedMaterials[slot], face);
            }
            foreach (var material in nativeMaterials) lease.BindSkinNormalStrength(material, face);
            if (skinScale is { } scale) lease.BindBodySkinTint(instance, scale);
        }
        internal static CharacterModelBlueprint ReadBlueprint(string directory, CharacterModelBlueprint previous)
        {
            var files = UpdateContext.PrepareCharacterModelFiles(directory, _characterModelReadCancellation);
            directory = files.Directory;
            var template = files.Catalog;
            var digest = files.CatalogSha;
            byte[] bytes = null;
            if (template == null)
            {
                var path = System.IO.Path.Combine(directory, "CharacterModels.manifest.json");
                if (!System.IO.File.Exists(path))
                    throw new System.IO.FileNotFoundException("The custom character model catalog is missing.", path);
                bytes = System.IO.File.ReadAllBytes(path);
                digest = UpdateContext.CharacterModelDocumentSha(bytes);
            }
            if (previous?.Digest == digest && previous.Directory == directory) return previous;
            template ??= UpdateContext.ReadCharacterModelDocument(bytes);
            ValidateDeclarationSchema(template);
            if ((int)template["schemaVersion"] != 3) return new CharacterModelBlueprint(digest, template, null, directory);
            var resources = CreateManifest(template);
            Validate(resources);
            return new CharacterModelBlueprint(digest, null, resources, directory);
        }
        internal static CharacterModelCatalog FromBlueprint(string directory, CharacterModelBlueprint blueprint)
        {
            CharacterModelManifest manifest;
            if (blueprint.Resources is { } resources)
            {
                // Resource declarations are immutable; live bundle state belongs to each catalog.
                manifest = new CharacterModelManifest
                {
                    schemaVersion = resources.schemaVersion, recipeVersion = resources.recipeVersion,
                    bundles = resources.bundles.Select(bundle => new CharacterModelBundle
                        { file = bundle.file, sha256 = bundle.sha256 }).ToArray(),
                    resources = resources.resources, renderMaterials = resources.renderMaterials,
                    meshes = [], materials = [], textureRemaps = []
                };
            }
            else
            {
                manifest = CreateManifest(blueprint.Template);
                Validate(manifest);
            }
            return new CharacterModelCatalog(blueprint.Directory, manifest);
        }
        private static void ValidateDeclarationSchema(JObject data)
        {
            if (data.Properties().Any(property => property.Name is not ("schemaVersion" or "recipeVersion" or "bundles" or "meshes" or "materials" or "textureRemaps" or "resources" or "renderMaterials")) ||
                !JsonField(data, "schemaVersion", JTokenType.Integer) || !JsonField(data, "recipeVersion", JTokenType.String) ||
                data["bundles"] is not JArray bundles || data["meshes"] is not JArray meshes || data["materials"] is not JArray materials)
                throw new System.IO.InvalidDataException("Invalid custom character model catalog JSON schema.");
            var version = (int)data["schemaVersion"];
            if (version is not (1 or 2 or 3) || version == 1 && data.Property("textureRemaps") != null ||
                version >= 2 && data["textureRemaps"] is not JArray || version < 3 && data.Property("resources") != null ||
                version == 3 && (data["resources"] is not JArray { Count: > 0 } || meshes.Count != 0 || materials.Count != 0 || ((JArray)data["textureRemaps"]).Count != 0))
                throw new System.IO.InvalidDataException("Invalid custom character model shared texture catalog version.");
            if (data.TryGetValue("renderMaterials", out var renderMaterials) &&
                (version != 3 || renderMaterials is not JObject rendering || rendering.Properties().Any(entry =>
                    string.IsNullOrWhiteSpace(entry.Name) || entry.Value is not JObject profile ||
                    profile.Count != 3 || !JsonField(profile, "bundleFile", JTokenType.String) ||
                    !JsonField(profile, "materialAsset", JTokenType.String) || !JsonField(profile, "shader", JTokenType.String))))
                throw new System.IO.InvalidDataException("Invalid custom character rendering material schema.");
            foreach (var token in bundles)
                if (token is not JObject bundle || bundle.Properties().Any(property => property.Name is not ("file" or "sha256")) ||
                    !JsonField(bundle, "file", JTokenType.String) || !JsonField(bundle, "sha256", JTokenType.String))
                    throw new System.IO.InvalidDataException("Invalid custom character model pack JSON schema.");
            foreach (var token in meshes)
                if (token is not JObject mesh || mesh.Properties().Any(property => property.Name is not ("sourceFingerprint" or "mode" or "authoredMeshAsset" or "authoredFingerprint" or "bundleFile" or "bindingFile" or "bindingSha256" or "jointAttachments")) ||
                    !JsonField(mesh, "sourceFingerprint", JTokenType.String) || !JsonField(mesh, "mode", JTokenType.String) ||
                    !JsonField(mesh, "authoredMeshAsset", JTokenType.String, false) || !JsonField(mesh, "authoredFingerprint", JTokenType.String, false) ||
                    !JsonField(mesh, "bundleFile", JTokenType.String, false) ||
                    !JsonField(mesh, "bindingFile", JTokenType.String, false) || !JsonField(mesh, "bindingSha256", JTokenType.String, false))
                    throw new System.IO.InvalidDataException("Invalid custom character model mesh JSON schema.");
            foreach (var token in materials)
            {
                if (token is not JObject material || material.Properties().Any(property => property.Name is not ("sourceFingerprint" or "sourceShader" or "bundleFile" or "materialSlot" or "properties" or "authoredProfile")) ||
                    !JsonField(material, "sourceFingerprint", JTokenType.String) || !JsonField(material, "sourceShader", JTokenType.String) ||
                    !JsonField(material, "bundleFile", JTokenType.String, false) || !JsonField(material, "materialSlot", JTokenType.Integer) ||
                    material["properties"] is not JArray properties)
                    throw new System.IO.InvalidDataException("Invalid custom character model material JSON schema.");
                if (material["authoredProfile"] is { Type: not JTokenType.Null } profileToken &&
                    (profileToken is not JObject profile || profile.Properties().Any(field => field.Name is not ("bundleFile" or "materialAsset" or "shader" or "layout")) ||
                     !JsonField(profile, "bundleFile", JTokenType.String) || !JsonField(profile, "materialAsset", JTokenType.String) ||
                     !JsonField(profile, "shader", JTokenType.String) || profile["layout"] is not JObject layout ||
                     layout.Properties().Any(field => field.Name is not ("sourceUv" or "groomUv" or "preservedUv" or "groomCodec")) ||
                     !JsonField(layout, "sourceUv", JTokenType.Integer) || !JsonField(layout, "groomUv", JTokenType.Integer) ||
                     layout.Property("groomCodec") != null && !JsonField(layout, "groomCodec", JTokenType.String) ||
                     layout["preservedUv"] is not JArray preserved ||
                     preserved.Any(channel => channel.Type != JTokenType.Integer)))
                    throw new System.IO.InvalidDataException("Invalid authored material profile JSON schema.");
                foreach (var value in properties)
                    if (value is not JObject property || property.Properties().Any(field => field.Name is not ("name" or "kind" or "textureAsset" or "sourceTextureFingerprint" or "sourceBodyTextureFingerprint" or "sourceWidth" or "sourceHeight" or "bundleFile" or "value")) ||
                        !JsonField(property, "name", JTokenType.String) || !JsonField(property, "kind", JTokenType.String) ||
                        !JsonField(property, "textureAsset", JTokenType.String, false) || !JsonField(property, "sourceTextureFingerprint", JTokenType.String, false) ||
                        !JsonField(property, "sourceBodyTextureFingerprint", JTokenType.String, false) ||
                        !JsonField(property, "sourceWidth", JTokenType.Integer, false) || !JsonField(property, "sourceHeight", JTokenType.Integer, false) ||
                        !JsonField(property, "bundleFile", JTokenType.String, false) ||
                        !JsonField(property, "value", JTokenType.Float, (string)property["kind"] == "float"))
                        throw new System.IO.InvalidDataException("Invalid custom character model property JSON schema.");
            }
            foreach (var token in data["textureRemaps"] as JArray ?? [])
                if (token is not JObject property || property.Properties().Any(field => field.Name is not
                        ("sourceShader" or "name" or "kind" or "sourceTextureFingerprint" or "sourceBodyTextureFingerprint" or "sourceWidth" or "sourceHeight" or "bundleFile" or "textureAsset")) ||
                    !JsonField(property, "sourceShader", JTokenType.String) || !JsonField(property, "name", JTokenType.String) ||
                    !JsonField(property, "kind", JTokenType.String) || !JsonField(property, "sourceTextureFingerprint", JTokenType.String) ||
                    !JsonField(property, "sourceBodyTextureFingerprint", JTokenType.String, false) ||
                    !JsonField(property, "sourceWidth", JTokenType.Integer, false) || !JsonField(property, "sourceHeight", JTokenType.Integer, false) ||
                    !JsonField(property, "bundleFile", JTokenType.String) || !JsonField(property, "textureAsset", JTokenType.String))
                    throw new System.IO.InvalidDataException("Invalid shared custom character model texture JSON schema.");
            foreach (var token in data["resources"] as JArray ?? [])
            {
                if (token is not JObject part || part.Properties().Any(field => field.Name is not
                        ("source" or "asset" or "type" or "bundles" or "parameters" or "bodySkinColorScale")) ||
                    !JsonField(part, "source", JTokenType.String) || !JsonField(part, "asset", JTokenType.String) || !JsonField(part, "type", JTokenType.String) ||
                    part["bundles"] is not JArray partBundles || part["parameters"] is not JArray parameters)
                    throw new System.IO.InvalidDataException("Invalid completed character part schema.");
                foreach (var value in partBundles)
                    if (value is not JObject bundle || bundle.Properties().Any(field => field.Name is not ("file" or "name")) ||
                        !JsonField(bundle, "file", JTokenType.String) || !JsonField(bundle, "name", JTokenType.String))
                        throw new System.IO.InvalidDataException("Invalid completed character part dependency.");
                foreach (var value in parameters)
                    if (value is not JObject parameter || parameter.Properties().Any(field => field.Name is not ("renderer" or "slot" or "set")) ||
                        !JsonField(parameter, "renderer", JTokenType.String) || !JsonField(parameter, "slot", JTokenType.Integer) ||
                        !JsonField(parameter, "set", JTokenType.String))
                        throw new System.IO.InvalidDataException("Invalid completed character part parameter binding.");
            }
        }

        private static CharacterModelManifest CreateManifest(JObject data)
        {
            var version = (int)data["schemaVersion"];
            var bundles = (JArray)data["bundles"];
            var meshes = (JArray)data["meshes"];
            var materials = (JArray)data["materials"];
            // All token types and member names were checked above. Construct the declaration
            // graph directly so first actor loading does not build Json.NET reflection contracts
            // for thousands of repeated material properties on the Unity thread.
            return new CharacterModelManifest
            {
                schemaVersion = version,
                recipeVersion = (string)data["recipeVersion"],
                bundles = bundles.Cast<JObject>().Select(bundle => new CharacterModelBundle
                {
                    file = (string)bundle["file"], sha256 = (string)bundle["sha256"]
                }).ToArray(),
                meshes = meshes.Cast<JObject>().Select(mesh => new CharacterModelMeshAsset
                {
                    sourceFingerprint = (string)mesh["sourceFingerprint"], mode = (string)mesh["mode"],
                    authoredMeshAsset = (string)mesh["authoredMeshAsset"], authoredFingerprint = (string)mesh["authoredFingerprint"],
                    bundleFile = (string)mesh["bundleFile"], bindingFile = (string)mesh["bindingFile"],
                    bindingSha256 = (string)mesh["bindingSha256"],
                    jointAttachments = mesh["jointAttachments"] == null ? null : mesh["jointAttachments"] is JArray joints
                        ? joints.Select(ReadJoint).ToArray() : [new CharacterModelJointAsset { InvalidReason = "Joint attachments must be an array." }]
                }).ToArray(),
                materials = materials.Cast<JObject>().Select(material => new CharacterModelMaterialAsset
                {
                    sourceFingerprint = (string)material["sourceFingerprint"], sourceShader = (string)material["sourceShader"],
                    bundleFile = (string)material["bundleFile"], materialSlot = ReadInteger(material["materialSlot"]),
                    properties = ((JArray)material["properties"]).Cast<JObject>().Select(ReadProperty).ToArray(),
                    authoredProfile = material["authoredProfile"] is JObject profile ? new CharacterModelMaterialProfile
                    {
                        bundleFile = (string)profile["bundleFile"], materialAsset = (string)profile["materialAsset"],
                        shader = (string)profile["shader"], layout = new CharacterModelSurfaceLayout
                        {
                            sourceUv = ReadInteger(profile["layout"]["sourceUv"]), groomUv = ReadInteger(profile["layout"]["groomUv"]),
                            preservedUv = ((JArray)profile["layout"]["preservedUv"]).Select(channel => ReadInteger(channel)).ToArray(),
                            groomCodec = (string)profile["layout"]["groomCodec"] ?? CharacterModelSurfaceLayout.DefaultGroomCodec
                        }
                    } : null
                }).ToArray(),
                textureRemaps = (data["textureRemaps"] as JArray)?.Cast<JObject>().Select(ReadProperty).ToArray(),
                renderMaterials = (data["renderMaterials"] as JObject)?.Properties().ToDictionary(entry => entry.Name,
                    entry => new CharacterModelMaterialProfile
                    {
                        bundleFile = (string)entry.Value["bundleFile"], materialAsset = (string)entry.Value["materialAsset"],
                        shader = (string)entry.Value["shader"]
                    }, StringComparer.Ordinal),
                resources = (data["resources"] as JArray)?.Cast<JObject>().Select(part => new CharacterModelResource(
                    (string)part["source"], (string)part["asset"], (string)part["type"],
                    ((JArray)part["bundles"]).Cast<JObject>().Select(bundle => new CharacterModelResourceBundle(
                        (string)bundle["file"], (string)bundle["name"])).ToArray(),
                    ((JArray)part["parameters"]).Cast<JObject>().Select(parameter => new CharacterModelPartParameter(
                        (string)parameter["renderer"], ReadInteger(parameter["slot"]), (string)parameter["set"])).ToArray(),
                    ReadBodySkinColorScale(part["bodySkinColorScale"]))).ToArray()
            };
        }
        private static Color? ReadBodySkinColorScale(JToken token)
        {
            if (token == null) return null;
            if (token is not JArray { Count: 3 } channels || channels.Any(channel => channel.Type is not (JTokenType.Integer or JTokenType.Float)))
                throw new System.IO.InvalidDataException("A body skin color scale needs three RGB factors.");
            var values = channels.Values<float>().ToArray();
            if (values.Any(value => value <= 0 || float.IsNaN(value) || float.IsInfinity(value)))
                throw new System.IO.InvalidDataException("A body skin color scale contains an invalid RGB factor.");
            return new Color(values[0], values[1], values[2], 1f);
        }
        private static CharacterModelProperty ReadProperty(JObject property) => new()
        {
            name = (string)property["name"], kind = (string)property["kind"],
            textureAsset = (string)property["textureAsset"], sourceTextureFingerprint = (string)property["sourceTextureFingerprint"],
            sourceShader = (string)property["sourceShader"], bundleFile = (string)property["bundleFile"],
            sourceBodyTextureFingerprint = (string)property["sourceBodyTextureFingerprint"],
            sourceWidth = property["sourceWidth"] is { Type: JTokenType.Integer } width ? ReadInteger(width) : null,
            sourceHeight = property["sourceHeight"] is { Type: JTokenType.Integer } height ? ReadInteger(height) : null,
            value = property["value"] is { Type: JTokenType.Null } value
                ? throw new JsonSerializationException($"A custom character model numeric value is null at {value.Path}.")
                : (float?)property["value"] ?? 0f
        };
        private static int ReadInteger(JToken value)
        {
            try { return (int)value; }
            catch (OverflowException exception)
            {
                throw new JsonReaderException($"A custom character model integer is out of range at {value.Path}.", exception);
            }
        }
        private static bool JsonField(JObject data, string name, JTokenType type, bool required = true) =>
            data.TryGetValue(name, StringComparison.Ordinal, out var token)
                ? token.Type == type || type == JTokenType.Float && token.Type == JTokenType.Integer || !required && token.Type == JTokenType.Null
                : !required;
        internal IEnumerable<Texture> NativeTextureSources(Material material)
        {
            if (!material || !material.shader || !_nativeTextureProperties.TryGetValue(material.shader.name, out var properties))
                yield break;
            foreach (var property in properties)
            {
                if (!material.HasProperty(property.Key)) continue;
                var texture = material.GetTexture(property.Key);
                if (texture && texture.dimension == UnityEngine.Rendering.TextureDimension.Tex2D &&
                    property.Value.Any(candidate => candidate.MatchesSourceDimensions(texture.width, texture.height)))
                    yield return texture;
            }
        }
        private static void Validate(CharacterModelManifest manifest)
        {
            if (manifest == null || manifest.schemaVersion is not (1 or 2 or 3) || manifest.schemaVersion == 1 && manifest.textureRemaps != null ||
                manifest.schemaVersion >= 2 && manifest.textureRemaps == null || string.IsNullOrWhiteSpace(manifest.recipeVersion) ||
                manifest.bundles == null || manifest.meshes == null || manifest.schemaVersion < 3 && manifest.meshes.Length == 0 || manifest.materials == null ||
                manifest.bundles.Any(value => value == null || !IsBundleFile(value.file) || !IsHash(value.sha256)) ||
                manifest.bundles.Select(value => value.file).Distinct(StringComparer.OrdinalIgnoreCase).Count() != manifest.bundles.Length)
                throw new InvalidOperationException("The custom character model catalog is incomplete or has duplicate packs.");
            var bundles = new HashSet<string>(manifest.bundles.Select(value => value.file), StringComparer.Ordinal);
            if (manifest.renderMaterials?.Values.Any(profile => !bundles.Contains(profile.bundleFile) ||
                    string.IsNullOrWhiteSpace(profile.materialAsset) || string.IsNullOrWhiteSpace(profile.shader)) == true)
                throw new InvalidOperationException("A custom character rendering material is incomplete or has no bundle.");
            var parts = manifest.resources ?? [];
            if (manifest.schemaVersion == 3 && (parts.Length == 0 || manifest.meshes.Length != 0 || manifest.materials.Length != 0 || manifest.textureRemaps.Length != 0) ||
                manifest.schemaVersion < 3 && parts.Length != 0 ||
                parts.Any(part => part.AssetType == null || string.IsNullOrWhiteSpace(part.Source) || part.Source.StartsWith("UB/", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(part.Asset) ||
                    part.AssetType != typeof(GameObject) && (part.Parameters.Length != 0 || part.BodySkinColorScale.HasValue) ||
                    part.Bundles.Length == 0 || part.Bundles.Any(bundle => !bundles.Contains(bundle.File) || string.IsNullOrWhiteSpace(bundle.Name)) ||
                    part.Bundles.Select(bundle => bundle.File).Distinct(StringComparer.Ordinal).Count() != part.Bundles.Length ||
                    part.Parameters.Any(parameter => parameter.Slot < 0 || parameter.Renderer == null || parameter.Renderer.StartsWith("/", StringComparison.Ordinal) ||
                        parameter.Renderer.Split('/').Any(segment => segment is "." or "..") || parameter.Set is not ("Skin" or "Face" or "Eyes" or "Groom" or "Armor"))) ||
                parts.Select(part => part.Source).Distinct(StringComparer.Ordinal).Count() != parts.Length)
                throw new InvalidOperationException("The completed character part catalog has invalid source or parameter bindings.");
            var partBundles = parts.SelectMany(part => part.Bundles).ToArray();
            if (partBundles.GroupBy(bundle => bundle.File, StringComparer.Ordinal)
                    .Any(group => group.Select(bundle => bundle.Name).Distinct(StringComparer.Ordinal).Count() != 1) ||
                partBundles.GroupBy(bundle => bundle.Name, StringComparer.Ordinal)
                    .Any(group => group.Select(bundle => bundle.File).Distinct(StringComparer.Ordinal).Count() != 1))
                throw new InvalidOperationException("A completed character bundle has conflicting file or provider identities.");
            if (manifest.schemaVersion == 3) return;
            var sourceFingerprints = new HashSet<string>(StringComparer.Ordinal);
            if (manifest.meshes.Any(value => value == null || !IsHash(value.sourceFingerprint) || value.mode is not ("native" or "authored") ||
                    value.mode == "native" && (!string.IsNullOrEmpty(value.authoredMeshAsset) || !string.IsNullOrEmpty(value.authoredFingerprint) || !string.IsNullOrEmpty(value.bundleFile) ||
                        !string.IsNullOrEmpty(value.bindingFile) || !string.IsNullOrEmpty(value.bindingSha256)) ||
                    (!string.IsNullOrEmpty(value.bindingFile) || !string.IsNullOrEmpty(value.bindingSha256)) &&
                        (!IsBundleFile(value.bindingFile) || !IsHash(value.bindingSha256)) ||
                    value.mode == "authored" && (!IsHash(value.authoredFingerprint) || string.IsNullOrWhiteSpace(value.authoredMeshAsset) ||
                        value.bundleFile == null || !bundles.Contains(value.bundleFile))) ||
                manifest.meshes.Any(value => !sourceFingerprints.Add(value.sourceFingerprint)))
                throw new InvalidOperationException("The custom character model catalog has invalid or duplicate mesh identities.");
            var authoredSources = new HashSet<string>(manifest.meshes.Where(mesh => mesh.mode == "authored")
                .Select(mesh => mesh.sourceFingerprint), StringComparer.Ordinal);
            var nativeProperties = NativeFaceAppearanceProperties();
            var nativeTextures = manifest.schemaVersion == 2 ? NativeFaceAppearanceProperties(true) : [];
            if ((manifest.textureRemaps ?? []).Any(property => property == null || string.IsNullOrWhiteSpace(property.sourceShader) ||
                    string.IsNullOrWhiteSpace(property.name) || property.kind != "texture-remap" || !IsHash(property.sourceTextureFingerprint) ||
                    property.sourceBodyTextureFingerprint != null && !IsHash(property.sourceBodyTextureFingerprint) || !SourceDimensionsValid(property) ||
                    string.IsNullOrWhiteSpace(property.textureAsset) || property.bundleFile == null || !bundles.Contains(property.bundleFile) ||
                    nativeProperties.Contains(Shader.PropertyToID(property.name)) && !nativeTextures.Contains(Shader.PropertyToID(property.name))) ||
                (manifest.textureRemaps ?? []).GroupBy(property => (property.sourceShader, property.name, property.sourceTextureFingerprint, property.sourceBodyTextureFingerprint)).Any(group => group.Count() != 1))
                throw new InvalidOperationException("A shared custom character model texture declaration is invalid or replaces a native choice parameter.");
            foreach (var material in manifest.materials)
            {
                if (material?.authoredProfile is { } profile &&
                    (!bundles.Contains(profile.bundleFile ?? "") || string.IsNullOrWhiteSpace(profile.materialAsset) ||
                     string.IsNullOrWhiteSpace(profile.shader) || profile.layout == null || profile.layout.preservedUv == null ||
                     !profile.layout.HasSupportedGroomCodec ||
                     new[] { profile.layout.sourceUv, profile.layout.groomUv }.Any(channel => channel is < 0 or > 7) ||
                     profile.layout.sourceUv == profile.layout.groomUv ||
                     profile.layout.preservedUv.Any(channel => channel is < 0 or > 7 || channel == profile.layout.sourceUv ||
                         channel == profile.layout.groomUv) ||
                     profile.layout.preservedUv.Distinct().Count() != profile.layout.preservedUv.Length ||
                     !authoredSources.Contains(material.sourceFingerprint)))
                    throw new InvalidOperationException("An authored material profile has no valid pack, source mesh or coordinate layout.");
                if (material == null || !IsHash(material.sourceFingerprint) || material.materialSlot < 0 || string.IsNullOrWhiteSpace(material.sourceShader) ||
                    !sourceFingerprints.Contains(material.sourceFingerprint) ||
                    material.properties == null || material.properties.Length == 0 && material.authoredProfile == null || material.properties.Any(property => property == null || string.IsNullOrWhiteSpace(property.name) ||
                        property.kind is not ("float" or "texture" or "texture-remap") || !SourceDimensionsValid(property) ||
                        property.sourceBodyTextureFingerprint != null && (property.kind != "texture-remap" || !IsHash(property.sourceBodyTextureFingerprint)) ||
                        property.kind == "float" && !BodyShapeFinite(property.value) ||
                        property.kind is "texture" or "texture-remap" && string.IsNullOrWhiteSpace(property.textureAsset) ||
                        property.kind == "texture-remap" && !IsHash(property.sourceTextureFingerprint) ||
                        property.bundleFile != null && (property.kind is not ("texture" or "texture-remap") || !bundles.Contains(property.bundleFile)) ||
                        property.kind is "texture" or "texture-remap" && !bundles.Contains(property.bundleFile ?? material.bundleFile ?? "") ||
                        nativeProperties.Contains(Shader.PropertyToID(property.name)) &&
                            !(property.kind == "texture-remap" && (manifest.schemaVersion == 2
                                ? nativeTextures.Contains(Shader.PropertyToID(property.name))
                                : property.name == "_MainTex" && material.sourceShader != "Custom/CharacterEye"))) ||
                    material.properties.GroupBy(value => value.name, StringComparer.Ordinal).Any(group => group.Count() > 1 &&
                        (group.Any(value => value.kind != "texture-remap") || group.Select(value => (value.sourceTextureFingerprint, value.sourceBodyTextureFingerprint)).Distinct().Count() != group.Count())) ||
                    !string.IsNullOrEmpty(material.bundleFile) && !bundles.Contains(material.bundleFile))
                    throw new InvalidOperationException("A custom character model material declaration is invalid or replaces a native appearance property.");
            }
            if (manifest.materials.Select(value => MaterialKey(value.sourceFingerprint, value.materialSlot, value.sourceShader)).Distinct(StringComparer.Ordinal).Count() != manifest.materials.Length)
                throw new InvalidOperationException("The custom character model catalog has duplicate material identities.");
        }
        private static HashSet<int> NativeFaceAppearanceProperties(bool texturesOnly = false)
        {
            var result = new HashSet<int>();
            var textures = new[] { "bdMainTexId", "bdMetallicGlossMapId", "bdNormalMapId", "colorMaskId", "mainTexId", "scarsMainTexId", "scarsNormalMapId" };
            // Native choice parameters stay native; selected texture sources can be remapped by exact identity.
            foreach (var name in texturesOnly ? textures : textures.Concat(new[] { "bdBlendFactorId", "bdColorId", "bdEmissiveColorId",
                         "bodyDecorationId", "bumpMapScaleId", "colorId", "scarsId", "specColorId" }))
                result.Add(NativeFaceAppearanceProperty(name));
            return result;
        }
        private static int NativeFaceAppearanceProperty(string name)
        {
            var factory = ServiceRepository.GetService<IGraphicsCharacterFactoryService>() as GraphicsCharacterFactoryManager;
            if (factory == null) throw new InvalidOperationException("Native face appearance properties are not available.");
            var field = AccessTools.Field(typeof(GraphicsCharacterFactoryManager), name);
            if (field?.GetValue(factory) is not int id) throw new MissingFieldException(typeof(GraphicsCharacterFactoryManager).FullName, name);
            return id;
        }
        private IEnumerator PrepareBundle(string file, Func<bool> current)
        {
            var entry = _bundles[file];
            if (entry.Owners <= 0) throw new InvalidOperationException("A custom character model pack has no active presentation owner.");
            if (entry.Loaded || !current()) yield break;
            var operation = entry.Verification;
            if (operation == null || operation.Cancelled)
            {
                operation?.Dispose();
                entry.Verification = operation = new BundleVerification(System.IO.Path.Combine(_directory, entry.file), entry.sha256);
            }
            while (!operation.Completed)
            {
                if (!current() || entry.Owners <= 0 || !ReferenceEquals(entry.Verification, operation)) yield break;
                yield return null;
            }
            if (current() && entry.Owners > 0 && ReferenceEquals(entry.Verification, operation)) operation.RequireReady();
        }
        private AssetBundle Bundle(string file)
        {
            var entry = _bundles[file];
            if (entry.Owners <= 0) throw new InvalidOperationException("A custom character model pack has no active presentation owner.");
            if (entry.Loaded) return entry.Loaded;
            var path = System.IO.Path.Combine(_directory, entry.file);
            var operation = entry.Verification; entry.Verification = null;
            if (operation != null && operation.Completed && !operation.Cancelled)
            {
                try
                {
                    operation.Consume(length =>
                    {
                        entry.StoredBytes = length;
                        entry.Loaded = AssetBundle.LoadFromFile(path);
                    });
                }
                finally { operation.Dispose(); }
            }
            else
            {
                operation?.Dispose();
                // Compatibility path for consumers which did not run preparation.
                using (var stream = System.IO.File.OpenRead(path))
                using (var sha = CustomModels.CreateAssetSha256())
                {
                    if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant() != entry.sha256)
                        throw new InvalidOperationException("A custom character model pack does not match its catalog: " + file);
                    entry.StoredBytes = stream.Length;
                    entry.Loaded = AssetBundle.LoadFromFile(path);
                }
            }
            if (!entry.Loaded) throw new InvalidOperationException("A custom character model pack could not be loaded: " + file);
            return entry.Loaded;
        }
        private static CharacterModelJointAsset ReadJoint(JToken token)
        {
            var result = new CharacterModelJointAsset();
            try
            {
                if (token is not JObject data || data.Properties().Any(p => p.Name is not
                    ("bodySourceFingerprint" or "headFingerprint" or "bodyFingerprint" or "authoredFingerprint" or "bundleFile" or "authoredMeshAsset" or
                     "origins" or "bodyToHead" or "donorBones" or "removedTriangles" or "uvEdges" or "uvFractions" or "headToBody" or "donorPart" or "tangentMode")))
                    throw new JsonReaderException("Invalid coupled joint declaration.");
                string Text(string name) => JsonField(data, name, JTokenType.String) ? (string)data[name] : throw new JsonReaderException("Missing joint identity: " + name);
                int[] Ints(string name) => data[name] is JArray a && a.Count <= 1000000 && a.All(t => t.Type == JTokenType.Integer)
                    ? a.Select(ReadInteger).ToArray() : throw new JsonReaderException("Invalid joint index channel: " + name);
                float[] Floats(string name) => data[name] is JArray a && a.Count <= 1000000 && a.All(t => t.Type is JTokenType.Integer or JTokenType.Float)
                    ? a.Select(t => (float)t).ToArray() : throw new JsonReaderException("Invalid joint scalar channel: " + name);
                if (data["donorPart"] != null &&
                    (!JsonField(data, "donorPart", JTokenType.String) ||
                     !Enum.TryParse(Text("donorPart"), false, out result.donorPart) ||
                     !Enum.IsDefined(typeof(GraphicsCharacterDefinitions.BodyPart), result.donorPart)))
                    throw new JsonReaderException("Invalid coupled joint donor body part.");
                if (data["tangentMode"] != null)
                {
                    result.tangentMode = Text("tangentMode");
                    if (result.tangentMode is not ("uvDerivative" or "sourceUvEdge"))
                        throw new JsonReaderException("Invalid coupled joint tangent owner.");
                }
                result.bodySourceFingerprint = Text("bodySourceFingerprint"); result.headFingerprint = Text("headFingerprint");
                result.bodyFingerprint = Text("bodyFingerprint"); result.authoredFingerprint = Text("authoredFingerprint");
                result.bundleFile = Text("bundleFile"); result.authoredMeshAsset = Text("authoredMeshAsset");
                if (!IsHash(result.bodySourceFingerprint) || !IsHash(result.headFingerprint) || !IsHash(result.bodyFingerprint) ||
                    !IsHash(result.authoredFingerprint) || !IsBundleFile(result.bundleFile) || string.IsNullOrWhiteSpace(result.authoredMeshAsset))
                    throw new JsonReaderException("Invalid coupled joint source identity.");
                result.origins = Ints("origins"); result.bodyToHead = Ints("bodyToHead"); result.donorBones = Ints("donorBones");
                result.removedTriangles = Ints("removedTriangles"); result.uvEdges = Ints("uvEdges");
                result.uvFractions = Floats("uvFractions"); result.headToBody = Floats("headToBody");
            }
            catch (Exception e) { result.InvalidReason = e.Message; }
            return result;
        }

        internal IEnumerator PrepareJointMeshes(GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics,
            IEnumerable<GameObject> parts, PreparedSources preparation, Func<bool> current, bool includePending = true)
        {
            if (!_hasJointAttachments || !current()) yield break;
            preparation.RetainNativeSources(factory, graphics, includePending);
            // Coupled choices are resolved while immutable prefabs are still owned,
            // before native publication. Only matching actual source pairs are loaded.
            var sources = new Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource>();
            foreach (var part in parts.Concat(CharacterModelPartSources(factory, graphics, includePending))
                         .Where(p => p && preparation.NativeSources.Contains(p)).Distinct())
            {
                var captured = CustomModels.SkinMeshSource.CapturePrefab(part,
                    part.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh));
                if (captured == null) continue;
                foreach (var pair in captured) sources[pair.Key] = pair.Value;
            }
            var immutable = sources.Values.Select(v => v.Original).Distinct().ToArray();
            foreach (var originalHead in immutable)
            {
                if (!current()) yield break;
                var hfp = CharacterModelFingerprint(originalHead);
                if (!_meshes.TryGetValue(hfp, out var entry)) continue;
                foreach (var joint in entry.jointAttachments ?? [])
                {
                    if (!current()) yield break;
                    if (joint.InvalidReason != null) { preparation.Failed = true; ReportCharacterModelError("joint-declaration", new InvalidOperationException(joint.InvalidReason)); continue; }
                    var originalBody = immutable.FirstOrDefault(v => CharacterModelFingerprint(v) == joint.bodySourceFingerprint);
                    if (!originalBody) continue;
                    var verificationFiles = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var fingerprint in new[] { hfp, joint.bodySourceFingerprint })
                        if (_meshes.TryGetValue(fingerprint, out var sourceEntry) && sourceEntry.mode != "native")
                            verificationFiles.Add(sourceEntry.bundleFile);
                    var verificationFailed = false;
                    foreach (var file in verificationFiles)
                    {
                        RetainBundle(preparation.Packs, file);
                        if (!_bundles[file].Loaded)
                            yield return ObserveCharacterModelPreparation(PrepareBundle(file, current), () => verificationFailed = true);
                        if (!current()) yield break;
                        if (verificationFailed) break;
                    }
                    if (verificationFailed) { preparation.Failed = true; continue; }
                    Mesh head = null, body = null, loaded = null;
                    try
                    {
                        head = Mesh(originalHead, hfp, preparation.Packs, out _);
                        body = Mesh(originalBody, joint.bodySourceFingerprint, preparation.Packs, out _);
                        if (CharacterModelFingerprint(head) != joint.headFingerprint || CharacterModelFingerprint(body) != joint.bodyFingerprint) continue;
                        if (!_bundles.ContainsKey(joint.bundleFile)) throw new InvalidOperationException("A joint has no declared immutable pack.");
                        RetainBundle(preparation.Packs, joint.bundleFile);
                    }
                    catch (Exception e) { preparation.Failed = true; ReportCharacterModelError("joint-prefetch", e); continue; }
                    var jointVerificationFailed = false;
                    if (!_bundles[joint.bundleFile].Loaded)
                        yield return ObserveCharacterModelPreparation(PrepareBundle(joint.bundleFile, current), () => jointVerificationFailed = true);
                    if (!current()) yield break;
                    if (jointVerificationFailed) { preparation.Failed = true; continue; }
                    try
                    {
                        loaded = joint.Loaded ? joint.Loaded : Bundle(joint.bundleFile).LoadAsset<Mesh>(joint.authoredMeshAsset);
                        if (!loaded || !loaded.isReadable) throw new InvalidOperationException("A coupled joint mesh is missing or unreadable.");
                    }
                    catch (Exception e) { preparation.Failed = true; ReportCharacterModelError("joint-prefetch", e); continue; }
                    yield return CharacterModelMeshPreparation.Prepare(loaded, current, () => preparation.Failed = true);
                    if (!current()) yield break;
                    try
                    {
                        if (CharacterModelFingerprint(loaded) != joint.authoredFingerprint) throw new InvalidOperationException("A coupled joint content fingerprint changed.");
                        if (!joint.Verified.Contains((head, body))) ValidateCharacterModelJoint(head, body, loaded, joint);
                        joint.Verified.Add((head, body)); joint.Loaded = loaded;
                    }
                    catch (Exception e) { joint.Verified.Remove((head, body)); preparation.Failed = true; ReportCharacterModelError("joint-source", e); }
                    yield return null;
                }
            }
        }
        // Keep the four-argument Head/Body entry used by existing source witnesses.
        internal (CharacterModelJointAsset Declaration, Mesh Mesh) Joint(string headSource, string bodySource,
            Mesh head, Mesh body) => JointForPart(headSource, bodySource, head, body, GraphicsCharacterDefinitions.BodyPart.Body);
        internal IEnumerable<GraphicsCharacterDefinitions.BodyPart> JointDonorParts(string source) =>
            _meshes.TryGetValue(source, out var entry)
                ? (entry.jointAttachments ?? []).Where(j => j.InvalidReason == null).Select(j => j.donorPart).Distinct()
                : [];
        internal (CharacterModelJointAsset Declaration, Mesh Mesh) JointForPart(string headSource, string bodySource,
            Mesh head, Mesh body, GraphicsCharacterDefinitions.BodyPart donorPart)
        {
            if (!_meshes.TryGetValue(headSource, out var entry)) return default;
            var matches = (entry.jointAttachments ?? []).Where(j => j.InvalidReason == null &&
                j.donorPart == donorPart && j.bodySourceFingerprint == bodySource && j.Loaded && j.Verified.Contains((head, body)) &&
                j.headFingerprint == CharacterModelFingerprint(head) && j.bodyFingerprint == CharacterModelFingerprint(body)).ToArray();
            if (matches.Length != 1) return default;
            var selected = matches[0];
            return (selected, selected.Loaded);
        }
        internal bool HasJointAttachments(string source) => _hasJointAttachments && _meshes.TryGetValue(source, out var entry) &&
            (entry.jointAttachments ?? []).Any(j => j.InvalidReason == null);

        internal Mesh Mesh(Mesh original, string fingerprint, HashSet<string> retained, out string bundleFile)
        {
            bundleFile = null;
            if (!_meshes.TryGetValue(fingerprint, out var entry) || entry.mode == "native") return original;
            bundleFile = entry.bundleFile;
            RetainBundle(retained, bundleFile);
            if (!entry.Loaded)
            {
                var identity = (_bundles[entry.bundleFile].sha256, entry.authoredMeshAsset, entry.authoredFingerprint);
                var verifyContent = entry.VerifiedContent != identity;
                try
                {
                    // Bundle verifies its complete file before each native load. Only
                    // immutable authored channels may reuse a previous successful proof.
                    var loaded = Bundle(entry.bundleFile).LoadAsset<Mesh>(entry.authoredMeshAsset);
                    if (!loaded || !loaded.isReadable || verifyContent && CharacterModelFingerprint(loaded) != entry.authoredFingerprint)
                        throw new InvalidOperationException("An authored character model mesh is missing or its content identity changed: " + entry.authoredMeshAsset);
                    ValidateCharacterModelBinding(original, loaded, verifyContent);
                    foreach (var layout in entry.Layouts) ValidateSurfaceLayout(original, loaded, layout, verifyContent);
                    entry.VerifiedContent = identity;
                    entry.Loaded = loaded;
                }
                catch
                {
                    entry.VerifiedContent = default;
                    throw;
                }
            }
            return entry.Loaded;
        }
        internal IEnumerator PrepareMesh(Mesh original, string fingerprint, PreparedSources preparation, Func<bool> current)
        {
            if (!_meshes.TryGetValue(fingerprint, out var entry) || entry.mode == "native") yield break;
            RetainBundle(preparation.Packs, entry.bundleFile);
            var wasReady = _bundles[entry.bundleFile].Loaded && entry.Loaded &&
                           (string.IsNullOrEmpty(entry.bindingFile) || entry.LoadedBinding != null);
            if (!_bundles[entry.bundleFile].Loaded)
                yield return PrepareBundle(entry.bundleFile, current);
            if (!current()) yield break;
            var loaded = entry.Loaded ? entry.Loaded : Bundle(entry.bundleFile).LoadAsset<Mesh>(entry.authoredMeshAsset);
            if (!loaded || !loaded.isReadable)
                throw new InvalidOperationException("An authored character model mesh is missing or unreadable: " + entry.authoredMeshAsset);
            var identity = (_bundles[entry.bundleFile].sha256, entry.authoredMeshAsset, entry.authoredFingerprint);
            var verifyContent = entry.VerifiedContent != identity;
            if (verifyContent)
                yield return CharacterModelMeshPreparation.Prepare(loaded, current, () => preparation.Failed = true);
            if (!current()) yield break;
            if (verifyContent && CharacterModelFingerprint(loaded) != entry.authoredFingerprint)
                throw new InvalidOperationException("An authored character model mesh content identity changed: " + entry.authoredMeshAsset);
            // Reuse only the immutable authored proof. Current native binding
            // and coordinate-layout compatibility are checked on every load.
            Mesh(original, fingerprint, preparation.Packs, out _);
            yield return PrepareBinding(original, fingerprint, entry, current);
            if (!wasReady) yield return null;
        }
        private static void ValidateSurfaceLayout(Mesh original, Mesh authored, CharacterModelSurfaceLayout layout, bool validateAuthored)
        {
            var nativeDimensions = ReadNativeRestMesh(original, readable => Enumerable.Range(0, 8).Select(channel => Dimension(readable, channel)).ToArray());
            if (nativeDimensions[layout.sourceUv] != 2 || nativeDimensions[layout.groomUv] != 0 ||
                Enumerable.Range(0, 8).Any(channel => nativeDimensions[channel] != 0 && channel != layout.sourceUv && !layout.preservedUv.Contains(channel)))
                throw new InvalidOperationException("An authored material layout overwrites an undeclared native coordinate channel.");
            foreach (var channel in layout.preservedUv)
                if (Dimension(authored, channel) != nativeDimensions[channel])
                    throw new InvalidOperationException("An authored material layout changed a retained native coordinate dimension.");
            if (Enumerable.Range(0, 8).Any(channel => Dimension(authored, channel) != 0 && nativeDimensions[channel] == 0 && channel != layout.groomUv))
                throw new InvalidOperationException("An authored material layout added an undeclared coordinate channel.");
            if (!validateAuthored) return;
            Coordinates(layout.sourceUv, 2);
            var groom = Coordinates(layout.groomUv, 4);
            // The declared codec owns its roles, handedness and optional strand rank.
            if (groom.Any(value => !layout.IsValidGroomCoordinate(value)))
                throw new InvalidOperationException("An authored material layout has an invalid surface tile or handedness.");
            for (var slot = 0; slot < authored.subMeshCount; slot++)
            {
                if (authored.GetTopology(slot) != MeshTopology.Triangles)
                    throw new InvalidOperationException("An authored material surface role requires triangle topology.");
                var indices = authored.GetIndices(slot);
                if (indices.Length % 3 != 0) throw new InvalidOperationException("An authored material surface has incomplete triangles.");
                for (var index = 0; index < indices.Length; index += 3)
                    if (!layout.IsSameGroomSurface(groom[indices[index]], groom[indices[index + 1]], groom[indices[index + 2]]))
                        throw new InvalidOperationException("An authored material surface role or strand rank changes within a triangle.");
            }
            return;
            int Dimension(Mesh mesh, int channel) => mesh.GetVertexAttributeDimension(
                (UnityEngine.Rendering.VertexAttribute)((int)UnityEngine.Rendering.VertexAttribute.TexCoord0 + channel));
            List<Vector4> Coordinates(int channel, int dimension)
            {
                var values = new List<Vector4>();
                authored.GetUVs(channel, values);
                if (Dimension(authored, channel) != dimension || values.Count != authored.vertexCount ||
                    values.Any(value => !BodyShapeFinite(value.x) || !BodyShapeFinite(value.y) || !BodyShapeFinite(value.z) || !BodyShapeFinite(value.w)))
                    throw new InvalidOperationException("An authored material coordinate channel is missing, nonfinite or has an invalid dimension.");
                return values;
            }
        }
        internal CustomModels.SkinMeshSource.SurfaceBinding Binding(Mesh original, string fingerprint)
        {
            if (!_meshes.TryGetValue(fingerprint, out var entry) || entry.mode != "authored" || string.IsNullOrEmpty(entry.bindingFile)) return null;
            if (!entry.Loaded || _bundles[entry.bundleFile].Owners <= 0)
                throw new InvalidOperationException("An authored source attachment has no mesh pack owner.");
            if (entry.LoadedBinding != null)
            {
                TouchBinding(entry);
                return entry.LoadedBinding;
            }
            var bytes = ReadBinding(entry);
            var tangents = ReadNativeRestMesh(original, readable => readable.tangents);
            ValidateBindingTangents(tangents, original.vertexCount);
            var template = CachedBinding(entry, original.vertexCount, entry.Loaded.vertexCount, entry.Loaded.subMeshCount);
            if (template == null)
            {
                template = ParseBindingTemplate(bytes, fingerprint, original.vertexCount, entry.Loaded.vertexCount, entry.Loaded.subMeshCount);
                RememberBinding(entry, template);
            }
            return entry.LoadedBinding = template.Instantiate(BindingIdentity(entry, fingerprint), tangents);
        }
        internal CustomModels.SkinMeshSource.SurfaceBinding BaseBinding(Mesh original, string fingerprint)
        {
            if (!_meshes.TryGetValue(fingerprint, out var entry) || entry.mode != "authored" ||
                !entry.Loaded || entry.Loaded.vertexCount != original.vertexCount || !string.IsNullOrEmpty(entry.bindingFile)) return null;
            if (_bundles[entry.bundleFile].Owners <= 0) throw new InvalidOperationException("An authored base has no immutable mesh owner.");
            if (entry.LoadedBaseBindingPrepared && ReferenceEquals(entry.LoadedBaseBindingTarget, entry.Loaded)) return entry.LoadedBaseBinding;
            var binding = CreateAuthoredBaseBinding(original, entry.Loaded,
                "authored-base:1:" + fingerprint + ":" + entry.authoredFingerprint);
            if (binding != null) binding.CacheAuthoredBaseValidation = true;
            entry.LoadedBaseBinding = binding; entry.LoadedBaseBindingTarget = entry.Loaded; entry.LoadedBaseBindingPrepared = true;
            return binding;
        }
        private byte[] ReadBinding(CharacterModelMeshAsset entry)
        {
            var bytes = System.IO.File.ReadAllBytes(System.IO.Path.Combine(_directory, entry.bindingFile));
            using var sha = CustomModels.CreateAssetSha256();
            if (BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant() != entry.bindingSha256)
                throw new InvalidOperationException("An authored source attachment does not match its catalog.");
            return bytes;
        }
        private static string BindingIdentity(CharacterModelMeshAsset entry, string fingerprint) =>
            fingerprint + ":" + entry.authoredFingerprint + ":" + entry.bindingSha256;
        private CharacterModelBindingTemplate CachedBinding(CharacterModelMeshAsset entry, int originalCount, int authoredCount, int slots)
        {
            var template = entry.ParsedBinding;
            if (template == null || template.OriginalCount != originalCount || template.AuthoredCount != authoredCount || template.Slots != slots) return null;
            TouchBinding(entry);
            return template;
        }
        private void TouchBinding(CharacterModelMeshAsset entry)
        {
            if (entry.ParsedBindingNode == null || ReferenceEquals(entry.ParsedBindingNode, _parsedBindings.Last)) return;
            _parsedBindings.Remove(entry.ParsedBindingNode);
            _parsedBindings.AddLast(entry.ParsedBindingNode);
        }
        private void RememberBinding(CharacterModelMeshAsset entry, CharacterModelBindingTemplate template)
        {
            if (entry.ParsedBindingNode != null)
            {
                _parsedBindings.Remove(entry.ParsedBindingNode);
                _parsedBindingBytes -= entry.ParsedBinding.Bytes;
            }
            entry.ParsedBinding = null;
            entry.ParsedBindingNode = null;
            if (template.Bytes > MaximumParsedBindingBytes) return;
            entry.ParsedBinding = template;
            entry.ParsedBindingNode = _parsedBindings.AddLast(entry);
            _parsedBindingBytes += template.Bytes;
            while (_parsedBindings.Count > MaximumParsedBindings || _parsedBindingBytes > MaximumParsedBindingBytes)
            {
                var evicted = _parsedBindings.First.Value;
                _parsedBindings.RemoveFirst();
                _parsedBindingBytes -= evicted.ParsedBinding.Bytes;
                evicted.ParsedBinding = null;
                evicted.ParsedBindingNode = null;
            }
        }
        private sealed class BindingPending(byte[] bytes, string fingerprint, int originalCount, int authoredCount, int slots)
        {
            internal readonly byte[] Bytes = bytes;
            internal readonly string Fingerprint = fingerprint;
            internal readonly int OriginalCount = originalCount, AuthoredCount = authoredCount, Slots = slots;
            internal volatile bool Cancelled;
            private int _references = 1;
            internal void RetainWorker()
            {
                if (Interlocked.CompareExchange(ref _references, 2, 1) != 1)
                    throw new InvalidOperationException("A binding packet has no exclusive preparing owner.");
            }
            internal void Release()
            {
                var remaining = Interlocked.Decrement(ref _references);
                if (remaining < 0) throw new InvalidOperationException("A binding packet has no matching owner.");
                if (remaining == 0) Interlocked.Exchange(ref _bindingPreparationBusy, 0);
            }
        }
        private static Task<CharacterModelBindingTemplate> QueueBinding(BindingPending pending)
        {
            pending.RetainWorker();
            try
            {
                return Task.Run(() =>
                {
                    try { return ParseBindingTemplate(pending.Bytes, pending.Fingerprint, pending.OriginalCount,
                        pending.AuthoredCount, pending.Slots, () => pending.Cancelled, MaximumParsedBindingBytes); }
                    finally { pending.Release(); }
                });
            }
            catch { pending.Release(); throw; }
        }
        internal CustomModels.SkinMeshSource.SourceGraph.NativeSurfacePacket PreparedSurfacePacket(Mesh original, Mesh target,
            CustomModels.SkinMeshSource.SurfaceBinding binding, CustomModels.SkinMeshSource.SourceGraph.NativeSurfacePlan plan)
        {
            if (!original || !CharacterModelFingerprints.TryGetValue(original, out var fingerprint) ||
                binding == null || IsRetiring || !ReferenceEquals(this, _characterModelCatalog) ||
                !_meshes.TryGetValue(fingerprint, out var entry) || entry.mode != "authored" ||
                !ReferenceEquals(binding, entry.LoadedBinding) || binding.BoundaryOverrides != null || binding.AuthoredBase ||
                !ReferenceEquals(target, entry.Loaded) || !target || plan == null || !ReferenceEquals(plan, binding.SurfacePlan) ||
                string.IsNullOrEmpty(entry.bundleFile) || _bundles[entry.bundleFile].Owners <= 0 ||
                binding.Fingerprint != BindingIdentity(entry, entry.sourceFingerprint)) return null;
            var owner = (_bundles[entry.bundleFile].sha256, entry.authoredMeshAsset, entry.authoredFingerprint);
            return entry.VerifiedContent == owner && entry.PreparedFinishPacket?.Matches(target, plan, binding.Fingerprint, owner) == true
                ? entry.PreparedFinishPacket : null;
        }
        internal IEnumerator PrepareSurfacePacket(Mesh original, CustomModels.SkinMeshSource.SurfaceBinding binding,
            PreparedSources preparation, Func<bool> current)
        {
            if (!original || !CharacterModelFingerprints.TryGetValue(original, out var fingerprint) ||
                !_meshes.TryGetValue(fingerprint, out var entry) || entry.mode != "authored" || binding == null ||
                !ReferenceEquals(entry.LoadedBinding, binding) || binding.BoundaryOverrides != null || binding.AuthoredBase ||
                binding.SurfacePlan == null || string.IsNullOrEmpty(entry.bundleFile) || !preparation.Packs.Contains(entry.bundleFile)) yield break;
            var target = entry.Loaded; var plan = binding.SurfacePlan;
            var owner = (_bundles[entry.bundleFile].sha256, entry.authoredMeshAsset, entry.authoredFingerprint);
            bool Current() => current() && !IsRetiring && ReferenceEquals(this, _characterModelCatalog) && target &&
                ReferenceEquals(target, entry.Loaded) && ReferenceEquals(binding, entry.LoadedBinding) &&
                ReferenceEquals(plan, binding.SurfacePlan) && entry.VerifiedContent == owner &&
                _bundles[entry.bundleFile].Owners > 0 && binding.Fingerprint == BindingIdentity(entry, fingerprint) &&
                CharacterModelFingerprints.TryGetValue(original, out var currentFingerprint) && currentFingerprint == fingerprint;
            if (!Current() || PreparedSurfacePacket(original, target, binding, plan) != null) yield break;
            while (Interlocked.CompareExchange(ref _bindingPreparationBusy, 1, 0) != 0)
            { if (!Current()) yield break; yield return null; }
            IEnumerator operation = null;
            try
            {
                if (!Current() || PreparedSurfacePacket(original, target, binding, plan) != null) yield break;
                operation = CustomModels.SkinMeshSource.SourceGraph.NativeSurfaceFinishState.PreparePacket(target, plan,
                    binding.Fingerprint, owner, Current, packet => { if (Current()) entry.PreparedFinishPacket = packet; });
                while (Current() && operation.MoveNext()) yield return operation.Current;
            }
            finally
            {
                try { (operation as IDisposable)?.Dispose(); }
                finally { Interlocked.Exchange(ref _bindingPreparationBusy, 0); }
            }
        }

        private IEnumerator PrepareBinding(Mesh original, string fingerprint, CharacterModelMeshAsset entry, Func<bool> current)
        {
            if (string.IsNullOrEmpty(entry.bindingFile) || !current()) yield break;
            if (entry.LoadedBinding != null) { TouchBinding(entry); yield break; }
            // The slot covers the input capture, worker and main-thread publication.
            // Cancelled work returns it only after both coroutine and worker release it.
            while (Interlocked.CompareExchange(ref _bindingPreparationBusy, 1, 0) != 0)
            {
                if (!current()) yield break;
                yield return null;
            }
            BindingPending pending = null;
            try
            {
                if (!current()) yield break;
                if (entry.LoadedBinding != null) { TouchBinding(entry); yield break; }
                var bytes = ReadBinding(entry);
                var originalCount = original.vertexCount;
                var authoredCount = entry.Loaded.vertexCount;
                var slots = entry.Loaded.subMeshCount;
                var tangents = ReadNativeRestMesh(original, readable => readable.tangents);
                ValidateBindingTangents(tangents, originalCount);
                var template = CachedBinding(entry, originalCount, authoredCount, slots);
                if (template == null)
                {
                    if (bytes.LongLength > MaximumBindingPacketBytes) yield break;
                    pending = new BindingPending(bytes, fingerprint, originalCount, authoredCount, slots);
                    var job = QueueBinding(pending);
                    while (!job.IsCompleted)
                    {
                        if (!current())
                        {
                            pending.Cancelled = true;
                            _ = job.ContinueWith(failed => _ = failed.Exception, TaskContinuationOptions.OnlyOnFaulted);
                            yield break;
                        }
                        yield return null;
                    }
                    if (job.IsFaulted && job.Exception.InnerException is CharacterModelBindingPacketLimit) yield break;
                    template = job.GetAwaiter().GetResult();
                    if (!current()) yield break;
                    RememberBinding(entry, template);
                }
                if (current()) entry.LoadedBinding = template.Instantiate(BindingIdentity(entry, fingerprint), tangents);
            }
            finally
            {
                if (pending != null)
                {
                    pending.Cancelled = true;
                    pending.Release();
                    pending = null;
                }
                else Interlocked.Exchange(ref _bindingPreparationBusy, 0);
            }
        }
        private static void ValidateBindingTangents(Vector4[] tangents, int originalVertexCount)
        {
            if (tangents == null || tangents.Length != originalVertexCount || tangents.Any(tangent => !BodyShapeFinite(tangent.x) || !BodyShapeFinite(tangent.y) ||
                    !BodyShapeFinite(tangent.z) || tangent.w is not (-1f or 1f)))
                throw new InvalidOperationException("The native source has incomplete tangent frames.");
        }
        private static CharacterModelBindingTemplate ParseBindingTemplate(byte[] bytes, string fingerprint,
            int originalVertexCount, int authoredVertexCount, int subMeshCount, Func<bool> cancelled = null, long maximumMemory = long.MaxValue)
        {
            CheckCancellation(cancelled);
            var estimatedMemory = 256L + CustomModels.SkinMeshSource.SurfaceVertex.EstimatedBytes * authoredVertexCount;
            Budget();
            using var stream = new System.IO.MemoryStream(bytes, false);
            using var compressed = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress);
            using var reader = new System.IO.BinaryReader(compressed, new System.Text.UTF8Encoding(false, true));
            var magic = System.Text.Encoding.ASCII.GetString(reader.ReadBytes(8));
            var multiSource = magic == "UBSFB002";
            var geometryFrame = magic == "UBSFB004";
            var explicitSurface = geometryFrame || magic == "UBSFB003";
            Require(multiSource || explicitSurface || magic == "UBSFB001");
            Require(!(multiSource || explicitSurface) || originalVertexCount > 0 && authoredVertexCount >= originalVertexCount);
            Require(BitConverter.ToString(reader.ReadBytes(32)).Replace("-", "").ToLowerInvariant() == fingerprint);
            var clothGenerated = Boolean();
            Require(!multiSource || !clothGenerated);
            var matrix = new Matrix4x4();
            for (var index = 0; index < 16; index++) matrix[index] = Number();
            var determinant = Vector3.Dot(Vector3.Cross((Vector3)matrix.GetColumn(0), (Vector3)matrix.GetColumn(1)), (Vector3)matrix.GetColumn(2));
            Require(BodyShapeFinite(determinant) && determinant != 0f &&
                matrix[3] == 0f && matrix[7] == 0f && matrix[11] == 0f && matrix[15] == 1f);
            if (explicitSurface) Require(reader.ReadInt32() == originalVertexCount);
            var roleCount = reader.ReadInt32();
            Require(roleCount > 0 && roleCount <= authoredVertexCount);
            var roles = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < roleCount; index++)
            {
                if ((index & 255) == 0) CheckCancellation(cancelled);
                var length = reader.ReadInt32();
                Require(length > 0 && length <= 4096);
                estimatedMemory += 64L + 2L * length; Budget();
                var encoded = reader.ReadBytes(length);
                Require(encoded.Length == length);
                var role = new System.Text.UTF8Encoding(false, true).GetString(encoded);
                Require(!string.IsNullOrWhiteSpace(role) && roles.Add(role));
            }
            Require(reader.ReadInt32() == authoredVertexCount);
            var vertices = new CustomModels.SkinMeshSource.SurfaceVertex[authoredVertexCount];
            for (var index = 0; index < vertices.Length; index++)
            {
                if ((index & 255) == 0) CheckCancellation(cancelled);
                var anchor = reader.ReadInt32(); var native = Boolean();
                var role = reader.ReadInt32(); var slot = reader.ReadInt32();
                Require(role >= 0 && role < roleCount && slot >= 0 && slot < subMeshCount);
                var sourceUv = new Vector2(Number(), Number());
                var offset = Vector(); var normal = Vector(); var tangent = Vector();
                var tangentW = Number();
                Require(tangentW is -1f or 1f);
                Require(anchor >= 0 && anchor < originalVertexCount && normal.sqrMagnitude >= 1e-8f && tangent.sqrMagnitude >= 1e-8f &&
                    Vector3.Cross(normal, tangent).sqrMagnitude >= 1e-8f &&
                    (!native || offset.Equals(Vector3.zero) && normal.Equals(Vector3.forward) && tangent.Equals(Vector3.right)));
                (int Anchor, float Weight)[] sources = null;
                if (multiSource)
                {
                    Require(native == (index < originalVertexCount) && (!native || anchor == index));
                    var count = reader.ReadInt32();
                    Require(count >= 1 && count <= 4);
                    estimatedMemory += 32L + 8L * count; Budget();
                    sources = new (int Anchor, float Weight)[count];
                    var total = 0d;
                    for (var source = 0; source < count; source++)
                    {
                        var sourceAnchor = reader.ReadInt32(); var weight = Number();
                        Require(sourceAnchor >= 0 && sourceAnchor < originalVertexCount && weight > 0f && weight <= 1f);
                        for (var previous = 0; previous < source; previous++) Require(sources[previous].Anchor != sourceAnchor);
                        sources[source] = (sourceAnchor, weight); total += weight;
                    }
                    Require(sources[0].Anchor == anchor && Math.Abs(total - 1d) <= 0.000001d &&
                        (!native || count == 1 && sources[0].Anchor == index && sources[0].Weight == 1f));
                }
                (int A, int B, int C)? surfaceTriangle = null;
                var surfaceBary = Vector3.zero;
                if (explicitSurface)
                {
                    Require(index >= originalVertexCount || native && anchor == index);
                    var present = Boolean();
                    Require(present == (!native && index >= originalVertexCount));
                    if (present)
                    {
                        var a = reader.ReadInt32(); var b = reader.ReadInt32(); var c = reader.ReadInt32();
                        surfaceBary = Vector(); var total = surfaceBary.x + surfaceBary.y + surfaceBary.z;
                        Require(a >= 0 && a < originalVertexCount && b >= 0 && b < originalVertexCount &&
                            c >= 0 && c < originalVertexCount && a != b && a != c && b != c &&
                            (anchor == a || anchor == b || anchor == c) &&
                            surfaceBary.x >= 0f && surfaceBary.y >= 0f && surfaceBary.z >= 0f &&
                            surfaceBary.x <= 1f && surfaceBary.y <= 1f && surfaceBary.z <= 1f &&
                            Math.Abs(total - 1f) <= .000001f);
                        surfaceTriangle = (a, b, c);
                    }
                }
                (int A, int B, int C)? geometryTriangle = null;
                var geometryBary = Vector3.zero;
                if (geometryFrame && Boolean())
                {
                    var a = reader.ReadInt32(); var b = reader.ReadInt32(); var c = reader.ReadInt32();
                    geometryBary = Vector();
                    Require(!native && surfaceTriangle.HasValue && a >= 0 && a < originalVertexCount &&
                        b >= 0 && b < originalVertexCount && c >= 0 && c < originalVertexCount &&
                        a != b && a != c && b != c && geometryBary.x >= 0f && geometryBary.y >= 0f &&
                        geometryBary.z >= 0f && geometryBary.x <= 1f && geometryBary.y <= 1f && geometryBary.z <= 1f &&
                        Math.Abs(geometryBary.x + geometryBary.y + geometryBary.z - 1f) <= .000001f);
                    geometryTriangle = (a, b, c);
                }
                vertices[index] = new CustomModels.SkinMeshSource.SurfaceVertex(anchor, offset, normal, tangent, native,
                    sources, tangentW, sourceUv, slot, surfaceTriangle, surfaceBary, geometryTriangle, geometryBary);
            }
            Require(compressed.ReadByte() == -1);
            return new CharacterModelBindingTemplate(matrix, vertices, originalVertexCount, authoredVertexCount, subMeshCount);
            void Budget() { if (estimatedMemory > maximumMemory) throw new CharacterModelBindingPacketLimit(); }
            void Require(bool valid)
            {
                if (!valid) throw new InvalidOperationException("An authored source attachment has an invalid schema, coordinate or source identity.");
            }
            bool Boolean()
            {
                var value = reader.ReadByte(); Require(value <= 1); return value == 1;
            }
            float Number()
            {
                var value = reader.ReadSingle(); Require(BodyShapeFinite(value)); return value;
            }
            Vector3 Vector() => new(Number(), Number(), Number());
        }
        private static CharacterModelMaterialAsset WithSharedTextures(CharacterModelMaterialAsset entry, CharacterModelProperty[] selectors)
        {
            var absolute = entry.properties.Where(property => property.kind is "texture" or "float")
                .Select(property => property.name).ToHashSet(StringComparer.Ordinal);
            return new CharacterModelMaterialAsset
            {
                sourceFingerprint = entry.sourceFingerprint, materialSlot = entry.materialSlot,
                sourceShader = entry.sourceShader, bundleFile = entry.bundleFile,
                // Conditional declarations retain their global fallback for other native sources.
                properties = entry.properties.Concat(selectors.Where(property => !absolute.Contains(property.name))).ToArray()
            };
        }
        internal CharacterModelMaterialAsset Material(string fingerprint, int slot, Shader shader)
        {
            if (!shader) return null;
            var key = MaterialKey(fingerprint, slot, shader.name);
            if (_materials.TryGetValue(key, out var entry) || !_textureProperties.TryGetValue(shader.name, out var selectors)) return entry;
            entry = new CharacterModelMaterialAsset
            {
                sourceFingerprint = fingerprint, materialSlot = slot, sourceShader = shader.name, properties = selectors
            };
            _materials[key] = entry;
            return entry;
        }
        internal CharacterModelProperty TextureRemap(string shader, string property, string fingerprint, string bodyFingerprint) =>
            fingerprint == null ? null : bodyFingerprint != null && _textureRemaps.TryGetValue((shader, property, fingerprint, bodyFingerprint), out var specific)
                ? specific : _textureRemaps.TryGetValue((shader, property, fingerprint, null), out var fallback) ? fallback : null;
        internal IEnumerator PrepareMaterialTextures(IEnumerable<GameObject> parts, IReadOnlyCollection<Texture> bodyTextures,
            PreparedSources preparation, Func<bool> current,
            IReadOnlyDictionary<int, IReadOnlyCollection<Texture>> nativeTextures)
        {
            var declarations = new Dictionary<Material, List<CharacterModelMaterialAsset>>();
            var allRenderers = new HashSet<Renderer>();
            foreach (var part in parts)
            {
                if (!current()) yield break;
                foreach (var renderer in part.GetComponentsInChildren<Renderer>(true)) allRenderers.Add(renderer);
                var sources = CustomModels.SkinMeshSource.CapturePrefab(part,
                    part.GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(renderer => renderer.sharedMesh));
                if (sources == null) continue;
                foreach (var pair in sources)
                {
                    if (!CharacterModelFingerprints.TryGetValue(pair.Value.Original, out var fingerprint)) continue;
                    var materials = pair.Key.sharedMaterials;
                    for (var slot = 0; slot < materials.Length; slot++)
                    {
                        var material = materials[slot];
                        if (!material || !material.shader || Material(fingerprint, slot, material.shader) is not { } declaration) continue;
                        // Prefab materials may be shared across native parts and LODs.
                        // Only the final instantiated material has a single live owner.
                        if (!declarations.TryGetValue(material, out var candidates))
                            declarations.Add(material, candidates = []);
                        if (!candidates.Any(previous => CharacterModelMaterial.SameDeclaration(previous, declaration)))
                            candidates.Add(declaration);
                    }
                }
            }
            foreach (var renderer in allRenderers)
            {
                var materials = renderer.sharedMaterials;
                for (var slot = 0; slot < materials.Length; slot++)
                {
                    var material = materials[slot];
                    if (material && material.shader && !declarations.ContainsKey(material) &&
                        Material(null, slot, material.shader) is { } declaration)
                        declarations.Add(material, [declaration]);
                }
            }
            // Unknown or ambiguous final pairing still needs its normal fallback prepared.
            string[] unconstrained = [null];
            var bodyFingerprints = bodyTextures.Count == 0 ? unconstrained : bodyTextures.Select(CharacterModelTextureFingerprint)
                .Where(IsBodyTextureFingerprint).Concat(unconstrained).Distinct(StringComparer.Ordinal).ToArray();
            foreach (var row in declarations)
            foreach (var declaration in row.Value)
            {
                if (!current()) yield break;
                Material profileMaterial = null;
                if (declaration.authoredProfile is { } profile)
                {
                    RetainBundle(preparation.Packs, profile.bundleFile);
                    if (!_bundles[profile.bundleFile].Loaded)
                        yield return PrepareBundle(profile.bundleFile, current);
                    if (!current()) yield break;
                    profileMaterial = Profile(profile);
                    yield return null;
                }
                foreach (var group in declaration.properties.GroupBy(property => property.name, StringComparer.Ordinal))
                {
                    if (!current()) yield break;
                    var properties = group.ToArray();
                    if (properties[0].kind == "float") continue;
                    var id = Shader.PropertyToID(group.Key);
                    // A new profile property has the authored default, while every
                    // retained native channel keeps the exact native source texture.
                    var native = row.Key.HasProperty(id) ? row.Key.GetTexture(id) :
                        profileMaterial && profileMaterial.HasProperty(id) ? profileMaterial.GetTexture(id) : null;
                    var nativeSources = nativeTextures.TryGetValue(id, out var overrides)
                        ? overrides.Prepend(native).Distinct() : new[] { native };
                    // Resolve the same declarations for prefab and native parameter sources.
                    // Final pairing and texture writes remain with the live material owner.
                    foreach (var source in nativeSources)
                    foreach (var bodyFingerprint in HasBodyTextureConditions && declaration.UsesBodyTexture ? bodyFingerprints : unconstrained)
                    {
                        if (!current()) yield break;
                        var selected = CharacterModelMaterialProperty.SelectTexture(properties, source, this,
                            declaration.sourceShader, declaration.AssetBundleFile, bodyFingerprint);
                        if (selected.Property == null) continue;
                        RetainBundle(preparation.Packs, selected.Bundle);
                        if (selected.Property.Loaded) continue;
                        if (!_bundles[selected.Bundle].Loaded)
                            yield return PrepareBundle(selected.Bundle, current);
                        if (!current()) yield break;
                        _ = Texture(selected.Bundle, selected.Property);
                        yield return null;
                    }
                }
            }
        }
        internal Texture2D Texture(string bundle, CharacterModelProperty property)
        {
            if (_bundles[bundle].Owners <= 0) throw new InvalidOperationException("A custom character model texture has no active presentation owner.");
            if (!property.Loaded) property.Loaded = Bundle(bundle).LoadAsset<Texture2D>(property.textureAsset);
            if (!property.Loaded) throw new InvalidOperationException("An authored character model texture is missing: " + property.textureAsset);
            return property.Loaded;
        }
        internal Material Profile(CharacterModelMaterialProfile profile)
        {
            if (_bundles[profile.bundleFile].Owners <= 0)
                throw new InvalidOperationException("An authored material profile has no active presentation owner.");
            if (!profile.Loaded) profile.Loaded = Bundle(profile.bundleFile).LoadAsset<Material>(profile.materialAsset);
            if (!profile.Loaded || !profile.Loaded.shader || !profile.Loaded.shader.isSupported || profile.Loaded.shader.name != profile.shader)
                throw new InvalidOperationException("An authored material profile or its declared shader is missing.");
            return profile.Loaded;
        }
        internal void RetainBundle(HashSet<string> retained, string file)
        {
            var entry = _bundles[file];
            if (!retained.Add(file)) return;
            RemoveUnusedBundle(entry);
            entry.Owners++;
        }
        internal Material RenderMaterial(string key, HashSet<string> retained)
        {
            if (!_renderMaterials.TryGetValue(key, out var profile)) return null;
            RetainBundle(retained, profile.bundleFile);
            return Profile(profile);
        }
        internal void RetainNativeSources(GraphicsCharacter graphics, HashSet<UnityEngine.Object> retained,
            HashSet<UnityEngine.Object> required)
        {
            required.Clear();
            foreach (var source in graphics.ShapeObjectPerBodySlot ?? []) RetainNativeSource(source, retained, required);
            foreach (var source in graphics.ArmorObjectPerBodySlot ?? []) RetainNativeSource(source, retained, required);
            foreach (var source in graphics.CustomArmorMaterialPerBodySlot ?? []) RetainNativeSource(source, retained, required);
            RetainNativeSource(graphics.BDMainTex, retained, required);
            RetainNativeSource(graphics.BDNormalMap, retained, required);
            RetainNativeSource(graphics.BDMetallicGlossMap, retained, required);
            RetainNativeSource(graphics.ScarsMainTex, retained, required);
            RetainNativeSource(graphics.ScarsNormalMap, retained, required);
            RetainNativeSource(graphics.EyeMainTex, retained, required);
            RetainNativeSource(graphics.EyeColorMask, retained, required);
            ReleaseNativeSources(retained, required);
        }
        internal void RetainCompletePartSources(GraphicsCharacter graphics, HashSet<UnityEngine.Object> retained,
            GraphicsCharacterFactoryManager factory = null)
        {
            var required = new HashSet<UnityEngine.Object>();
            void Keep(UnityEngine.Object source, Func<AsyncOperationHandle> acquire)
            {
                if (source) RetainNativeSource(source, acquire, retained, required);
            }
            void KeepLoaded(UnityEngine.Object source)
            {
                if (!source) return;
                if (_nativeSources.ContainsKey(source))
                {
                    Keep(source, () => throw new InvalidOperationException("An owned resource lost its source handle."));
                    return;
                }
                var cached = _retainedResources.Values.FirstOrDefault(entry => entry.Handle.IsValid() && entry.Handle.IsDone &&
                    entry.Handle.Status == AsyncOperationStatus.Succeeded && entry.Handle.Result as UnityEngine.Object == source);
                if (cached != null) Keep(source, () =>
                {
                    Addressables.ResourceManager.Acquire(cached.Handle);
                    return cached.Handle;
                });
            }
            foreach (var source in (graphics.ShapeObjectPerBodySlot ?? []).Concat(graphics.ArmorObjectPerBodySlot ?? []))
            {
                if (source.Value && source.Key?.StartsWith("UB/CharacterResources/", StringComparison.Ordinal) == true)
                    Keep(source.Value, () => Addressables.LoadAssetAsync<GameObject>(source.Key));
                else KeepLoaded(source.Value);
            }
            foreach (var source in graphics.CustomArmorMaterialPerBodySlot ?? []) KeepLoaded(source.Value);
            if (graphics.Animator)
            {
                KeepLoaded(graphics.Animator.avatar);
                var controller = graphics.Animator.runtimeAnimatorController;
                while (controller)
                {
                    KeepLoaded(controller);
                    if (controller is not AnimatorOverrideController overridden) break;
                    controller = overridden.runtimeAnimatorController;
                }
            }
            if (factory)
            {
                KeepPending(factory.shapePartsLoadOperations, factory.shapePartsToLoad);
                KeepPending(factory.armorPartsLoadOperations, factory.armorPartsToLoad);
                foreach (var handle in factory.customArmorMaterialLoadOperations.Values)
                    if (handle.IsValid() && handle.IsDone && handle.Status == AsyncOperationStatus.Succeeded) KeepLoaded(handle.Result);
            }
            ReleaseNativeSources(retained, required);
            return;
            void KeepPending(IReadOnlyDictionary<GraphicsCharacterDefinitions.BodyPart, AsyncOperationHandle<GameObject>> pending, string[] keys)
            {
                foreach (var pair in pending)
                {
                    var index = (int)pair.Key;var handle = pair.Value;
                    if (index < 0 || index >= keys.Length || keys[index]?.StartsWith("UB/CharacterResources/", StringComparison.Ordinal) != true ||
                        !handle.IsValid() || !handle.IsDone || handle.Status != AsyncOperationStatus.Succeeded || !handle.Result) continue;
                    Keep(handle.Result, () => { Addressables.ResourceManager.Acquire(handle); return handle; });
                }
            }
        }
        internal void RetainNativePrefabSources(GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics,
            HashSet<UnityEngine.Object> retained, bool includePending = true)
        {
            var required = new HashSet<UnityEngine.Object>();
            if (!includePending)
            {
                RetainNativeSources(graphics, retained, required);
                return;
            }
            foreach (var source in factory.shapePartsLoadOperations.Values.Concat(factory.armorPartsLoadOperations.Values))
            {
                if (!source.IsValid() || !source.IsDone ||
                    source.Status != UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded || !source.Result) continue;
                UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle handle = source;
                RetainNativeSource(source.Result, () => { Addressables.ResourceManager.Acquire(handle); return handle; }, retained, required);
            }
            // Unchanged parts have no pending factory handle. Keep their exact loaded
            // prefab Result while a new adjacent source is prepared, just as live owners do.
            if (_hasJointAttachments)
            {
                RetainUnchanged(factory.shapePartsLoadOperations, graphics.ShapeObjectPerBodySlot);
                RetainUnchanged(factory.armorPartsLoadOperations, graphics.ArmorObjectPerBodySlot);
            }
            ReleaseNativeSources(retained, required);
            return;

            void RetainUnchanged(IReadOnlyDictionary<GraphicsCharacterDefinitions.BodyPart,
                UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle<GameObject>> pending,
                KeyValuePair<string, GameObject>[] native)
            {
                if (native == null) return;
                for (var index = 0; index < native.Length; index++)
                    if (native[index].Value && native[index].Value == CharacterModelPartSource(
                        (GraphicsCharacterDefinitions.BodyPart)index, pending, native))
                        RetainNativeSource(native[index], retained, required);
            }
        }
        private void RetainNativeSource<T>(KeyValuePair<string, T> native,
            HashSet<UnityEngine.Object> retained, HashSet<UnityEngine.Object> required) where T : UnityEngine.Object
        {
            if (!native.Value || string.IsNullOrEmpty(native.Key)) return;
            RetainNativeSource(native.Value, () => Addressables.LoadAssetAsync<T>(native.Key), retained, required);
        }
        private void RetainNativeSource(UnityEngine.Object source,
            Func<UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationHandle> acquire,
            HashSet<UnityEngine.Object> retained, HashSet<UnityEngine.Object> required)
        {
            if (!_nativeSources.TryGetValue(source, out var entry))
            {
                // Acquire an actual completed Addressable result, never an identity
                // inferred from its asset key or the instance currently using it.
                var handle = acquire();
                try
                {
                    if (!handle.IsValid() || !handle.IsDone ||
                        handle.Status != UnityEngine.ResourceManagement.AsyncOperations.AsyncOperationStatus.Succeeded ||
                        handle.Result as UnityEngine.Object != source) return;
                    var acquired = new NativeSourceEntry(source, handle, NativeAssetSizes(source));
                    _nativeSources.Add(source, acquired);
                    entry = acquired;
                }
                finally
                {
                    if (entry == null && handle.IsValid()) Addressables.Release(handle);
                }
            }
            required.Add(source);
            if (!retained.Add(source)) return;
            if (entry.Unused != null)
            {
                _unusedNativeSources.Remove(entry.Unused);
                entry.Unused = null;
            }
            entry.Owners++;
        }
        internal void ReleaseNativeSources(HashSet<UnityEngine.Object> retained, ISet<UnityEngine.Object> keep = null)
        {
            var releasing = false;
            foreach (var source in retained)
                if (keep?.Contains(source) != true) { releasing = true; break; }
            if (!releasing) return;
            foreach (var source in retained.ToArray())
            {
                if (keep?.Contains(source) == true) continue;
                var entry = _nativeSources[source];
                if (entry.Owners <= 0) throw new InvalidOperationException("A native appearance source lease has no matching owner.");
                retained.Remove(source);
                if (--entry.Owners != 0) continue;
                entry.Unused = _unusedNativeSources.AddLast(entry);
            }
            TrimUnusedNativeSources();
        }
        internal string NativeDataFingerprint(UnityEngine.Object source, Func<string> create)
        {
            // Only the original serialized data of an acquired prefab participates.
            // Mutable runtime clones and shared-binding validation always hash fresh.
            if (!source || !_nativeSources.Values.Any(entry => entry.Data.Contains(source))) return create();
            if (_nativeDataFingerprints.TryGetValue(source, out var fingerprint)) return fingerprint;
            fingerprint = create();
            _nativeDataFingerprints.Add(source, fingerprint);
            return fingerprint;
        }
        internal IEnumerator PrepareNativeFingerprint(UnityEngine.Object source, Func<bool> current)
        {
            if (!source || _nativeDataFingerprints.ContainsKey(source) ||
                !_nativeSources.Values.Any(entry => entry.Owners > 0 && entry.Data.Contains(source))) yield break;
            string fingerprint = null;
            yield return CustomModels.SkinMeshSource.PrepareNativeFingerprint(source, current, value => fingerprint = value);
            if (current() && fingerprint != null && _nativeSources.Values.Any(entry => entry.Owners > 0 && entry.Data.Contains(source)))
                _ = NativeDataFingerprint(source, () => fingerprint);
        }
        internal bool HasPreparedBinding(string fingerprint) => _meshes.TryGetValue(fingerprint, out var entry) &&
            entry.mode == "authored" && !string.IsNullOrEmpty(entry.bindingFile) && entry.LoadedBinding != null;

        private Dictionary<UnityEngine.Object, long> NativeAssetSizes(UnityEngine.Object source) =>
            _nativeAssetSizes.GetValue(source, value => NativeSourceAssets(value).ToDictionary(asset => asset,
                asset => Math.Max(0L, UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(asset))));

        private static HashSet<UnityEngine.Object> NativeSourceAssets(UnityEngine.Object source)
        {
            var assets = new HashSet<UnityEngine.Object> { source };
            if (source is Material nativeMaterial) AddMaterial(nativeMaterial);
            if (source is not GameObject prefab) return assets;
            foreach (var component in prefab.GetComponentsInChildren<Component>(true))
            {
                if (!component) continue;
                assets.Add(component);
                if (component is MeshFilter filter && filter.sharedMesh) assets.Add(filter.sharedMesh);
                if (component is SkinnedMeshRenderer skin && skin.sharedMesh) assets.Add(skin.sharedMesh);
                if (component is not Renderer renderer) continue;
                foreach (var material in renderer.sharedMaterials) AddMaterial(material);
            }
            return assets;
            void AddMaterial(Material material)
            {
                if (!material || !assets.Add(material) && material != source) return;
                var shader = material.shader;
                if (!shader) return;
                assets.Add(shader);
                for (var index = 0; index < shader.GetPropertyCount(); index++)
                    if (shader.GetPropertyType(index) == UnityEngine.Rendering.ShaderPropertyType.Texture &&
                        material.GetTexture(shader.GetPropertyName(index)) is { } texture && texture) assets.Add(texture);
            }
        }
        private long UnusedNativeSourceBytes()
        {
            // Shared dependencies are counted once and active sources already own theirs.
            var assets = new Dictionary<UnityEngine.Object, long>();
            foreach (var entry in _unusedNativeSources)
                foreach (var asset in entry.Assets) assets[asset.Key] = asset.Value;
            foreach (var entry in _nativeSources.Values)
                if (entry.Owners != 0)
                    foreach (var asset in entry.Assets.Keys) assets.Remove(asset);
            return assets.Values.Sum();
        }
        private void TrimUnusedNativeSources()
        {
            while (_unusedNativeSources.Count > MaximumUnusedNativeSources ||
                   _unusedNativeSources.Count != 0 && UnusedNativeSourceBytes() > MaximumUnusedNativeSourceBytes)
                ReleaseUnusedNativeSource(_unusedNativeSources.First.Value);
        }
        private void ReleaseUnusedNativeSource(NativeSourceEntry entry)
        {
            if (entry.Owners != 0) throw new InvalidOperationException("An active native appearance source cannot be evicted.");
            _unusedNativeSources.Remove(entry.Unused);
            entry.Unused = null;
            _nativeSources.Remove(entry.Source);
            foreach (var data in entry.Data)
                if (!_nativeSources.Values.Any(source => source.Data.Contains(data))) _nativeDataFingerprints.Remove(data);
            Addressables.Release(entry.Handle);
        }
        internal void ReleaseBundles(HashSet<string> retained, ISet<string> keep = null)
        {
            var releasing = false;
            foreach (var file in retained)
                if (keep?.Contains(file) != true) { releasing = true; break; }
            if (!releasing) return;
            foreach (var file in retained.ToArray())
            {
                if (keep?.Contains(file) == true) continue;
                var entry = _bundles[file];
                if (entry.Owners <= 0) throw new InvalidOperationException("A custom character model pack lease has no matching owner.");
                entry.Owners--;
                retained.Remove(file);
                if (entry.Owners == 0)
                {
                    entry.Verification?.Dispose(); entry.Verification = null;
                }
                if (entry.Owners == 0 && entry.Loaded)
                {
                    if (_characterModelsUnloading) UnloadBundle(entry);
                    else
                    {
                        entry.CachedBytes = BundleMemorySize(entry);
                        entry.Unused = _unusedBundles.AddLast(entry);
                        _unusedBundleBytes += entry.CachedBytes;
                    }
                }
            }
            TrimUnusedBundles();
        }
        private static long BundleMemorySize(CharacterModelBundle entry)
        {
            var assets = new HashSet<UnityEngine.Object> { entry.Loaded };
            foreach (var mesh in entry.Meshes) if (mesh.Loaded) assets.Add(mesh.Loaded);
            foreach (var joint in entry.Joints) if (joint.Loaded) assets.Add(joint.Loaded);
            foreach (var property in entry.Textures) if (property.Loaded) assets.Add(property.Loaded);
            foreach (var profile in entry.Profiles)
            {
                var material = profile.Loaded;
                if (!material) continue;
                assets.Add(material);
                if (!material.shader) continue;
                assets.Add(material.shader);
                for (var index = 0; index < material.shader.GetPropertyCount(); index++)
                    if (material.shader.GetPropertyType(index) == UnityEngine.Rendering.ShaderPropertyType.Texture &&
                        material.GetTexture(material.shader.GetPropertyName(index)) is { } texture && texture)
                        assets.Add(texture);
            }
            var skinBytes = entry.Meshes.Select(mesh => mesh.LoadedBinding?.SkinEncodingSource)
                .Where(binding => binding != null).Distinct().Sum(binding => binding.SkinEncodingBytes);
            var baseBytes = entry.Meshes.Select(mesh => mesh.LoadedBaseBinding).Where(binding => binding != null).Distinct()
                .Sum(binding => binding.VertexBytes + binding.SourceTangents.LongLength * 16L + binding.AuthoredBaseProofBytes);
            var surfaceBytes = entry.Meshes.Select(mesh => mesh.LoadedBinding?.SurfacePlanSource)
                .Where(binding => binding != null).Distinct().Sum(binding => binding.NativeSurface?.Bytes ?? 0L);
            var finishBytes = entry.Meshes.Select(mesh => mesh.PreparedFinishPacket).Where(packet => packet != null).Distinct().Sum(packet => packet.Bytes);
            return Math.Max(entry.StoredBytes, CharacterModelMemorySize(assets)) + skinBytes + baseBytes + surfaceBytes + finishBytes;
        }
        private void RemoveUnusedBundle(CharacterModelBundle entry)
        {
            if (entry.Unused == null) return;
            _unusedBundles.Remove(entry.Unused);
            entry.Unused = null;
            _unusedBundleBytes -= entry.CachedBytes;
            entry.CachedBytes = 0;
        }
        private void TrimUnusedBundles()
        {
            // A presentation lease protects its native objects. Only idle packs
            // participate in the LRU budget when previews or culling release them.
            while (_unusedBundles.Count > MaximumUnusedBundles || _unusedBundleBytes > MaximumUnusedBundleBytes)
                UnloadBundle(_unusedBundles.First.Value);
        }
        private void UnloadBundle(CharacterModelBundle entry)
        {
            if (entry.Owners != 0)
                throw new InvalidOperationException("An active custom character model pack cannot be evicted.");
            RemoveUnusedBundle(entry);
            entry.Verification?.Dispose(); entry.Verification = null;
            if (entry.Loaded) entry.Loaded.Unload(true);
            entry.Loaded = null;
            foreach (var mesh in entry.Meshes)
            {
                mesh.PreparedFinishPacket = null;
                mesh.Loaded = null;
                mesh.LoadedBinding = null;
                mesh.LoadedBaseBinding = null; mesh.LoadedBaseBindingTarget = null; mesh.LoadedBaseBindingPrepared = false;
            }
            foreach (var joint in entry.Joints) { joint.Loaded = null; joint.Verified.Clear(); }
            foreach (var property in entry.Textures) property.Loaded = null;
            foreach (var profile in entry.Profiles) profile.Loaded = null;
        }
        public void Dispose()
        {
            if (_disposed) return;
            if (HasPreparedSources) throw new InvalidOperationException("Custom character model native sources are still preparing.");
            if (HasLiveSourceOwners)
                throw new InvalidOperationException("Custom character model presentations still own native appearance sources.");
            if (HasPackOwners)
                throw new InvalidOperationException("Custom character model presentations still own catalog packs.");
            _disposed = true;
            while (_unusedClothMeshes.First is { } unused) DestroyClothMesh(unused.Value);
            if (UsesCompleteParts) Addressables.RemoveResourceLocator(this);
            while (_retainedResourceOrder.First is { } retained) ReleaseRetainedResource(retained.Value);
            _retainedResourceAssets.Clear();
            _retainedResourceBytes = 0;
            _resourceLocations.Clear();
            _verifiedResourceFiles.Clear();
            while (_unusedNativeSources.First != null) ReleaseUnusedNativeSource(_unusedNativeSources.First.Value);
            _nativeDataFingerprints.Clear();
            foreach (var entry in _parsedBindings)
            {
                entry.ParsedBinding = null;
                entry.ParsedBindingNode = null;
            }
            _parsedBindings.Clear();
            _parsedBindingBytes = 0;
            foreach (var entry in _bundles.Values) UnloadBundle(entry);
            foreach (var entry in _meshes.Values)
            {
                entry.PreparedFinishPacket = null;
                entry.LoadedBinding = null;
                entry.LoadedBaseBinding = null; entry.LoadedBaseBindingTarget = null; entry.LoadedBaseBindingPrepared = false;
                entry.VerifiedContent = default;
            }
        }
    }

    private static void ValidateCharacterModelBinding(Mesh original, Mesh authored, bool validateAuthored)
    {
        var originalPoses = original.bindposes; var authoredPoses = authored.bindposes;
        if (originalPoses.Length != authoredPoses.Length || original.blendShapeCount != authored.blendShapeCount)
            throw new InvalidOperationException("An authored character model changed the native binding or expression count.");
        for (var bone = 0; bone < originalPoses.Length; bone++)
            for (var element = 0; element < 16; element++)
                if (!BitConverter.GetBytes(originalPoses[bone][element]).SequenceEqual(BitConverter.GetBytes(authoredPoses[bone][element])))
                    throw new InvalidOperationException("An authored character model changed a native bind pose.");
        if (validateAuthored)
        {
            var weights = authored.boneWeights;
            if (weights.Length != authored.vertexCount) throw new InvalidOperationException("An authored character model has incomplete skin weights.");
            foreach (var weight in weights)
            {
                var sum = weight.weight0 + weight.weight1 + weight.weight2 + weight.weight3;
                if (!BodyShapeFinite(sum) || Mathf.Abs(sum - 1f) > 0.00001f)
                    throw new InvalidOperationException("An authored character model skin weight is not normalized.");
                for (var influence = 0; influence < 4; influence++)
                    if (!BodyShapeFinite(BodyShapeWeight(weight, influence)) || BodyShapeWeight(weight, influence) < 0f || BodyShapeWeight(weight, influence) > 1f ||
                        BodyShapeWeight(weight, influence) > 0f && (BodyShapeWeightIndex(weight, influence) < 0 || BodyShapeWeightIndex(weight, influence) >= originalPoses.Length))
                        throw new InvalidOperationException("An authored character model references an invalid native bone.");
            }
        }
        for (var shape = 0; shape < original.blendShapeCount; shape++)
        {
            if (original.GetBlendShapeName(shape) != authored.GetBlendShapeName(shape) || original.GetBlendShapeFrameCount(shape) != authored.GetBlendShapeFrameCount(shape))
                throw new InvalidOperationException("An authored character model changed native expression names or ordering.");
            for (var frame = 0; frame < original.GetBlendShapeFrameCount(shape); frame++)
                if (!BitConverter.GetBytes(original.GetBlendShapeFrameWeight(shape, frame)).SequenceEqual(BitConverter.GetBytes(authored.GetBlendShapeFrameWeight(shape, frame))))
                    throw new InvalidOperationException("An authored character model changed a native expression frame weight.");
        }
    }
    private static long CharacterModelMemorySize(IEnumerable<UnityEngine.Object> data) => data.Where(value => value)
        .Distinct().Sum(CustomModels.SkinMeshSource.NativeDataMemorySize);

    internal static CustomModels.SkinMeshSource.SourceGraph BeginCharacterModelNativeSurfaceFinish(object deformer, int bufferIndex)
    {
        var graphics = CustomModels.SkinMeshSource.NativeSourceGraphics(deformer);
        var graph = graphics ? graphics.GetComponent<BodyShapePresentation>()?.OwnedSourceGraph(deformer) ??
            graphics.GetComponent<CharacterModelPresentation>()?._sourceGraph : null;
        return graph?.BeginNativeSurfaceFinish(deformer, bufferIndex) == true ? graph : null;
    }

    private sealed class CharacterModelResourceLease : MonoBehaviour
    {
        private readonly struct MaterialBinding(GameObject part, GraphicsCharacterDefinitions.BodyPart bodyPart,
            bool shape, Material source, Material instance)
        {
            internal readonly GameObject Part = part;
            internal readonly int Slot = (int)bodyPart;
            internal readonly bool Shape = shape;
            internal readonly Material Source = source;
            internal readonly Material Instance = instance;
        }

        internal GraphicsCharacter Graphics { get; private set; }
        private CharacterModelCatalog _catalog;
        private readonly HashSet<UnityEngine.Object> _sources = [];
        private readonly HashSet<string> _renderPacks = new(StringComparer.Ordinal);
        private readonly HashSet<Material> _headSkin = [];
        private readonly Dictionary<Material, (float Authored, float Micro, bool Face)> _skinNormalStrengths = [];
        private static readonly int SurfaceColor = Shader.PropertyToID("_Color");
        private static readonly int GroomSpecularColor = Shader.PropertyToID("_Spec_Color");
        private static readonly int SkinNormalMap = Shader.PropertyToID("_BumpMap");
        private static readonly int SkinNormalStrength = Shader.PropertyToID("_BumpMapScale");
        private static readonly int UseMicroBumps = Shader.PropertyToID("_UseMicroBumps");
        private static readonly int MicroBumpMap = Shader.PropertyToID("_MicroBumpMap");
        private static readonly int MicroBumpStrength = Shader.PropertyToID("_MicroBumpScale");
        private GameObject _skinTintHead;
        private Color _bodySkinTint;
        private int _loading;
        private Dictionary<(Renderer Renderer, int Slot), MaterialBinding> _materialBindings = [];

        internal void BindBodySkinTint(GameObject head, Color scale)
        {
            _skinTintHead = head;
            _bodySkinTint = scale;
            _headSkin.Clear();
            foreach (var renderer in head.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                foreach (var material in renderer.sharedMaterials)
                    if (Graphics.SkinMaterials.Contains(material)) _headSkin.Add(material);
        }

        internal void RefreshBodySkinTint()
        {
            if (!_skinTintHead || !Graphics || Graphics.CharacterType == GraphicsCharacterDefinitions.CharacterType.ActionChainGhost ||
                Graphics.ShapeInstancePerBodySlot[(int)GraphicsCharacterDefinitions.BodyPart.Head] != _skinTintHead ||
                Graphics.RulesetCharacter?.MorphotypeElements.TryGetValue(MorphotypeElementDefinition.ElementCategory.Skin, out var skin) != true)
                return;
            var definition = DatabaseRepository.GetDatabase<MorphotypeElementDefinition>().GetElement(skin, false);
            if (definition == null) return;
            var color = definition.MainColor * _bodySkinTint;
            foreach (var material in Graphics.SkinMaterials)
                if (material && !_headSkin.Contains(material) && material.HasProperty(SurfaceColor)) material.SetColor(SurfaceColor, color);
        }

        internal void BindSkinNormalStrength(Material material, bool face)
        {
            if (!material || !Graphics.SkinMaterials.Contains(material) ||
                !Graphics.MaterialsToDestroy.Contains(material) || _skinNormalStrengths.ContainsKey(material) ||
                !material.shader || material.shader.name is not ("Lux/Human/Skin" or "Lux/Human/Skin (double sided)") ||
                material.renderQueue >= 2500 || !material.HasProperty(SkinNormalStrength) ||
                !material.HasProperty(SkinNormalMap) || !material.GetTexture(SkinNormalMap)) return;

            var hasMicroBumps = material.HasProperty(UseMicroBumps) && material.GetFloat(UseMicroBumps) > 0f &&
                                material.HasProperty(MicroBumpMap) && material.GetTexture(MicroBumpMap);
            var strength = material.GetFloat(SkinNormalStrength);
            if (!(strength >= 0f) || float.IsInfinity(strength) ||
                !face && (!hasMicroBumps || strength == 1f)) return;

            // The game animates the main normal even on faces without a micro normal.
            var authored = face && strength == 1f ? .125f : strength;
            var micro = hasMicroBumps && material.HasProperty(MicroBumpStrength)
                ? material.GetFloat(MicroBumpStrength)
                : 0f;
            _skinNormalStrengths.Add(material, (authored, micro, face));
        }

        internal void ApplySkinNormalStrength()
        {
            if (Graphics.RulesetCharacter?.MorphotypeElementAdditionalValues
                    .TryGetValue(MorphotypeElementDefinition.ElementCategory.Age, out var age) != true) return;
            // The native age callback has just supplied the actor's age factor.
            var ageProgress = FaceAgeProgress(age);
            foreach (var entry in _skinNormalStrengths)
            {
                var material = entry.Key;
                if (!material || !Graphics.SkinMaterials.Contains(material)) continue;
                var (authored, micro, face) = entry.Value;
                var strength = material.GetFloat(SkinNormalStrength) * authored;
                // Keep broad stamped-in detail subdued even at the oldest setting.
                if (face)
                {
                    strength += Mathf.Min(.16f * ageProgress, Mathf.Max(0f, .43f - strength));
                    if (micro > 0f) material.SetFloat(MicroBumpStrength, micro * (1f + .24f * ageProgress));
                }
                material.SetFloat(SkinNormalStrength, strength);
            }
        }

        internal bool OwnsFaceSkin(Material material) =>
            _skinNormalStrengths.TryGetValue(material, out var strengths) && strengths.Face;

        internal void RefreshGroomAge()
        {
            var actor = Graphics.RulesetCharacter;
            if (actor == null || Graphics.CharacterType == GraphicsCharacterDefinitions.CharacterType.ActionChainGhost ||
                !actor.MorphotypeElementAdditionalValues.TryGetValue(MorphotypeElementDefinition.ElementCategory.Age, out var age) ||
                !actor.MorphotypeElements.TryGetValue(MorphotypeElementDefinition.ElementCategory.HairColor, out var selection))
                return;
            var palette = DatabaseRepository.GetDatabase<MorphotypeElementDefinition>().GetElement(selection, false);
            if (palette == null) return;
            var progress = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(52f, 100f, age));
            SetTint(Graphics.HairMaterials, palette.SecondColor, .64f * progress);
            SetTint(Graphics.BeardMaterials, palette.ThirdColor, .73f * progress);

            void SetTint(IEnumerable<Material> materials, Color specular, float amount)
            {
                var selected = palette.MainColor;
                var silver = Mathf.Lerp(.30f, .79f, Mathf.Sqrt(Mathf.Clamp01(selected.grayscale)));
                var tint = Color.Lerp(selected, new Color(silver, silver, silver * .97f, selected.a), amount);
                var specularTint = Color.Lerp(specular,
                    new Color(specular.grayscale, specular.grayscale, specular.grayscale, specular.a), amount);
                foreach (var material in materials)
                {
                    if (!material || !Graphics.MaterialsToDestroy.Contains(material) || !material.HasProperty(SurfaceColor)) continue;
                    material.SetColor(SurfaceColor, tint);
                    if (material.HasProperty(GroomSpecularColor)) material.SetColor(GroomSpecularColor, specularTint);
                }
            }
        }

        internal void BindMaterials(GameObject part, GraphicsCharacterDefinitions.BodyPart bodyPart, bool shape,
            IReadOnlyList<(Renderer Renderer, int Slot, HashSet<Material> Owners)> parameters)
        {
            SynchronizeMaterials();
            var created = new HashSet<Material>();
            var previous = new Dictionary<Renderer, Material[]>();
            var bindings = new Dictionary<(Renderer Renderer, int Slot), MaterialBinding>(_materialBindings);
            var added = new List<(HashSet<Material> Owners, Material Instance)>();
            try
            {
                foreach (var group in parameters.GroupBy(parameter => parameter.Renderer))
                {
                    var renderer = group.Key;
                    if (!renderer) throw new InvalidOperationException("A completed part lost its material renderer.");
                    var original = renderer.sharedMaterials;
                    if (group.Any(parameter => parameter.Slot < 0 || parameter.Slot >= original.Length || !original[parameter.Slot]))
                        throw new InvalidOperationException("A completed part lost its declared material slot.");
                    var materials = original;
                    if (group.Any(parameter => !Graphics.MaterialsToDestroy.Contains(original[parameter.Slot])))
                    {
                        previous.Add(renderer, original);
                        // Native NPC initialization later requests Renderer.materials. Acquire the same
                        // renderer instances here so their parameter ownership survives that request.
                        materials = renderer.materials;
                        for (var slot = 0; slot < materials.Length; slot++)
                        {
                            var material = materials[slot];
                            if (!material || material == original[slot] || Graphics.MaterialsToDestroy.Contains(material)) continue;
                            created.Add(material);
                            bindings[(renderer, slot)] = new MaterialBinding(part, bodyPart, shape, original[slot], material);
                        }
                    }
                    foreach (var parameter in group)
                    {
                        var material = materials[parameter.Slot];
                        if (!Graphics.MaterialsToDestroy.Contains(material) && !created.Contains(material))
                            throw new InvalidOperationException("A completed part material has no actor owner.");
                        if (parameter.Owners?.Add(material) == true) added.Add((parameter.Owners, material));
                    }
                }
                foreach (var material in created)
                    if (Graphics.MaterialsToDestroy.Add(material)) added.Add((Graphics.MaterialsToDestroy, material));
                _materialBindings = bindings;
            }
            catch (Exception error)
            {
                var errors = new List<Exception> { error };
                foreach (var pair in added)
                    try { pair.Owners.Remove(pair.Instance); } catch (Exception rollback) { errors.Add(rollback); }
                foreach (var pair in previous)
                    try { if (pair.Key) pair.Key.sharedMaterials = pair.Value; } catch (Exception rollback) { errors.Add(rollback); }
                foreach (var material in created)
                    try { if (material) UnityEngine.Object.Destroy(material); } catch (Exception rollback) { errors.Add(rollback); }
                if (errors.Count != 1) throw new AggregateException("A completed part material transition and its restoration failed.", errors);
                throw;
            }
            SynchronizeMaterials();
        }
        internal void SynchronizeMaterials()
        {
            if (_skinNormalStrengths.Count != 0)
                foreach (var material in _skinNormalStrengths.Keys.Where(material =>
                             !material || !Graphics || !Graphics.SkinMaterials.Contains(material)).ToArray())
                    _skinNormalStrengths.Remove(material);
            if (_materialBindings.Count == 0) return;
            var released = new HashSet<Material>();
            foreach (var pair in _materialBindings.ToArray())
            {
                var (renderer, materialSlot) = pair.Key;
                var entry = pair.Value;
                if (Graphics && renderer && entry.Part)
                {
                    var slots = entry.Shape ? Graphics.ShapeInstancePerBodySlot : Graphics.ArmorInstancePerBodySlot;
                    if (slots != null && entry.Slot < slots.Length && slots[entry.Slot] == entry.Part)
                    {
                        var materials = renderer.sharedMaterials;
                        if (materialSlot < materials.Length && materials[materialSlot] == entry.Instance) continue;
                    }
                }
                _materialBindings.Remove(pair.Key);
                released.Add(entry.Instance);
            }
            if (released.Count == 0) return;
            released.ExceptWith(_materialBindings.Values.Select(binding => binding.Instance));
            foreach (var material in released) ReleaseMaterial(material);
        }
        private void ReleaseMaterial(Material material)
        {
            _skinNormalStrengths.Remove(material);
            if (!ReferenceEquals(Graphics, null))
            {
                Graphics.MaterialsToDestroy.Remove(material);
                Graphics.SkinMaterials.Remove(material); Graphics.FaceMaterials.Remove(material);
                Graphics.EyeMaterials.Remove(material); Graphics.HairMaterials.Remove(material);
                Graphics.BeardMaterials.Remove(material); Graphics.ArmorMaterials.Remove(material);
            }
            if (material) UnityEngine.Object.Destroy(material);
        }
        private void ReleaseMaterials()
        {
            foreach (var group in _materialBindings.GroupBy(pair => pair.Key.Renderer))
            {
                if (!group.Key) continue;
                var materials = group.Key.sharedMaterials; var changed = false;
                foreach (var pair in group)
                    if (pair.Key.Slot < materials.Length && materials[pair.Key.Slot] == pair.Value.Instance)
                    { materials[pair.Key.Slot] = pair.Value.Source; changed = true; }
                if (changed) group.Key.sharedMaterials = materials;
            }
            foreach (var material in _materialBindings.Values.Select(binding => binding.Instance).Distinct()) ReleaseMaterial(material);
            _materialBindings.Clear();
        }
        internal void Bind(GraphicsCharacter graphics, CharacterModelCatalog catalog)
        {
            if (_catalog != null && !ReferenceEquals(_catalog, catalog))
            {
                if (_sources.Count != 0) throw new InvalidOperationException("A live character still owns another resource catalog.");
                Release();
            }
            Graphics = graphics;_catalog = catalog;
            CharacterModelResourceOwners.Add(this);
        }
        internal void BeginLoad() => _loading++;

        internal Material RenderMaterial(string key) => _catalog?.RenderMaterial(key, _renderPacks);
        internal void EndLoad()
        {
            if (_loading <= 0) throw new InvalidOperationException("A character source load has no matching lease.");
            _loading--;
            Synchronize();
        }
        internal void Synchronize(GraphicsCharacterFactoryManager factory = null)
        {
            SynchronizeMaterials();
            if (_catalog == null || !Graphics || _loading != 0 && !factory) return;
            _catalog.RetainCompletePartSources(Graphics, _sources, factory);
            ReleaseUnusedCharacterModelCatalog();
        }
        internal void Release()
        {
            SynchronizeMaterials();
            _skinNormalStrengths.Clear();
            var catalog = _catalog;_catalog = null;
            catalog?.ReleaseNativeSources(_sources);
            catalog?.ReleaseBundles(_renderPacks);
            CharacterModelResourceOwners.Remove(this);
            ReleaseUnusedCharacterModelCatalog();
        }
        // Cached previews remain owners while hidden; their meshes and material
        // instances still use these assets when the preview is shown again.
        private void LateUpdate()
        {
            if (_catalog?.IsRetiring == true) Synchronize();
        }
        private void OnDestroy()
        {
            try { ReleaseMaterials(); }
            finally { Release(); }
        }
    }

    private sealed partial class CharacterModelPresentation : MonoBehaviour
    {
        private const long MaximumUnusedDerivedBytes = 64L * 1024 * 1024;
        private const int MaximumUnusedDerivedEntries = 256;
        private const string GroomContactKeyPrefix = "groom-contact:";
        private const string FaceAgeKeyPrefix = "face-age:";
        private const string NoseSurfaceKeyPrefix = "nose-surface:";
        private static readonly ConditionalWeakTable<Mesh, CustomModels.SkinMeshSource.SurfaceBinding> GroomBindings = new();
        private sealed class UnusedDerivedData(long preferredBytes, int preferredEntries)
        {
            internal readonly LinkedList<string> Keys = new();
            internal long Bytes;
            internal bool ExceedsPreferredSize => Bytes > preferredBytes || Keys.Count > preferredEntries;
        }

        private sealed class DerivedDataEntry(string key, UnityEngine.Object[] data)
        {
            internal readonly UnityEngine.Object[] Data = data;
            internal readonly long Bytes = CharacterModelMemorySize(data);
            internal readonly UnusedDerivedData Pool = key.StartsWith(GroomContactKeyPrefix, StringComparison.Ordinal)
                ? _unusedGroomData
                : key.StartsWith(FaceAgeKeyPrefix, StringComparison.Ordinal) ||
                  key.StartsWith(NoseSurfaceKeyPrefix, StringComparison.Ordinal)
                    ? _unusedFaceData
                    : key.StartsWith(PreviewWardrobeContactKeyPrefix, StringComparison.Ordinal) ||
                      key.StartsWith(BodyShapeGeometryKeyPrefix, StringComparison.Ordinal) ||
                      key.StartsWith(GroomWardrobeProfileKeyPrefix, StringComparison.Ordinal) ||
                      key.StartsWith(CustomModels.SkinMeshSource.SourceGraph.PhysicalRestKeyPrefix, StringComparison.Ordinal) ||
                      key.StartsWith(CustomModels.SkinMeshSource.SourceGraph.NativeBindingKeyPrefix, StringComparison.Ordinal)
                        ? _unusedBodyData
                        : _unusedDerivedData;
            internal int Owners;
            internal LinkedListNode<string> Unused;
        }
        private static readonly Dictionary<string, DerivedDataEntry> _derivedData = new(StringComparer.Ordinal);
        private static readonly UnusedDerivedData _unusedDerivedData = new(0, 0);
        private static readonly UnusedDerivedData _unusedGroomData =
            new(MaximumUnusedDerivedBytes / 4, MaximumUnusedDerivedEntries / 4);
        private static readonly UnusedDerivedData _unusedFaceData =
            new(MaximumUnusedDerivedBytes / 8, MaximumUnusedDerivedEntries / 8);
        private static readonly UnusedDerivedData _unusedBodyData =
            new(MaximumUnusedDerivedBytes / 2, MaximumUnusedDerivedEntries / 2);
        private static readonly UnusedDerivedData[] UnusedDerivedPools =
            [_unusedGroomData, _unusedFaceData, _unusedBodyData, _unusedDerivedData];
        private static long _unusedDerivedBytes;
        private UnityEngine.Object[] RetainDerivedData(string key, Func<UnityEngine.Object[]> create) =>
            RetainSourceData(_derivedKeys, key, create, null);
        internal static bool RetainExistingSourceData(HashSet<string> retained, string key)
            => ExistingSourceData(retained, key) != null;
        internal static UnityEngine.Object[] ExistingSourceData(HashSet<string> retained, string key)
        {
            if (!_derivedData.TryGetValue(key, out var entry)) return null;
            if (retained.Add(key)) { RemoveUnusedDerivedData(entry); entry.Owners++; }
            return entry.Data;
        }
        internal static void RetainPreparedSourceData(HashSet<string> retained, string key, UnityEngine.Object[] data) =>
            _ = RetainSourceData(retained, key, null, data);
        internal static UnityEngine.Object[] RetainSourceData(HashSet<string> retained, string key,
            Func<UnityEngine.Object[]> create, UnityEngine.Object[] prepared)
        {
            if (!_derivedData.TryGetValue(key, out var entry))
            {
                var data = prepared ?? create();
                try
                {
                    if (data == null || data.Length == 0 || data.Any(value => !value))
                        throw new InvalidOperationException("Derived source binding construction did not return owned native data.");
                    entry = new DerivedDataEntry(key, data);
                    _derivedData.Add(key, entry);
                }
                catch { foreach (var value in data ?? []) if (value) UnityEngine.Object.Destroy(value); throw; }
            }
            else if (prepared != null)
                foreach (var value in prepared) if (value) UnityEngine.Object.Destroy(value);
            if (retained.Add(key)) { RemoveUnusedDerivedData(entry); entry.Owners++; }
            return entry.Data;
        }
        private static void RemoveUnusedDerivedData(DerivedDataEntry entry)
        {
            if (entry.Unused == null) return;
            entry.Pool.Keys.Remove(entry.Unused);
            entry.Pool.Bytes -= entry.Bytes;
            entry.Unused = null;
            _unusedDerivedBytes -= entry.Bytes;
        }
        private static void DestroyUnusedDerivedData(string key)
        {
            var entry = _derivedData[key];
            if (entry.Owners != 0)
                throw new InvalidOperationException("An active derived native binding cannot be evicted.");
            RemoveUnusedDerivedData(entry);
            foreach (var data in entry.Data) if (data) UnityEngine.Object.Destroy(data);
            _derivedData.Remove(key);
        }
        internal static void ClearUnusedDerivedData()
        {
            foreach (var pool in UnusedDerivedPools)
                while (pool.Keys.First != null) DestroyUnusedDerivedData(pool.Keys.First.Value);
        }
        private static void TrimUnusedDerivedData()
        {
            while (UnusedDerivedPools.Sum(pool => pool.Keys.Count) > MaximumUnusedDerivedEntries ||
                   _unusedDerivedBytes > MaximumUnusedDerivedBytes)
            {
                // The preferred shares add up to less than the global limit.
                // Keep reusable fitted data ahead of unclassified transients.
                DestroyUnusedDerivedData(UnusedDerivedPools.First(pool => pool.ExceedsPreferredSize).Keys.First.Value);
            }
        }
        private void ReleaseDerivedData() => ReleaseSourceData(_derivedKeys);
        internal static void ReleaseSourceData(HashSet<string> retained)
        {
            foreach (var key in retained.ToArray()) ReleaseSourceData(retained, key);
            TrimUnusedDerivedData();
        }
        private static void ReleaseSourceData(HashSet<string> retained, string key)
        {
            if (!retained.Contains(key)) return;
            var entry = _derivedData[key];
            if (entry.Owners <= 0)
                throw new InvalidOperationException("A derived native binding has no active presentation owner.");
            if (--entry.Owners == 0)
            {
                // Keep only the immutable mesh and derived binding data in this cache.
                entry.Unused = entry.Pool.Keys.AddLast(key);
                entry.Pool.Bytes += entry.Bytes;
                _unusedDerivedBytes += entry.Bytes;
                if (_characterModelsUnloading) DestroyUnusedDerivedData(key);
            }
            retained.Remove(key);
        }

        private GraphicsCharacter _graphics;
        private RulesetCharacter _actor;
        private readonly List<CharacterModelSkin> _skins = [];
        internal CustomModels.SkinMeshSource.SourceGraph _sourceGraph;
        private readonly HashSet<string> _derivedKeys = new(StringComparer.Ordinal);
        private readonly List<CharacterModelMaterial> _materials = [];
        private readonly HashSet<string> _packs = new(StringComparer.Ordinal);
        private readonly HashSet<UnityEngine.Object> _nativeSources = [];
        private readonly HashSet<UnityEngine.Object> _requiredNativeSources = [];
        private CharacterModelCatalog _catalog;
        private LOD[] _jointLods;
        private CharacterModelCatalog.PreparedSources _preparedSources, _sourcePreparationReceipt;
        private IEnumerator _sourcePreparation;
        private Coroutine _sourcePreparationCoroutine;
        private GraphicsCharacterFactoryManager _sourcePreparationFactory;
        private int _sourcePreparationRequest;
        private bool _busy, _suspended, _initializationFailed, _refreshPending, _awaitingNativeParts;
        private int _wardrobeRequestedFrame = -1;
        private int _materialRefreshDepth;
        private bool _materialRefreshPending, _materialRefreshFailed;
        private int _initializationDepth;
        internal bool IsInitializing => _initializationDepth != 0;
        internal bool IsPreparingAppearanceFit => _appearanceFit != null;
        internal bool HasPendingSourceRefresh => _refreshPending;
        internal bool WaitingForGroomGeometry => IsPreparingAppearanceFit &&
            _groomContactWork.Values.Any(work => !work.Result.IsCompleted);
        internal bool HasPendingGroomFit => _groomContactWork.Count != 0;
        internal bool IsPending => _refreshPending || IsPreparingAppearanceFit || HasPendingGroomFit ||
                                   _wardrobeRequestedFrame >= 0;
        internal bool HasSources => _skins.Count != 0 || _materials.Count != 0 || _packs.Count != 0 || _nativeSources.Count != 0;
        internal bool HasCatalogSources => _catalog != null && HasSources || _preparedSources != null || _sourcePreparation != null;
        private bool OnlySourceSnapshots => _graphics && _catalog == null && _sourceGraph == null &&
            _graphics.GetComponent<BodyShapePresentation>() is not { ReadsModelSources: true } && _materials.Count == 0 &&
            _packs.Count == 0 && _nativeSources.Count == 0 && _requiredNativeSources.Count == 0 && _derivedKeys.Count == 0 &&
            _preparedSources == null && _sourcePreparationReceipt == null && _sourcePreparation == null &&
            _sourcePreparationCoroutine == null && !_sourcePreparationFactory && _skins.All(skin => skin.IsSourceSnapshot);
        private bool SnapshotScopeCurrent => !IsInitializing && !_suspended && !_initializationFailed &&
            _materialRefreshDepth == 0 && !_materialRefreshPending && !_materialRefreshFailed;
        internal void RetireSourceSnapshots(GameObject part, IReadOnlyCollection<Component> components)
        {
            if (_busy || !SnapshotScopeCurrent || !OnlySourceSnapshots || !_graphics ||
                !ReferenceEquals(_actor, _graphics.RulesetCharacter)) return;
            var current = CustomModels.SkinMeshSource.Capture(_graphics, _skins.Select(skin => skin.Renderer));
            if (current == null || _skins.Any(skin => !current.TryGetValue(skin.Renderer, out var source) ||
                    !skin.IsCurrent(_graphics, source))) return;
            // These rows have never written a mesh, channel, palette, bounds or
            // material and have no surface/derived plan for an upper owner to read.
            _skins.RemoveAll(skin => components.Contains(skin.Renderer) ||
                part && skin.Renderer.transform.IsChildOf(part.transform));
        }
        internal bool DependsOnPart(GameObject part, IReadOnlyCollection<Component> components, IReadOnlyCollection<Material> materials) =>
            (_busy || IsInitializing) && HasSources ||
            _sourceGraph?.DependsOnPart(part, components, materials) == true ||
            _skins.Any(skin => !skin.Renderer || components.Contains(skin.Renderer) ||
                part && skin.Renderer.transform.IsChildOf(part.transform)) ||
            _materials.Any(owner => materials.Contains(owner.Material)) ||
            part && part.GetComponentsInChildren<Renderer>(true).Any(renderer =>
                renderer.sharedMaterials.Any(material => _materials.Any(owner => owner.Material == material)));
        internal void PrepareSources(CharacterModelCatalog.PreparedSources preparation)
        {
            CancelSourcePreparation();
            ReleasePreparedSources(); _preparedSources = preparation; DeferRefresh();
        }
        internal void ReleasePreparedSources()
        {
            var preparation = _preparedSources; _preparedSources = null;
            try { preparation?.Dispose(); }
            catch { _preparedSources = preparation; throw; }
        }

        internal void Bind(GraphicsCharacter graphics)
        {
            if (_graphics && !ReferenceEquals(_graphics, graphics)) CancelSourcePreparation();
            _graphics = graphics;
        }

        private void CancelSourcePreparation()
        {
            _sourcePreparationRequest++;
            var operation = _sourcePreparation;
            var coroutine = _sourcePreparationCoroutine;
            var factory = _sourcePreparationFactory;
            _sourcePreparation = null; _sourcePreparationCoroutine = null; _sourcePreparationFactory = null;
            try { if (factory && coroutine != null) factory.StopCoroutine(coroutine); }
            finally { (operation as IDisposable)?.Dispose(); }
        }

        private bool EnsurePreparedSources(GraphicsCharacter graphics, CharacterModelCatalog catalog)
        {
            if (catalog == null) { CancelSourcePreparation(); return true; }
            var factory = ServiceRepository.GetService<IGraphicsCharacterFactoryService>() as GraphicsCharacterFactoryManager;
            if (_preparedSources is { Completed: true, Failed: false } prepared && ReferenceEquals(prepared.Catalog, catalog) &&
                prepared.SourcesCurrent(factory, graphics, false)) return true;
            if (_sourcePreparationReceipt is { } receipt && ReferenceEquals(receipt.Catalog, catalog) &&
                receipt.SourcesCurrent(factory, graphics, false))
            {
                if (receipt.Completed && !receipt.Failed) return true;
                _refreshPending = false;
                SynchronizeCharacterModelRefreshPending();
                return false;
            }
            if (_sourcePreparation != null) { DeferRefresh(); return false; }
            ReleasePreparedSources();
            _sourcePreparationReceipt = null;
            if (!factory) { DeferRefresh(); return false; }
            var preparation = catalog.PrepareSources();
            preparation.CaptureSources(factory, graphics, false);
            var request = ++_sourcePreparationRequest;
            _sourcePreparationFactory = factory;
            _sourcePreparation = PrepareLiveSources(factory, graphics, preparation, request);
            try { _sourcePreparationCoroutine = factory.StartCoroutine(_sourcePreparation); }
            catch { CancelSourcePreparation(); preparation.Dispose(); throw; }
            DeferRefresh();
            return false;
        }

        private IEnumerator PrepareLiveSources(GraphicsCharacterFactoryManager factory, GraphicsCharacter graphics,
            CharacterModelCatalog.PreparedSources preparation, int request)
        {
            var requestedSources = preparation;
            bool Current() => this && factory && graphics && isActiveAndEnabled && !_characterModelsUnloading &&
                              SettingsContext.GuiModManagerInstance.EnableCustomFaces && !IsInitializing &&
                              request == _sourcePreparationRequest && ReferenceEquals(_graphics, graphics) &&
                              !factory.IsAbortingGraphicsCharacter(graphics) && requestedSources.SourcesCurrent(factory, graphics, false);
            IEnumerator operation = null;
            try
            {
                // Ensure StartCoroutine has returned its handle before completion can publish.
                yield return null;
                if (!Current()) yield break;
                CharacterModelTextureReadback.SetEnabled(true);
                operation = ObserveCharacterModelPreparation(PrepareCharacterModelAssets(factory, graphics, preparation, Current, false), () => requestedSources.Failed = true);
                while (Current() && operation.MoveNext()) yield return operation.Current;
                if (!Current()) yield break;
                if (preparation.Completed && !preparation.Failed)
                {
                    _preparedSources = preparation;
                    preparation = null;
                    DeferRefresh();
                }
                else
                {
                    // Keep failed-source metadata, not its leases, until the source changes.
                    _sourcePreparationReceipt = preparation;
                    _refreshPending = false;
                }
            }
            finally
            {
                try { (operation as IDisposable)?.Dispose(); }
                finally
                {
                    try { preparation?.Dispose(); }
                    finally
                    {
                        if (request == _sourcePreparationRequest)
                        {
                            _sourcePreparation = null; _sourcePreparationCoroutine = null; _sourcePreparationFactory = null;
                            if (!this || !factory || !graphics || !isActiveAndEnabled || _characterModelsUnloading ||
                                !SettingsContext.GuiModManagerInstance.EnableCustomFaces || IsInitializing ||
                                graphics.RulesetCharacter == null || factory.IsAbortingGraphicsCharacter(graphics))
                            {
                                _refreshPending = false;
                                if (!HasSources && _preparedSources == null) CharacterModelOwners.Remove(this);
                            }
                            SynchronizeCharacterModelRefreshPending();
                        }
                    }
                }
            }
            // Outgame has no world-ready Update drain. Publish through the normal
            // owner path only after this factory job has released its running scope.
            if (ReferenceEquals(_preparedSources, requestedSources) && requestedSources.Completed &&
                !requestedSources.Failed && Current()) RefreshCharacterModels(graphics);
        }

        internal void DeferRefresh()
        {
            _refreshPending = _characterModelRefreshPending = true;
            CharacterModelOwners.Add(this);
        }

        internal void RefreshPending()
        {
            if (!_refreshPending) return;
            RefreshCharacterModels(_graphics);
            if (_refreshPending) _characterModelRefreshPending = true;
        }

        internal void BeginMaterialRefresh()
        {
            if (_materialRefreshDepth++ == 0) _materialRefreshFailed = false;
        }

        internal void EndMaterialRefresh(bool failed)
        {
            if (_materialRefreshDepth <= 0)
                throw new InvalidOperationException("Custom material refresh has no matching owner.");
            _materialRefreshFailed |= failed;
            if (--_materialRefreshDepth != 0) return;
            var pending = _materialRefreshPending;
            _materialRefreshPending = false;
            if (pending && !_materialRefreshFailed) RefreshMaterials();
        }

        private bool TryPreparedJoint(GraphicsCharacter graphics, CharacterModelSkin head, CharacterModelSkin body,
            Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding> bindings,
            GraphicsCharacterDefinitions.BodyPart donorPart, Mesh headBasis, Mesh bodyBasis)
        {
            if (_catalog == null || !_catalog.HasJointAttachments(head.Fingerprint) || head.Source.ClothOwner || body.Source.ClothOwner) return false;
            try
            {
                var selected = _catalog.JointForPart(head.Fingerprint, body.Fingerprint, headBasis, bodyBasis, donorPart);
                var declaration = selected.Declaration; var target = selected.Mesh; if (declaration == null || !target || !JointPeriodicSamplers(head.Renderer)) return false;
                var hb = head.Renderer.bones; var bb = body.Renderer.bones;
                var hp = headBasis.bindposes; var bp = bodyBasis.bindposes;
                if (hb.Length != hp.Length || bb.Length != bp.Length) return false;
                var frame = new Matrix4x4(); for (var i = 0; i < 16; i++) frame[i] = declaration.headToBody[i];
                var palette = hb.Concat(declaration.donorBones.Select(i => bb[i])).ToArray();
                var common = 0;
                for (var i = 0; i < declaration.bodyToHead.Length; i++)
                {
                    var index = declaration.bodyToHead[i]; if (index < 0) continue;
                    if (index >= palette.Length || !bb[i] || !ReferenceEquals(palette[index], bb[i]))
                        throw new InvalidOperationException("A coupled joint's live bone reference differs from its source palette index.");
                    if (index < hp.Length)
                    {
                        if (!JointPose(hp[index], bp[i] * frame)) throw new InvalidOperationException("A coupled joint has a different live common bind frame.");
                        common++;
                    }
                }
                if (common == 0 || palette.Any(v => !v)) return false;
                var palettePoses = target.bindposes;
                if (palettePoses.Length != palette.Length) return false;
                // One live transform can have different native bind poses in the two
                // source meshes. Their distinct skinning bindings need separate slots.
                for (var index = 0; index < palette.Length; index++)
                for (var previous = 0; previous < index; previous++)
                    if (ReferenceEquals(palette[index], palette[previous]) &&
                        JointPose(palettePoses[index], palettePoses[previous])) return false;
                // Protected native samples may border the owned cut, but may not be
                // consumed inside its removed patch. PN samples are derived geometry.
                var native = ReadBodyShapeRest(headBasis);
                var original = ReadBodyShapeRest(head.Source.Original);
                var protectedBoundary = original.Cut.Points.ToHashSet();
                var removed = declaration.removedTriangles.ToHashSet();
                var retained = native.Triangles.Where((_, index) => !removed.Contains(index / 3)).ToArray();
                protectedBoundary.UnionWith(new BodyShapeCut(native.Vertices, retained).Points);
                foreach (var triangle in declaration.removedTriangles)
                for (var corner = 0; corner < 3; corner++)
                {
                    var vertex = native.Triangles[triangle * 3 + corner];
                    if (vertex >= original.Vertices.Length || protectedBoundary.Contains(native.Vertices[vertex])) continue;
                    var weight = native.Weights[vertex];
                    for (var slot = 0; slot < 4; slot++)
                        if (BodyShapeWeight(weight, slot) > 0f && IsProtectedBodyBone(hb[BodyShapeWeightIndex(weight, slot)]))
                            throw new InvalidOperationException("A coupled joint consumes a protected native articulation.");
                }
                var count = headBasis.vertexCount; var normals = target.normals; var tangents = target.tangents;
                var canonical = ReadJointCanonicalWeights(target);
                bindings.TryGetValue(head.Renderer, out var headBinding);
                headBinding ??= _catalog.BaseBinding(head.Source.Original, head.Fingerprint);
                if (headBinding != null && headBinding.Vertices.Length != count ||
                    count != head.Source.Original.vertexCount && headBinding == null)
                    throw new InvalidOperationException("A coupled receiver has no complete native-to-authored base binding.");
                var vertices = new CustomModels.SkinMeshSource.SurfaceVertex[target.vertexCount];
                var overrides = new Dictionary<int, (BoneWeight Weights, Vector3 Normal, Vector4 Tangent)>();
                for (var i = 0; i < vertices.Length; i++)
                {
                    var origin = declaration.origins[i]; var anchor = origin >= 0 ? origin : 0;
                    vertices[i] = origin >= 0 && headBinding != null ? headBinding.Vertices[origin] :
                        new CustomModels.SkinMeshSource.SurfaceVertex(anchor, Vector3.zero, Vector3.forward, Vector3.right, origin >= 0);
                    if (i >= count && vertices[i].Native && vertices[i].Sources != null)
                    {
                        var source = vertices[i];
                        vertices[i] = new CustomModels.SkinMeshSource.SurfaceVertex(source.Anchor, source.Offset,
                            source.Normal, source.Tangent, false, source.Sources, source.TangentW, source.SourceUv,
                            source.SourceSlot, source.SurfaceTriangle, source.SurfaceBary, source.GeometryTriangle, source.GeometryBary);
                    }
                    if (i >= count) overrides.Add(i, (canonical[i], normals[i], tangents[i]));
                }
                var additions = declaration.donorBones.Select(i => (body.Renderer, body.Source, i, frame)).ToArray();
                var identity = "skin-joint:coupled:1:" + head.Fingerprint + ":" + body.Fingerprint + ":" +
                    declaration.headFingerprint + ":" + declaration.bodyFingerprint + ":" + declaration.authoredFingerprint;
                var attachment = new CustomModels.SkinMeshSource.SurfaceBinding(identity, Matrix4x4.identity,
                    headBinding?.SourceTangents ?? ReadNativeRestMesh(head.Source.Original, m => m.tangents), vertices, target, overrides,
                    paletteAdditions: additions, paletteSource: (body.Renderer, body.Source, frame, declaration.bodyToHead), skinEncodingSource: headBinding, authoredBase: headBinding?.AuthoredBase);
                _catalog.RetainBundle(_packs, declaration.bundleFile);
                bindings[head.Renderer] = attachment;
                head.SetAuthored(target);
                return true;
            }
            catch (Exception e) { ReportCharacterModelError("joint-presentation", e); return false; }
        }
        private static BoneWeight[] ReadJointCanonicalWeights(Mesh mesh)
        {
            var canonical = CustomModels.SkinMeshSource.ReadSkinWeights(mesh, Enumerable.Range(0, mesh.vertexCount));
            return Enumerable.Range(0, mesh.vertexCount).Select(index => canonical[index]).ToArray();
        }

        private void PrepareJoints(GraphicsCharacter graphics,
            Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding> bindings, LOD[] jointLods)
        {
            const float weld = 0.0001f;
            var slots = graphics.ShapeSkinnedMeshRenderersPerBodySlot;
            if (slots == null) return;
            var jointSkins = SkinJoints.SelectMany(pair => new[] { pair.Receiver, pair.Donor }).Distinct()
                .ToDictionary(part => part, part =>
                {
                    var partRenderers = CharacterSkinPartRenderers(graphics, part).ToHashSet();
                    return _skins.Where(skin => partRenderers.Contains(skin.Renderer)).ToArray();
                });
            var lods = jointLods ?? SkinJointLods(graphics);
            var changes = new Dictionary<CharacterModelSkin, Dictionary<int,
                (BoneWeight Weights, Vector3 Normal, Vector4 Tangent, Vector3? DeltaNormal, Vector3? DeltaTangent)>>();
            var positions = new Dictionary<CharacterModelSkin, Dictionary<int,
                (Vector3 Original, Vector3 Position, float MaximumDistance)>>();
            var blendShapePositions = new Dictionary<CharacterModelSkin, Dictionary<int, Vector3>>();
            var repairedShading = new Dictionary<CharacterModelSkin, (Vector3[] Normals, Vector3[] Tangents)>();
            var mapped = new (int Bone, float Weight)[4];
            foreach (var head in jointSkins[BodyPart.Head])
            {
                if (NativeBodyShapeFrame(head.Authored) < 0) continue;
                var repair = ReadBodyShapeRest(head.Authored).RepairedShading;
                if (repair.Normals != null) repairedShading.Add(head, repair);
            }
            var dependencies = new Dictionary<CharacterModelSkin, List<string>>();
            var coupled = new HashSet<CharacterModelSkin>();
            // Resolve every declaration against the immutable initial authored bases.
            // A Body receiver may also be the donor of a Head joint in this refresh.
            var jointBases = _skins.ToDictionary(skin => skin, skin => skin.Authored);
            foreach (var receiver in _skins.Where(skin => _catalog?.HasJointAttachments(skin.Fingerprint) == true && IsJointSkin(skin.Renderer)))
            foreach (var donorPart in _catalog.JointDonorParts(receiver.Fingerprint))
            {
                var donors = CharacterPartRenderers(slots, donorPart)
                    .Concat(CharacterPartRenderers(graphics.ArmorSkinnedMeshRenderersPerBodySlot, donorPart)).ToHashSet();
                foreach (var donor in _skins.Where(skin => skin != receiver && donors.Contains(skin.Renderer) && IsJointSkin(skin.Renderer)))
                {
                    if (coupled.Contains(receiver)) break;
                    if (lods.Length != 0 && !lods.Any(lod => lod.renderers.Contains(receiver.Renderer) && lod.renderers.Contains(donor.Renderer))) continue;
                    if (TryPreparedJoint(graphics, receiver, donor, bindings, donorPart, jointBases[receiver], jointBases[donor])) coupled.Add(receiver);
                }
            }
            foreach (var (receiver, donor) in SkinJoints)
            foreach (var head in jointSkins[receiver])
            foreach (var body in jointSkins[donor])
            {
                if (head == body) continue;
                if (lods.Length != 0 && !lods.Any(lod => lod.renderers.Contains(head.Renderer) && lod.renderers.Contains(body.Renderer))) continue;
                if (coupled.Contains(head)) continue;
                // Retopology requires its original source map. A joint must not
                // invent authored-count identity anchors for a smaller native source.
                if (head.Authored.vertexCount != head.Source.Original.vertexCount && !bindings.ContainsKey(head.Renderer) ||
                    body.Authored.vertexCount != body.Source.Original.vertexCount && !bindings.ContainsKey(body.Renderer)) continue;
                var hRest = ReadBodyShapeRest(head.Authored); var bRest = ReadBodyShapeRest(body.Authored);
                if (!TrySkinPaletteFrame(head.RestBones, hRest.BindPoses, body.RestBones, bRest.BindPoses,
                        out var hToBody, out var bToH, out var hToB)) continue;
                var normalToHead = hToBody.transpose;
                var toHead = hToBody.inverse;
                var headDistanceScale = Mathf.Sqrt(((Vector3)toHead.GetColumn(0)).sqrMagnitude +
                    ((Vector3)toHead.GetColumn(1)).sqrMagnitude + ((Vector3)toHead.GetColumn(2)).sqrMagnitude);
                var paired = false;
                foreach (var correspondence in hRest.MatchCut(bRest, hToBody, weld))
                {
                    var vertex = correspondence.Key;
                    var matches = correspondence.Value.Vertices;
                    var first = matches[0];
                    // Prefer the body's existing influences; both palettes must already contain every selected bone.
                    var donorWeight = bRest.Weights[first];
                    BoneWeight hWeight, bWeight;
                    if (!Remap(donorWeight, null, bRest.BindPoses.Length, out bWeight) ||
                        !Remap(donorWeight, bToH, hRest.BindPoses.Length, out hWeight))
                    {
                        var receiverWeight = hRest.Weights[vertex];
                        if (!Remap(receiverWeight, null, hRest.BindPoses.Length, out hWeight) ||
                            !Remap(receiverWeight, hToB, bRest.BindPoses.Length, out bWeight)) continue;
                    }
                    var bNormal = bRest.Normals[first];
                    var hNormal = normalToHead.MultiplyVector(bNormal);
                    var hDelta = hRest.Muscular == null ? (Vector3?)null : MuscleNormal(head, hRest, vertex);
                    var bDelta = bRest.Muscular == null ? (Vector3?)null : bRest.MuscularNormals[first];
                    if (hDelta.HasValue && bDelta.HasValue) hDelta = normalToHead.MultiplyVector(bDelta.Value);
                    Add(head, hRest, vertex, hWeight, hNormal, hDelta);
                    if (hRest.Muscular != null && bRest.Muscular != null)
                    {
                        var muscular = toHead.MultiplyVector(bRest.Muscular[first]);
                        if (!muscular.Equals(hRest.Muscular[vertex]))
                        {
                            if (!blendShapePositions.TryGetValue(head, out var overrides)) blendShapePositions.Add(head, overrides = []);
                            if (overrides.TryGetValue(vertex, out var old))
                            {
                                if ((old - muscular).sqrMagnitude > weld * weld * headDistanceScale * headDistanceScale)
                                    throw new InvalidOperationException("A shared skin boundary has conflicting adjacent muscle positions.");
                            }
                            else overrides.Add(vertex, muscular);
                        }
                    }
                    var position = toHead.MultiplyPoint3x4(bRest.Vertices[first]);
                    if (!position.Equals(hRest.Vertices[vertex]))
                    {
                        if (!positions.TryGetValue(head, out var overrides)) positions.Add(head, overrides = []);
                        var declaration = (hRest.Vertices[vertex], position, correspondence.Value.MaximumDistance * headDistanceScale);
                        if (overrides.TryGetValue(vertex, out var old))
                        {
                            if ((old.Position - position).sqrMagnitude > weld * weld * headDistanceScale * headDistanceScale)
                                throw new InvalidOperationException("A shared skin boundary has conflicting adjacent positions.");
                        }
                        else overrides.Add(vertex, declaration);
                    }
                    foreach (var target in matches) Add(body, bRest, target, bWeight, bNormal, bDelta);
                    paired = true;
                }
                if (!paired) continue;
                var frameKey = string.Join(",", Enumerable.Range(0, 16).Select(component =>
                    hToBody[component].ToString("R", System.Globalization.CultureInfo.InvariantCulture)));
                var pairKey = head.Fingerprint + ":" + CharacterModelFingerprint(head.Authored) + ":" +
                    body.Fingerprint + ":" + CharacterModelFingerprint(body.Authored) + ":" +
                    frameKey + ":" + string.Join(",", bToH) + ":" + string.Join(",", hToB);
                RecordDependency(head, pairKey);
                RecordDependency(body, pairKey);
            }
            foreach (var skin in repairedShading.Keys)
                if (!changes.ContainsKey(skin)) changes.Add(skin, []);
            foreach (var row in changes)
            {
                var skin = row.Key;
                var baseline = skin.Authored;
                var rest = ReadBodyShapeRest(baseline);
                positions.TryGetValue(skin, out var positionOverrides);
                blendShapePositions.TryGetValue(skin, out var blendShapePositionOverrides);
                repairedShading.TryGetValue(skin, out var frameRepair);
                if (frameRepair.Normals == null && positionOverrides == null && blendShapePositionOverrides == null && !row.Value.Any(pair => !rest.Weights[pair.Key].Equals(pair.Value.Weights) ||
                    !rest.Normals[pair.Key].Equals(pair.Value.Normal) || rest.Tangents.Length == rest.Vertices.Length && !rest.Tangents[pair.Key].Equals(pair.Value.Tangent) ||
                    pair.Value.DeltaNormal.HasValue && !rest.MuscularNormals[pair.Key].Equals(pair.Value.DeltaNormal.Value) ||
                    pair.Value.DeltaTangent.HasValue && !rest.MuscularTangents[pair.Key].Equals(pair.Value.DeltaTangent.Value))) continue;
                // Only joints that write to this mesh affect the retained result.
                var dependency = dependencies.TryGetValue(skin, out var pairs)
                    ? string.Join("|", pairs.OrderBy(value => value, StringComparer.Ordinal))
                    : string.Empty;
                var key = "skin-joint:6:" + skin.Fingerprint + ":" + CharacterModelFingerprint(baseline) + ":" +
                          (frameRepair.Normals != null) + ":" + dependency;
                var retained = RetainDerivedData(key, () =>
                {
                    Mesh readable = null, owned = null;
                    try
                    {
                        readable = baseline.isReadable ? baseline : ReadNativeRestMesh(baseline, native =>
                        {
                            var clone = UnityEngine.Object.Instantiate(native);
                            try
                            {
                                clone.name = baseline.name;
                                clone.bounds = baseline.bounds;
                                clone.bindposes = rest.BindPoses;
                                clone.boneWeights = rest.Weights;
                                CopyFrames(baseline, clone, null, shading: frameRepair);
                                return clone;
                            }
                            catch
                            {
                                UnityEngine.Object.Destroy(clone);
                                throw;
                            }
                        });
                        if (baseline.isReadable && frameRepair.Normals != null)
                        {
                            // The face's frame correction forms the source for the attachment.
                            // Boundary validation then only sees changes at the matched cut.
                            readable = UnityEngine.Object.Instantiate(baseline);
                            readable.name = baseline.name;
                            CopyFrames(baseline, readable, null, shading: frameRepair);
                        }
                        if (row.Value.Count == 0) return [readable];

                        owned = UnityEngine.Object.Instantiate(readable);
                        owned.name = baseline.name;
                        var weights = (BoneWeight[])rest.Weights.Clone();
                        var normals = (Vector3[])rest.Normals.Clone();
                        var tangents = (Vector4[])rest.Tangents.Clone();
                        foreach (var pair in row.Value)
                        {
                            weights[pair.Key] = pair.Value.Weights; normals[pair.Key] = pair.Value.Normal;
                            if (tangents.Length == weights.Length) tangents[pair.Key] = pair.Value.Tangent;
                        }
                        owned.boneWeights = weights; owned.normals = normals;
                        if (tangents.Length == weights.Length) owned.tangents = tangents;
                        if (positionOverrides != null)
                        {
                            var positionArray = (Vector3[])rest.Vertices.Clone();
                            var bounds = owned.bounds;
                            foreach (var pair in positionOverrides)
                            { positionArray[pair.Key] = pair.Value.Position; bounds.Encapsulate(pair.Value.Position); }
                            owned.vertices = positionArray;
                            owned.bounds = bounds;
                        }
                        if (blendShapePositionOverrides != null ||
                            row.Value.Values.Any(value => value.DeltaNormal.HasValue || value.DeltaTangent.HasValue))
                            CopyFrames(readable, owned, row.Value, blendShapePositionOverrides);
                        CustomModels.SkinMeshSource.VerifySkinEncoding(owned, row.Value.ToDictionary(pair => pair.Key, pair => pair.Value.Weights));
                        return readable == baseline ? [owned] : [owned, readable];
                    }
                    catch
                    {
                        if (owned) UnityEngine.Object.Destroy(owned);
                        if (readable && readable != baseline) UnityEngine.Object.Destroy(readable);
                        throw;
                    }
                });
                var replacement = (Mesh)retained[0];
                if (row.Value.Count == 0)
                {
                    skin.SetAuthored(replacement, key);
                    continue;
                }
                var boundarySource = retained.Length == 1 ? baseline : (Mesh)retained[1];
                bindings.TryGetValue(skin.Renderer, out var binding);
                binding ??= _catalog?.BaseBinding(skin.Source.Original, skin.Fingerprint);
                var vertices = binding?.Vertices ?? Enumerable.Range(0, baseline.vertexCount)
                    .Select(index => new CustomModels.SkinMeshSource.SurfaceVertex(index, Vector3.zero, Vector3.forward, Vector3.right, true)).ToArray();
                var canonicalWeights = CustomModels.SkinMeshSource.ReadSkinWeights(replacement, row.Value.Keys);
                var declared = row.Value.ToDictionary(pair => pair.Key,
                    pair => (canonicalWeights[pair.Key], pair.Value.Normal, pair.Value.Tangent));
                Dictionary<int, (Vector3, Vector3)> declaredBlendShapePositions = null;
                if (blendShapePositionOverrides != null)
                {
                    var muscle = ReadBodyShapeRest(boundarySource).Muscular;
                    declaredBlendShapePositions = blendShapePositionOverrides.ToDictionary(pair => pair.Key,
                        pair => (muscle[pair.Key], pair.Value));
                }
                var nativeFrame = NativeBodyShapeFrame(boundarySource);
                var sourceTangents = binding?.SourceTangents ??
                    (BodyShapeRestCache.TryGetValue(skin.Source.Original, out var originalRest)
                        ? originalRest.Tangents
                        : ReadNativeRestMesh(skin.Source.Original, mesh => mesh.tangents));
                bindings[skin.Renderer] = new CustomModels.SkinMeshSource.SurfaceBinding(binding?.Fingerprint ?? skin.Fingerprint,
                    binding?.RendererToPrefab ?? Matrix4x4.identity, sourceTangents, vertices,
                    boundarySource, declared, nativeFrame >= 0 ? boundarySource.GetBlendShapeName(nativeFrame) : null,
                    positionOverrides, null, declaredBlendShapePositions, skinEncodingSource: binding, authoredBase: binding?.AuthoredBase);
                skin.SetAuthored(replacement, key);
            }
            return;

            void RecordDependency(CharacterModelSkin skin, string pairKey)
            {
                if (!dependencies.TryGetValue(skin, out var pairs)) dependencies.Add(skin, pairs = []);
                pairs.Add(pairKey);
            }

            Vector3 MuscleNormal(CharacterModelSkin skin, BodyShapeRest rest, int vertex) =>
                repairedShading.TryGetValue(skin, out var repair) ? repair.Normals[vertex] : rest.MuscularNormals[vertex];

            bool Remap(BoneWeight source, int[] indices, int targetCount, out BoneWeight result)
            {
                result = default;
                var count = 0;
                var merged = false;
                for (var influence = 0; influence < 4; influence++)
                {
                    var weight = BodyShapeWeight(source, influence);
                    if (weight <= 0f) continue;
                    var index = BodyShapeWeightIndex(source, influence);
                    if (index < 0 || indices != null && index >= indices.Length) return false;
                    var bone = indices == null ? index : indices[index];
                    if (bone < 0 || bone >= targetCount) return false;
                    // Several source slots can resolve to the same target bind frame.
                    var slot = 0;
                    while (slot < count && mapped[slot].Bone != bone) slot++;
                    if (slot == count) mapped[count++] = (bone, weight);
                    else
                    {
                        merged = true;
                        mapped[slot].Weight += weight;
                    }
                }
                if (count == 0) return false;
                if (merged)
                    Array.Sort(mapped, 0, count, Comparer<(int Bone, float Weight)>.Create((a, b) => b.Weight.CompareTo(a.Weight)));
                Array.Clear(mapped, count, mapped.Length - count);
                result = new BoneWeight { boneIndex0 = mapped[0].Bone, boneIndex1 = mapped[1].Bone,
                    boneIndex2 = mapped[2].Bone, boneIndex3 = mapped[3].Bone, weight0 = mapped[0].Weight,
                    weight1 = mapped[1].Weight, weight2 = mapped[2].Weight, weight3 = mapped[3].Weight };
                return true;
            }
            void Add(CharacterModelSkin skin, BodyShapeRest rest, int vertex, BoneWeight weight, Vector3 normal, Vector3? deltaNormal)
            {
                if (!changes.TryGetValue(skin, out var values)) changes.Add(skin, values = []);
                var tangent = rest.Tangents.Length == rest.Vertices.Length ? rest.Tangents[vertex] : Vector4.zero;
                var oldTangent = (Vector3)tangent;
                var newTangent = Quaternion.FromToRotation(rest.Normals[vertex], normal) * oldTangent;
                tangent = new Vector4(newTangent.x, newTangent.y, newTangent.z, tangent.w);
                Vector3? deltaTangent = null;
                if (deltaNormal.HasValue && rest.Muscular != null)
                {
                    var oldNormal = rest.Normals[vertex] + MuscleNormal(skin, rest, vertex);
                    var posedTangent = oldTangent + (repairedShading.TryGetValue(skin, out var repair)
                        ? repair.Tangents[vertex] : rest.MuscularTangents[vertex]);
                    deltaTangent = Quaternion.FromToRotation(oldNormal, normal + deltaNormal.Value) * posedTangent - newTangent;
                }
                if (values.TryGetValue(vertex, out var existing))
                {
                    if (!existing.Weights.Equals(weight) || (existing.Normal - normal).sqrMagnitude > weld * weld ||
                        existing.DeltaNormal.HasValue != deltaNormal.HasValue || deltaNormal.HasValue &&
                        (existing.DeltaNormal.Value - deltaNormal.Value).sqrMagnitude > weld * weld)
                        throw new InvalidOperationException("A shared skin boundary has conflicting adjacent surface attributes.");
                    return;
                }
                values.Add(vertex, (weight, normal, tangent, deltaNormal, deltaTangent));
            }


            void CopyFrames(Mesh source, Mesh target, Dictionary<int,
                (BoneWeight Weights, Vector3 Normal, Vector4 Tangent, Vector3? DeltaNormal, Vector3? DeltaTangent)> overrides,
                IReadOnlyDictionary<int, Vector3> musclePositions = null,
                (Vector3[] Normals, Vector3[] Tangents) shading = default)
            {
                target.ClearBlendShapes();
                if (source.blendShapeCount == 0) return;
                using var buffers = CharacterModelMeshData.Frame.Rent(source.vertexCount);
                var positions = buffers.Positions;
                var normals = buffers.Normals;
                var tangents = buffers.Tangents;
                var nativeFrame = NativeBodyShapeFrame(source);
                for (var shape = 0; shape < source.blendShapeCount; shape++)
                for (var frame = 0; frame < source.GetBlendShapeFrameCount(shape); frame++)
                {
                    var name = source.GetBlendShapeName(shape); var value = source.GetBlendShapeFrameWeight(shape, frame);
                    source.GetBlendShapeFrameVertices(shape, frame, positions, normals, tangents);
                    if (shape == nativeFrame && shading.Normals != null)
                        for (var index = 0; index < normals.Length; index++)
                        {
                            normals[index] = shading.Normals[index] * (value / 100f);
                            tangents[index] = shading.Tangents[index] * (value / 100f);
                        }
                    if (shape == nativeFrame && overrides != null) foreach (var pair in overrides)
                    {
                        if (pair.Value.DeltaNormal.HasValue) normals[pair.Key] = pair.Value.DeltaNormal.Value * (value / 100f);
                        if (pair.Value.DeltaTangent.HasValue) tangents[pair.Key] = pair.Value.DeltaTangent.Value * (value / 100f);
                    }
                    if (shape == nativeFrame && musclePositions != null)
                        foreach (var pair in musclePositions) positions[pair.Key] = pair.Value * (value / 100f);
                    target.AddBlendShapeFrame(name, value, positions, normals, tangents);
                }
            }
        }

        private readonly struct FaceAgeFrame(Vector3 eyes, Vector3 across, Vector3 up, Vector3 forward,
            float scale, float noseHeight, float lipHeight, float noseWidth, float lipWidth)
        {
            internal readonly Vector3 Eyes = eyes;
            internal readonly Vector3 Across = across;
            internal readonly Vector3 Up = up;
            internal readonly Vector3 Forward = forward;
            internal readonly float Scale = scale;
            internal readonly float NoseHeight = noseHeight;
            internal readonly float LipHeight = lipHeight;
            internal readonly float NoseWidth = noseWidth;
            internal readonly float LipWidth = lipWidth;

            internal Vector4 Landmarks => new(NoseHeight, LipHeight, NoseWidth, LipWidth);

            internal Matrix4x4 AnatomicalCoordinates(Matrix4x4 toHead)
            {
                var frame = Matrix4x4.identity;
                frame.SetRow(0, Row(Across, Eyes) / Scale);
                frame.SetRow(1, Row(Up, Eyes) / Scale);
                frame.SetRow(2, Row(Forward, Eyes) / Scale);
                return frame * toHead;

                static Vector4 Row(Vector3 axis, Vector3 origin) => new(axis.x, axis.y, axis.z, -Vector3.Dot(axis, origin));
            }
        }

        private FaceAgeFrame _faceAgeFrame;
        private readonly Dictionary<Material, FaceAgeColorSurface> _faceAgeMaterials = [];
        private readonly HashSet<Material> _activeFaceAgeMaterials = [];
        private readonly List<Material> _faceAgeSlots = [];
        private readonly GroomWardrobe _groomWardrobe = new();
        private static readonly Dictionary<string, GroomContactOperation> SharedGroomContactWork = new(StringComparer.Ordinal);
        private static readonly HashSet<string> PreparedGroomContact = new(StringComparer.Ordinal);
        private static readonly long AppearancePreparationBudget = Stopwatch.Frequency / 500;
        private static int _appearancePreparationFrame = -1;
        private static long _appearancePreparationStarted;
        private readonly Dictionary<string, GroomContactOperation> _groomContactWork = new(StringComparer.Ordinal);
        private AppearanceFit _appearanceFit;

        private sealed class AppearanceFit(
            Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding> bindings)
        {
            internal readonly Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding> Bindings = bindings;
            internal List<(CharacterModelSkin Skin, string Key)> Grooms { get; private set; }
            internal Dictionary<SkinnedMeshRenderer, string[]> FaceExpressions { get; private set; }
            internal CustomModels.SkinMeshSource.SourceGraph PreparedGraph { get; private set; }
            internal bool FaceAgePrepared { get; private set; }
            internal bool JointsPending { get; private set; } = true;
            internal int PreparedFrame { get; private set; } = Time.frameCount;

            internal void CompleteJointPreparation()
            {
                JointsPending = false;
                HoldPreparationFrame();
            }

            internal void CompleteGroomPreparation(List<(CharacterModelSkin Skin, string Key)> groomsToFit)
            {
                Grooms = groomsToFit;
                HoldPreparationFrame();
            }

            internal void CompleteAgePreparation(Dictionary<SkinnedMeshRenderer, string[]> faceExpressions)
            {
                FaceExpressions = faceExpressions;
                FaceAgePrepared = true;
                HoldPreparationFrame();
            }

            internal void HoldPreparedGraph(CustomModels.SkinMeshSource.SourceGraph graph)
            {
                PreparedGraph = graph;
                HoldPreparationFrame();
            }

            internal void HoldPreparationFrame() => PreparedFrame = Time.frameCount;
        }

        private sealed class GroomContactOperation(Mesh source, Mesh originalCloth, Task<GroomContactGeometry> result,
            CancellationTokenSource cancellation)
        {
            internal readonly Mesh Source = source;
            internal readonly Mesh OriginalCloth = originalCloth;
            internal readonly Task<GroomContactGeometry> Result = result;
            internal readonly CancellationTokenSource Cancellation = cancellation;
            internal ExceptionDispatchInfo PreparationFailure;
            internal int Owners;
            internal bool CanPrepare => Source && Result.Status == TaskStatus.RanToCompletion && PreparationFailure == null;
        }

        private bool GroomContactReady => _groomContactWork.Count != 0 &&
                                         _groomContactWork.All(pair => _derivedData.ContainsKey(pair.Key) ||
                                             pair.Value.Result.IsCompleted && !pair.Value.CanPrepare);
        private bool AppearanceFitReady => _appearanceFit is { } fit && fit.PreparedFrame != Time.frameCount &&
                                           _equipmentContactWork is not { Result.IsCompleted: false } &&
                                           (fit.PreparedGraph != null || fit.Grooms == null ||
                                            !fit.FaceAgePrepared && UsesStagedAppearanceFit(_graphics) ||
                                            !HasPendingGroomFit || GroomContactReady);

        private static bool HasAppearancePreparationTime => _appearancePreparationFrame != Time.frameCount ||
            Stopwatch.GetTimestamp() - _appearancePreparationStarted < AppearancePreparationBudget;

        private static void BeginAppearancePreparationSlice()
        {
            if (_appearancePreparationFrame == Time.frameCount) return;
            _appearancePreparationFrame = Time.frameCount;
            _appearancePreparationStarted = Stopwatch.GetTimestamp();
        }

        private void LateUpdate()
        {
            if (_suspended || _busy) return;
            if ((_awaitingNativeParts || IsPreparingAppearanceFit || HasPendingGroomFit) && _graphics && !IsInitializing &&
                !_characterModelsUnloading && !DeferCharacterModelRefresh &&
                !CharacterModelCreations.ContainsKey(_graphics) &&
                HasAppearancePreparationTime)
            {
                var ready = _awaitingNativeParts
                    ? _graphics.GetComponent<BodyShapePresentation>()?.NativePartsRetiring(_graphics) != true
                    : AppearanceFitReady || !IsPreparingAppearanceFit && GroomContactReady;
                if (ready)
                {
                    BeginAppearancePreparationSlice();
                    RefreshCharacterModels(_graphics);
                }
                else if (!_awaitingNativeParts) PrepareCompletedGroomContact();
            }

            if (_wardrobeRequestedFrame >= 0 && _wardrobeRequestedFrame != Time.frameCount &&
                _graphics && !IsInitializing && !IsPreparingAppearanceFit && !HasPendingGroomFit &&
                !_refreshPending && !_characterModelsUnloading && !DeferCharacterModelRefresh &&
                !CharacterModelCreations.ContainsKey(_graphics) && HasAppearancePreparationTime)
            {
                BeginAppearancePreparationSlice();
                _wardrobeRequestedFrame = -1;
                try { ApplyGroomWardrobe(); }
                catch (Exception exception) { ReportCharacterModelError("groom wardrobe", exception); }
                finally { SynchronizeCharacterModelRefreshPending(); }
            }

            _groomWardrobe.Apply();
        }

        private void PrepareCompletedGroomContact()
        {
            // Several light detail levels can fit in one frame. Keep publication
            // on a separate frame and stop preparing once this slice is spent.
            var batch = UsesStagedAppearanceFit(_graphics);
            foreach (var pair in _groomContactWork)
            {
                var work = pair.Value;
                if (!work.CanPrepare || _derivedData.ContainsKey(pair.Key)) continue;
                // Unity mesh creation and cloth binding can run a detail level at a time.
                // Publish the complete set of levels together through Refresh.
                BeginAppearancePreparationSlice();
                _appearanceFit?.HoldPreparationFrame();
                try
                {
                    RetainSourceData(PreparedGroomContact, pair.Key,
                        () => CreateGroomContactData(pair.Key, work.Source, work.OriginalCloth,
                            work.Result.GetAwaiter().GetResult()), null);
                }
                catch (Exception exception) { work.PreparationFailure = ExceptionDispatchInfo.Capture(exception); }
                if (!batch || !HasAppearancePreparationTime) return;
            }
        }

        private static UnityEngine.Object[] CreateGroomContactData(string key, Mesh source, Mesh cloth,
            GroomContactGeometry geometry)
        {
            var fitted = ApplyGroomContact(source, geometry);
            if (!fitted) return [new TextAsset("null")];
            try
            {
                if (cloth)
                    GroomBindings.GetValue(fitted, mesh =>
                        CreateAuthoredBaseBinding(cloth, mesh, key, fixedClothOffsets: true));
                return [fitted];
            }
            catch
            {
                UnityEngine.Object.Destroy(fitted);
                throw;
            }
        }

        private void RefreshGroomWardrobe()
        {
            if (!UsesCompleteCharacterModels || _faceAgeFrame.Scale <= 0f) return;
            if (UsesStagedAppearanceFit(_graphics))
            {
                // Contact with the new equipment can generate a contour texture. Give it
                // a slice of its own after publishing the new face and cloth sources.
                if (_wardrobeRequestedFrame < 0)
                {
                    _wardrobeRequestedFrame = Time.frameCount;
                    _characterModelRefreshPending = true;
                }
                return;
            }

            ApplyGroomWardrobe();
        }

        private void ApplyGroomWardrobe()
        {
            if (!UsesCompleteCharacterModels || _faceAgeFrame.Scale <= 0f) return;
            _groomWardrobe.Refresh(_graphics, CharacterModelLodStates.TryGetValue(_graphics, out var lod) ?
                lod.Levels : SkinJointLods(_graphics), _skins, _faceAgeFrame.AnatomicalCoordinates(Matrix4x4.identity),
                _faceAgeFrame.LipHeight);
        }

        private static bool TryFaceAgeFrame(GraphicsCharacter graphics, CharacterModelSkin skin, out FaceAgeFrame frame)
        {
            frame = default;
            var bones = skin.Renderer.bones;
            var bind = skin.Source.Original.bindposes;
            if (bones.Length != bind.Length) return false;
            var head = Array.FindIndex(bones, bone => bone && bone.name == "Bip001 Head");
            var left = Array.FindIndex(bones, bone => bone && bone.name == "b_eyelid_lower_L");
            var right = Array.FindIndex(bones, bone => bone && bone.name == "b_eyelid_lower_R");
            var leftNostril = Array.FindIndex(bones, bone => bone && bone.name == "b_nostril_L");
            var rightNostril = Array.FindIndex(bones, bone => bone && bone.name == "b_nostril_R");
            var lip = Array.FindIndex(bones, bone => bone && bone.name == "b_lip_upper_C");
            var corner = Array.FindIndex(bones, bone => bone && bone.name == "b_lip_corner_L");
            if (head < 0 || left < 0 || right < 0 || leftNostril < 0 || lip < 0 || corner < 0) return false;

            Vector3 Point(int index) => bind[head].MultiplyPoint3x4(bind[index].inverse.GetColumn(3));

            var eyes = (Point(left) + Point(right)) * .5f;
            var span = Point(left) - Point(right);
            if (span.sqrMagnitude < 1e-6f) return false;
            var across = span.normalized;
            // Convert the model's vertical direction to head bind space. A head bone's Y axis can point forward.
            var modelUp = skin.Renderer.transform.worldToLocalMatrix.MultiplyVector(graphics.transform.up);
            var up = Vector3.ProjectOnPlane(bind[head].MultiplyVector(modelUp), across).normalized;
            var forward = Vector3.Cross(across, up);
            var nostril = Point(leftNostril);
            var lips = Point(lip);
            var noseOffset = (rightNostril >= 0 ? (nostril + Point(rightNostril)) * .5f : nostril) - eyes;
            if (Vector3.Dot(forward, noseOffset) < 0f) forward = -forward;
            var scale = span.magnitude * .5f;
            var noseHeight = Vector3.Dot(noseOffset, up) / scale;
            var lipHeight = Vector3.Dot(lips - eyes, up) / scale;
            var noseWidth = rightNostril >= 0
                ? Mathf.Abs(Vector3.Dot(nostril - Point(rightNostril), across)) / (2f * scale)
                : Mathf.Abs(Vector3.Dot(nostril - lips, across)) / scale;
            var lipWidth = Mathf.Abs(Vector3.Dot(Point(corner) - lips, across)) / scale;
            frame = new FaceAgeFrame(eyes, across, up, forward, scale, noseHeight, lipHeight,
                Mathf.Clamp(noseWidth, .25f, .78f), Mathf.Clamp(lipWidth, .52f, 1.25f));
            return forward.sqrMagnitude > .9f && noseHeight < 0f && lipHeight < noseHeight;
        }

        private void PrepareFaceAndGroomFit(GraphicsCharacter graphics, LOD[] levels,
            Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding> bindings,
            List<(CharacterModelSkin Skin, string Key)> deferred = null)
        {
            var faceRenderers = FacialAgeRenderers(graphics).ToHashSet();
            var heads = _skins.Where(skin => faceRenderers.Contains(skin.Renderer)).ToArray();
            var headFrames = new Dictionary<Transform, (FaceAgeFrame Frame, string Source)>();
            var faces = new Dictionary<CharacterModelSkin, (Transform Bone, Matrix4x4 Bind)>();
            foreach (var head in heads)
            {
                var renderer = head.Renderer;
                var bones = renderer.bones;
                var index = Array.FindIndex(bones, bone => bone && bone.name == "Bip001 Head");
                var poses = head.Authored.bindposes;
                if (index < 0 || index >= poses.Length) continue;
                var bone = bones[index];
                faces.Add(head, (bone, poses[index]));
                // Lower detail skins can omit the facial bones while sharing the same head bone.
                if (!headFrames.ContainsKey(bone) && TryFaceAgeFrame(graphics, head, out var frame))
                    headFrames.Add(bone, (frame, head.Fingerprint));
            }
            foreach (var pair in faces)
            {
                var head = pair.Key;
                var (bone, bind) = pair.Value;
                if (!headFrames.TryGetValue(bone, out var reference)) continue;
                if (head.Source.ClothOwner) continue;
                var frame = reference.Frame;
                var source = head.Authored;
                var surfaceSlots = SurfaceSubMeshes(source, head.Renderer, true);
                var key = $"{NoseSurfaceKeyPrefix}3:{head.AuthoredIdentity}:{reference.Source}:{string.Join(",", surfaceSlots)}";
                var repaired = RetainDerivedData(key, () =>
                {
                    var mesh = RepairNoseSurface(source, ReadSurfaceTriangles(source, surfaceSlots),
                        frame.AnatomicalCoordinates(bind), frame.NoseHeight, frame.NoseWidth);
                    return mesh ? [mesh] : [new TextAsset("null")];
                })[0] as Mesh;
                if (repaired) head.SetAuthored(repaired, key);
            }
            if (headFrames.Count == 0 || !SettingsContext.GuiModManagerInstance.EnableCustomFaces)
            {
                CancelGroomContact();
                return;
            }

            var grooms = GroomRenderers(graphics.ShapeSkinnedMeshRenderersPerBodySlot).GroupBy(entry => entry.Renderer)
                .ToDictionary(entries => entries.Key, entries => entries.Any(entry => entry.Beard));
            var surfaces = new Dictionary<CharacterModelSkin, (BodyShapeRest SkinRest, Lazy<ContactSurface> Surface)>();
            var requested = new HashSet<string>(StringComparer.Ordinal);
            void WaitForFit(CharacterModelSkin skin, string key)
            {
                requested.Add(key);
                deferred?.Add((skin, key));
            }
            if (CharacterModelLodStates.TryGetValue(graphics, out var lodState)) levels = lodState.Levels;
            var primaryGrooms = levels.Length == 0 ? [] : levels[0].renderers.ToHashSet();
            var nativeFits = new Dictionary<(bool Beard, string Shape), float>();
            if (SelectedGroomFace(graphics.RulesetCharacter) is { } selected)
            {
                foreach (var part in grooms)
                {
                    var renderer = part.Key;
                    if (!primaryGrooms.Contains(renderer)) continue;
                    var mesh = renderer.sharedMesh;
                    for (var index = 0; index < mesh.blendShapeCount; index++)
                    {
                        var name = mesh.GetBlendShapeName(index);
                        var value = renderer.GetBlendShapeWeight(index);
                        if (value != 0f && BodyShapeFinite(value) && name.Length != 0 && selected.Contains(name))
                            nativeFits[(part.Value, name)] = value;
                    }
                }
            }
            var hasDefaultHeadShape = TryGetBodyShapeSelection(graphics, out var bodyShape);
            foreach (var groom in _skins)
            {
                if (!grooms.TryGetValue(groom.Renderer, out var beard) || groom.Renderer.forceRenderingOff ||
                    bindings.ContainsKey(groom.Renderer)) continue;
                var head = faces.Keys.FirstOrDefault(skin => SharesDetailLevel(levels, skin.Renderer, groom.Renderer));
                if (head == null) continue;
                var face = faces[head];
                if (!headFrames.TryGetValue(face.Bone, out var reference)) continue;
                var frame = reference.Frame;
                var groomBones = groom.Renderer.bones;
                var groomIndex = Array.IndexOf(groomBones, face.Bone);
                var source = groom.Authored;
                var poses = source.bindposes;
                if (groomIndex < 0 || groomIndex >= poses.Length) continue;
                var toSkin = face.Bind.inverse * poses[groomIndex];
                var live = groom.Renderer.sharedMesh;
                // The game's fallback morph can differ from the face option's name.
                var inheritFit = !groom.Source.ClothOwner && !primaryGrooms.Contains(groom.Renderer);
                var weights = Enumerable.Range(0, Math.Min(source.blendShapeCount, live.blendShapeCount))
                    .Where(channel => source.GetBlendShapeName(channel) == live.GetBlendShapeName(channel))
                    .Select(channel =>
                    {
                        var weight = groom.Renderer.GetBlendShapeWeight(channel);
                        // Native code applies the face morph only to LOD0. Apply the same
                        // authored fit to the rigid lower detail whenever it has the channel.
                        if (weight == 0f && inheritFit &&
                            nativeFits.TryGetValue((beard, source.GetBlendShapeName(channel)), out var fit))
                            return (Channel: channel, Weight: fit, Bake: true);
                        return (Channel: channel, Weight: weight, Bake: false);
                    })
                    .Where(shape => shape.Weight != 0f && BodyShapeFinite(shape.Weight)).ToArray();
                var channels = string.Join(",", weights.Select(shape => FormattableString.Invariant($"{shape.Channel}/{shape.Weight:R}/{shape.Bake}")));
                HashSet<int> clothRoots = null;
                var anchors = string.Empty;
                if (groom.Source.ClothOwner)
                {
                    clothRoots = CustomModels.SkinMeshSource.SourceGraph.FixedClothRenderVertices(graphics, groom.Source);
                    if (clothRoots.Count == 0) continue;
                    var mask = new byte[(source.vertexCount + 7) / 8];
                    foreach (var root in clothRoots) mask[root / 8] |= (byte)(1 << (root % 8));
                    anchors = Convert.ToBase64String(mask);
                }
                var cutout = beard && clothRoots == null ? ReadGroomCutout(groom.Renderer) : default;
                var palette = beard && clothRoots == null
                    ? BeardContactPalette(poses, groomBones, head.Authored.bindposes, head.Renderer.bones, toSkin)
                    : null;
                var protectScalpCover = !beard && inheritFit && primaryGrooms.Count > 0;
                var revision = beard ? 42 : protectScalpCover ? 54 : 49;
                var headChannel = NativeBodyShapeFrame(head.Renderer.sharedMesh);
                var headMuscle = headChannel >= 0 ? head.Renderer.GetBlendShapeWeight(headChannel) : 0f;
                if (headChannel >= 0 && hasDefaultHeadShape && graphics.BlendShapeRenderers.Contains(head.Renderer))
                    headMuscle = bodyShape.DefaultValue;
                if (!BodyShapeFinite(headMuscle)) headMuscle = 0f;
                var originalCloth = clothRoots == null ? null : groom.Source.Original;
                var key = $"{GroomContactKeyPrefix}{revision}:{groom.AuthoredIdentity}:" +
                          $"{head.AuthoredIdentity}:{reference.Source}:{groomIndex}:{channels}:{beard}:{anchors}:{cutout.Key}:" +
                          FormattableString.Invariant($"{headMuscle:R}:") +
                          (originalCloth ? groom.Fingerprint + ":" : string.Empty) +
                          (palette == null ? string.Empty : string.Join(",", palette));
                Mesh fitted;
                if (_derivedData.ContainsKey(key))
                {
                    fitted = RetainDerivedData(key, null)[0] as Mesh;
                }
                else if (_groomContactWork.TryGetValue(key, out var work))
                {
                    if (!work.Result.IsCompleted || work.CanPrepare)
                    {
                        WaitForFit(groom, key);
                        continue;
                    }
                    fitted = FinishGroomContact(key, work, source, originalCloth);
                }
                else if (SharedGroomContactWork.TryGetValue(key, out var shared))
                {
                    RetainGroomContact(key, shared);
                    WaitForFit(groom, key);
                    continue;
                }
                else
                {
                    var geometry = CaptureGroomContactGeometry(source, weights, cutout.Mask != null);
                    if (geometry == null) continue;
                    if (!surfaces.TryGetValue(head, out var contactInput))
                    {
                        var rest = ReadBodyShapeRest(head.Authored);
                        var triangles = SurfaceTriangles(head.Authored, head.Renderer, true);
                        var points = BodySurfaceAt(head.Authored, rest, headMuscle != 0f, headMuscle, headMuscle);
                        contactInput = (rest, new Lazy<ContactSurface>(() => new ContactSurface(points, triangles,
                            GroomContactReach)));
                        surfaces.Add(head, contactInput);
                    }
                    var contactRig = CaptureBeardContactRig(source, contactInput.SkinRest, palette);
                    var surface = contactInput.Surface;
                    var anatomy = frame.AnatomicalCoordinates(face.Bind);
                    var landmarks = frame.Landmarks;
                    var shapeHairEnds = !beard && clothRoots == null && source.subMeshCount == 1;
                    var cancellationSource = new CancellationTokenSource();
                    var cancellation = cancellationSource.Token;
                    // Mesh and texture access stays on the main thread. Workers receive the copied geometry.
                    var operation = Task.Run(async () =>
                    {
                        await SurfaceContactWorkers.WaitAsync(cancellation).ConfigureAwait(false);
                        try
                        {
                            cancellation.ThrowIfCancellationRequested();
                            return FitGroomContact(geometry, toSkin, surface.Value, anatomy, landmarks, beard,
                                clothRoots, cutout, contactRig, shapeHairEnds, protectScalpCover, cancellation);
                        }
                        finally { SurfaceContactWorkers.Release(); }
                    }, cancellation);
                    _ = operation.ContinueWith(faulted => _ = faulted.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    var pending = new GroomContactOperation(source, originalCloth, operation, cancellationSource);
                    SharedGroomContactWork.Add(key, pending);
                    RetainGroomContact(key, pending);
                    WaitForFit(groom, key);
                    continue;
                }
                ApplyGroomContactBinding(groom, key, fitted, bindings);
            }
            foreach (var obsolete in _groomContactWork.Keys.Where(key => !requested.Contains(key)).ToArray())
                ReleaseGroomContact(obsolete);
        }

        private Mesh FinishGroomContact(string key, GroomContactOperation work, Mesh source, Mesh originalCloth)
        {
            try
            {
                work.PreparationFailure?.Throw();
                return RetainDerivedData(key, () =>
                    CreateGroomContactData(key, source, originalCloth, work.Result.GetAwaiter().GetResult()))[0] as Mesh;
            }
            finally { ReleaseGroomContact(key); }
        }

        private static void ApplyGroomContactBinding(CharacterModelSkin groom, string key, Mesh fitted,
            Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding> bindings)
        {
            if (!fitted) return;
            if (groom.Source.ClothOwner)
            {
                // Offset the native render binding while preserving the simulation mesh and pins.
                var binding = GroomBindings.GetValue(fitted, mesh =>
                    CreateAuthoredBaseBinding(groom.Source.Original, mesh, key, fixedClothOffsets: true));
                if (binding == null) return;
                bindings.Add(groom.Renderer, binding);
            }
            groom.SetAuthored(fitted, key);
        }

        private void CancelGroomContact()
        {
            foreach (var key in _groomContactWork.Keys.ToArray()) ReleaseGroomContact(key);
        }

        private void RetainGroomContact(string key, GroomContactOperation work)
        {
            _groomContactWork.Add(key, work);
            work.Owners++;
        }

        private void ReleaseGroomContact(string key)
        {
            var work = _groomContactWork[key];
            _groomContactWork.Remove(key);
            // The preview and the portrait can request the same immutable fit.
            // A later selection retires only the caller's interest in that work.
            if (--work.Owners != 0) return;
            SharedGroomContactWork.Remove(key);
            ReleaseSourceData(PreparedGroomContact, key);
            TrimUnusedDerivedData();
            if (work.Result.IsCompleted) work.Cancellation.Dispose();
            else
            {
                work.Cancellation.Cancel();
                _ = work.Result.ContinueWith(_ => work.Cancellation.Dispose(), TaskScheduler.Default);
            }
        }

        private Dictionary<SkinnedMeshRenderer, string[]> PrepareFaceAge(GraphicsCharacter graphics,
            IReadOnlyDictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding> bindings)
        {
            if (!UsesCompleteCharacterModels) return null;
            var ageRenderers = new HashSet<SkinnedMeshRenderer>(FacialAgeRenderers(graphics));
            var frame = default(FaceAgeFrame);
            var anchor = _skins.FirstOrDefault(skin => ageRenderers.Contains(skin.Renderer) &&
                TryFaceAgeFrame(graphics, skin, out frame));
            if (anchor == null) return null;
            _faceAgeFrame = frame;
            var anchorFingerprint = CharacterModelFingerprint(anchor.Source.Original);
            var expressions = new Dictionary<SkinnedMeshRenderer, string[]>();
            string[] names = [YouthfulFace, ElderlyFace];
            foreach (var skin in _skins)
            {
                var source = skin.Authored;
                if (!ageRenderers.Contains(skin.Renderer) || !source.isReadable || skin.Source.ClothOwner) continue;
                var bones = skin.Renderer.bones;
                var head = Array.FindIndex(bones, bone => bone && bone.name == "Bip001 Head");
                var bind = source.bindposes;
                if (head < 0 || head >= bind.Length) continue;
                var boundary = bindings.TryGetValue(skin.Renderer, out var binding) ? binding.BoundaryOverrides?.Keys : null;
                var protectedVertices = boundary == null ? null : new HashSet<int>(boundary);
                var key = FaceAgeKeyPrefix + "6:" + anchorFingerprint + ":" + skin.AuthoredIdentity + ":" +
                          (protectedVertices == null
                              ? string.Empty
                              : string.Join(",", protectedVertices.OrderBy(vertex => vertex)));
                var mesh = (Mesh)RetainDerivedData(key, () => [BuildFaceAgeMesh(source, bind[head], frame, protectedVertices)])[0];
                skin.SetAuthored(mesh);
                expressions.Add(skin.Renderer, names);
            }
            return expressions;
        }

        private static Mesh BuildFaceAgeMesh(Mesh source, Matrix4x4 toHead, FaceAgeFrame frame, ISet<int> protectedVertices)
        {
            var mesh = UnityEngine.Object.Instantiate(source);
            try
            {
                mesh.name = source.name;
                var positions = source.vertices;
                var normals = source.normals;
                var tangents = source.tangents;
                var reliefScale = Mathf.Clamp(.028f, .8f * frame.Scale, 1.2f * frame.Scale);
                var headForward = toHead.inverse.MultiplyVector(frame.Forward) * reliefScale;
                var gradientToMesh = toHead.transpose;
                using var youthful = CharacterModelMeshData.Frame.Rent(positions.Length, clear: true);
                using var elderly = CharacterModelMeshData.Frame.Rent(positions.Length, clear: true);
                const float step = .01f;
                for (var vertex = 0; vertex < positions.Length; vertex++)
                {
                    if (protectedVertices?.Contains(vertex) == true) continue;
                    var point = (toHead.MultiplyPoint3x4(positions[vertex]) - frame.Eyes) / frame.Scale;
                    var x = Vector3.Dot(point, frame.Across);
                    var y = Vector3.Dot(point, frame.Up);
                    var depth = Vector3.Dot(point, frame.Forward);
                    var depthWeight = ContactFade(-.85f, -.24f, depth);
                    if (depthWeight == 0f) continue;
                    var relief = FaceAgeRelief(x, y, frame);
                    var amount = relief.AtDepth(depthWeight);
                    youthful.Positions[vertex] = headForward * amount.Young;
                    elderly.Positions[vertex] = headForward * amount.Old;
                    if ((amount.Young == 0f && amount.Old == 0f) || normals.Length != positions.Length) continue;

                    var right = FaceAgeRelief(x + step, y, frame).AtDepth(depthWeight);
                    var left = FaceAgeRelief(x - step, y, frame).AtDepth(depthWeight);
                    var upper = FaceAgeRelief(x, y + step, frame).AtDepth(depthWeight);
                    var lower = FaceAgeRelief(x, y - step, frame).AtDepth(depthWeight);
                    var front = relief.AtDepth(ContactFade(-.85f, -.24f, depth + step));
                    var back = relief.AtDepth(ContactFade(-.85f, -.24f, depth - step));
                    if (amount.Young != 0f)
                        UpdateBasis(vertex, youthful, right.Young - left.Young, upper.Young - lower.Young,
                            front.Young - back.Young);
                    if (amount.Old != 0f)
                        UpdateBasis(vertex, elderly, right.Old - left.Old, upper.Old - lower.Old, front.Old - back.Old);
                }
                mesh.AddBlendShapeFrame(YouthfulFace, 100f, youthful.Positions, youthful.Normals, youthful.Tangents);
                mesh.AddBlendShapeFrame(ElderlyFace, 100f, elderly.Positions, elderly.Normals, elderly.Tangents);
                return mesh;

                void UpdateBasis(int vertex, CharacterModelMeshData.Frame target,
                    float across, float up, float forward)
                {
                    var gradient = gradientToMesh.MultiplyVector(
                        (frame.Across * across + frame.Up * up + frame.Forward * forward) / (2f * step * frame.Scale));
                    var normal = normals[vertex];
                    var adjusted = (normal - gradient * (Vector3.Dot(normal, headForward) /
                        Mathf.Max(.5f, 1f + Vector3.Dot(gradient, headForward)))).normalized;
                    target.Normals[vertex] = adjusted - normal;
                    if (tangents.Length != positions.Length) return;
                    var tangent = (Vector3)tangents[vertex];
                    target.Tangents[vertex] = Quaternion.FromToRotation(normal, adjusted) * tangent - tangent;
                }
            }
            catch
            {
                UnityEngine.Object.Destroy(mesh);
                throw;
            }
        }

        private readonly struct FaceAgeProfile(float area, float lipGuard, float noseGuard, float young, float old)
        {
            internal (float Young, float Old) AtDepth(float depthWeight)
            {
                var mask = area * depthWeight * lipGuard * noseGuard;
                return mask == 0f ? default : (young * mask, mask * old);
            }
        }

        private static FaceAgeProfile FaceAgeRelief(float x, float y, in FaceAgeFrame frame)
        {
            // Eyelids, the lip line, hairline and the head/torso cut keep their original fit.
            var side = Mathf.Abs(x);
            var eyeOpening = Mathf.Max(Fade(.17f, .48f, Mathf.Abs(y)), Fade(1.34f, 1.67f, side));
            var area = eyeOpening * Fade(2.18f, 1.59f, side) *
                       Fade(frame.LipHeight - .27f, frame.LipHeight + .27f, y) * Fade(2.82f, 2.09f, y);
            if (area == 0f) return default;
            var lipLine = Fade(.12f, .52f, Mathf.Abs(y - frame.LipHeight));
            var lipCorners = Fade(frame.LipWidth, frame.LipWidth + .32f, side);
            var lipGuard = Mathf.Max(lipLine, lipCorners);
            var noseEdge = Fade(frame.NoseWidth * .72f, frame.NoseWidth + .26f, side);
            var noseGuard = Mathf.Max(noseEdge, Fade(.22f, .58f, y));
            if (lipGuard == 0f || noseGuard == 0f) return default;
            var cheekHeight = Mathf.Lerp(frame.NoseHeight, 0f, .23f);
            var cheek = Bell(side, 1.12f, .56f) * Bell(y, cheekHeight, .58f);
            var young = .035f * cheek;
            var tearTrough = Bell(side, .86f, .53f) * Bell(y, -.46f - .14f * side, .21f);
            var smileLevel = Mathf.InverseLerp(frame.LipHeight, frame.NoseHeight, y);
            var smileSide = Mathf.Lerp(frame.LipWidth + .13f, frame.NoseWidth + .15f, smileLevel);
            var smileLine = Bell(side, smileSide, .21f) * Bell(smileLevel, .63f, .34f) *
                            Fade(frame.NoseHeight + .13f, frame.NoseHeight, y);
            var forehead = Bell(side, .45f, .92f) *
                (.064f * Bell(y, 1.14f - .17f * side * side, .15f) +
                 .057f * Bell(y, 1.59f - .22f * side * side, .16f) +
                 .034f * Bell(y, 2.06f - .24f * side * side, .18f));
            var outerEye = Bell(side, 1.58f, .34f) * Bell(y, -.16f - .46f * (side - 1.35f), .13f);
            var lowerCheek = Bell(side, 1.37f, .35f) * Bell(y, frame.LipHeight + .20f, .43f);
            var temple = Bell(side, 1.47f, .39f) * Bell(y, .64f, .49f);
            // Keep the age relief shallow where it crosses the cheek and mandibular contour.
            var old = .020f * lowerCheek - .035f * cheek - .055f * tearTrough - .040f * smileLine -
                      .065f * outerEye - .045f * temple - forehead;
            return new FaceAgeProfile(area, lipGuard, noseGuard, young, old);

            static float Fade(float edge, float center, float value) =>
                Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(edge, center, value));

            static float Bell(float value, float center, float width)
            {
                var distance = (value - center) / width;
                return Mathf.Exp(-distance * distance);
            }
        }

        internal void RefreshFaceAge()
        {
            if (!_graphics || _graphics.RulesetCharacter?.MorphotypeElementAdditionalValues
                    .TryGetValue(MorphotypeElementDefinition.ElementCategory.Age, out var age) != true)
            {
                RefreshFaceAgeColor(0f);
                return;
            }
            var youthful = Mathf.SmoothStep(0f, 100f, Mathf.InverseLerp(50f, 0f, age));
            var ageProgress = FaceAgeProgress(age);
            foreach (var skin in _skins)
            {
                var renderer = skin.Renderer;
                var mesh = renderer ? renderer.sharedMesh : null;
                if (!mesh) continue;
                var youthfulFrame = mesh.GetBlendShapeIndex(YouthfulFace);
                var elderlyFrame = mesh.GetBlendShapeIndex(ElderlyFace);
                if (youthfulFrame >= 0) SetBlendShapeWeight(renderer, youthfulFrame, youthful);
                if (elderlyFrame >= 0) SetBlendShapeWeight(renderer, elderlyFrame, 100f * ageProgress);
            }
            RefreshFaceAgeColor(ageProgress);
        }

        private void RefreshFaceAgeColor(float amount)
        {
            if (!_graphics || _faceAgeFrame.Scale == 0f) return;
            var resources = _graphics.GetComponent<CharacterModelResourceLease>();
            if (!resources) return;
            _activeFaceAgeMaterials.Clear();
            foreach (var skin in _skins)
            {
                var mesh = skin.Authored;
                if (!skin.Renderer || !mesh || mesh.GetBlendShapeIndex(ElderlyFace) < 0) continue;
                var head = Array.FindIndex(skin.Renderer.bones, bone => bone && bone.name == "Bip001 Head");
                if (head < 0) continue;
                var frame = _faceAgeFrame.AnatomicalCoordinates(mesh.bindposes[head]);
                skin.Renderer.GetSharedMaterials(_faceAgeSlots);
                for (var slot = 0; slot < Mathf.Min(_faceAgeSlots.Count, mesh.subMeshCount); slot++)
                {
                    var material = _faceAgeSlots[slot];
                    var main = FaceAgeColorSurface.MainTexture;
                    if (!material || !_graphics.SkinMaterials.Contains(material) || !_graphics.MaterialsToDestroy.Contains(material) ||
                        !material.shader || material.shader.name is not ("Lux/Human/Skin" or "Lux/Human/Skin (double sided)") ||
                        !material.HasProperty(main) || _activeFaceAgeMaterials.Contains(material)) continue;
                    _faceAgeMaterials.TryGetValue(material, out var color);
                    color?.Restore();
                    if (material.GetTexture(main) is not Texture2D source || !source) continue;
                    var repairPigment = resources.OwnsFaceSkin(material);
                    if (amount == 0f && !repairPigment) continue;
                    if (color == null)
                    {
                        var paint = resources.RenderMaterial(FaceAgeColorSurface.MaterialKey);
                        if (!paint) continue;
                        _faceAgeMaterials.Add(material, color = new FaceAgeColorSurface(material, paint));
                    }
                    _activeFaceAgeMaterials.Add(material);
                    color.Apply(mesh, slot, frame, _faceAgeFrame.Landmarks, repairPigment, amount, RetainDerivedData);
                }
            }
            _faceAgeSlots.Clear();
            if (_faceAgeMaterials.Count == _activeFaceAgeMaterials.Count) return;
            foreach (var material in _faceAgeMaterials.Keys.Where(material => !_activeFaceAgeMaterials.Contains(material)).ToArray())
            {
                _faceAgeMaterials[material].Dispose();
                _faceAgeMaterials.Remove(material);
            }
        }

        internal void Refresh(GraphicsCharacter graphics, CharacterModelCatalog catalog,
            HashSet<SkinnedMeshRenderer> jointRenderers)
        {
            if (_busy || IsInitializing || !isActiveAndEnabled) return;
            // Native part creation can still have cloth components queued for destruction.
            _awaitingNativeParts = graphics.GetComponent<BodyShapePresentation>()?.NativePartsRetiring(graphics) == true;
            if (_awaitingNativeParts)
            {
                DeferRefresh();
                return;
            }
            var staged = UsesStagedAppearanceFit(graphics);
            if (IsPreparingAppearanceFit && (!AppearanceFitReady || IsSupersededAppearancePreview(graphics) ||
                                             staged && !HasAppearancePreparationTime)) return;
            if (!EnsurePreparedSources(graphics, catalog)) return;
            if (staged && IsPreparingAppearanceFit) BeginAppearancePreparationSlice();
            var preparationStarted = Stopwatch.GetTimestamp();
            var published = false;
            var preparedSources = _preparedSources; _preparedSources = null;
            _busy = true;
            _refreshPending = false;
            CharacterModelOwners.Add(this);
            try
            {
                var renderers = jointRenderers ?? CharacterModelRenderers(graphics);
                var jointLods = jointRenderers == null ? null : SkinJointLods(graphics);
                if (renderers.Count == 0)
                {
                    if (HasSources || _groomContactWork.Count != 0) Release(false, true);
                    else CharacterModelOwners.Remove(this);
                    return;
                }
                var sameScope = preparedSources == null && ReferenceEquals(_actor, graphics.RulesetCharacter) &&
                                SameSkinJointLods(_jointLods, jointLods, renderers);
                var canReuse = sameScope && _catalog == catalog && renderers.Count == _skins.Count;
                var canExtend = sameScope && catalog == null && !IsPreparingAppearanceFit &&
                                SnapshotScopeCurrent && OnlySourceSnapshots;
                var sameSources = false;
                if (canReuse || canExtend)
                {
                    var current = CustomModels.SkinMeshSource.Capture(graphics, renderers) ??
                                  throw new InvalidOperationException("Native face source ownership could not be resolved.");
                    var existingSourcesMatch = _skins.All(skin => current.TryGetValue(skin.Renderer, out var source) &&
                        (IsPreparingAppearanceFit ? skin.KeepsPreparedSource(source) : skin.IsCurrent(graphics, source)));
                    sameSources = canReuse && existingSourcesMatch;
                    if (sameSources && !IsPreparingAppearanceFit && !GroomContactReady)
                    {
                        RefreshMaterials();
                        RefreshGroomWardrobe();
                        return;
                    }
                    if (canExtend && existingSourcesMatch)
                    {
                        var body = graphics.GetComponent<BodyShapePresentation>();
                        foreach (var renderer in renderers.Where(renderer => !_skins.Any(skin => skin.Renderer == renderer)))
                        {
                            var source = body?.SourceBeforeOverlay(renderer) ?? current[renderer];
                            _skins.Add(new CharacterModelSkin(graphics, renderer, source,
                                CharacterModelFingerprint(source.Original), source.Original, null));
                        }
                        // A newly seen source can require a joint correction.
                        // Apply it through the normal source transaction.
                        PrepareJoints(graphics, new Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding>(), jointLods);
                        if (OnlySourceSnapshots) { RefreshBodyShape(graphics); return; }
                    }
                }
                Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding> bindings;
                AppearanceFit publishingFit = null;
                if (sameSources && _appearanceFit is { } ready)
                {
                    bindings = ready.Bindings;
                    if (ready.JointsPending)
                    {
                        if (!PrepareAppearanceContacts(graphics, jointLods)) return;
                        PrepareJoints(graphics, bindings, jointLods);
                        ready.CompleteJointPreparation();
                        return;
                    }

                    if (ready.Grooms == null)
                    {
                        var deferred = new List<(CharacterModelSkin Skin, string Key)>();
                        PrepareFaceAndGroomFit(graphics, jointLods ?? SkinJointLods(graphics), bindings, deferred);
                        ready.CompleteGroomPreparation(deferred);
                        if (staged && (!HasAppearancePreparationTime ||
                                       Stopwatch.GetTimestamp() - preparationStarted >= AppearancePreparationBudget))
                            return;
                    }

                    if (staged && !ready.FaceAgePrepared)
                    {
                        ready.CompleteAgePreparation(PrepareFaceAge(graphics, bindings));
                        if (!HasAppearancePreparationTime ||
                            Stopwatch.GetTimestamp() - preparationStarted >= AppearancePreparationBudget)
                            return;
                    }

                    if (ready.PreparedGraph == null && HasPendingGroomFit && !GroomContactReady) return;
                    publishingFit = ready;
                    _appearanceFit = null;
                    if (ready.PreparedGraph == null)
                        foreach (var (groom, key) in ready.Grooms)
                        {
                            var fitted = _groomContactWork.TryGetValue(key, out var work)
                                ? FinishGroomContact(key, work, groom.Authored,
                                    groom.Source.ClothOwner ? groom.Source.Original : null)
                                : RetainDerivedData(key, null)[0] as Mesh;
                            ApplyGroomContactBinding(groom, key, fitted, bindings);
                        }
                }
                else
                {
                    if (!sameSources) CancelGroomContact();
                    var sourceReceipt = sameSources ? _sourcePreparationReceipt : null;
                    ReleaseCore(false, false, false, preserveGroom: true);
                    _sourcePreparationReceipt = sourceReceipt;
                    if (HasSources) throw new InvalidOperationException("Previous custom character model sources have not finished restoring.");
                    // Release removes the previous registration before this owner acquires new sources.
                    CharacterModelOwners.Add(this);
                    _actor = graphics.RulesetCharacter;
                    _catalog = catalog;
                    var sources = CustomModels.SkinMeshSource.Capture(graphics, renderers);
                    if (sources == null) throw new InvalidOperationException("Restored native character model sources could not be resolved.");
                    // Resolve and validate every source before changing any renderer.
                    foreach (var renderer in renderers)
                    {
                        var source = sources[renderer];
                        var fingerprint = CharacterModelFingerprint(source.Original);
                        string bundleFile = null;
                        var authored = catalog?.Mesh(source.Original, fingerprint, _packs, out bundleFile) ?? source.Original;
                        _skins.Add(new CharacterModelSkin(graphics, renderer, source, fingerprint, authored, bundleFile,
                            catalog?.HasJointAttachments(fingerprint) == true));
                    }
                    bindings = new Dictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource.SurfaceBinding>();
                    foreach (var skin in _skins.Where(skin => skin.ChangesSource))
                        if (_catalog?.Binding(skin.Source.Original, skin.Fingerprint) is { } binding)
                            bindings.Add(skin.Renderer, binding);
                    if (staged || jointLods != null)
                    {
                        // Retain the native parts while measuring and publishing the complete fit.
                        HoldAppearancePreview(graphics);
                        _jointLods = jointLods;
                        _appearanceFit = new AppearanceFit(bindings);
                        return;
                    }
                    PrepareJoints(graphics, bindings, jointLods);
                    PrepareFaceAndGroomFit(graphics, SkinJointLods(graphics), bindings);
                }
                var graph = publishingFit?.PreparedGraph;
                if (graph == null)
                {
                    var faceExpressions = publishingFit?.FaceAgePrepared == true
                        ? publishingFit.FaceExpressions
                        : PrepareFaceAge(graphics, bindings);
                    foreach (var skin in _skins) skin.ValidateSource(bindings.ContainsKey(skin.Renderer));
                    var changes = _skins.Where(skin => skin.ChangesSource).ToDictionary(skin => skin.Renderer,
                        skin => (skin.Source, skin.Authored));
                    if (changes.Count != 0)
                    {
                        _catalog?.RetainNativeSources(_graphics, _nativeSources, _requiredNativeSources);
                        graph = CustomModels.SkinMeshSource.PrepareMeshes(graphics, changes, bindings,
                            RetainDerivedData, _catalog == null ? null : _catalog.NativeDataFingerprint,
                            _catalog == null ? null : _catalog.PreparedSurfacePacket, supplementalExpressions: faceExpressions);
                        if (publishingFit != null && graph.HasNativeOwners &&
                            Stopwatch.GetTimestamp() - preparationStarted >= Stopwatch.Frequency / 125)
                        {
                            // Keep the prepared sources private until the cloth transaction can run in a fresh frame.
                            publishingFit.HoldPreparedGraph(graph);
                            _appearanceFit = publishingFit;
                            return;
                        }
                    }
                }
                if (graph != null)
                {
                    _sourceGraph = graph;
                    _sourceGraph.Apply();
                }
                foreach (var skin in _skins) skin.Apply(_sourceGraph?.Installed);
                _jointLods = jointLods;
                RefreshMaterials();
                // The preview is still staging. Give body and garment fitting
                // their own update instead of running both source graphs here.
                if (ApplyingAppearanceEdit(graphics) is { } publishing)
                {
                    publishing.BodyDeferredFrame = Time.frameCount;
                    publishing.PublishedRevision = publishing.ApplyingRevision;
                }
                RefreshBodyShape(graphics);
                RefreshFaceAge();
                RefreshGroomWardrobe();
                published = true;
            }
            catch (Exception failure)
            {
                try
                {
                    Release(false, false);
                    if (_graphics) RefreshBodyShape(_graphics);
                }
                catch (Exception rollback)
                { throw new AggregateException("Custom appearance preparation and rollback failed.", failure, rollback); }
                throw;
            }
            finally
            {
                _busy = false;
                try
                {
                    if (published && preparedSources != null) _sourcePreparationReceipt = preparedSources;
                    preparedSources?.Dispose();
                }
                finally { SynchronizeCharacterModelRefreshPending(); }
            }
        }

        internal void RefreshMaterials()
        {
            if (IsInitializing || _suspended || !isActiveAndEnabled || !_graphics || _catalog == null) return;
            if (_materialRefreshDepth != 0)
            {
                _materialRefreshPending = true;
                return;
            }
            foreach (var color in _faceAgeMaterials.Values) color.Restore();
            var renderers = new HashSet<Renderer>(_graphics.Renderers ?? []);
            var nativeMaterials = NativeCharacterModelMaterialOwners(_graphics);
            var declarations = new Dictionary<Material, (CharacterModelMaterialAsset Declaration, Shader Shader, CharacterModelMaterial.NativeProfile Native, string Body)>();
            Dictionary<Renderer, string> bodyContexts = null;
            var nativeProfiles = new Dictionary<Material, CharacterModelMaterial.NativeProfile>();
            foreach (var skin in _skins)
            {
                if (!skin.Renderer || !renderers.Contains(skin.Renderer)) continue;
                var materials = skin.Renderer.sharedMaterials;
                for (var slot = 0; slot < materials.Length; slot++)
                {
                    var material = materials[slot];
                    if (!material || !nativeMaterials.Contains(material)) continue;
                    CharacterModelMaterial.TryGet(material, out var existing);
                    var shader = existing?.SourceShader ?? material.shader;
                    var declaration = _catalog.Material(skin.Fingerprint, slot, shader);
                    if (declaration == null) continue;
                    if (_graphics.EyeMaterials.Contains(material) && declaration.properties.Any(property => property.name == "_MainTex" && property.kind == "texture"))
                        throw new InvalidOperationException("A custom appearance cannot replace a native eye-style texture.");
                    var body = _catalog.HasBodyTextureConditions && declaration.UsesBodyTexture ? BodyTextureFingerprint(skin.Renderer, bodyContexts ??= []) : null;
                    if (declarations.TryGetValue(material, out var previous) &&
                        !CharacterModelMaterial.SameSelection(material, shader, _catalog, previous.Declaration, previous.Body, declaration, body))
                        throw new InvalidOperationException("A shared native character model material has conflicting authored properties.");
                    CharacterModelMaterial.NativeProfile native = null;
                    if (declaration.authoredProfile != null)
                        if (!nativeProfiles.TryGetValue(material, out native))
                            nativeProfiles.Add(material, native = CharacterModelMaterial.CaptureNativeProfile(material));
                    declarations[material] = (declaration, shader, native, body);
                }
            }
            // Geometry and material scope differ: body surfaces can own separate skin atlases.
            // Explicit mesh-slot profiles take precedence over shared texture declarations.
            foreach (var renderer in renderers)
            {
                if (!renderer) continue;
                var materials = renderer.sharedMaterials;
                for (var slot = 0; slot < materials.Length; slot++)
                {
                    var material = materials[slot];
                    if (!material || !nativeMaterials.Contains(material) || declarations.ContainsKey(material)) continue;
                    CharacterModelMaterial.TryGet(material, out var existing);
                    var shader = existing?.SourceShader ?? material.shader;
                    if (_catalog.Material(null, slot, shader) is { } declaration)
                        declarations.Add(material, (declaration, shader, null, _catalog.HasBodyTextureConditions && declaration.UsesBodyTexture ? BodyTextureFingerprint(renderer, bodyContexts ??= []) : null));
                }
            }
            if (declarations.Count != 0) _catalog.RetainNativeSources(_graphics, _nativeSources, _requiredNativeSources);
            else _catalog.ReleaseNativeSources(_nativeSources);
            var requiredPacks = new HashSet<string>(_skins.Select(skin => skin.BundleFile).Where(file => file != null), StringComparer.Ordinal);
            foreach (var owner in _materials.ToArray())
            {
                if (declarations.TryGetValue(owner.Material, out var current) && CharacterModelMaterial.SameDeclaration(owner.Declaration, current.Declaration)) continue;
                owner.Restore();
                _materials.Remove(owner);
            }
            foreach (var row in declarations)
            {
                var owner = _materials.FirstOrDefault(item => item.Material == row.Key);
                if (owner == null)
                {
                    owner = CharacterModelMaterial.Acquire(row.Key, row.Value.Shader, row.Value.Declaration, _catalog, row.Value.Native, row.Value.Body);
                    _materials.Add(owner);
                }
                owner.Apply(row.Value.Body);
            }
            var age = _graphics.RulesetCharacter?.MorphotypeElementAdditionalValues
                .TryGetValue(MorphotypeElementDefinition.ElementCategory.Age, out var value) == true ? FaceAgeProgress(value) : 0f;
            RefreshFaceAgeColor(age);
            var bodyPresentation = _graphics.GetComponent<BodyShapePresentation>();
            bodyPresentation?.RefreshNativeSurfaceMaterials();
            _sourceGraph?.RefreshNativeSurfaceMaterials(bodyPresentation == null ? null : bodyPresentation.OwnsNativeDeformer);
            _catalog.ReleaseBundles(_packs, requiredPacks);
        }

        private string BodyTextureFingerprint(Renderer target, Dictionary<Renderer, string> resolved)
        {
            if (!_catalog.HasBodyTextureConditions) return null;
            if (resolved.TryGetValue(target, out var cached)) return cached;
            var group = AccessTools.Field(_graphics.GetType(), "sharedLodGroup")?.GetValue(_graphics) as LODGroup;
            var lods = group ? group.GetLODs() : [];
            var id = Shader.PropertyToID("_MainTex");
            string fingerprint = null;
            var ambiguous = false;
            foreach (var slots in new[] { _graphics.ShapeSkinnedMeshRenderersPerBodySlot, _graphics.ArmorSkinnedMeshRenderersPerBodySlot })
            {
                if (slots == null) continue;
                for (var index = 0; index < slots.Length; index++)
                {
                    if (index == (int)GraphicsCharacterDefinitions.BodyPart.Head || slots[index] == null) continue;
                    foreach (var renderer in slots[index])
                    {
                        if (!renderer ||
                            lods.Length != 0 && !lods.Any(lod => lod.renderers.Contains(target) && lod.renderers.Contains(renderer))) continue;
                        foreach (var material in renderer.sharedMaterials)
                        {
                            if (!material) continue;
                            CharacterModelMaterial.TryGet(material, out var owner);
                            var shader = owner?.SourceShader ?? material.shader;
                            if (!shader || !shader.name.StartsWith("Lux/Human/Skin", StringComparison.Ordinal) || !material.HasProperty(id)) continue;
                            var texture = CharacterModelMaterial.NativeTexture(material, id);
                            if (!texture || texture.dimension != UnityEngine.Rendering.TextureDimension.Tex2D) continue;
                            var current = CharacterModelTextureFingerprint(texture);
                            // An exposed limb is a body context only by exact content
                            // equality with a body source registered by this catalog.
                            if (!_catalog.IsBodyTextureFingerprint(current)) continue;
                            if (fingerprint != null && fingerprint != current) ambiguous = true;
                            fingerprint = current;
                        }
                    }
                }
            }
            resolved.Add(target, ambiguous ? null : fingerprint);
            return ambiguous ? null : fingerprint;
        }

        internal void Suspend()
        {
            CancelSourcePreparation();
            if (++_initializationDepth != 1) return;
            _initializationFailed = false;
            if (!HasSources) return;
            _suspended = true;
            try
            {
                if (_graphics && _graphics.GetComponent<BodyShapePresentation>() is { HasSources: true })
                    throw new InvalidOperationException("Body overlays still reference a custom character model source before animator initialization.");
                foreach (var color in _faceAgeMaterials.Values) color.Restore();
                _groomWardrobe.DetachGroom();
                // Pin assets only until this synchronous native initialization has completed.
                foreach (var owner in _materials) owner.RetainBundles(_packs);
                foreach (var owner in _materials) owner.Restore();
                _materials.Clear();
                _sourceGraph?.Restore(true);
                foreach (var skin in _skins)
                {
                    skin.SourceRestored();
                    skin.Restore(false);
                }
            }
            catch (Exception failure)
            {
                _initializationDepth--;
                try { Release(false, false); }
                catch (Exception rollback) { throw new AggregateException("Custom appearance suspension and rollback failed.", failure, rollback); }
                throw;
            }
        }

        internal void Resume(bool failed)
        {
            if (_initializationDepth <= 0)
                throw new InvalidOperationException("Custom character model initialization has no matching suspend owner.");
            _initializationFailed |= failed;
            if (--_initializationDepth != 0) return;
            if (_initializationFailed || _characterModelsUnloading || !isActiveAndEnabled || !_graphics ||
                !UsesCharacterModelPresentation(_graphics))
            {
                Release(false, false);
                return;
            }
            if (!_suspended)
            {
                RefreshCharacterModels(_graphics);
                return;
            }
            _busy = true;
            try
            {
                var complete = UsesCompleteCharacterModels;
                var renderers = complete ? CompleteCharacterModelRenderers(_graphics) : CharacterModelRenderers(_graphics);
                var sources = CustomModels.SkinMeshSource.Capture(_graphics, renderers);
                var same = ReferenceEquals(_actor, _graphics.RulesetCharacter) &&
                    ReferenceEquals(_catalog, CharacterModelMeshCatalog) && sources != null &&
                    SameSkinJointLods(_jointLods, complete ? SkinJointLods(_graphics) : null, renderers) &&
                    renderers.Count == _skins.Count && _skins.All(skin =>
                        sources.TryGetValue(skin.Renderer, out var source) && skin.IsNativeCurrent(source)) &&
                    (_sourceGraph == null || _sourceGraph.CanReapply());
                if (!same)
                {
                    CancelGroomContact();
                    ReleaseCore(false, false, true, preserveGroom: true);
                    _busy = false;
                    RefreshCharacterModels(_graphics);
                    return;
                }
                if (IsPreparingAppearanceFit)
                {
                    // The prepared meshes are still private. Let Refresh publish the
                    // complete graph once its contact work has finished.
                    _suspended = false;
                    _busy = false;
                    RefreshCharacterModels(_graphics);
                    return;
                }
                _sourceGraph?.Apply();
                foreach (var skin in _skins) skin.Apply(_sourceGraph?.Installed);
                _suspended = false;
                RefreshMaterials();
                RefreshFaceAge();
                RefreshGroomWardrobe();
            }
            catch (Exception failure)
            {
                try { Release(false, false); }
                catch (Exception rollback) { throw new AggregateException("Custom appearance resumption and rollback failed.", failure, rollback); }
                throw;
            }
            finally { _busy = false; }
        }

        internal void Release(bool destroying, bool reapplyBody) => ReleaseCore(destroying, reapplyBody, false);

        private void ReleaseCore(bool destroying, bool reapplyBody, bool preservePreparedSources, bool preserveGroom = false)
        {
            CancelSourcePreparation();
            _sourcePreparationReceipt = null;
            try
            {
            _refreshPending = false;
            _awaitingNativeParts = false;
            _wardrobeRequestedFrame = -1;
            _appearanceFit = null;
            CancelEquipmentContact();
            _suspended = false;
            if (preserveGroom) _groomWardrobe.DetachGroom();
            else
            {
                CancelGroomContact();
                _groomWardrobe.Dispose();
            }
            foreach (var color in _faceAgeMaterials.Values) color.Dispose();
            _faceAgeMaterials.Clear();
            _activeFaceAgeMaterials.Clear();
            _faceAgeSlots.Clear();
            _faceAgeFrame = default;
            if (_graphics) ReleaseBodyShape(_graphics);
            if (_graphics && _graphics.GetComponent<BodyShapePresentation>() is { HasSources: true })
                throw new InvalidOperationException("Body overlays still reference a custom character model source.");
            if (_sourceGraph != null)
            {
                _sourceGraph.Restore(!destroying);
                _sourceGraph = null;
                foreach (var skin in _skins) skin.SourceRestored();
            }
            // Keep every asset lease until the native source graph has restored.
            foreach (var owner in _materials) owner.Restore();
            _materials.Clear();
            ReleaseDerivedData();
            foreach (var skin in _skins.ToArray())
            {
                skin.Restore(destroying);
                _skins.Remove(skin);
            }
            if (_packs.Count != 0)
                (_catalog ?? throw new InvalidOperationException("Owned custom character model packs lost their catalog.")).ReleaseBundles(_packs);
            if (_nativeSources.Count != 0)
                (_catalog ?? throw new InvalidOperationException("Owned native appearance sources lost their catalog.")).ReleaseNativeSources(_nativeSources);
            _requiredNativeSources.Clear();
            if (!HasSources) { _catalog = null; _actor = null; _jointLods = null; CharacterModelOwners.Remove(this); }
            if (reapplyBody && !destroying && _graphics) RefreshBodyShape(_graphics);
            }
            finally
            {
                try { if (!preservePreparedSources) ReleasePreparedSources(); }
                finally { SynchronizeCharacterModelRefreshPending(); }
            }
        }

        private void OnEnable() { if (!_characterModelsUnloading && _graphics && !_busy) RefreshCharacterModels(_graphics); }
        private void OnDisable() { try { Release(false, false); } catch (Exception exception) { ReportCharacterModelError("disable", exception); } }
        private void OnDestroy() { try { Release(true, false); } catch (Exception exception) { ReportCharacterModelError("destroy", exception); } }
    }

    private static HashSet<Material> NativeCharacterModelMaterialOwners(GraphicsCharacter graphics)
    {
        var result = new HashSet<Material>(graphics.MaterialsToDestroy);
        // Native monster/proxy instancing runs in RefreshRenderers, after the initial animator rebind.
        if (AccessTools.Field(graphics.GetType(), "materialInstances")?.GetValue(graphics) is IEnumerable<Material> instances)
            result.UnionWith(instances);
        return result;
    }

    private static HashSet<SkinnedMeshRenderer> CharacterModelRenderers(GraphicsCharacter graphics)
    {
        var result = new HashSet<SkinnedMeshRenderer>();
        var slots = graphics.ShapeSkinnedMeshRenderersPerBodySlot;
        // Native slot arrays define source ownership for every body surface and wearable.
        // Keep the same complete set for refresh, source counts and animator suspension.
        foreach (var collection in new[] { slots, graphics.ArmorSkinnedMeshRenderersPerBodySlot })
        {
            if (collection == null) continue;
            foreach (var part in collection)
            {
                if (part == null) continue;
                foreach (var renderer in part) if (renderer && renderer.sharedMesh) result.Add(renderer);
            }
        }
        if (slots != null && slots.Any(part => part is { Length: > 0 })) return result;
        // Classic models own an entire skin hierarchy. The catalog explicitly
        // distinguishes authored surfaces from native ones; anatomy is not guessed.
        var wielded = graphics.WieldedInstantiatedItems.Values.Where(value => value).Select(value => value.transform).ToArray();
        foreach (var renderer in graphics.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (renderer && renderer.sharedMesh && !wielded.Any(root => renderer.transform == root || renderer.transform.IsChildOf(root)))
                result.Add(renderer);
        return result;
    }

    private static IEnumerable<SkinnedMeshRenderer> CharacterPartRenderers(SkinnedMeshRenderer[][] parts, BodyPart part) =>
        parts != null && (int)part < parts.Length ? parts[(int)part] ?? [] : [];

    private static LOD[] SkinJointLods(GraphicsCharacter graphics) =>
        CharacterLodGroupField?.GetValue(graphics) is LODGroup group && group ? group.GetLODs() : [];

    private static bool SameSkinJointLods(LOD[] previous, LOD[] current, HashSet<SkinnedMeshRenderer> renderers)
    {
        if (previous == null || current == null) return previous == current;
        if (previous.Length != current.Length) return false;
        for (var index = 0; index < previous.Length; index++)
            if (!previous[index].renderers.Where(IsJointRenderer).SequenceEqual(current[index].renderers.Where(IsJointRenderer)))
                return false;
        return true;

        bool IsJointRenderer(Renderer renderer) => renderer is SkinnedMeshRenderer skin && renderers.Contains(skin);
    }

    private static IEnumerable<SkinnedMeshRenderer> CharacterSkinPartRenderers(GraphicsCharacter graphics, BodyPart part)
    {
        var shape = CharacterPartRenderers(graphics.ShapeSkinnedMeshRenderersPerBodySlot, part);
        var renderers = part == BodyPart.Head
            ? shape
            : shape.Concat(CharacterPartRenderers(graphics.ArmorSkinnedMeshRenderersPerBodySlot, part));
        return renderers.Where(renderer => renderer && renderer.sharedMesh && IsJointSkin(renderer));
    }

    private static IEnumerable<SkinnedMeshRenderer> FacialAgeRenderers(GraphicsCharacter graphics) =>
        CharacterSkinPartRenderers(graphics, BodyPart.Head)
            .Where(renderer => renderer.sharedMaterials.Any(material => material && material.shader &&
                material.shader.name is "Lux/Human/Skin" or "Lux/Human/Skin (double sided)"));

    private static IEnumerable<(SkinnedMeshRenderer Renderer, bool Beard)> GroomRenderers(SkinnedMeshRenderer[][] parts) =>
        CharacterPartRenderers(parts, BodyPart.Hair).Where(renderer => renderer && renderer.sharedMesh)
            .Select(renderer => (renderer, false))
            .Concat(CharacterPartRenderers(parts, BodyPart.Beard).Where(renderer => renderer && renderer.sharedMesh)
                .Select(renderer => (renderer, true))).Distinct();

    private static readonly ConditionalWeakTable<SkinnedMeshRenderer, NativeGroomFaceFit> NativeGroomFaceFits = new();

    private static string SelectedGroomFace(RulesetCharacter actor) =>
        actor != null && actor.MorphotypeElements.TryGetValue(MorphotypeElementDefinition.ElementCategory.FaceShape, out var face)
            ? actor.FaceShapeAssetPrefix + "_" + face
            : null;

    private static void BindNativeGroomFace(GraphicsCharacter graphics, GameObject prefab, BodyPart part, string face)
    {
        var instance = graphics.ShapeSkinnedMeshRenderersPerBodySlot[(int)part];
        if (instance == null || !instance.Any(renderer => renderer && renderer.sharedMesh &&
                renderer.sharedMesh.blendShapeCount != 0 && renderer.name.Contains("LOD0"))) return;
        var defaults = prefab.GetComponentsInChildren<SkinnedMeshRenderer>();
        if (defaults.Length != instance.Length) return;
        for (var index = 0; index < instance.Length; index++)
        {
            var renderer = instance[index];
            if (!renderer || !defaults[index] || renderer.name != defaults[index].name || !renderer.name.Contains("LOD0") ||
                !defaults[index].sharedMesh || defaults[index].sharedMesh.blendShapeCount == 0) continue;
            NativeGroomFaceFits.Add(renderer, new NativeGroomFaceFit(defaults[index], face));
        }
    }

    private sealed class NativeGroomFaceFit(SkinnedMeshRenderer prefab, string face)
    {
        private string _appliedFace = face;

        internal void Apply(SkinnedMeshRenderer renderer, string selected)
        {
            if (_appliedFace == selected || !prefab || !prefab.sharedMesh || !renderer.sharedMesh) return;
            var mesh = renderer.sharedMesh;
            var source = prefab.sharedMesh;
            // The native factory sets this channel when it instantiates the groom.
            // A retained renderer needs the same change when only the face is replaced.
            for (var index = 0; index < source.blendShapeCount; index++)
            {
                var name = source.GetBlendShapeName(index);
                if (name.Length == 0) continue;
                var next = selected.Contains(name);
                if (!next && !_appliedFace.Contains(name)) continue;
                var channel = index < mesh.blendShapeCount && mesh.GetBlendShapeName(index) == name
                    ? index
                    : mesh.GetBlendShapeIndex(name);
                if (channel >= 0) SetBlendShapeWeight(renderer, channel, next ? 100f : prefab.GetBlendShapeWeight(index));
            }
            _appliedFace = selected;
        }
    }

    private static HashSet<SkinnedMeshRenderer> CompleteCharacterModelRenderers(GraphicsCharacter graphics)
    {
        // A head still needs its own shapes when armor hides every body surface at its cut.
        var result = new HashSet<SkinnedMeshRenderer>(FacialAgeRenderers(graphics));
        if (result.Count != 0)
            result.UnionWith(GroomRenderers(graphics.ShapeSkinnedMeshRenderersPerBodySlot).Select(entry => entry.Renderer));
        foreach (var (receiver, donor) in SkinJoints)
        {
            var receivers = CharacterSkinPartRenderers(graphics, receiver).ToArray();
            if (receivers.Length == 0) continue;
            var donors = CharacterSkinPartRenderers(graphics, donor).ToArray();
            if (donors.Length == 0) continue;
            result.UnionWith(receivers);
            result.UnionWith(donors);
        }
        if (graphics is GraphicsCharacterHero or GraphicsCharacterMonster { HumanoidMonsterPresentationDefinition: not null })
        {
            var armor = CharacterModelArmorRenderers(graphics).ToArray();
            if (armor.Length != 0)
            {
                result.UnionWith(armor);
                foreach (var part in new[] { BodyPart.Head, BodyPart.Body, BodyPart.Forearms, BodyPart.Hands, BodyPart.Feet })
                    result.UnionWith(CharacterSkinPartRenderers(graphics, part));
            }
        }
        if (LowerDetailRenderers(CompleteModelPortraitLod(graphics)) is { } lowerDetail)
            result.RemoveWhere(lowerDetail.Contains);
        return result;
    }

    private static HashSet<Renderer> LowerDetailRenderers(LODGroup group)
    {
        if (!group) return null;
        var levels = group.GetLODs();
        if (levels.Length < 2) return null;
        var result = new HashSet<Renderer>();
        for (var index = 1; index < levels.Length; index++) result.UnionWith(levels[index].renderers);
        result.ExceptWith(levels[0].renderers);
        return result;
    }

    private static bool IsJointSkin(SkinnedMeshRenderer renderer) => renderer.sharedMaterials.Any(IsJointSkinMaterial);

    private static bool IsJointSkinMaterial(Material material) => material && material.shader &&
        material.shader.name.StartsWith("Lux/Human/Skin", StringComparison.Ordinal);

    private sealed class CharacterModelSkin(GraphicsCharacter graphics, SkinnedMeshRenderer renderer, CustomModels.SkinMeshSource source, string fingerprint, Mesh authored, string bundleFile, bool jointSamplerCondition = false)
    {
        internal readonly SkinnedMeshRenderer Renderer = renderer;
        internal readonly string Fingerprint = fingerprint;
        internal readonly string BundleFile = bundleFile;
        private readonly Mesh _original = source.Original;
        private readonly bool _jointSkin = IsJointSkin(renderer);
        private readonly bool _trackJointSampler = jointSamplerCondition;
        private readonly bool _jointSamplerState = !jointSamplerCondition || JointPeriodicSamplers(renderer);
        private readonly Transform[] _bones = renderer.bones;
        private Transform[] _appliedBones = renderer.bones;
        private readonly Bounds _nativeBounds = renderer.localBounds;
        private Bounds _appliedBounds;
        private CustomModels.SkinMeshSource _source = source;
        private string _authoredIdentity;
        private bool _clothInstalled;
        internal bool IsCurrent(GraphicsCharacter owner, CustomModels.SkinMeshSource current) => Renderer &&
            _jointSkin == IsJointSkin(Renderer) && (!_trackJointSampler || _jointSamplerState == JointPeriodicSamplers(Renderer)) &&
            current.MatchesBones(_appliedBones) && current.OwnerCurrent && current.AcceptsCurrentMesh() &&
            (current.Original == authored || owner.GetComponent<BodyShapePresentation>()?.IsBodyOverlayOf(Renderer, authored, current) == true);
        internal bool IsNativeCurrent(CustomModels.SkinMeshSource current) => Renderer && _original && authored &&
            _jointSkin == IsJointSkin(Renderer) &&
            current.Original == _original && current.OwnerCurrent && current.AcceptsCurrentMesh() &&
            (!_trackJointSampler || _jointSamplerState == JointPeriodicSamplers(Renderer)) && current.MatchesBones(_bones);
        internal bool KeepsPreparedSource(CustomModels.SkinMeshSource current) =>
            ReferenceEquals(_source.ClothDeformer, current.ClothDeformer) && _source.AcceptsCurrentMesh() &&
            IsNativeCurrent(current);
        internal bool ChangesSource => authored != _original;
        internal bool IsSourceSnapshot => _original && authored == _original && _source != null &&
            _source.Original == _original && !_clothInstalled && _restoreGraph == null && !_trackJointSampler &&
            _appliedBounds.Equals(default(Bounds)) && _appliedBones.SequenceEqual(_bones);
        internal CustomModels.SkinMeshSource Source => _source;
        internal Mesh RestMesh => _original;
        internal Transform[] RestBones => _bones;
        internal Mesh Authored => authored;
        internal string AuthoredIdentity => _authoredIdentity ??=
            authored == _original ? Fingerprint : CharacterModelFingerprint(authored);
        internal void SetAuthored(Mesh mesh, string derivedIdentity = null)
        {
            authored = mesh;
            _authoredIdentity = derivedIdentity;
        }
        internal void ValidateSource(bool hasBinding)
        {
            if (authored == _original) return;
            if (_source.ClothOwner && !hasBinding)
            {
                if (_original.vertexCount != authored.vertexCount || _original.subMeshCount != authored.subMeshCount ||
                    !_original.boneWeights.SequenceEqual(authored.boneWeights) ||
                    Enumerable.Range(0, _original.subMeshCount).Any(index => !_original.GetIndices(index).SequenceEqual(authored.GetIndices(index))))
                    throw new InvalidOperationException("An authored cloth surface changed native vertex, index or skin-weight correspondence.");
            }
        }
        internal void Apply(IReadOnlyDictionary<SkinnedMeshRenderer, CustomModels.SkinMeshSource> sources)
        {
            if (authored == _original) return;
            if (sources == null || !sources.TryGetValue(Renderer, out var source) || source.Original != authored)
                throw new InvalidOperationException("A native character model changed before its authored source could be installed.");
            _source = source;
            _appliedBones = Renderer.bones;
            _clothInstalled = source.ClothOwner;
            _appliedBounds = _nativeBounds;
            _appliedBounds.Encapsulate(authored.bounds);
            Renderer.localBounds = _appliedBounds;
        }
        private CustomModels.SkinMeshSource.SourceGraph _restoreGraph;
        internal void SourceRestored() { _clothInstalled = false; _appliedBones = _bones; }
        internal void Restore(bool destroying)
        {
            if (authored == _original) return;
            if (_restoreGraph != null)
            {
                _restoreGraph.Restore(!destroying);
                _restoreGraph = null;
            }
            if (!Renderer)
            {
                if (_clothInstalled && _source.ClothOwner && _source.OwnerCurrent)
                    throw new InvalidOperationException("A native cloth owner still references an authored character model after renderer destruction.");
                return;
            }
            var sources = CustomModels.SkinMeshSource.Capture(graphics, new[] { Renderer });
            CustomModels.SkinMeshSource current = null;
            sources?.TryGetValue(Renderer, out current);
            if (current != null && current.Original == authored)
            {
                if (!SwitchSkinSource(graphics, Renderer, current, _original, !destroying, false, ref _source, ref _clothInstalled, ref _restoreGraph))
                    throw new InvalidOperationException("An authored character model has not finished restoring its native source.");
                _restoreGraph = null;
                _clothInstalled = false;
            }
            else if (Renderer.sharedMesh == authored || _clothInstalled && _source.ClothOwner && _source.OwnerCurrent)
                throw new InvalidOperationException("An authored character model source is still referenced by a native skin owner.");
            if (Renderer.localBounds.Equals(_appliedBounds)) Renderer.localBounds = _nativeBounds;
        }
    }

    private sealed class CharacterModelMaterial
    {
        private static readonly Dictionary<Material, CharacterModelMaterial> Shared = [];
        internal readonly Material Material;
        internal readonly Shader SourceShader;
        internal readonly CharacterModelMaterialAsset Declaration;
        private readonly CharacterModelCatalog _catalog;
        private readonly NativeProfile _nativeProfile;
        private readonly NativeProfile _authoredProfile;
        private readonly string[] _profileProperties = [], _profileKeywords = [];
        private bool _profileApplied;
        private int _appliedQueue;
        private readonly List<CharacterModelMaterialProperty> _properties = [];
        private readonly HashSet<string> _packs = new(StringComparer.Ordinal);
        private readonly HashSet<string> _requiredPacks = new(StringComparer.Ordinal);
        private int _leases;
        private string _bodyFingerprint;
        internal static bool TryGet(Material material, out CharacterModelMaterial owner)
        {
            owner = null;
            return material && Shared.TryGetValue(material, out owner);
        }
        internal static CharacterModelMaterial Acquire(Material material, Shader shader, CharacterModelMaterialAsset declaration, CharacterModelCatalog catalog, NativeProfile native, string bodyFingerprint)
        {
            if (!Shared.TryGetValue(material, out var owner))
            {
                owner = new CharacterModelMaterial(material, shader, declaration, catalog, native, bodyFingerprint);
                Shared.Add(material, owner);
            }
            else if (!ReferenceEquals(owner._catalog, catalog) || owner.SourceShader != shader || !SameSelection(material, shader, catalog, owner.Declaration, owner._bodyFingerprint, declaration, bodyFingerprint))
                throw new InvalidOperationException("A shared native material has incompatible custom character model owners.");
            owner._leases++;
            return owner;
        }
        private CharacterModelMaterial(Material material, Shader shader, CharacterModelMaterialAsset declaration, CharacterModelCatalog catalog, NativeProfile native, string bodyFingerprint)
        {
            _bodyFingerprint = bodyFingerprint;
            Material = material; SourceShader = shader; Declaration = declaration; _catalog = catalog;
            _nativeProfile = native;
            try
            {
                if (declaration.authoredProfile is { } profile)
                {
                    if (native == null || !ReferenceEquals(native.Material, material) || native.Shader != shader || material.shader != shader)
                        throw new InvalidOperationException("An authored material profile has no original native source snapshot.");
                    _catalog.RetainBundle(_packs, profile.bundleFile);
                    _authoredProfile = new NativeProfile(_catalog.Profile(profile));
                    native.ValidateTarget(_authoredProfile);
                    _profileProperties = _authoredProfile.Names.Where(name => !native.Contains(name)).ToArray();
                    _profileKeywords = _authoredProfile.Keywords.Except(native.Keywords, StringComparer.Ordinal).ToArray();
                    if (declaration.properties.Any(property => native.Contains(property.name)))
                        throw new InvalidOperationException("An authored material profile cannot replace a retained native property.");
                }
                var effectiveShader = _authoredProfile?.Shader ?? shader;
                foreach (var group in declaration.properties.GroupBy(property => property.name, StringComparer.Ordinal))
                {
                    var property = group.First();
                    if (group.Any(value => value.kind == "float") && group.Count() != 1)
                        throw new InvalidOperationException("A face material property has incompatible value declarations.");
                    var index = -1;
                    for (var candidate = 0; candidate < effectiveShader.GetPropertyCount(); candidate++)
                        if (effectiveShader.GetPropertyName(candidate) == property.name) { index = candidate; break; }
                    if (index < 0 || _authoredProfile == null && !material.HasProperty(property.name) ||
                        property.kind != "float" && effectiveShader.GetPropertyType(index) != UnityEngine.Rendering.ShaderPropertyType.Texture ||
                        property.kind == "float" && effectiveShader.GetPropertyType(index) is not (UnityEngine.Rendering.ShaderPropertyType.Float or UnityEngine.Rendering.ShaderPropertyType.Range))
                        throw new InvalidOperationException("An authored character model property does not match its native shader: " + property.name);
                    _properties.Add(new CharacterModelMaterialProperty(group.ToArray()));
                }
            }
            catch { _catalog.ReleaseBundles(_packs); throw; }
        }
        internal static bool SameDeclaration(CharacterModelMaterialAsset first, CharacterModelMaterialAsset second) =>
            ReferenceEquals(first, second) || first.AssetBundleFile == second.AssetBundleFile &&
            (first.authoredProfile == null && second.authoredProfile == null || first.authoredProfile != null && second.authoredProfile != null &&
             first.authoredProfile.bundleFile == second.authoredProfile.bundleFile && first.authoredProfile.materialAsset == second.authoredProfile.materialAsset &&
             first.authoredProfile.shader == second.authoredProfile.shader && first.authoredProfile.layout.sourceUv == second.authoredProfile.layout.sourceUv &&
             first.authoredProfile.layout.groomUv == second.authoredProfile.layout.groomUv &&
             first.authoredProfile.layout.groomCodec == second.authoredProfile.layout.groomCodec &&
             first.authoredProfile.layout.preservedUv.SequenceEqual(second.authoredProfile.layout.preservedUv)) &&
            first.properties.Length == second.properties.Length &&
            first.properties.Zip(second.properties, (a, b) => a.name == b.name && a.kind == b.kind && a.value.Equals(b.value) &&
                a.textureAsset == b.textureAsset && a.sourceTextureFingerprint == b.sourceTextureFingerprint && a.sourceBodyTextureFingerprint == b.sourceBodyTextureFingerprint &&
                a.sourceWidth == b.sourceWidth && a.sourceHeight == b.sourceHeight && a.bundleFile == b.bundleFile).All(value => value);
        internal static Texture NativeTexture(Material material, int id)
        {
            if (TryGet(material, out var owner))
                foreach (var property in owner._properties)
                    if (property.Id == id) return property.NativeTexture(material);
            return material.GetTexture(id);
        }
        internal static bool SameSelection(Material material, Shader shader, CharacterModelCatalog catalog,
            CharacterModelMaterialAsset first, string firstBody, CharacterModelMaterialAsset second, string secondBody)
        {
            if (!SameDeclaration(first, second)) return false;
            if (firstBody == secondBody || !first.UsesBodyTexture) return true;
            HashSet<string> retained = null;
            try
            {
                foreach (var group in first.properties.GroupBy(property => property.name, StringComparer.Ordinal))
                {
                    var properties = group.ToArray();
                    if (properties[0].kind == "float") continue;
                    var id = Shader.PropertyToID(group.Key);
                    var native = material.HasProperty(id) ? NativeTexture(material, id) : null;
                    if (!material.HasProperty(id) && first.authoredProfile is { } profile)
                    {
                        catalog.RetainBundle(retained ??= [], profile.bundleFile);
                        var authored = catalog.Profile(profile);
                        if (authored.HasProperty(id)) native = authored.GetTexture(id);
                    }
                    var a = CharacterModelMaterialProperty.SelectTexture(properties, native, catalog, shader.name, first.AssetBundleFile, firstBody);
                    var b = CharacterModelMaterialProperty.SelectTexture(properties, native, catalog, shader.name, second.AssetBundleFile, secondBody);
                    if (a.Property?.textureAsset != b.Property?.textureAsset || a.Bundle != b.Bundle) return false;
                }
                return true;
            }
            finally { if (retained != null) catalog.ReleaseBundles(retained); }
        }
        internal void Apply(string bodyFingerprint)
        {
            if (!Material) return;
            if (_leases > 1 && !SameSelection(Material, SourceShader, _catalog, Declaration, _bodyFingerprint, Declaration, bodyFingerprint))
                throw new InvalidOperationException("A shared native material has incompatible body-dependent texture owners.");
            _bodyFingerprint = bodyFingerprint;
            if (_authoredProfile != null)
            {
                if (!_profileApplied)
                {
                    if (Material.shader != SourceShader)
                        throw new InvalidOperationException("A different shader owns the authored material profile target.");
                    // Shader changes retain the live native property sheet; only added profile values are written.
                    var current = new NativeProfile(Material);
                    Material.shader = _authoredProfile.Shader;
                    _profileApplied = true;
                    _appliedQueue = current.RawQueue < 0 && Material.shader.renderQueue != current.EffectiveQueue ? current.EffectiveQueue : current.RawQueue;
                    current.CopyState(Material, current.Keywords.Concat(_profileKeywords), _appliedQueue);
                    _authoredProfile.Copy(Material, _profileProperties);
                }
                else if (Material.shader != _authoredProfile.Shader)
                    throw new InvalidOperationException("A different shader prevents reapplying the owned authored material profile.");
            }
            else if (Material.shader != SourceShader) return;
            var required = _requiredPacks;
            required.Clear();
            if (Declaration.authoredProfile is { } profile) required.Add(profile.bundleFile);
            foreach (var property in _properties)
                if (property.Resolve(Material, _catalog, SourceShader.name, Declaration.AssetBundleFile, _bodyFingerprint) is { } file) required.Add(file);
            foreach (var file in required) _catalog.RetainBundle(_packs, file);
            foreach (var property in _properties) property.Apply(Material, _catalog);
            _catalog.ReleaseBundles(_packs, required);
        }
        internal void RetainBundles(HashSet<string> retained)
        {
            foreach (var file in _packs) _catalog.RetainBundle(retained, file);
        }
        internal void Restore()
        {
            if (_leases <= 0) return;
            if (_leases > 1) { _leases--; return; }
            if (Material)
            {
                if (_profileApplied && Material.shader != _authoredProfile.Shader)
                    throw new InvalidOperationException("A different shader prevents releasing the owned authored material profile.");
                foreach (var property in _properties) property.Restore(Material);
                if (_profileApplied)
                {
                    var current = new NativeProfile(Material);
                    foreach (var name in _profileProperties)
                        _authoredProfile.Clear(Material, name);
                    Material.shader = SourceShader;
                    current.CopyState(Material, current.Keywords.Except(_profileKeywords, StringComparer.Ordinal),
                        current.RawQueue == _appliedQueue ? _nativeProfile.RawQueue : current.RawQueue);
                    _profileApplied = false;
                }
            }
            _catalog.ReleaseBundles(_packs);
            _leases = 0;
            Shared.Remove(Material);
        }

        internal static NativeProfile CaptureNativeProfile(Material material) =>
            TryGet(material, out var owner)
                ? owner._nativeProfile ?? throw new InvalidOperationException("A declared native profile source lost its pre-application snapshot.")
                : new NativeProfile(material);

        internal sealed class NativeProfile
        {
            internal readonly Material Material;
            internal readonly Shader Shader;
            internal readonly int RawQueue;
            internal readonly int EffectiveQueue;
            internal readonly string[] Keywords;
            internal IEnumerable<string> Names => _values.Keys;
            private readonly bool _instancing, _doubleSided;
            private readonly MaterialGlobalIlluminationFlags _illumination;
            private readonly Dictionary<string, bool> _passes = new(StringComparer.Ordinal);
            private readonly Dictionary<string, UnityEngine.Rendering.TextureDimension> _dimensions = new(StringComparer.Ordinal);
            private readonly Dictionary<string, (UnityEngine.Rendering.ShaderPropertyType Kind, object Value, Vector2 Scale, Vector2 Offset)> _values = new(StringComparer.Ordinal);
            internal NativeProfile(Material material)
            {
                Material = material; Shader = material.shader; RawQueue = RawRenderQueue(material); EffectiveQueue = material.renderQueue;
                Keywords = material.shaderKeywords.ToArray(); _instancing = material.enableInstancing;
                _doubleSided = material.doubleSidedGI; _illumination = material.globalIlluminationFlags;
                for (var pass = 0; pass < material.passCount; pass++)
                {
                    var name = material.GetPassName(pass);
                    if (!string.IsNullOrEmpty(name)) _passes[name] = material.GetShaderPassEnabled(name);
                }
                for (var index = 0; index < Shader.GetPropertyCount(); index++)
                {
                    var name = Shader.GetPropertyName(index); var kind = Shader.GetPropertyType(index);
                    if (kind == UnityEngine.Rendering.ShaderPropertyType.Texture) _dimensions.Add(name, Shader.GetPropertyTextureDimension(index));
                    object value = kind switch
                    {
                        UnityEngine.Rendering.ShaderPropertyType.Texture => material.GetTexture(name),
                        UnityEngine.Rendering.ShaderPropertyType.Float or UnityEngine.Rendering.ShaderPropertyType.Range => material.GetFloat(name),
                        UnityEngine.Rendering.ShaderPropertyType.Color => material.GetColor(name),
                        UnityEngine.Rendering.ShaderPropertyType.Vector => material.GetVector(name),
                        _ => throw new InvalidOperationException("A native material has an unsupported shader property kind: " + name)
                    };
                    _values.Add(name, (kind, value,
                        kind == UnityEngine.Rendering.ShaderPropertyType.Texture ? material.GetTextureScale(name) : Vector2.one,
                        kind == UnityEngine.Rendering.ShaderPropertyType.Texture ? material.GetTextureOffset(name) : Vector2.zero));
                }
            }
            internal bool Contains(string name) => _values.ContainsKey(name);
            internal bool Matches(Material material, string name)
            {
                if (!_values.TryGetValue(name, out var row) || !material.HasProperty(name)) return false;
                return row.Kind switch
                {
                    UnityEngine.Rendering.ShaderPropertyType.Texture => material.GetTexture(name) == (Texture)row.Value &&
                        material.GetTextureScale(name).Equals(row.Scale) && material.GetTextureOffset(name).Equals(row.Offset),
                    UnityEngine.Rendering.ShaderPropertyType.Float or UnityEngine.Rendering.ShaderPropertyType.Range => material.GetFloat(name).Equals((float)row.Value),
                    UnityEngine.Rendering.ShaderPropertyType.Color => material.GetColor(name).Equals((Color)row.Value),
                    UnityEngine.Rendering.ShaderPropertyType.Vector => material.GetVector(name).Equals((Vector4)row.Value),
                    _ => false
                };
            }
            internal static int RawRenderQueue(Material material) =>
                (int)(AccessTools.Property(typeof(Material), "rawRenderQueue") ??
                    throw new MissingMemberException(typeof(Material).FullName, "rawRenderQueue")).GetValue(material, null);
            internal void ValidateTarget(NativeProfile target)
            {
                foreach (var pair in _values)
                    if (!target._values.TryGetValue(pair.Key, out var row) || !Compatible(pair.Value.Kind, row.Kind) ||
                        pair.Value.Kind == UnityEngine.Rendering.ShaderPropertyType.Texture && _dimensions[pair.Key] != target._dimensions[pair.Key])
                        throw new InvalidOperationException("An authored material profile does not retain a native property and kind: " + pair.Key);
            }
            private static bool Compatible(UnityEngine.Rendering.ShaderPropertyType first, UnityEngine.Rendering.ShaderPropertyType second) =>
                first == second || first is UnityEngine.Rendering.ShaderPropertyType.Float or UnityEngine.Rendering.ShaderPropertyType.Range &&
                    second is UnityEngine.Rendering.ShaderPropertyType.Float or UnityEngine.Rendering.ShaderPropertyType.Range;
            internal void CopyState(Material target, IEnumerable<string> keywords, int queue)
            {
                target.shaderKeywords = keywords.Distinct(StringComparer.Ordinal).ToArray();
                target.renderQueue = queue; target.enableInstancing = _instancing;
                target.doubleSidedGI = _doubleSided; target.globalIlluminationFlags = _illumination;
                for (var pass = 0; pass < target.passCount; pass++)
                {
                    var name = target.GetPassName(pass);
                    if (_passes.TryGetValue(name, out var enabled)) target.SetShaderPassEnabled(name, enabled);
                }
            }
            internal void Clear(Material target, string name)
            {
                var row = _values[name];
                switch (row.Kind)
                {
                    case UnityEngine.Rendering.ShaderPropertyType.Texture:
                        if (target.GetTexture(name) == (Texture)row.Value) target.SetTexture(name, null);
                        if (target.GetTextureScale(name).Equals(row.Scale)) target.SetTextureScale(name, Vector2.one);
                        if (target.GetTextureOffset(name).Equals(row.Offset)) target.SetTextureOffset(name, Vector2.zero);
                        break;
                    case UnityEngine.Rendering.ShaderPropertyType.Color: if (Matches(target, name)) target.SetColor(name, default); break;
                    case UnityEngine.Rendering.ShaderPropertyType.Vector: if (Matches(target, name)) target.SetVector(name, default); break;
                    default: if (Matches(target, name)) target.SetFloat(name, 0f); break;
                }
            }
            internal void Copy(Material target, IEnumerable<string> names)
            {
                foreach (var name in names)
                {
                    var row = _values[name];
                    if (!target.HasProperty(name)) throw new InvalidOperationException("An authored profile target has no declared property: " + name);
                    if (row.Kind == UnityEngine.Rendering.ShaderPropertyType.Texture)
                    {
                        target.SetTexture(name, (Texture)row.Value);
                        target.SetTextureScale(name, row.Scale); target.SetTextureOffset(name, row.Offset);
                    }
                    else if (row.Kind == UnityEngine.Rendering.ShaderPropertyType.Color) target.SetColor(name, (Color)row.Value);
                    else if (row.Kind == UnityEngine.Rendering.ShaderPropertyType.Vector) target.SetVector(name, (Vector4)row.Value);
                    else target.SetFloat(name, (float)row.Value);
                }
            }
        }

    }

    private sealed class CharacterModelMaterialProperty(CharacterModelProperty[] declarations)
    {
        private readonly int _id = Shader.PropertyToID(declarations[0].name);
        internal int Id => _id;
        internal Texture NativeTexture(Material material)
        {
            var current = material.GetTexture(_id);
            return _applied && current == _appliedTexture ? _nativeTexture : current;
        }
        private bool _applied;
        private Texture _nativeTexture, _appliedTexture;
        private float _nativeFloat, _appliedFloat;
        private bool _resolved;
        private Texture _resolvedNativeTexture;
        private string _resolvedBodyFingerprint;
        private CharacterModelProperty _selected;
        private string _selectedBundle;
        private static bool HasSourceDimensions(CharacterModelProperty[] declarations, int width, int height)
        {
            foreach (var declaration in declarations)
            {
                if (declaration.kind == "texture-remap" && declaration.MatchesSourceDimensions(width, height)) return true;
                if (declaration.SourceCandidates is { } candidates)
                    foreach (var candidate in candidates)
                        if (candidate.MatchesSourceDimensions(width, height)) return true;
            }
            return false;
        }
        internal string Resolve(Material material, CharacterModelCatalog catalog, string shader, string bundle, string bodyFingerprint)
        {
            var declaration = declarations[0];
            if (declaration.kind == "float") return null;
            var current = material.GetTexture(_id);
            if (!_applied || current != _appliedTexture) _nativeTexture = current;
            if (_resolved && ReferenceEquals(_resolvedNativeTexture, _nativeTexture) && _resolvedBodyFingerprint == bodyFingerprint) return _selectedBundle;
            (_selected, _selectedBundle) = SelectTexture(declarations, _nativeTexture, catalog, shader, bundle, bodyFingerprint);
            _resolvedNativeTexture = _nativeTexture;
            _resolvedBodyFingerprint = bodyFingerprint;
            _resolved = true;
            return _selectedBundle;
        }
        internal static (CharacterModelProperty Property, string Bundle) SelectTexture(CharacterModelProperty[] declarations,
            Texture native, CharacterModelCatalog catalog, string shader, string bundle, string bodyFingerprint)
        {
            var selected = declarations.FirstOrDefault(value => value.kind == "texture");
            var selectedBundle = selected == null ? null : selected.bundleFile ?? bundle;
            if (selected == null)
            {
                var fingerprint = native && native.dimension == UnityEngine.Rendering.TextureDimension.Tex2D &&
                    HasSourceDimensions(declarations, native.width, native.height)
                    ? CharacterModelTextureFingerprint(native) : null;
                selected = bodyFingerprint == null ? null : declarations.FirstOrDefault(value => value.kind == "texture-remap" &&
                    value.sourceTextureFingerprint == fingerprint && value.sourceBodyTextureFingerprint == bodyFingerprint);
                selected ??= declarations.FirstOrDefault(value => value.kind == "texture-remap" &&
                    value.sourceTextureFingerprint == fingerprint && value.sourceBodyTextureFingerprint == null);
                if (selected != null) selectedBundle = selected.bundleFile ?? bundle;
                else if (declarations.Any(value => value.kind == "texture-index"))
                {
                    selected = catalog.TextureRemap(shader, declarations[0].name, fingerprint, bodyFingerprint);
                    selectedBundle = selected?.bundleFile;
                }
            }
            return (selected, selectedBundle);
        }
        internal void Apply(Material material, CharacterModelCatalog catalog)
        {
            var declaration = declarations[0];
            if (declaration.kind != "float")
            {
                var current = material.GetTexture(_id);
                _appliedTexture = _selected == null ? _nativeTexture : catalog.Texture(_selectedBundle, _selected);
                if (current != _appliedTexture) material.SetTexture(_id, _appliedTexture);
            }
            else
            {
                var current = material.GetFloat(_id);
                if (!_applied || !current.Equals(_appliedFloat)) _nativeFloat = current;
                _appliedFloat = declaration.value;
                material.SetFloat(_id, _appliedFloat);
            }
            _applied = true;
        }
        internal void Restore(Material material)
        {
            if (!_applied) return;
            if (!material.HasProperty(_id))
                throw new InvalidOperationException("A native material must restore its source shader before an owned custom appearance property can be released.");
            if (declarations[0].kind != "float") { if (material.GetTexture(_id) == _appliedTexture) material.SetTexture(_id, _nativeTexture); }
            else if (material.GetFloat(_id).Equals(_appliedFloat)) material.SetFloat(_id, _nativeFloat);
            _applied = false;
        }

    }

    // Source identities used to validate the baked muscle calibration.
    private static readonly string[][] BodyShapeSampleKeys =
    [
        ["f710eacb3971f134d8fc4789d28eaf1c", "7dff7203cd76ba44fa32480f6493b741"],
        ["915364237588fd14a91ed6ccaf75097c", "3fbf74040c64ee14fa50d9ec1c4f56d9"]
    ];

    private static void ApplySupplementalBodyShape(GraphicsCharacter graphics, BodyShapeSelection selection)
    {
        if (_bodyShapesUnloading) return;
        var owner = graphics.GetComponent<BodyShapePresentation>() ?? graphics.gameObject.AddComponent<BodyShapePresentation>();
        owner.Bind(graphics);
        if (!owner.isActiveAndEnabled) return;
        if (DeferCharacterModelRefresh)
        {
            owner.DeferRefresh();
            return;
        }
        owner.Refresh(graphics, selection.Field, selection.Value, selection.DefaultValue, selection.Supplemental);
    }

    private static BodyShapeField GetBodyShapeField(int sex) => _bodyShapesUnloading ? null : BodyShapeFields[sex];

    private static void LoadBodyShapeFields()
    {
        for (var sex = 0; sex < BodyShapeFields.Length; sex++)
        {
            if (BodyShapeFields[sex] != null) continue;
            try
            {
                var filename = sex == 0 ? "BodyShapeFieldMale.json" : "BodyShapeFieldFemale.json";
                var path = System.IO.Path.Combine(Main.ModFolder, "BlenderModels", "BodyShapes", filename);
                BodyShapeFields[sex] = BodyShapeField.FromCalibration(JObject.Parse(System.IO.File.ReadAllText(path)), sex,
                    BodyShapeField.Continuation.Affine);
            }
            catch (Exception exception) { ReportBodyShapeError("calibration-" + sex, exception); }
        }
    }

    private static void ReportBodyShapeError(string key, Exception exception)
    {
        if (BodyShapeErrors.Add(key)) Main.Error("Unable to apply a body shape (" + key + "): " + exception);
    }

    private static bool IsProtectedBodyBone(Transform bone)
    {
        for (var current = bone; current; current = current.parent)
        {
            if (current.name is "Bip001 Head" or "Bip001 Neck" or "Bip001 L Hand" or "Bip001 R Hand" or
                "Bip001 L Foot" or "Bip001 R Foot" || current.name.StartsWith("Bip001 Tail", StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static float BodyShapeBoneLength(Transform bone)
    {
        for (var current = bone; current; current = current.parent)
        {
            if (current.localPosition.magnitude > 0.0001f) return current.localPosition.magnitude;
        }
        throw new InvalidOperationException("A native muscle bone has no measurable anchor spacing: " + bone.name);
    }

    private static int BodyShapeWeightIndex(BoneWeight weight, int index) => index switch
    { 0 => weight.boneIndex0, 1 => weight.boneIndex1, 2 => weight.boneIndex2, _ => weight.boneIndex3 };
    private static float BodyShapeWeight(BoneWeight weight, int index) => index switch
    { 0 => weight.weight0, 1 => weight.weight1, 2 => weight.weight2, _ => weight.weight3 };
    private static bool BodyShapeFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    private static bool BodyShapeFinite(Vector3 value) => BodyShapeFinite(value.x) && BodyShapeFinite(value.y) && BodyShapeFinite(value.z);

    private static CustomModels.SkinMeshSource.SurfaceBinding CreateAuthoredBaseBinding(Mesh original, Mesh authored, string identity,
        bool fixedClothOffsets = false)
    {
        if (!original || !authored || original == authored || original.vertexCount != authored.vertexCount) return null;
        var native = ReadBodyShapeRest(original); var target = ReadBodyShapeRest(authored);
        var count = original.vertexCount;
        var shapeCount = original.blendShapeCount;
        if (native.Tangents.Length != count || target.Tangents.Length != count ||
            !native.BindPoses.SequenceEqual(target.BindPoses) || !native.Weights.SequenceEqual(target.Weights) ||
            shapeCount != authored.blendShapeCount)
            throw new InvalidOperationException("An authored base changed its native skin, palette or physical layout.");
        var changed = Enumerable.Range(0, count).Select(index =>
            !native.Vertices[index].Equals(target.Vertices[index]) || !native.Normals[index].Equals(target.Normals[index]) ||
            !native.Tangents[index].Equals(target.Tangents[index])).ToArray();
        if (shapeCount > 0)
        {
            var sp = new Vector3[count]; var sn = new Vector3[count]; var st = new Vector3[count];
            var tp = new Vector3[count]; var tn = new Vector3[count]; var tt = new Vector3[count];
            for (var channel = 0; channel < shapeCount; channel++)
            {
                var frames = original.GetBlendShapeFrameCount(channel);
                if (original.GetBlendShapeName(channel) != authored.GetBlendShapeName(channel) ||
                    frames != authored.GetBlendShapeFrameCount(channel))
                    throw new InvalidOperationException("An authored base changed a native physical channel.");
                for (var frame = 0; frame < frames; frame++)
                {
                    if (original.GetBlendShapeFrameWeight(channel, frame) != authored.GetBlendShapeFrameWeight(channel, frame))
                        throw new InvalidOperationException("An authored base changed a native physical frame range.");
                    original.GetBlendShapeFrameVertices(channel, frame, sp, sn, st);
                    authored.GetBlendShapeFrameVertices(channel, frame, tp, tn, tt);
                    for (var index = 0; index < count; index++)
                        changed[index] |= !sp[index].Equals(tp[index]) || !sn[index].Equals(tn[index]) || !st[index].Equals(tt[index]);
                }
            }
        }
        if (!changed.Any(value => value)) return null;
        var vertices = new CustomModels.SkinMeshSource.SurfaceVertex[count];
        for (var index = 0; index < count; index++)
        {
            if (!changed[index])
            {
                vertices[index] = new CustomModels.SkinMeshSource.SurfaceVertex(index, Vector3.zero, Vector3.forward, Vector3.right, true);
                continue;
            }
            var normal = native.Normals[index].normalized; var tangent = (Vector3)native.Tangents[index];
            tangent = (tangent - normal * Vector3.Dot(normal, tangent)).normalized;
            var handedness = native.Tangents[index].w; var bitangent = Vector3.Cross(normal, tangent) * handedness;
            if (normal.sqrMagnitude < 0.99f || tangent.sqrMagnitude < 0.99f || bitangent.sqrMagnitude < 0.99f ||
                handedness is not (-1f or 1f) || target.Tangents[index].w != handedness)
                throw new InvalidOperationException("An authored base has no compatible native tangent frame.");
            Vector3 Coordinates(Vector3 value) => new(Vector3.Dot(value, tangent), Vector3.Dot(value, bitangent), Vector3.Dot(value, normal));
            vertices[index] = new CustomModels.SkinMeshSource.SurfaceVertex(index,
                Coordinates(target.Vertices[index] - native.Vertices[index]), Coordinates(target.Normals[index]),
                Coordinates((Vector3)target.Tangents[index]), false);
        }
        return new CustomModels.SkinMeshSource.SurfaceBinding(identity, Matrix4x4.identity, native.Tangents, vertices,
            authoredBase: authored, fixedClothOffsets: fixedClothOffsets);
    }

    private sealed class BodyShapeRest
    {
        internal Vector3[] Vertices, Normals, Muscular, MuscularNormals, MuscularTangents;
        internal Vector4[] Tangents;
        internal Matrix4x4[] BindPoses;
        internal BoneWeight[] Weights;
        internal int[] WeightedBones;
        internal int[] Triangles;
        private bool[] _boundary;
        private BodyShapeCut _cut;
        private ConditionalWeakTable<BodyShapeRest, JointMatch> _jointMatches;
        private bool _shadingChecked;
        private (Vector3[] Normals, Vector3[] Tangents) _repairedShading;
        internal bool[] Boundary => _boundary ??= BodyShapeBoundary(Vertices.Length, Triangles);
        internal BodyShapeCut Cut => _cut ??= new BodyShapeCut(Vertices, Triangles);

        private sealed class JointMatch
        {
            internal Matrix4x4 Frame;
            internal float Tolerance;
            internal IReadOnlyDictionary<int, (List<int> Vertices, float MaximumDistance)> Correspondence;
        }

        internal IReadOnlyDictionary<int, (List<int> Vertices, float MaximumDistance)> MatchCut(
            BodyShapeRest donor, Matrix4x4 frame, float tolerance)
        {
            // The preview and portrait can share the measured cut of the same rest meshes.
            _jointMatches ??= new ConditionalWeakTable<BodyShapeRest, JointMatch>();
            var match = _jointMatches.GetValue(donor, static _ => new JointMatch());
            if (match.Correspondence == null || !match.Frame.Equals(frame) || match.Tolerance != tolerance)
            {
                match.Correspondence = BodyShapeCut.Match(this, donor, frame, tolerance);
                match.Frame = frame;
                match.Tolerance = tolerance;
            }
            return match.Correspondence;
        }

        internal (Vector3[] Normals, Vector3[] Tangents) RepairedShading
        {
            get
            {
                if (_shadingChecked) return _repairedShading;
                _repairedShading = RepairShading();
                _shadingChecked = true;
                return _repairedShading;
            }
        }

        private (Vector3[] Normals, Vector3[] Tangents) RepairShading()
        {
            const float movementTolerance = 0.00001f * 0.00001f;
            var moving = new HashSet<(Vector3 Vertex, Vector3 Normal)>();
            for (var index = 0; index < Triangles.Length; index += 3)
            {
                var first = Triangles[index]; var second = Triangles[index + 1]; var third = Triangles[index + 2];
                // A translated triangle keeps its normal. Shared rest normals also
                // depend on triangles across a split UV seam.
                if ((Muscular[first] - Muscular[second]).sqrMagnitude <= movementTolerance &&
                    (Muscular[first] - Muscular[third]).sqrMagnitude <= movementTolerance &&
                    (Muscular[second] - Muscular[third]).sqrMagnitude <= movementTolerance) continue;
                moving.Add((Vertices[first], Normals[first])); moving.Add((Vertices[second], Normals[second]));
                moving.Add((Vertices[third], Normals[third]));
            }
            var stationary = new List<int>();
            var largeCorrections = 0;
            for (var index = 0; index < Vertices.Length; index++)
            {
                var normal = MuscularNormals[index];
                var tangent = MuscularTangents[index];
                if (normal.sqrMagnitude <= 0.00000001f && tangent.sqrMagnitude <= 0.00000001f ||
                    moving.Contains((Vertices[index], Normals[index]))) continue;
                stationary.Add(index);
                if (Vector3.Angle(Normals[index], Normals[index] + normal) > 5f) largeCorrections++;
            }
            if (stationary.Count == 0) return default;
            if (largeCorrections < Math.Max(3, Vertices.Length / 100))
            {
                var normals = (Vector3[])MuscularNormals.Clone();
                var tangents = (Vector3[])MuscularTangents.Clone();
                foreach (var index in stationary) normals[index] = tangents[index] = Vector3.zero;
                return (normals, tangents);
            }

            // A damaged frame can contain discontinuities at moving vertices too.
            // Transport the imported rest frame across the actual deformed triangles.
            var groups = new Dictionary<(Vector3 Vertex, Vector3 Normal, Vector3 Motion), int>();
            var rest = new List<Vector3>();
            var posed = new List<Vector3>();
            var indices = new int[Vertices.Length];
            for (var index = 0; index < Vertices.Length; index++)
            {
                var key = (Vertices[index], Normals[index], Muscular[index]);
                if (!groups.TryGetValue(key, out var group))
                {
                    groups.Add(key, group = rest.Count);
                    rest.Add(key.Item1);
                    posed.Add(key.Item1 + key.Item3);
                }
                indices[index] = group;
            }
            var triangles = Triangles.Select(index => indices[index]).ToArray();
            var before = BodyShapeNormals(rest.ToArray(), triangles);
            var after = BodyShapeNormals(posed.ToArray(), triangles);
            var repairedNormals = new Vector3[Vertices.Length];
            var repairedTangents = new Vector3[Vertices.Length];
            for (var index = 0; index < Vertices.Length; index++)
            {
                var group = indices[index];
                if (before[group].sqrMagnitude == 0f || after[group].sqrMagnitude == 0f) continue;
                var rotation = Quaternion.FromToRotation(before[group], after[group]);
                repairedNormals[index] = rotation * Normals[index] - Normals[index];
                if (Tangents.Length != Vertices.Length) continue;
                var tangent = (Vector3)Tangents[index];
                repairedTangents[index] = rotation * tangent - tangent;
            }
            return (repairedNormals, repairedTangents);
        }
    }

    private sealed class BodyShapeCut
    {
        internal readonly Vector3[] Points;
        internal readonly int[][] Vertices;
        internal readonly int[] Groups, Components;
        internal readonly bool[] Closed;
        internal readonly (int First, int Second)[] Edges;

        internal BodyShapeCut(Vector3[] vertices, int[] triangles)
        {
            var indices = new Dictionary<Vector3, int>();
            var points = new List<Vector3>();
            var groups = new int[vertices.Length];
            for (var vertex = 0; vertex < vertices.Length; vertex++)
            {
                if (!indices.TryGetValue(vertices[vertex], out var group))
                { indices.Add(vertices[vertex], group = points.Count); points.Add(vertices[vertex]); }
                groups[vertex] = group;
            }
            var boundary = BodyShapeEdges(triangles, groups).Where(pair => pair.Value == 1).Select(pair => pair.Key).ToArray();
            var members = boundary.SelectMany(edge => new[] { edge.Item1, edge.Item2 }).Distinct().OrderBy(index => index).ToArray();
            var remap = members.Select((group, index) => (group, index)).ToDictionary(pair => pair.group, pair => pair.index);
            Points = members.Select(group => points[group]).ToArray();
            var aliases = members.Select(_ => new List<int>()).ToArray();
            Groups = Enumerable.Repeat(-1, vertices.Length).ToArray();
            for (var vertex = 0; vertex < vertices.Length; vertex++)
                if (remap.TryGetValue(groups[vertex], out var group)) { Groups[vertex] = group; aliases[group].Add(vertex); }
            Vertices = aliases.Select(list => list.ToArray()).ToArray();
            Edges = boundary.Select(edge => (remap[edge.Item1], remap[edge.Item2])).ToArray();
            var neighbours = Points.Select(_ => new List<int>()).ToArray();
            foreach (var edge in Edges) { neighbours[edge.First].Add(edge.Second); neighbours[edge.Second].Add(edge.First); }
            Components = Enumerable.Repeat(-1, Points.Length).ToArray();
            var closed = new List<bool>();
            for (var seed = 0; seed < Points.Length; seed++)
            {
                if (Components[seed] >= 0) continue;
                var pending = new Stack<int>(); pending.Push(seed);
                var isClosed = true;
                while (pending.Count != 0)
                {
                    var point = pending.Pop();
                    if (Components[point] >= 0) continue;
                    Components[point] = closed.Count;
                    isClosed &= neighbours[point].Count == 2;
                    foreach (var neighbour in neighbours[point]) if (Components[neighbour] < 0) pending.Push(neighbour);
                }
                closed.Add(isClosed);
            }
            Closed = closed.ToArray();
        }

        internal float[] MinimumEdges(Vector3[] points)
        {
            var result = Enumerable.Repeat(float.PositiveInfinity, points.Length).ToArray();
            foreach (var edge in Edges)
            {
                var length = (points[edge.First] - points[edge.Second]).magnitude;
                result[edge.First] = Mathf.Min(result[edge.First], length);
                result[edge.Second] = Mathf.Min(result[edge.Second], length);
            }
            return result;
        }

        internal static Dictionary<int, (List<int> Vertices, float MaximumDistance)> Match(
            BodyShapeRest head, BodyShapeRest body, Matrix4x4 headToBody, float tolerance)
        {
            var result = new Dictionary<int, (List<int> Vertices, float MaximumDistance)>();
            var cells = new Dictionary<(int, int, int), List<int>>();
            var bodyBoundary = body.Boundary;
            for (var vertex = 0; vertex < body.Vertices.Length; vertex++)
            {
                if (!bodyBoundary[vertex]) continue;
                var key = Cell(body.Vertices[vertex]);
                if (!cells.TryGetValue(key, out var list)) cells.Add(key, list = []);
                list.Add(vertex);
            }
            var headBoundary = head.Boundary;
            for (var vertex = 0; vertex < head.Vertices.Length; vertex++)
            {
                if (!headBoundary[vertex]) continue;
                var point = headToBody.MultiplyPoint3x4(head.Vertices[vertex]);
                var cell = Cell(point);
                List<int> matches = null;
                for (var x = -1; x <= 1; x++) for (var y = -1; y <= 1; y++) for (var z = -1; z <= 1; z++)
                    if (cells.TryGetValue((cell.Item1 + x, cell.Item2 + y, cell.Item3 + z), out var candidates))
                        foreach (var candidate in candidates)
                            if ((body.Vertices[candidate] - point).sqrMagnitude <= tolerance * tolerance)
                                (matches ??= []).Add(candidate);
                if (matches != null) result.Add(vertex, (matches, tolerance));
            }
            var h = head.Cut; var b = body.Cut;
            var anchors = new HashSet<(int, int)>();
            foreach (var pair in result)
            {
                var group = h.Groups[pair.Key];
                if (group < 0) continue;
                foreach (var vertex in pair.Value.Vertices)
                {
                    var target = b.Groups[vertex];
                    if (target >= 0 && h.Closed[h.Components[group]] && b.Closed[b.Components[target]])
                        anchors.Add((h.Components[group], b.Components[target]));
                }
            }
            var ambiguousHeads = anchors.GroupBy(pair => pair.Item1).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            var ambiguousBodies = anchors.GroupBy(pair => pair.Item2).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            anchors.RemoveWhere(pair => ambiguousHeads.Contains(pair.Item1) || ambiguousBodies.Contains(pair.Item2));
            if (h.Points.Length != 0 && b.Points.Length != 0)
            {
                var hPoints = h.Points.Select(headToBody.MultiplyPoint3x4).ToArray();
                var hEdges = h.MinimumEdges(hPoints); var bEdges = b.MinimumEdges(b.Points);
                var hNearest = Enumerable.Repeat(-1, hPoints.Length).ToArray();
                var bNearest = Enumerable.Repeat(-1, b.Points.Length).ToArray();
                var hDistances = Enumerable.Repeat(float.PositiveInfinity, hPoints.Length).ToArray();
                var bDistances = Enumerable.Repeat(float.PositiveInfinity, b.Points.Length).ToArray();
                var hTies = new bool[hPoints.Length]; var bTies = new bool[b.Points.Length];
                // A pair can only pass the cut check within half of both local edge lengths.
                // Within that range, keep all competitors so reciprocal nearest points and ties are preserved.
                var searchDistance = bEdges.Max() * 0.5f;
                var searchDistanceSquared = searchDistance * searchDistance;
                var targetsByX = Enumerable.Range(0, b.Points.Length).OrderBy(index => b.Points[index].x).ToArray();
                for (var source = 0; source < hPoints.Length; source++)
                {
                    var point = hPoints[source];
                    var start = 0;
                    var end = targetsByX.Length;
                    while (start < end)
                    {
                        var middle = start + (end - start) / 2;
                        var x = point.x - b.Points[targetsByX[middle]].x;
                        if (x > 0f && x * x > searchDistanceSquared) start = middle + 1;
                        else end = middle;
                    }
                    for (var index = start; index < targetsByX.Length; index++)
                    {
                        var target = targetsByX[index];
                        var delta = point - b.Points[target];
                        if (delta.x < 0f && delta.x * delta.x > searchDistanceSquared) break;
                        var distance = delta.sqrMagnitude;
                        if (distance > searchDistanceSquared) continue;
                        if (distance < hDistances[source]) { hDistances[source] = distance; hNearest[source] = target; hTies[source] = false; }
                        else if (distance == hDistances[source]) hTies[source] = true;
                        if (distance < bDistances[target]) { bDistances[target] = distance; bNearest[target] = source; bTies[target] = false; }
                        else if (distance == bDistances[target]) bTies[target] = true;
                    }
                }
                var cycles = new Dictionary<(int, int), Dictionary<int, int>>();
                for (var source = 0; source < hPoints.Length; source++)
                {
                    var target = hNearest[source];
                    if (target < 0 || bNearest[target] != source || hTies[source] || bTies[target] ||
                        !h.Closed[h.Components[source]] || !b.Closed[b.Components[target]]) continue;
                    var maximum = Mathf.Min(hEdges[source], bEdges[target]) * 0.5f;
                    if (!BodyShapeFinite(maximum) || maximum <= 0f || hDistances[source] >= maximum * maximum) continue;
                    var key = (h.Components[source], b.Components[target]);
                    if (!cycles.TryGetValue(key, out var cycle)) cycles.Add(key, cycle = []);
                    cycle.Add(source, target);
                }
                var bodyEdges = b.Edges.Select(edge => Edge(edge.First, edge.Second)).ToHashSet();
                var complete = cycles.Where(pair => pair.Value.Count == h.Components.Count(value => value == pair.Key.Item1) &&
                    pair.Value.Count == b.Components.Count(value => value == pair.Key.Item2) &&
                    h.Edges.Where(edge => h.Components[edge.First] == pair.Key.Item1).All(edge =>
                        bodyEdges.Contains(Edge(pair.Value[edge.First], pair.Value[edge.Second])))).Select(pair => pair.Key).ToHashSet();
                for (var source = 0; source < hPoints.Length; source++)
                {
                    var target = hNearest[source];
                    if (target < 0 || bNearest[target] != source || hTies[source] || bTies[target]) continue;
                    var key = (h.Components[source], b.Components[target]);
                    // A complete reciprocal cycle identifies a cut whose source vertices all have an offset.
                    var full = complete.Contains(key);
                    if (!full && !anchors.Contains(key)) continue;
                    var maximum = Mathf.Min(hEdges[source], bEdges[target]) * (full ? 0.5f : 0.1f);
                    if (!BodyShapeFinite(maximum) || maximum <= 0f ||
                        (full ? hDistances[source] >= maximum * maximum : hDistances[source] > maximum * maximum)) continue;
                    foreach (var vertex in h.Vertices[source])
                    {
                        if (!result.TryGetValue(vertex, out var current)) current = ([], tolerance);
                        foreach (var member in b.Vertices[target]) if (!current.Vertices.Contains(member)) current.Vertices.Add(member);
                        result[vertex] = (current.Vertices, Mathf.Max(current.MaximumDistance, maximum));
                    }
                }
            }
            foreach (var pair in result) pair.Value.Vertices.Sort();
            return result;

            (int, int, int) Cell(Vector3 point) => (Mathf.FloorToInt(point.x / tolerance),
                Mathf.FloorToInt(point.y / tolerance), Mathf.FloorToInt(point.z / tolerance));
            static (int, int) Edge(int first, int second) => first < second ? (first, second) : (second, first);
        }
    }

    private static BodyShapeRest ReadBodyShapeRest(Mesh source)
    {
        return BodyShapeRestCache.GetValue(source, static mesh => ReadNativeRestMesh(mesh, readable =>
        {
            var vertexCount = mesh.vertexCount;
            var result = new BodyShapeRest { BindPoses = mesh.bindposes, Weights = mesh.boneWeights };
            result.Vertices = readable.vertices;
            result.Normals = readable.normals;
            result.Tangents = readable.tangents;
            result.Triangles = readable.triangles;
            if (result.Vertices.Length != vertexCount || result.Normals.Length != vertexCount ||
                result.Weights.Length != vertexCount || !result.Vertices.All(BodyShapeFinite) ||
                !result.Normals.All(BodyShapeFinite) || result.Triangles.Length % 3 != 0 ||
                result.Triangles.Any(index => index < 0 || index >= vertexCount))
                throw new InvalidOperationException("Native rest channels are incomplete: " + mesh.name);
            var weightedBones = new HashSet<int>();
            foreach (var weights in result.Weights)
            {
                for (var influence = 0; influence < 4; influence++)
                {
                    var weight = BodyShapeWeight(weights, influence);
                    var index = BodyShapeWeightIndex(weights, influence);
                    if (!BodyShapeFinite(weight) || weight < 0f || weight > 0f && (index < 0 || index >= result.BindPoses.Length))
                        throw new InvalidOperationException("A body skin weight references an invalid bindpose: " + mesh.name);
                    if (weight <= 0f) continue;
                    weightedBones.Add(index);
                }
            }
            result.WeightedBones = weightedBones.ToArray();
            var muscular = NativeBodyShapeFrame(mesh);
            if (muscular >= 0)
            {
                var frameWeight = mesh.GetBlendShapeFrameCount(muscular) == 1 ? mesh.GetBlendShapeFrameWeight(muscular, 0) : 0f;
                if (frameWeight <= 0f)
                    throw new InvalidOperationException("The native body frame range is unsupported: " + mesh.name);
                result.Muscular = new Vector3[vertexCount];
                result.MuscularNormals = new Vector3[vertexCount];
                result.MuscularTangents = new Vector3[vertexCount];
                mesh.GetBlendShapeFrameVertices(muscular, 0, result.Muscular, result.MuscularNormals, result.MuscularTangents);
                var multiplier = 100f / frameWeight;
                for (var index = 0; index < result.Muscular.Length; index++)
                {
                    result.Muscular[index] *= multiplier;
                    result.MuscularNormals[index] *= multiplier;
                    result.MuscularTangents[index] *= multiplier;
                    if (!BodyShapeFinite(result.Muscular[index]) || !BodyShapeFinite(result.MuscularNormals[index]) ||
                        !BodyShapeFinite(result.MuscularTangents[index]))
                        throw new InvalidOperationException("Native muscle channels are nonfinite: " + mesh.name);
                }
            }
            return result;
        }));
    }

    private static NativeRestProxy _nativeRestProxy;

    private sealed class NativeRestProxy
    {
        private readonly GameObject _host = new("Body shape rest proxy") { hideFlags = HideFlags.HideAndDontSave };
        private readonly SkinnedMeshRenderer _skin;
        private readonly List<Transform> _bones = [];

        internal NativeRestProxy()
        {
            _host.SetActive(false);
            _skin = _host.AddComponent<SkinnedMeshRenderer>();
            _skin.enabled = false;
        }

        internal bool IsAlive => _host;
        internal int BoneCapacity => _bones.Count;

        internal void Bake(Mesh source, Mesh target)
        {
            var bindPoses = source.bindposes;
            if (bindPoses.Length == 0) throw new InvalidOperationException("A body mesh has no bind bones.");
            while (_bones.Count < bindPoses.Length)
            {
                var bone = new GameObject("Bind proxy").transform;
                bone.SetParent(_host.transform, false);
                _bones.Add(bone);
            }

            var bones = new Transform[bindPoses.Length];
            for (var index = 0; index < bones.Length; index++)
            {
                var matrix = bindPoses[index].inverse;
                var bone = _bones[index];
                var x = (Vector3)matrix.GetColumn(0);
                var y = (Vector3)matrix.GetColumn(1);
                var z = (Vector3)matrix.GetColumn(2);
                var scale = new Vector3(x.magnitude, y.magnitude, z.magnitude);
                if (scale.x < 1e-8f || scale.y < 1e-8f || scale.z < 1e-8f) throw new InvalidOperationException("A body bindpose is singular.");
                if (Vector3.Dot(Vector3.Cross(x, y), z) < 0f) scale.x = -scale.x;
                bone.localPosition = matrix.GetColumn(3);
                bone.localRotation = Quaternion.LookRotation(z / scale.z, y / scale.y);
                bone.localScale = scale;
                var identity = bone.localToWorldMatrix * bindPoses[index];
                for (var component = 0; component < 16; component++)
                {
                    if (!BodyShapeFinite(identity[component]) || Mathf.Abs(identity[component] - Matrix4x4.identity[component]) > 0.0001f)
                        throw new InvalidOperationException("A body bindpose did not form an identity skin matrix.");
                }
                bones[index] = bone;
            }

            _skin.sharedMesh = source;
            _skin.bones = bones;
            _skin.rootBone = bones[0];
            for (var index = 0; index < source.blendShapeCount; index++) _skin.SetBlendShapeWeight(index, 0f);
            _skin.BakeMesh(target);
        }

        internal void Reset()
        {
            _skin.sharedMesh = null;
            _skin.bones = [];
            _skin.rootBone = null;
        }

        internal void Destroy()
        {
            if (_host) UnityEngine.Object.Destroy(_host);
        }
    }

    internal static T ReadNativeRestMesh<T>(Mesh mesh, Func<Mesh, T> read)
    {
        if (mesh.isReadable) return read(mesh);

        // A nested read rents a different proxy. The cached one owns no source
        // mesh and retains only a bounded number of inactive transforms.
        const int maximumRetainedBones = 256;
        var proxy = _nativeRestProxy;
        _nativeRestProxy = null;
        if (proxy?.IsAlive != true) proxy = new NativeRestProxy();
        Mesh baked = null;
        try
        {
            baked = new Mesh();
            proxy.Bake(mesh, baked);
            return read(baked);
        }
        finally
        {
            if (baked) UnityEngine.Object.Destroy(baked);
            if (proxy.IsAlive && !_bodyShapesUnloading && _nativeRestProxy == null &&
                proxy.BoneCapacity <= maximumRetainedBones)
            {
                proxy.Reset();
                _nativeRestProxy = proxy;
            }
            else proxy.Destroy();
        }
    }


    private static bool[] BodyShapeBoundary(int vertices, int[] triangles)
    {
        var result = new bool[vertices];
        foreach (var pair in BodyShapeEdges(triangles).Where(pair => pair.Value == 1))
        { result[pair.Key.Item1] = true; result[pair.Key.Item2] = true; }
        return result;
    }

    private static Dictionary<(int, int), int> BodyShapeEdges(int[] triangles, int[] groups = null,
        Dictionary<(int, int), int> workspace = null)
    {
        var edges = workspace ?? new Dictionary<(int, int), int>(triangles.Length / 2);
        edges.Clear();
        for (var index = 0; index < triangles.Length; index += 3)
        {
            var first = groups == null ? triangles[index] : groups[triangles[index]];
            var second = groups == null ? triangles[index + 1] : groups[triangles[index + 1]];
            var third = groups == null ? triangles[index + 2] : groups[triangles[index + 2]];
            if (first == second || second == third || first == third) continue;
            Add(first, second); Add(second, third); Add(third, first);
        }
        return edges;
        void Add(int first, int second)
        {
            var key = first < second ? (first, second) : (second, first);
            edges.TryGetValue(key, out var count);
            edges[key] = count + 1;
        }
    }

    private readonly struct BodyShapeSample(Vector3 point, Vector3 delta, float weight)
    {
        internal readonly Vector3 Point = point;
        internal readonly Vector3 Delta = delta;
        internal readonly float Weight = weight;
    }

    private sealed class BodyShapeField
    {
        internal enum Continuation { Bounded, Affine }
        private readonly Dictionary<string, BodyShapeSample[]> _samples;
        private readonly Dictionary<string, float> _support;
        private readonly Dictionary<string, SampleIndex> _indices;
        private readonly BodyShapeField _parent;
        private readonly Dictionary<string, AffineRest> _affine;

        internal sealed class AffineRest
        {
            private readonly Vector3 _center, _mean;
            private readonly Matrix4x4 _gradient;
            internal readonly Matrix4x4 Derivative;
            internal AffineRest(IReadOnlyList<BodyShapeSample> samples)
            {
                var total = samples.Sum(sample => (double)sample.Weight);
                var center = new double[3]; var mean = new double[3];
                if (total <= 0d || double.IsNaN(total) || double.IsInfinity(total))
                    throw new InvalidOperationException("A physical affine rest has no finite sample support.");
                var origin = samples[0];
                for (var axis = 0; axis < 3; axis++)
                {
                    center[axis] = origin.Point[axis];
                    mean[axis] = origin.Delta[axis];
                }
                for (var index = 0; index < samples.Count; index++)
                {
                    var sample = samples[index];
                    for (var axis = 0; axis < 3; axis++)
                    {
                        center[axis] += ((double)sample.Point[axis] - origin.Point[axis]) * sample.Weight / total;
                        mean[axis] += ((double)sample.Delta[axis] - origin.Delta[axis]) * sample.Weight / total;
                    }
                }
                var covariance = new double[3, 3];
                var cross = new double[3, 3];
                var point = new double[3];
                var delta = new double[3];
                for (var index = 0; index < samples.Count; index++)
                {
                    var sample = samples[index];
                    var weight = sample.Weight / total;
                    for (var axis = 0; axis < 3; axis++)
                    {
                        point[axis] = sample.Point[axis] - center[axis];
                        delta[axis] = sample.Delta[axis] - mean[axis];
                    }
                    for (var row = 0; row < 3; row++)
                        for (var column = 0; column < 3; column++)
                        {
                            covariance[row, column] += point[row] * point[column] * weight;
                            cross[row, column] += delta[row] * point[column] * weight;
                        }
                }
                var axes = new double[3, 3];
                for (var axis = 0; axis < 3; axis++) axes[axis, axis] = 1d;
                for (var iteration = 0; iteration < 32; iteration++)
                {
                    var first = 0; var second = 1;
                    for (var row = 0; row < 3; row++)
                        for (var column = row + 1; column < 3; column++)
                            if (Math.Abs(covariance[row, column]) > Math.Abs(covariance[first, second]))
                            { first = row; second = column; }
                    var scale = Enumerable.Range(0, 3).Max(axis => Math.Abs(covariance[axis, axis]));
                    if (Math.Abs(covariance[first, second]) <= Math.Max(scale * 1e-14d, double.Epsilon)) break;
                    var angle = .5d * Math.Atan2(2d * covariance[first, second], covariance[second, second] - covariance[first, first]);
                    var cosine = Math.Cos(angle); var sine = Math.Sin(angle);
                    var rotation = new double[3, 3];
                    for (var axis = 0; axis < 3; axis++) rotation[axis, axis] = 1d;
                    rotation[first, first] = rotation[second, second] = cosine;
                    rotation[first, second] = sine; rotation[second, first] = -sine;
                    var next = new double[3, 3]; var basis = new double[3, 3];
                    for (var row = 0; row < 3; row++)
                        for (var column = 0; column < 3; column++)
                        {
                            for (var i = 0; i < 3; i++)
                            {
                                basis[row, column] += axes[row, i] * rotation[i, column];
                                for (var j = 0; j < 3; j++)
                                    next[row, column] += rotation[i, row] * covariance[i, j] * rotation[j, column];
                            }
                        }
                    covariance = next; axes = basis;
                }
                var maximum = Enumerable.Range(0, 3).Max(axis => covariance[axis, axis]);
                var inverse = new double[3, 3];
                for (var eigen = 0; eigen < 3; eigen++)
                {
                    var value = covariance[eigen, eigen];
                    if (value <= maximum * 1e-8d || value <= 0d) continue;
                    for (var row = 0; row < 3; row++)
                        for (var column = 0; column < 3; column++)
                            inverse[row, column] += axes[row, eigen] * axes[column, eigen] / value;
                }
                // Unobserved covariance directions have zero displacement gradient,
                // retaining the identity rest map instead of inventing compression.
                _gradient = Matrix4x4.zero;
                Derivative = Matrix4x4.identity;
                for (var row = 0; row < 3; row++)
                    for (var column = 0; column < 3; column++)
                    {
                        var value = 0d;
                        for (var axis = 0; axis < 3; axis++) value += cross[row, axis] * inverse[axis, column];
                        if (double.IsNaN(value) || double.IsInfinity(value) || !BodyShapeFinite((float)value))
                            throw new InvalidOperationException("A physical affine rest has a nonfinite displacement gradient.");
                        _gradient[row, column] = (float)value;
                        Derivative[row, column] += _gradient[row, column];
                    }
                var determinant = Derivative.determinant;
                if (!BodyShapeFinite(determinant) || determinant < 0.001f)
                {
                    // A thin or sparsely weighted surface can give the fit a
                    // collapsing extrapolation away from its samples. Preserve
                    // the fitted motion at the sample center and limit the gradient.
                    var squaredNorm = 0d;
                    for (var row = 0; row < 3; row++)
                    for (var column = 0; column < 3; column++)
                    {
                        var coefficient = (double)_gradient[row, column];
                        squaredNorm += coefficient * coefficient;
                    }

                    var amount = (float)(0.8d / Math.Sqrt(squaredNorm));
                    Derivative = Matrix4x4.identity;
                    for (var row = 0; row < 3; row++)
                    for (var column = 0; column < 3; column++)
                    {
                        _gradient[row, column] *= amount;
                        Derivative[row, column] += _gradient[row, column];
                    }
                }
                _center = new Vector3((float)center[0], (float)center[1], (float)center[2]);
                _mean = new Vector3((float)mean[0], (float)mean[1], (float)mean[2]);
            }
            internal Vector3 Evaluate(Vector3 point) => _gradient.MultiplyVector(point - _center) + _mean;
        }
        private BodyShapeField(Dictionary<string, BodyShapeSample[]> samples, Dictionary<string, float> support)
        {
            _samples = samples;
            _support = support;
            _indices = samples.ToDictionary(pair => pair.Key, pair => new SampleIndex(pair.Value), StringComparer.Ordinal);
        }
        internal static BodyShapeField FromCalibration(JObject document, int sex, Continuation continuation)
        {
            if ((int?)document["schemaVersion"] != 1 || (int?)document["sex"] != sex ||
                (string)document["coordinateDomain"] != "normalized-native-bone-local" ||
                document["sourceKeys"] is not JArray sources || !sources.Values<string>().SequenceEqual(BodyShapeSampleKeys[sex]) ||
                document["samples"] is not JArray rows || rows.Count == 0)
                throw new InvalidOperationException("The body-shape calibration has an incompatible source or schema.");
            var samples = new Dictionary<string, BodyShapeSample[]>(StringComparer.Ordinal);
            var support = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (var row in rows)
            {
                var bone = (string)row["bone"];
                if (string.IsNullOrWhiteSpace(bone) || samples.ContainsKey(bone) ||
                    row["points"] is not JArray points || row["delta"] is not JArray delta ||
                    row["weights"] is not JArray weights || weights.Count == 0 ||
                    points.Count != weights.Count * 3 || delta.Count != points.Count)
                    throw new InvalidOperationException("The body-shape calibration has an incomplete bone sample.");
                var radius = Number(row["support"]);
                if (radius <= 0f) throw new InvalidOperationException("A body-shape calibration has no spatial support.");
                var values = new BodyShapeSample[weights.Count];
                for (var index = 0; index < values.Length; index++)
                {
                    var weight = Number(weights[index]);
                    if (weight <= 0f || weight > 1f) throw new InvalidOperationException("A body-shape calibration has an invalid skin weight.");
                    values[index] = new BodyShapeSample(Vector(points, index), Vector(delta, index), weight);
                }
                samples.Add(bone, values);
                support.Add(bone, radius);
            }
            // Supplemental volume changes must remain smooth inside coarse garment
            // triangles as well as the finer body surface they cover.
            return continuation == Continuation.Bounded ? new BodyShapeField(samples, support) :
                new BodyShapeField(samples.ToDictionary(pair => pair.Key, pair => pair.Value.ToList(), StringComparer.Ordinal),
                    null, continuation);

            static float Number(JToken value)
            {
                if (value == null || value.Type is not (JTokenType.Float or JTokenType.Integer) || !BodyShapeFinite((float)value))
                    throw new InvalidOperationException("A body-shape calibration has a nonfinite or nonnumeric sample.");
                return (float)value;
            }
            static Vector3 Vector(JArray values, int index) => new(Number(values[index * 3]),
                Number(values[index * 3 + 1]), Number(values[index * 3 + 2]));
        }
        private BodyShapeField(Dictionary<string, List<BodyShapeSample>> samples, BodyShapeField parent,
            Continuation continuation)
        {
            _parent = parent;
            if (continuation == Continuation.Affine)
            {
                _affine = samples.ToDictionary(pair => pair.Key, pair => new AffineRest(pair.Value), StringComparer.Ordinal);
                _samples = samples.ToDictionary(pair => pair.Key, _ => Array.Empty<BodyShapeSample>(), StringComparer.Ordinal);
                _support = []; _indices = [];
                return;
            }
            _samples = samples.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
            _support = [];
            foreach (var pair in _samples.ToArray())
            {
                var values = pair.Value;
                var minimum = values[0].Point;
                var maximum = minimum;
                foreach (var sample in values)
                {
                    minimum = Vector3.Min(minimum, sample.Point);
                    maximum = Vector3.Max(maximum, sample.Point);
                }
                var spread = maximum - minimum;
                var axis = spread.y > spread.x ? 1 : 0;
                if (spread.z > spread[axis]) axis = 2;
                var order = Enumerable.Range(0, values.Length).ToArray();
                Array.Sort(order, (first, second) =>
                {
                    var comparison = values[first].Point[axis].CompareTo(values[second].Point[axis]);
                    return comparison != 0 ? comparison : first.CompareTo(second);
                });
                var distances = new List<float>();
                for (var position = 0; position < order.Length; position++)
                {
                    var sample = values[order[position]];
                    var distance = float.MaxValue;
                    for (var direction = -1; direction <= 1; direction += 2)
                    for (var next = position + direction; next >= 0 && next < order.Length; next += direction)
                    {
                        var other = values[order[next]];
                        var along = other.Point[axis] - sample.Point[axis];
                        if (along * along >= distance) break;
                        var squared = (other.Point - sample.Point).sqrMagnitude;
                        if (squared > 1e-8f) distance = Mathf.Min(distance, squared);
                    }
                    if (distance < float.MaxValue) distances.Add(Mathf.Sqrt(distance));
                }
                // A sparse twist influence can describe only one spatial point.
                // Inherit the calibrated field or a supported ancestor for that bone.
                if (distances.Count == 0) { _samples.Remove(pair.Key); continue; }
                distances.Sort();
                _support.Add(pair.Key, distances[(distances.Count - 1) * 3 / 4] * 3f);
            }
            _indices = _samples.ToDictionary(pair => pair.Key, pair => new SampleIndex(pair.Value), StringComparer.Ordinal);
        }
        internal bool Contains(string bone) => _samples.ContainsKey(bone) || _parent != null && _parent.Contains(bone);
        internal int ResolveAnchor(Transform[] bones, int influence)
        {
            if (Contains(bones[influence].name)) return influence;
            for (var bone = bones[influence].parent; bone; bone = bone.parent)
            {
                if (!Contains(bone.name)) continue;
                var index = Array.IndexOf(bones, bone);
                if (index >= 0) return index;
            }
            throw new InvalidOperationException("The native muscle field has no mapped ancestor for: " + bones[influence].name);
        }
        internal static BodyShapeField Complete(BodyShapeField parent, List<BodyShapeRenderer> rows,
            Func<BodyShapeRenderer, BodyShapeRest> physicalRest = null,
            Func<BodyShapeRenderer, Transform[]> physicalBones = null,
            Func<Transform, float> physicalLength = null, Continuation continuation = Continuation.Bounded)
        {
            var samples = new Dictionary<string, List<BodyShapeSample>>(StringComparer.Ordinal);
            var seen = new List<(Mesh Original, Transform[] Bones)>();
            foreach (var row in rows)
            {
                if (physicalRest == null && NativeBodyShapeFrame(row.Original) < 0) continue;
                var sourceBones = physicalBones == null ? row.Renderer.bones : physicalBones(row);
                if (seen.Any(source => source.Original == row.Original && source.Bones.SequenceEqual(sourceBones))) continue;
                var rest = physicalRest == null ? ReadBodyShapeRest(row.Original) : physicalRest(row);
                var bones = sourceBones.Take(rest.BindPoses.Length).ToArray();
                if (bones.Length < rest.BindPoses.Length || rest.Muscular == null)
                    throw new InvalidOperationException("An actor's native muscle source is incomplete.");
                seen.Add((row.Original, sourceBones));
                var lengths = physicalLength == null ? bones.Select(BodyShapeBoneLength).ToArray() : new float[bones.Length];
                var boneSamples = new List<BodyShapeSample>[bones.Length];
                for (var vertex = 0; vertex < rest.Vertices.Length; vertex++)
                {
                    var weights = rest.Weights[vertex];
                    for (var influence = 0; influence < 4; influence++)
                    {
                        var weight = BodyShapeWeight(weights, influence);
                        if (weight <= 0f) continue;
                        var index = BodyShapeWeightIndex(weights, influence);
                        var list = boneSamples[index];
                        if (list == null)
                        {
                            var bone = bones[index];
                            var name = bone.name;
                            if (!samples.TryGetValue(name, out list)) samples.Add(name, list = []);
                            boneSamples[index] = list;
                            if (physicalLength != null) lengths[index] = physicalLength(bone);
                        }
                        list.Add(new BodyShapeSample(rest.BindPoses[index].MultiplyPoint3x4(rest.Vertices[vertex]) / lengths[index],
                            rest.BindPoses[index].MultiplyVector(rest.Muscular[vertex]) / lengths[index], weight));
                    }
                }
            }
            return samples.Count == 0 ? parent : new BodyShapeField(samples, parent, continuation);
        }
        internal Vector3 Evaluate(string bone, Vector3 point)
        {
            if (_affine != null && _affine.TryGetValue(bone, out var affine)) return affine.Evaluate(point);
            if (!_samples.TryGetValue(bone, out var samples))
            {
                if (_parent != null) return _parent.Evaluate(bone, point);
                throw new InvalidOperationException("The native muscle field has no bone: " + bone);
            }
            var nearest = _indices[bone].Find(point);
            if (nearest.Exact != int.MaxValue) return samples[nearest.Exact].Delta;
            var support = _support[bone];
            var confidence = _parent == null ? Mathf.Clamp01(1f - nearest.FirstDistance / (support * support)) : 1f;
            if (_parent == null && confidence == 0f) return Vector3.zero;
            var blend = _parent == null ? 0f : Mathf.Clamp01((Mathf.Sqrt(nearest.FirstDistance) - support) / support);
            blend = blend * blend * (3f - 2f * blend);
            if (blend == 1f) return _parent.Contains(bone) ? _parent.Evaluate(bone, point) : Vector3.zero;
            var result = Vector3.zero;
            var total = 0f;
            var radius = Mathf.Sqrt(nearest.FarthestDistance);
            for (var index = 0; index < 8; index++)
            {
                var (sampleIndex, distance) = nearest.Get(index);
                if (sampleIndex == int.MaxValue) break;
                // The outer neighbour has zero weight and zero derivative when
                // the neighbourhood changes. Nearby garment layers share a continuous field.
                var length = Mathf.Sqrt(distance);
                var kernel = (radius - length) / (radius * length);
                var weight = samples[sampleIndex].Weight * kernel * kernel;
                result += samples[sampleIndex].Delta * weight;
                total += weight;
            }
            var local = total > 0f ? result / total : samples[nearest.Get(0).Index].Delta;
            if (_parent == null) return local * confidence * confidence;
            if (blend == 0f) return local;
            return Vector3.Lerp(local, _parent.Contains(bone) ? _parent.Evaluate(bone, point) : Vector3.zero, blend);
        }

        internal AffineRest FindAffineRest(string bone) =>
            _affine != null && _affine.TryGetValue(bone, out var affine) ? affine : _parent?.FindAffineRest(bone);

        private sealed class SampleIndex
        {
            private readonly BodyShapeSample[] _samples;
            private readonly int[] _order;
            private readonly byte[] _axes;
            private readonly IComparer<int>[] _comparers;

            internal SampleIndex(BodyShapeSample[] samples)
            {
                _samples = samples;
                _order = Enumerable.Range(0, samples.Length).ToArray();
                _axes = new byte[samples.Length];
                _comparers = Enumerable.Range(0, 3).Select(axis => Comparer<int>.Create((first, second) =>
                {
                    var comparison = samples[first].Point[axis].CompareTo(samples[second].Point[axis]);
                    return comparison != 0 ? comparison : first.CompareTo(second);
                })).ToArray();
                Build(0, samples.Length);
            }

            private void Build(int first, int end)
            {
                if (first >= end) return;
                var minimum = _samples[_order[first]].Point;
                var maximum = minimum;
                for (var index = first + 1; index < end; index++)
                {
                    var point = _samples[_order[index]].Point;
                    minimum = Vector3.Min(minimum, point);
                    maximum = Vector3.Max(maximum, point);
                }
                var spread = maximum - minimum;
                var axis = spread.y > spread.x ? 1 : 0;
                if (spread.z > spread[axis]) axis = 2;
                Array.Sort(_order, first, end - first, _comparers[axis]);
                var middle = first + (end - first) / 2;
                _axes[middle] = (byte)axis;
                Build(first, middle);
                Build(middle + 1, end);
            }

            internal Neighbours Find(Vector3 point)
            {
                var result = new Neighbours();
                result.Initialize();
                Search(0, _order.Length, point, ref result);
                return result;
            }

            private void Search(int first, int end, Vector3 point, ref Neighbours result)
            {
                if (first >= end) return;
                var middle = first + (end - first) / 2;
                var source = _order[middle];
                var delta = _samples[source].Point - point;
                result.Offer(source, delta.sqrMagnitude);
                var difference = delta[_axes[middle]];
                if (difference > 0f) Search(first, middle, point, ref result);
                else Search(middle + 1, end, point, ref result);
                // Keep equal-distance candidates and the first source within
                // the original exact-match radius, regardless of tree order.
                if (difference * difference > result.Radius) return;
                if (difference > 0f) Search(middle + 1, end, point, ref result);
                else Search(first, middle, point, ref result);
            }

            internal struct Neighbours
            {
                private int _first, _second, _third, _fourth, _fifth, _sixth, _seventh, _eighth;
                private float _one, _two, _three, _four, _five, _six, _seven, _eight;
                internal int Exact;
                internal float FirstDistance => _one;
                internal float FarthestDistance => _eight < float.MaxValue ? _eight :
                    _seven < float.MaxValue ? _seven : _six < float.MaxValue ? _six : _five < float.MaxValue ? _five :
                    _four < float.MaxValue ? _four : _three < float.MaxValue ? _three : _two < float.MaxValue ? _two : _one;
                internal float Radius => Exact == int.MaxValue ? _eight : 1e-10f;
                internal void Initialize()
                {
                    _first = _second = _third = _fourth = _fifth = _sixth = _seventh = _eighth = Exact = int.MaxValue;
                    _one = _two = _three = _four = _five = _six = _seven = _eight = float.MaxValue;
                }
                private static bool Earlier(float distance, int source, float currentDistance, int current) =>
                    distance < currentDistance || distance == currentDistance && source < current;
                internal void Offer(int source, float distance)
                {
                    if (distance < 1e-10f) { Exact = Math.Min(Exact, source); return; }
                    if (Exact != int.MaxValue || !Earlier(distance, source, _eight, _eighth)) return;
                    for (var index = 0; index < 8; index++)
                    {
                        var current = Get(index);
                        if (!Earlier(distance, source, current.Distance, current.Index)) continue;
                        for (var next = 7; next > index; next--) { var previous = Get(next - 1); Set(next, previous.Index, previous.Distance); }
                        Set(index, source, distance);
                        break;
                    }
                }
                private void Set(int index, int source, float distance)
                {
                    switch (index)
                    {
                        case 0: _first = source; _one = distance; break;
                        case 1: _second = source; _two = distance; break;
                        case 2: _third = source; _three = distance; break;
                        case 3: _fourth = source; _four = distance; break;
                        case 4: _fifth = source; _five = distance; break;
                        case 5: _sixth = source; _six = distance; break;
                        case 6: _seventh = source; _seven = distance; break;
                        case 7: _eighth = source; _eight = distance; break;
                    }
                }
                internal (int Index, float Distance) Get(int index) => index switch
                { 0 => (_first, _one), 1 => (_second, _two), 2 => (_third, _three), 3 => (_fourth, _four),
                    4 => (_fifth, _five), 5 => (_sixth, _six), 6 => (_seventh, _seven), 7 => (_eighth, _eight),
                    _ => throw new ArgumentOutOfRangeException(nameof(index)) };
            }
        }
    }

    private sealed class BodyShapeRenderer
    {
        internal SkinnedMeshRenderer Renderer;
        internal CustomModels.SkinMeshSource Source;
        internal Mesh Original;
        internal bool UseNativeFrame;
        internal bool Identity;
        internal bool HeadAttachment;
        internal bool CalibrationSource;
        internal bool Wardrobe;
    }

    private sealed class BodyShapeSeam(Vector3 point, Vector3 delta, bool native,
        Quaternion? positiveRotation = null, Quaternion? negativeRotation = null)
    {
        internal readonly Vector3 Point = point;
        internal Vector3 Delta { get; private set; } = delta;
        internal readonly bool Native = native;
        internal Matrix4x4? Derivative { get; private set; }
        internal readonly Quaternion? PositiveRotation = positiveRotation, NegativeRotation = negativeRotation;

        internal void SetSurface(Vector3 displacement, Matrix4x4 gradient)
        {
            Delta = displacement;
            Derivative = gradient;
        }
    }

    private sealed class BodyShapeSeams
    {
        private const float Weld = 0.0001f;
        private readonly Dictionary<(string, int, int, int), List<BodyShapeSeam>> _points = [];
        internal BodyShapeSeam Reserve(string bone, Vector3 point)
        {
            var seam = new BodyShapeSeam(point, Vector3.zero, false);
            Add(bone, seam);
            return seam;
        }

        internal void Remove(string bone, BodyShapeSeam seam)
        {
            var key = Key(bone, seam.Point);
            var list = _points[key];
            if (list.Remove(seam) && list.Count == 0) _points.Remove(key);
        }

        internal void AddNative(string bone, Vector3 point, Vector3 delta, Vector3 normal, Vector3? tangent,
            Vector3 deltaNormal, Vector3 deltaTangent)
        {
            if (tangent is { } nativeTangent)
            {
                var rest = Quaternion.Inverse(Orientation(normal, nativeTangent));
                Add(bone, new BodyShapeSeam(point, delta, true, positiveRotation: Orientation(normal + deltaNormal, nativeTangent + deltaTangent) * rest,
                    negativeRotation: Orientation(normal - deltaNormal, nativeTangent - deltaTangent) * rest));
            }
            else Add(bone, new BodyShapeSeam(point, delta, true,
                positiveRotation: Quaternion.FromToRotation(normal, normal + deltaNormal),
                negativeRotation: Quaternion.FromToRotation(normal, normal - deltaNormal)));
        }

        private static Quaternion Orientation(Vector3 normal, Vector3 tangent)
        {
            normal.Normalize();
            tangent = (tangent - normal * Vector3.Dot(normal, tangent)).normalized;
            if (!BodyShapeFinite(normal) || !BodyShapeFinite(tangent) || normal.sqrMagnitude < 0.99f || tangent.sqrMagnitude < 0.99f)
                throw new InvalidOperationException("A native body cut has an invalid surface frame.");
            return Quaternion.LookRotation(normal, tangent);
        }

        private void Add(string bone, BodyShapeSeam seam)
        {
            var key = Key(bone, seam.Point);
            if (!_points.TryGetValue(key, out var list)) _points.Add(key, list = []);
            list.Add(seam);
        }
        internal bool TryGet(string bone, Vector3 point, out BodyShapeSeam seam)
        {
            seam = null;
            var key = Key(bone, point);
            BodyShapeSeam match = null;
            var minimum = Weld * Weld;
            for (var x = -1; x <= 1; x++) for (var y = -1; y <= 1; y++) for (var z = -1; z <= 1; z++)
            {
                if (!_points.TryGetValue((bone, key.Item2 + x, key.Item3 + y, key.Item4 + z), out var list)) continue;
                foreach (var candidate in list)
                {
                    var distance = (candidate.Point - point).sqrMagnitude;
                    if (distance > Weld * Weld || match != null && match.Native && !candidate.Native) continue;
                    if (match == null || candidate.Native && !match.Native || distance < minimum) { minimum = distance; match = candidate; }
                }
            }
            if (match == null) return false;
            seam = match;
            return true;
        }
        private static (string, int, int, int) Key(string bone, Vector3 point) =>
            (bone, Mathf.FloorToInt(point.x / Weld), Mathf.FloorToInt(point.y / Weld), Mathf.FloorToInt(point.z / Weld));
    }

    private static bool IsBodyIdentityPart(GraphicsCharacterDefinitions.BodyPart part) => part is
        GraphicsCharacterDefinitions.BodyPart.Head or GraphicsCharacterDefinitions.BodyPart.Helmet or
        GraphicsCharacterDefinitions.BodyPart.Hair or
        GraphicsCharacterDefinitions.BodyPart.Beard or
        GraphicsCharacterDefinitions.BodyPart.Horns or GraphicsCharacterDefinitions.BodyPart.Tail;

    private static bool IsProtectedBodyRenderer(GraphicsCharacter graphics, SkinnedMeshRenderer renderer, out bool headAttachment)
    {
        headAttachment = false;
        foreach (var slots in new[] { graphics.ShapeSkinnedMeshRenderersPerBodySlot, graphics.ArmorSkinnedMeshRenderersPerBodySlot })
        {
            if (slots == null) continue;
            for (var slot = 0; slot < slots.Length; slot++)
            {
                var part = (BodyPart)slot;
                if (!IsBodyIdentityPart(part) || slots[slot]?.Contains(renderer) != true) continue;
                if (part != BodyPart.Head) return true;
                headAttachment = true;
            }
        }
        return false;
    }

    private static List<BodyShapeRenderer> CaptureBodyShapeRenderers(GraphicsCharacter graphics, bool bodyShapeEnabled)
    {
        var result = new Dictionary<SkinnedMeshRenderer, BodyShapeRenderer>();
        var allowNativeFrames = bodyShapeEnabled || !UsesBodyShapeAppearance(graphics.RulesetCharacter);
        foreach (var slots in new[] { graphics.ShapeSkinnedMeshRenderersPerBodySlot, graphics.ArmorSkinnedMeshRenderersPerBodySlot })
        {
            if (slots == null) continue;
            for (var slot = 0; slot < slots.Length; slot++)
            {
                if (slots[slot] == null) continue;
                var identityPart = IsBodyIdentityPart((GraphicsCharacterDefinitions.BodyPart)slot);
                var headAttachment = slot == (int)GraphicsCharacterDefinitions.BodyPart.Head;
                var calibrationSource = ReferenceEquals(slots, graphics.ShapeSkinnedMeshRenderersPerBodySlot) &&
                    slot == (int)GraphicsCharacterDefinitions.BodyPart.Body;
                foreach (var renderer in slots[slot])
                {
                    if (!renderer || !renderer.sharedMesh) continue;
                    if (result.TryGetValue(renderer, out var row))
                    {
                        row.Identity |= identityPart;
                        row.HeadAttachment |= headAttachment;
                        row.CalibrationSource |= calibrationSource;
                        row.Wardrobe |= !ReferenceEquals(slots, graphics.ShapeSkinnedMeshRenderersPerBodySlot);
                    }
                    else result.Add(renderer, new BodyShapeRenderer
                    { Renderer = renderer, Identity = identityPart,
                        HeadAttachment = headAttachment,
                        // A race can lack its own frame and still wear equipment with an authored frame.
                        UseNativeFrame = allowNativeFrames && NativeBodyShapeFrame(renderer.sharedMesh) >= 0 &&
                            graphics.BlendShapeRenderers.Contains(renderer),
                        CalibrationSource = calibrationSource,
                        Wardrobe = !ReferenceEquals(slots, graphics.ShapeSkinnedMeshRenderersPerBodySlot) });
                }
            }
        }
        var sources = CustomModels.SkinMeshSource.Capture(graphics, result.Keys.ToHashSet());
        foreach (var row in result.Values)
        {
            var single = sources ?? CustomModels.SkinMeshSource.Capture(graphics, new HashSet<SkinnedMeshRenderer> { row.Renderer });
            if (single != null && single.TryGetValue(row.Renderer, out var source) && source.AcceptsCurrentMesh())
            { row.Source = source; row.Original = source.Original; }
        }
        return result.Values.Where(row => row.Original).ToList();
    }

    private static int BodyShapeDominantBone(BoneWeight weights, Transform[] bones)
    {
        var result = -1;
        var maximum = 0f;
        for (var influence = 0; influence < 4; influence++)
        {
            var weight = BodyShapeWeight(weights, influence);
            var index = BodyShapeWeightIndex(weights, influence);
            if (weight > maximum || weight > 0f && weight == maximum && result >= 0 && string.CompareOrdinal(bones[index].name, bones[result].name) < 0)
            { maximum = weight; result = index; }
        }
        return result;
    }

    private static float BodyShapeBodyWeight(BoneWeight weights, bool[] protectedBones, out float total)
    {
        total = 0f;
        var body = 0f;
        for (var influence = 0; influence < 4; influence++)
        {
            var weight = BodyShapeWeight(weights, influence);
            if (weight <= 0f) continue;
            var index = BodyShapeWeightIndex(weights, influence);
            if (index < 0 || index >= protectedBones.Length)
                throw new InvalidOperationException("A skin weight references a missing bindpose.");
            total += weight;
            if (!protectedBones[index]) body += weight;
        }
        return total > 0f ? Mathf.Clamp01(body / total) : 0f;
    }

    private sealed class BodyShapePresentation : MonoBehaviour
    {
        private static List<BodyShapeRenderer> HighestDetailRows(GraphicsCharacter graphics,
            IEnumerable<BodyShapeRenderer> rows) => LowerDetailRenderers(graphics.sharedLodGroup) is { } lowerDetail
            ? rows.Where(row => !lowerDetail.Contains(row.Renderer)).ToList()
            : rows.ToList();

        private static List<BodyShapeRenderer> PhysicalBodyRows(GraphicsCharacter graphics, List<BodyShapeRenderer> rows)
        {
            var body = HighestDetailRows(graphics, rows.Where(row => row.CalibrationSource));
            if (body.Count != 0) return body;
            var slots = graphics.ArmorSkinnedMeshRenderersPerBodySlot;
            var index = (int)GraphicsCharacterDefinitions.BodyPart.Body;
            var renderers = slots != null && index < slots.Length ? slots[index] : null;
            return renderers == null ? body : HighestDetailRows(graphics, rows.Where(row => renderers.Contains(row.Renderer)));
        }

        private GraphicsCharacter _graphics;
        private BodyShapeField _baseField, _field;
        private string _fieldGeometryKey;
        private Animator _spacingRig;
        private Avatar _spacingAvatar;
        private ConditionalWeakTable<Transform, UnboundBoneSpacing> _unboundBoneSpacing;
        private Animator _fieldRig;
        private Avatar _fieldAvatar;
        private RulesetCharacter _fieldActor;
        private readonly List<FieldSource> _fieldSources = [];
        private bool _fieldSourcesReady;
        private bool _supplemental;
        private readonly List<BodyShapePiece> _pieces = [];
        private readonly HashSet<string> _derivedKeys = new(StringComparer.Ordinal);
        private readonly Dictionary<SkinnedMeshRenderer, HashSet<string>> _pieceData = [];
        private CustomModels.SkinMeshSource.SourceGraph _sourceGraph;
        private LODGroup _portraitLodGroup;
        private float _value;
        private float _default;
        private bool _busy, _refreshPending;
        private bool _wardrobeFitPrepared;
        private readonly HashSet<string> _wardrobeFitKeys = new(StringComparer.Ordinal);
        private WardrobeFitWork _wardrobeFitWork;
        private const float PreviewIdleSeconds = .18f;
        private readonly List<PreviewChannel> _previewChannels = [];
        private bool _interactivePreview;
        private bool _previewHasSupplementalTargets, _previewRequiresPhysicalRest;
        private float _previewDeadline;
        private Slider _previewSlider;
        private static readonly Func<Selectable, bool> SliderIsPressed =
            AccessTools.MethodDelegate<Func<Selectable, bool>>(AccessTools.DeclaredMethod(typeof(Selectable), "IsPressed"));

        private sealed class WardrobeFitWork(
            Task<Dictionary<string, (Vector3[] Positive, Vector3[] Negative)>> result,
            CancellationTokenSource cancellation, HashSet<CustomModels.SkinMeshSource> sources)
        {
            internal readonly Task<Dictionary<string, (Vector3[] Positive, Vector3[] Negative)>> Result = result;
            internal readonly CancellationTokenSource Cancellation = cancellation;
            internal readonly HashSet<CustomModels.SkinMeshSource> Sources = sources;
        }

        private bool WaitsForGroomFit => _graphics && _value != _default && UsesBodyShapeAppearance(_graphics.RulesetCharacter) &&
            _graphics.GetComponent<CharacterModelPresentation>() is { HasPendingGroomFit: true };
        internal bool IsWardrobeFitPending => _wardrobeFitWork != null ||
            _refreshPending && !_wardrobeFitPrepared && _value != _default;

        private sealed class PreviewChannel(SkinnedMeshRenderer renderer, CustomModels.SkinMeshSource source,
            int index, float baked, int direction)
        {
            internal bool IsCurrent => source.AcceptsCurrentMesh();

            internal void Set(float value, float neutral)
            {
                var weight = direction == 0 ? value : Mathf.Max(0f, (value - neutral) * direction);
                SetBlendShapeWeight(renderer, index, weight - baked);
            }
        }

        internal bool NeedsPreviewPreparation => _interactivePreview && !_previewHasSupplementalTargets;

        internal void EnablePreview()
        {
            _interactivePreview = true;
            if (NeedsPreviewPreparation) DeferRefresh();
        }

        internal bool TryPreview(GraphicsCharacter graphics, BodyShapeSelection selection, Slider slider)
        {
            if (_busy || _refreshPending || !isActiveAndEnabled ||
                !UsesCurrentField(graphics, selection.Field, selection.DefaultValue, selection.Supplemental) ||
                (selection.Value != selection.DefaultValue && !_wardrobeFitPrepared) ||
                !_previewHasSupplementalTargets || _previewChannels.Count == 0 ||
                _previewChannels.Any(channel => !channel.IsCurrent)) return false;

            // The baked physical rest remains the base pose throughout input.
            // The renderer applies only the difference from that rest.
            var value = selection.Value;
            foreach (var channel in _previewChannels) channel.Set(value, _default);
            if (_previewRequiresPhysicalRest)
            {
                _previewSlider = slider;
                _previewDeadline = value == _value ? 0f : Time.realtimeSinceStartup + PreviewIdleSeconds;
            }
            else
                _value = value;
            return true;
        }

        internal void RestorePreview()
        {
            _previewSlider = null;
            if (_previewDeadline == 0f) return;
            _previewDeadline = 0f;
            foreach (var channel in _previewChannels)
                if (channel.IsCurrent) channel.Set(_value, _default);
        }

        internal void CommitPreview()
        {
            if (_previewDeadline == 0f) return;
            // ApplyBodyShape resets the preview when the native attachments are ready.
            _previewSlider = null;
            RefreshBodyShape(_graphics);
        }

        private bool UsesCurrentField(GraphicsCharacter graphics, BodyShapeField field, float defaultValue, bool supplemental) =>
            _fieldSourcesReady && _graphics == graphics && _baseField == field && _default == defaultValue &&
            _supplemental == supplemental && ReferenceEquals(_fieldActor, graphics.RulesetCharacter) &&
            _fieldRig == graphics.Animator && _fieldAvatar == (graphics.Animator ? graphics.Animator.avatar : null);

        private readonly ConditionalWeakTable<GameObject, NativePartRetirement> _retiringNativeParts = new();
        private readonly ConditionalWeakTable<GameObject, CustomModels.SkinMeshSource.NativePartRest> _nativePartRests = new();
        internal void BindNativePart(GameObject source, GameObject instance)
        {
            _nativePartRests.Remove(instance);
            var rest = CustomModels.SkinMeshSource.CaptureNativePartRest(_graphics, source, instance);
            if (rest != null) _nativePartRests.Add(instance, rest);
            DeferRefresh();
        }
        internal void BindDerivedBone(SkinnedMeshRenderer renderer, Transform parent, Transform bone, Matrix4x4 local)
        {
            foreach (var shape in new[] { true, false })
            {
                var slots = shape ? _graphics.ShapeSkinnedMeshRenderersPerBodySlot : _graphics.ArmorSkinnedMeshRenderersPerBodySlot;
                var parts = shape ? _graphics.ShapeInstancePerBodySlot : _graphics.ArmorInstancePerBodySlot;
                if (slots == null || parts == null) continue;
                for (var index = 0; index < Math.Min(slots.Length, parts.Length); index++)
                    if (slots[index]?.Contains(renderer) == true && parts[index])
                    {
                        if (_nativePartRests.TryGetValue(parts[index], out var rest)) rest.BindDerivedBone(parent, bone, local);
                        else if ((!_retiringNativeParts.TryGetValue(parts[index], out var retirement) || !retirement.IsPending) &&
                                 CustomModels.SkinMeshSource.NativePartRestConsumers(parts[index]).Length != 0)
                            throw new InvalidOperationException("A generated native source bone lost its part's authored rest binding.");
                        return;
                    }
            }
            throw new InvalidOperationException("A generated native source bone has no current renderer slot owner.");
        }
        private IReadOnlyDictionary<Transform, Matrix4x4> NativePartFrames(Component owner)
        {
            foreach (var part in (_graphics.ShapeInstancePerBodySlot ?? []).Concat(_graphics.ArmorInstancePerBodySlot ?? []).Where(part => part).Distinct())
                if (_nativePartRests.TryGetValue(part, out var rest) && rest.Contains(owner))
                    return rest.Frames(owner, _graphics.transform);
            throw new InvalidOperationException("A native physical owner has no retained source-prefab rest binding.");
        }
        private sealed class NativePartRetirement(Component[] components)
        {
            internal bool IsPending => components.Any(component => component);
        }
        internal void RetireNativePart(GameObject part, Component[] components)
        {
            _nativePartRests.Remove(part);
            _retiringNativeParts.Remove(part);
            _retiringNativeParts.Add(part, new NativePartRetirement(components));
            DeferRefresh();
        }
        internal bool NativePartsRetiring(GraphicsCharacter graphics)
        {
            var pending = false;
            foreach (var part in (graphics.ShapeInstancePerBodySlot ?? []).Concat(graphics.ArmorInstancePerBodySlot ?? []).Where(part => part).Distinct())
            {
                if (!_retiringNativeParts.TryGetValue(part, out var retirement)) continue;
                if (retirement.IsPending) pending = true;
                else _retiringNativeParts.Remove(part);
            }
            return pending;
        }
        internal bool IsPending => _refreshPending;
        internal void Bind(GraphicsCharacter graphics) => _graphics = graphics;
        internal void DeferRefresh()
        {
            _refreshPending = _characterModelRefreshPending = true;
            BodyShapeOwners.Add(this);
        }
        internal void RefreshPending()
        {
            if (!_refreshPending) return;
            if (!_graphics || _graphics.RulesetCharacter == null || !_graphics.Animator) { Release(false); return; }
            if (_wardrobeFitWork is { Result.IsCompleted: false } || WaitsForGroomFit ||
                HasPendingBodyShapeSources(_graphics) ||
                ApplyingAppearanceEdit(_graphics)?.BodyDeferredFrame == Time.frameCount) return;
            RefreshBodyShape(_graphics);
            if (_refreshPending) _characterModelRefreshPending = true;
        }
        private sealed class FieldSource(BodyShapeRenderer row)
        {
            private readonly SkinnedMeshRenderer _renderer = row.Renderer;
            private readonly Mesh _original = row.Original;
            private readonly Transform[] _bones = row.Renderer.bones;
            private readonly bool _identity = row.Identity;
            private readonly bool _headAttachment = row.HeadAttachment;
            private readonly bool _useNativeFrame = row.UseNativeFrame;
            private readonly bool _calibrationSource = row.CalibrationSource;
            internal bool DependsOnPart(GameObject part, IReadOnlyCollection<Component> components) => !_renderer ||
                components.Contains(_renderer) || part && (_renderer.transform.IsChildOf(part.transform) ||
                _bones.Any(bone => bone && bone.IsChildOf(part.transform)));
            internal bool Matches(BodyShapeRenderer current) => current.Renderer == _renderer &&
                current.Original == _original && current.Identity == _identity &&
                current.HeadAttachment == _headAttachment &&
                current.UseNativeFrame == _useNativeFrame &&
                current.CalibrationSource == _calibrationSource &&
                current.Source != null && current.Source.MatchesBones(_bones);
        }
        private bool FieldSourcesCurrent(GraphicsCharacter graphics, BodyShapeField field, List<BodyShapeRenderer> sources, bool supplemental) =>
            _fieldSourcesReady && _supplemental == supplemental && _baseField == field && _fieldRig == graphics.Animator &&
            _fieldAvatar == (graphics.Animator ? graphics.Animator.avatar : null) && ReferenceEquals(_fieldActor, graphics.RulesetCharacter) &&
            sources.Count == _fieldSources.Count && _fieldSources.All(source => sources.Any(source.Matches));
        internal bool HasSources => _pieces.Count != 0 || _sourceGraph != null;
        internal bool KeepsBodyShape(GraphicsCharacter graphics, BodyShapeSelection selection) =>
            _value == selection.Value && UsesCurrentField(graphics, selection.Field, selection.DefaultValue, selection.Supplemental) &&
            (_sourceGraph == null || _sourceGraph.KeepsPhysicalRest()) &&
            _pieces.All(piece => piece.KeepsCurrent(_sourceGraph));

        internal bool TryResumeWardrobeFit(GraphicsCharacter graphics, BodyShapeSelection selection)
        {
            if (_wardrobeFitWork == null || _value != selection.Value ||
                !UsesCurrentField(graphics, selection.Field, selection.DefaultValue, selection.Supplemental) ||
                _wardrobeFitWork.Sources.Any(source => !source.AcceptsCurrentMesh())) return false;
            if (_wardrobeFitWork.Result.IsCompleted)
                Refresh(graphics, selection.Field, selection.Value, selection.DefaultValue, selection.Supplemental);
            return true;
        }

        internal bool TryReuseBodyShape(GraphicsCharacter graphics, BodyShapeSelection selection)
        {
            if (!_interactivePreview || _busy || _refreshPending || selection.Value == _value ||
                !UsesCurrentField(graphics, selection.Field, selection.DefaultValue, selection.Supplemental) ||
                _pieces.Any(piece => !piece.KeepsCurrent(_sourceGraph))) return false;

            if (_sourceGraph == null) return true;
            if (!_sourceGraph.KeepsPhysicalRest()) return false;

            // Only the cloth-backed rest depends on the selected weight. The
            // other owned blend shapes can keep their renderer attachments.
            var physical = _sourceGraph;
            var detached = _pieces.Where(piece => physical.Installed.ContainsKey(piece.Renderer)).ToArray();
            try { physical.Restore(true); }
            catch (Exception exception)
            {
                ReportBodyShapeError("presentation-restore", exception);
                return false;
            }
            _sourceGraph = null;
            foreach (var piece in detached)
            {
                if (piece.TryReturnToSource(physical.OriginalSource(piece.Renderer))) continue;
                piece.Release(true);
                _pieces.Remove(piece);
            }
            CharacterModelPresentation.ReleaseSourceData(_derivedKeys);
            return true;
        }

        internal void ReleaseForRetirement() => ReleaseCore(false, null, propagateFailure: true);
        internal void ReleasePart(GameObject part, IReadOnlyCollection<Component> components,
            IReadOnlyCollection<Material> materials, bool all)
        {
            if (all || _sourceGraph?.DependsOnPart(part, components, materials) == true ||
                _fieldSources.Any(source => source.DependsOnPart(part, components)))
                ReleaseCore(false, null, propagateFailure: true);
            else
            {
                foreach (var piece in _pieces.Where(piece => piece.DependsOnPart(part, components)).ToArray())
                {
                    piece.Release(true);
                    _pieces.Remove(piece);
                    ReleasePieceData(piece.Renderer);
                }
                foreach (var renderer in _pieceData.Keys.Where(renderer => !renderer || components.Contains(renderer) ||
                             part && renderer.transform.IsChildOf(part.transform)).ToArray())
                    ReleasePieceData(renderer);
            }
            DeferRefresh();
        }

        private void ReleasePieceData(SkinnedMeshRenderer renderer)
        {
            if (!_pieceData.TryGetValue(renderer, out var keys)) return;
            CharacterModelPresentation.ReleaseSourceData(keys);
            _pieceData.Remove(renderer);
        }
        internal CustomModels.SkinMeshSource.SourceGraph OwnedSourceGraph(object deformer) =>
            _sourceGraph?.OwnsNativeDeformer(deformer) == true ? _sourceGraph : null;
        internal bool OwnsNativeDeformer(object deformer) => _sourceGraph?.OwnsNativeDeformer(deformer) == true;
        internal void RefreshNativeSurfaceMaterials() => _sourceGraph?.RefreshNativeSurfaceMaterials();
        internal bool IsBodyOverlayOf(SkinnedMeshRenderer renderer, Mesh original, CustomModels.SkinMeshSource source) =>
            _sourceGraph?.IsPhysicalOverlayOf(renderer, original, source) == true ||
            _pieces.Any(piece => piece.Renderer == renderer && piece.IsOverlayOf(original, source));
        internal CustomModels.SkinMeshSource SourceBeforeOverlay(SkinnedMeshRenderer renderer) =>
            _sourceGraph?.OriginalSource(renderer) ?? _pieces.FirstOrDefault(piece => piece.Renderer == renderer)?.OriginalSource;
        internal bool ReadsModelSources => _sourceGraph?.HasSurfaceSource == true;
        private const float PhysicalRestBoneLength = 1f;
        private const BodyShapeField.Continuation PhysicalRestContinuation = BodyShapeField.Continuation.Affine;
        private CustomModels.SkinMeshSource.RestDeformation PhysicalRestDeformation(string key,
            IReadOnlyDictionary<SkinnedMeshRenderer, IReadOnlyDictionary<(string Name, int Occurrence), float>> channels,
            IReadOnlyList<SkinnedMeshRenderer> bodySources)
        {
            var fields = new Dictionary<CustomModels.SkinMeshSource.RestDeformation.Group, BodyShapeField>();
            var anchors = new Dictionary<(CustomModels.SkinMeshSource.RestDeformation.Group, Transform),
                (BodyShapeField.AffineRest Field, Matrix4x4 ToAnchor, Matrix4x4 FromAnchor, Matrix4x4 Derivative)>();
            return new CustomModels.SkinMeshSource.RestDeformation(key, Evaluate, channels,
                _graphics.GetComponent<CharacterModelPresentation>()?._sourceGraph, NativePartFrames, bodySources, Detail);

            IReadOnlyList<SkinnedMeshRenderer> Detail(IReadOnlyList<SkinnedMeshRenderer> renderers) =>
                HighestDetailRows(_graphics, renderers.Select(renderer => new BodyShapeRenderer { Renderer = renderer }))
                    .Select(row => row.Renderer).ToArray();

            (Vector3 Position, Matrix4x4 Derivative) Evaluate(CustomModels.SkinMeshSource.RestDeformation.Group group,
                Transform bone, Vector3 point)
            {
                if (!fields.TryGetValue(group, out var field))
                {
                    var sampled = new Dictionary<SkinnedMeshRenderer, BodyShapeRest>();
                    BodyShapeRest Rest(BodyShapeRenderer row)
                    {
                        if (sampled.TryGetValue(row.Renderer, out var existing)) return existing;
                        var surface = group.Surfaces[row.Renderer];
                        var source = ReadBodyShapeRest(surface.Source);
                        var target = ReadNativeRestMesh(surface.Target, readable => readable.vertices);
                        if (target.Length != source.Vertices.Length || !surface.Source.bindposes.SequenceEqual(surface.Target.bindposes))
                            throw new InvalidOperationException("A physical body field has different source and target rest topology.");
                        var frames = group.SkinFrames(row.Renderer, surface.Source);
                        var vertices = source.Vertices.Select((position, index) =>
                            CustomModels.SkinMeshSource.RestDeformation.Group.SkinValue(position, source.Weights[index], frames, true)).ToArray();
                        var positions = target.Select((position, index) =>
                            CustomModels.SkinMeshSource.RestDeformation.Group.SkinValue(position, source.Weights[index], frames, true)).ToArray();
                        var result = new BodyShapeRest
                        {
                            Vertices = vertices, Weights = source.Weights,
                            BindPoses = group.Palettes[row.Renderer].Take(source.BindPoses.Length).Select(bone => group.BoneFrame(bone).inverse).ToArray(),
                            Muscular = positions.Select((position, index) => position - vertices[index]).ToArray()
                        };
                        sampled.Add(row.Renderer, result);
                        return result;
                    }
                    List<BodyShapeRenderer> Rows(IEnumerable<SkinnedMeshRenderer> renderers) =>
                        renderers.Where(group.Surfaces.ContainsKey)
                            .Select(renderer => new BodyShapeRenderer
                            { Renderer = renderer, Original = group.Surfaces[renderer].Source }).ToList();
                    BodyShapeField Complete(BodyShapeField parent, List<BodyShapeRenderer> rows) =>
                        BodyShapeField.Complete(parent, rows, Rest, row => group.Palettes[row.Renderer],
                            // Physical fits use authored bone-local units. Their affine
                            // map has no dependency on animated bone spacing.
                            _ => PhysicalRestBoneLength, PhysicalRestContinuation);
                    var parent = Complete(null, Rows(group.BodyRenderers));
                    field = group.BodySurface && parent != null ? parent : Complete(parent, Rows(group.FieldRenderers));
                    if (field == null) throw new InvalidOperationException("A physical cloth owner has no source-to-target deformation samples.");
                    fields.Add(group, field);
                }
                if (!anchors.TryGetValue((group, bone), out var basis))
                {
                    if (!group.Bones.TryGetValue(bone, out var boneRest))
                        throw new InvalidOperationException("A physical field point has no canonical source bone frame.");
                    for (var anchor = bone; anchor; anchor = anchor.parent)
                    {
                        if (!group.Bones.TryGetValue(anchor, out var anchorRest) ||
                            field.FindAffineRest(anchor.name) is not { } anchorField) continue;
                        var toAnchor = anchorRest.inverse * boneRest;
                        var fromAnchor = toAnchor.inverse;
                        var derivative = CustomModels.SkinMeshSource.RestDeformation.RebaseDerivative(
                            anchorField.Derivative, toAnchor, fromAnchor);
                        basis = (anchorField, toAnchor, fromAnchor, derivative);
                        anchors.Add((group, bone), basis);
                        break;
                    }
                    if (basis.Field == null)
                        throw new InvalidOperationException("A physical body field has no canonical supported ancestor: " + bone.name);
                }
                var delta = basis.Field.Evaluate(basis.ToAnchor.MultiplyPoint3x4(point));
                return (point + basis.FromAnchor.MultiplyVector(delta), basis.Derivative);
            }
        }

        private static string GeometryKey(GraphicsCharacter graphics, BodyShapeField field,
            List<BodyShapeRenderer> rows, bool supplemental, Func<Transform, float> boneLength)
        {
            // Only immutable geometry is shared. The live renderer, cloth graph and
            // current weights are rebound by each presentation after a cache hit.
            using var hash = CustomModels.CreateAssetSha256();
            using var hashing = new CustomModels.FingerprintHashStream(hash);
            using var writer = new CustomModels.FingerprintWriter(hashing);
            writer.Write(Array.IndexOf(BodyShapeFields, field));
            writer.Write(supplemental);
            writer.Write(rows.Count);
            var poses = new List<Matrix4x4>();
            foreach (var row in rows)
            {
                var native = NativeBodyShapeFrame(row.Original);
                writer.Write(GeometrySource(row.Original));
                writer.Write(row.UseNativeFrame);
                writer.Write(row.HeadAttachment);
                writer.Write(row.CalibrationSource);
                writer.Write(!row.UseNativeFrame && native >= 0 ? row.Renderer.GetBlendShapeWeight(native) : 0f);
                row.Original.GetBindposes(poses);
                var bones = row.Renderer.bones;
                var count = Math.Min(bones.Length, poses.Count);
                writer.Write(count);
                for (var index = 0; index < count; index++)
                {
                    var bone = bones[index];
                    for (var node = bone; node && node != graphics.transform; node = node.parent)
                    {
                        writer.Write(true);
                        writer.Write(node.name);
                    }
                    writer.Write(false);
                    writer.Write(boneLength(bone));
                }
            }
            writer.Flush();
            hash.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
            return "body-volume:5:" + BitConverter.ToString(hash.Hash).Replace("-", "");
        }

        private static string GeometrySource(Mesh mesh)
        {
            var center = mesh.bounds.center;
            var size = mesh.bounds.size;
            return FormattableString.Invariant(
                $"{CharacterModelFingerprint(mesh)}:{center.x:R},{center.y:R},{center.z:R},{size.x:R},{size.y:R},{size.z:R}");
        }

        private static Dictionary<Transform, float> RestBoneLengths(IEnumerable<BodyShapeRenderer> rows)
        {
            var lengths = new Dictionary<Transform, float>();
            var poses = new List<Matrix4x4>();
            var palette = new Dictionary<Transform, int>();
            foreach (var row in rows)
            {
                var bones = row.Renderer.bones;
                row.Original.GetBindposes(poses);
                var count = Math.Min(bones.Length, poses.Count);
                palette.Clear();
                for (var index = 0; index < count; index++)
                {
                    if (bones[index] && !palette.ContainsKey(bones[index])) palette.Add(bones[index], index);
                }
                foreach (var pair in palette)
                {
                    var parent = pair.Key.parent;
                    if (!parent || lengths.ContainsKey(pair.Key) || !palette.TryGetValue(parent, out var parentIndex)) continue;
                    var restPoint = poses[pair.Value].inverse.MultiplyPoint3x4(Vector3.zero);
                    var length = poses[parentIndex].MultiplyPoint3x4(restPoint).magnitude;
                    if (BodyShapeFinite(length) && length > 0.0001f) lengths.Add(pair.Key, length);
                }
            }
            return lengths;
        }

        private sealed class UnboundBoneSpacing(Transform parent, float length)
        {
            internal readonly Transform Parent = parent;
            internal readonly float Length = length;
        }

        private float UnboundRestBoneLength(Transform bone)
        {
            var rig = _graphics.Animator;
            var avatar = rig ? rig.avatar : null;
            if (_unboundBoneSpacing == null || _spacingRig != rig || _spacingAvatar != avatar)
            {
                _spacingRig = rig;
                _spacingAvatar = avatar;
                _unboundBoneSpacing = new ConditionalWeakTable<Transform, UnboundBoneSpacing>();
            }
            // A twist bone can be in the skin palette without its parent.
            // Keep the spacing acquired for this rig across animation frames.
            var parent = bone.parent;
            if (_unboundBoneSpacing.TryGetValue(bone, out var spacing))
            {
                if (spacing.Parent == parent) return spacing.Length;
                _unboundBoneSpacing.Remove(bone);
            }
            var length = BodyShapeBoneLength(bone);
            _unboundBoneSpacing.Add(bone, new UnboundBoneSpacing(parent, length));
            return length;
        }
        internal void Refresh(GraphicsCharacter graphics, BodyShapeField field, float value, float defaultValue, bool supplemental)
        {
            if (_busy || _bodyShapesUnloading) return;
            _refreshPending = false;
            BodyShapeOwners.Add(this);
            _busy = true;
            try
            {
                _graphics = graphics;
                _value = value;
                _default = defaultValue;
                if (supplemental && WaitsForGroomFit)
                {
                    DeferRefresh();
                    return;
                }
                var rows = CaptureBodyShapeRenderers(graphics, supplemental);
                var supplementalWeight = value - defaultValue;
                bool NativeChannels(BodyShapeRenderer row) => NativeBodyShapeFrame(row.Original) >= 0 &&
                    graphics.BlendShapeRenderers.Contains(row.Renderer);
                bool SupportsSupplementalChannels(BodyShapeRenderer row) => supplemental &&
                    (row.HeadAttachment || !row.Identity && !row.UseNativeFrame);
                bool SupplementalChannels(BodyShapeRenderer row) =>
                    (supplementalWeight != 0f || _interactivePreview) && SupportsSupplementalChannels(row);
                IEnumerable<BodyShapeRenderer> PhysicalConsumers(IEnumerable<BodyShapeRenderer> candidates) =>
                    candidates.Where(row => (!row.Identity || row.HeadAttachment) && row.Source.ClothOwner &&
                        (NativeChannels(row) || SupplementalChannels(row)));
                if (_pieces.Any(piece => !rows.Any(row => row.Renderer == piece.Renderer && piece.IsCurrent(row, _sourceGraph))) ||
                    _sourceGraph != null && !_sourceGraph.HasPhysicalSources(
                        PhysicalBodyRows(graphics, rows).Select(row => row.Renderer).ToArray(),
                        PhysicalConsumers(rows).Select(row => row.Renderer)))
                {
                    Release(false);
                    if (HasSources) throw new InvalidOperationException("Previous body sources have not finished restoring.");
                    rows = CaptureBodyShapeRenderers(graphics, supplemental);
                }
                foreach (var row in rows)
                    if (_sourceGraph?.OriginalMesh(row.Renderer) is { } original) row.Original = original;
                foreach (var piece in _pieces)
                {
                    rows.Single(row => row.Renderer == piece.Renderer).Original = piece.Original;
                }
                var sources = HighestDetailRows(graphics, rows.Where(row => row.CalibrationSource && row.UseNativeFrame && NativeBodyShapeFrame(row.Original) >= 0));
                // Calibration samples and seam donors are the field's inputs.
                // Other logical skins do not invalidate their unchanged owners.
                List<BodyShapeRenderer> FieldInputs() => sources.Concat(rows.Where(row => !row.Identity && row.UseNativeFrame ||
                    supplemental && (row.HeadAttachment || !row.Identity && (row.Wardrobe || IsJointSkin(row.Renderer)))))
                    .Distinct().ToList();
                if (!FieldSourcesCurrent(graphics, field, FieldInputs(), supplemental))
                {
                    // A mesh owner or an active preview can change the inputs when released.
                    var recapture = HasSources || _previewDeadline != 0f;
                    Release(false);
                    if (HasSources) throw new InvalidOperationException("Native body sources have not finished restoring.");
                    if (recapture)
                    {
                        rows = CaptureBodyShapeRenderers(graphics, supplemental);
                        sources = HighestDetailRows(graphics, rows.Where(row =>
                            row.CalibrationSource && row.UseNativeFrame && NativeBodyShapeFrame(row.Original) >= 0));
                    }
                    _baseField = field;
                    _supplemental = supplemental;
                    _fieldRig = graphics.Animator;
                    _fieldAvatar = _fieldRig ? _fieldRig.avatar : null;
                    _fieldActor = graphics.RulesetCharacter;
                    _fieldSources.AddRange(FieldInputs().Select(row => new FieldSource(row)));
                    _fieldSourcesReady = true;
                }
                Dictionary<Transform, float> restLengths = null;
                float BoneLength(Transform bone)
                {
                    // Calibration and fitted layers use the same authored spacing.
                    // Animation can translate the same rig between two face selections.
                    restLengths ??= RestBoneLengths(sources.Concat(rows.Where(row => !row.Identity)).Distinct());
                    return restLengths.TryGetValue(bone, out var length) ? length : UnboundRestBoneLength(bone);
                }

                // Head parts can include the neck, shoulders and upper chest. Their
                // body-weighted attachments share the body field; facial bones stay fixed.
                var bodyRows = rows.Where(SupplementalChannels).ToList();
                if (graphics.CharacterType == GraphicsCharacterDefinitions.CharacterType.Photo && graphics.sharedLodGroup)
                {
                    // The photo renders once from a fixed camera. Use the same detail level
                    // for its mesh preparation and capture, including renderers outside the LOD group.
                    _portraitLodGroup = graphics.sharedLodGroup;
                    _portraitLodGroup.ForceLOD(0);
                    bodyRows = HighestDetailRows(graphics, bodyRows);
                }
                string calibrationKey = null;
                var fieldAttempted = false;
                string CalibrationKey() => calibrationKey ??= GeometryKey(graphics, field, sources, supplemental, BoneLength);
                BodyShapeField GetField()
                {
                    var key = CalibrationKey();
                    if (_fieldGeometryKey == key || fieldAttempted) return _field;
                    fieldAttempted = true;
                    _field = null;
                    _fieldGeometryKey = null;
                    try
                    {
                        _field = BodyShapeField.Complete(field, sources, physicalLength: BoneLength);
                        _fieldGeometryKey = key;
                    }
                    catch (Exception exception)
                    {
                        // Native rows retain their own frames if supplemental calibration is unavailable.
                        ReportBodyShapeError("actor-native-field", exception);
                    }
                    return _field;
                }
                BodyShapeSeams seams = null;
                var readingSeams = false;
                BodyShapeSeams GetSeams()
                {
                    if (seams != null) return seams;
                    readingSeams = true;
                    seams = new BodyShapeSeams();
                    foreach (var row in rows)
                    {
                        if (row.Identity || !row.UseNativeFrame || NativeBodyShapeFrame(row.Original) < 0) continue;
                        var bones = row.Renderer.bones;
                        var rest = ReadBodyShapeRest(row.Original);
                        var normalBasis = rest.BindPoses.Select(basis => basis.inverse.transpose).ToArray();
                        for (var vertex = 0; vertex < rest.Vertices.Length; vertex++)
                        {
                            if (!rest.Boundary[vertex]) continue;
                            var dominant = BodyShapeDominantBone(rest.Weights[vertex], bones);
                            if (dominant < 0) continue;
                            var basis = rest.BindPoses[dominant];
                            seams.AddNative(bones[dominant].name, basis.MultiplyPoint3x4(rest.Vertices[vertex]),
                                basis.MultiplyVector(rest.Muscular[vertex]),
                                normalBasis[dominant].MultiplyVector(rest.Normals[vertex]),
                                rest.Tangents.Length == rest.Vertices.Length ? basis.MultiplyVector((Vector3)rest.Tangents[vertex]) : null,
                                normalBasis[dominant].MultiplyVector(rest.MuscularNormals[vertex]),
                                basis.MultiplyVector(rest.MuscularTangents[vertex]));
                        }
                    }
                    readingSeams = false;
                    return seams;
                }
                foreach (var row in bodyRows)
                {
                    if (_pieces.Any(piece => piece.Renderer == row.Renderer)) continue;
                    if (!_pieceData.TryGetValue(row.Renderer, out var pieceData))
                        _pieceData.Add(row.Renderer, pieceData = new HashSet<string>(StringComparer.Ordinal));
                    try
                    {
                        // Native face refresh recreates the actor's parts. Geometry is
                        // cached per part and calibration, so a new face does not evict
                        // unchanged body and garment calculations. Live cloth ownership
                        // is still installed as one complete transition below.
                        var headBones = row.UseNativeFrame && row.HeadAttachment ? WardrobeHeadBones(row.Renderer) : null;
                        var key = headBones != null
                            ? BodyShapeGeometryKeyPrefix + "native-head:" + GeometrySource(row.Original) + ":" +
                              new string(headBones.Select(protectedBone => protectedBone ? '1' : '0').ToArray())
                            : BodyShapeGeometryKeyPrefix + CalibrationKey() + ":" +
                              GeometryKey(graphics, field, [row], supplemental, BoneLength);
                        if (!pieceData.Contains(key)) CharacterModelPresentation.ReleaseSourceData(pieceData);
                        var cached = CharacterModelPresentation.ExistingSourceData(pieceData, key);
                        if (cached != null)
                        {
                            if (cached.Length == 1) continue;
                            var piece = new BodyShapePiece(row, (Mesh)cached[1], (float)JToken.Parse(((TextAsset)cached[0]).text));
                            piece.Retained();
                            _pieces.Add(piece);
                            continue;
                        }
                        var count = _pieces.Count;
                        BodyShapePiece.Create(row, headBones, GetField, GetSeams, _pieces, BoneLength);
                        if (_pieces.Count == count)
                        {
                            CharacterModelPresentation.RetainPreparedSourceData(pieceData, key, [new TextAsset("null")]);
                            continue;
                        }
                        var created = _pieces[_pieces.Count - 1];
                        CharacterModelPresentation.RetainPreparedSourceData(pieceData, key,
                            [new TextAsset(new JValue(created.Expansion).ToString(Formatting.None)), created.Owned]);
                        created.Retained();
                    }
                    catch (Exception exception)
                    {
                        if (readingSeams) throw;
                        ReportBodyShapeError(row.Original.name, exception);
                    }
                }
                // Wardrobe clearance only affects supplemental channels away from neutral.
                // The first actual slider change takes the full path before enabling preview.
                if (supplementalWeight != 0f && supplemental && UsesBodyShapeAppearance(graphics.RulesetCharacter) &&
                    !_wardrobeFitPrepared && !TryPrepareWardrobeFit(graphics, rows, defaultValue))
                {
                    DeferRefresh();
                    return;
                }
                if (_sourceGraph == null)
                {
                    var fallback = PhysicalBodyRows(graphics, rows);
                    var consumers = PhysicalConsumers(rows).Select(row => row.Renderer).ToHashSet();
                    var changed = new Dictionary<SkinnedMeshRenderer, (CustomModels.SkinMeshSource Source, Mesh Mesh)>();
                    var channels = new Dictionary<SkinnedMeshRenderer, IReadOnlyDictionary<(string Name, int Occurrence), float>>();
                    // Native or supplemental body-channel consumers enter this transaction.
                    // The native graph closes their shared VD/child relations and
                    // retains collider/bone dependencies; body read sources remain.
                    foreach (var row in rows.Where(row => (!row.Identity || row.HeadAttachment) &&
                                 (consumers.Contains(row.Renderer) || fallback.Any(source => source.Renderer == row.Renderer))))
                    {
                        var piece = _pieces.SingleOrDefault(piece => piece.Renderer == row.Renderer);
                        var target = piece?.Owned ?? row.Original;
                        changed.Add(row.Renderer, (row.Source, target));
                        var values = new Dictionary<(string Name, int Occurrence), float>();
                        var native = NativeBodyShapeFrame(row.Original);
                        var nativeWeight = NativeChannels(row) ? row.Renderer.GetBlendShapeWeight(native) : 0f;
                        if (nativeWeight != 0f) values.Add(Channel(native), nativeWeight);
                        if (piece != null && supplementalWeight != 0f)
                        {
                            var shape = supplementalWeight > 0f ? BodyVolumePositive : BodyVolumeNegative;
                            values.Add(Channel(target.GetBlendShapeIndex(shape)), Mathf.Abs(supplementalWeight));
                        }
                        if (values.Count != 0) channels.Add(row.Renderer, values);
                        (string Name, int Occurrence) Channel(int index)
                        {
                            if (index < 0 || index >= target.blendShapeCount)
                                throw new InvalidOperationException("A desired physical body channel is absent from its target mesh.");
                            var name = target.GetBlendShapeName(index);
                            return (name, Enumerable.Range(0, index).Count(previous => target.GetBlendShapeName(previous) == name));
                        }
                    }
                    if (changed.Values.Any(change => change.Source.ClothOwner) &&
                        (channels.Count != 0 || _pieces.Any(piece => changed.ContainsKey(piece.Renderer))))
                    {
                        // Physical fits use authored source/target rest, not the legacy
                        // geometry cache's animated bone lengths or weak mesh identities.
                        var declaration = new JArray((int)PhysicalRestContinuation, PhysicalRestBoneLength,
                            supplemental, value, defaultValue,
                            new JArray(fallback.Select(row => new JArray(CharacterModelFingerprint(row.Original),
                                row.UseNativeFrame, row.HeadAttachment, row.CalibrationSource))));
                        var rest = PhysicalRestDeformation(declaration.ToString(Formatting.None), channels,
                            fallback.Select(row => row.Renderer).ToArray());
                        _sourceGraph = CustomModels.SkinMeshSource.PrepareMeshes(graphics, changed, null,
                            (key, create) => CharacterModelPresentation.RetainSourceData(_derivedKeys, key, create, null),
                            restDeformation: rest);
                        _sourceGraph.Apply(true);
                    }
                }
                List<BodyShapePiece> ordinary = null;
                foreach (var piece in _pieces)
                    if (!piece.IsInstalled)
                    {
                        if (_sourceGraph?.Installed.TryGetValue(piece.Renderer, out var installed) == true) piece.Installed(installed);
                        else (ordinary ??= []).Add(piece);
                    }
                if (ordinary != null)
                {
                    var graphs = ordinary.Select(piece => piece.PrepareOrdinary(graphics)).ToArray();
                    CustomModels.SkinMeshSource.SourceGraph.ApplyOrdinaryGraphs(graphics, graphs);
                    for (var index = 0; index < ordinary.Count; index++)
                    {
                        var piece = ordinary[index];
                        piece.Installed(graphs[index].Installed[piece.Renderer]);
                    }
                }
                if (UsesBodyShapeAppearance(graphics.RulesetCharacter))
                {
                    foreach (var row in rows.Where(row => !row.Identity || row.HeadAttachment))
                    {
                        if (_sourceGraph?.ConsumesPhysicalChannels(row.Renderer) == true) continue;
                        var native = NativeBodyShapeFrame(row.Original);
                        if (native >= 0 && graphics.BlendShapeRenderers.Contains(row.Renderer))
                            SetBlendShapeWeight(row.Renderer, native, row.UseNativeFrame && !row.HeadAttachment ? value : defaultValue);
                    }
                }
                foreach (var piece in _pieces)
                    if (_sourceGraph?.ConsumesPhysicalChannels(piece.Renderer) != true) piece.SetValue(value, defaultValue);
                if (_interactivePreview)
                {
                    _previewChannels.Clear();
                    _previewHasSupplementalTargets = true;
                    _previewRequiresPhysicalRest = _sourceGraph != null ||
                        rows.Any(row => row.Source.ClothOwner && (!row.Identity || row.HeadAttachment) &&
                            (row.UseNativeFrame && NativeChannels(row) || SupportsSupplementalChannels(row)));
                    foreach (var row in rows.Where(row => !row.Identity && row.UseNativeFrame && NativeChannels(row)))
                        AddPreviewChannel(row.Renderer, row.Source, NativeBodyShapeFrame(row.Original), 0);
                    foreach (var piece in _pieces)
                    {
                        AddPreviewChannel(piece.Renderer, piece.Source, piece.Owned.GetBlendShapeIndex(BodyVolumePositive), 1);
                        AddPreviewChannel(piece.Renderer, piece.Source, piece.Owned.GetBlendShapeIndex(BodyVolumeNegative), -1);
                    }
                }

                void AddPreviewChannel(SkinnedMeshRenderer renderer, CustomModels.SkinMeshSource source, int index, int direction)
                {
                    if (_sourceGraph?.Installed.TryGetValue(renderer, out var installed) == true)
                        source = installed;
                    else
                        source = _pieces.FirstOrDefault(piece => piece.Renderer == renderer)?.Source ?? source;
                    var baked = _sourceGraph?.BakedPhysicalWeight(renderer, index) ?? 0f;
                    _previewChannels.Add(new PreviewChannel(renderer, source, index, baked, direction));
                }
            }
            catch (Exception exception)
            {
                try { Release(false); }
                catch (Exception cleanup) { exception = new AggregateException(exception, cleanup); }
                ReportBodyShapeError("presentation", exception);
            }
            finally { _busy = false; SynchronizeCharacterModelRefreshPending(); }
        }

        private bool TryPrepareWardrobeFit(GraphicsCharacter graphics, List<BodyShapeRenderer> rows, float neutral)
        {
            if (_wardrobeFitWork is { Result.IsCompleted: false }) return false;
            var completed = _wardrobeFitWork?.Result.GetAwaiter().GetResult();
            CancelWardrobeFit();
            var pending = new Dictionary<string, WardrobeContactInput>(StringComparer.Ordinal);
            var dependencies = new HashSet<CustomModels.SkinMeshSource>();
            var replacements = new List<(BodyShapeRenderer Skin, BodyShapePiece Current, Mesh Fitted)>();
            var wardrobe = rows.Where(row => row.Wardrobe && !row.Identity && row.Renderer.enabled).ToArray();
            var garments = new Dictionary<BodyShapeRenderer, (Mesh Mesh, BodyShapeRest RestShape, Transform[] Bones)>();
            Dictionary<BodyShapeRenderer, WardrobeSurface> garmentSurfaces = null;
            var levels = SkinJointLods(graphics);
            var preview = UsesStagedAppearanceFit(graphics);
            foreach (var skin in rows)
            {
                if (skin.Identity && !skin.HeadAttachment || skin.Source.ClothOwner ||
                    !skin.Renderer.enabled || !IsJointSkin(skin.Renderer)) continue;
                var current = _pieces.FirstOrDefault(piece => piece.Renderer == skin.Renderer);
                if (!skin.UseNativeFrame && current == null) continue;
                var source = current?.Owned ?? skin.Original;
                var skinRest = ReadBodyShapeRest(source);
                var matching = new List<(BodyShapeRenderer Row, Mesh Mesh, Matrix4x4 ToSkin)>();
                Transform[] skinBones = null;
                foreach (var row in wardrobe)
                {
                    if (row == skin || !SharesDetailLevel(levels, skin.Renderer, row.Renderer)) continue;
                    if (!garments.TryGetValue(row, out var garment))
                    {
                        var mesh = _pieces.FirstOrDefault(piece => piece.Renderer == row.Renderer)?.Owned ?? row.Original;
                        garment = (mesh, ReadBodyShapeRest(mesh), row.Renderer.bones);
                        garments.Add(row, garment);
                    }
                    skinBones ??= skin.Renderer.bones;
                    if (TryWardrobeFrame(garment.Bones, garment.RestShape, skinBones, skinRest, skin.HeadAttachment, out var toSkin))
                        matching.Add((row, garment.Mesh, toSkin));
                }
                if (matching.Count == 0) continue;
                // The game recreates identical meshes while refreshing appearance. Reuse the
                // clearance for the same geometry, material slots and relative bind transforms.
                var headBones = WardrobeHeadBones(skin.Renderer);
                var key = WardrobeClearanceKey(skin, source, matching, neutral, preview, headBones);
                var data = CharacterModelPresentation.ExistingSourceData(_wardrobeFitKeys, key);
                if (data == null)
                {
                    var rebuildFrames = !source.isReadable || source.GetBlendShapeIndex(BodyVolumePositive) >= 0 ||
                                        source.GetBlendShapeIndex(BodyVolumeNegative) >= 0;
                    if (rebuildFrames && !CanCopyBlendShapeFrames(source)) continue;
                    if (completed == null || !completed.TryGetValue(key, out var fit))
                    {
                        if (!pending.ContainsKey(key))
                            pending.Add(key, CaptureWardrobeContact(skin, source, matching, neutral, headBones,
                                garmentSurfaces ??= []));
                        dependencies.Add(skin.Source);
                        foreach (var entry in matching) dependencies.Add(entry.Row.Source);
                        continue;
                    }
                    data = CharacterModelPresentation.RetainSourceData(_wardrobeFitKeys, key, () =>
                        fit.Positive == null && fit.Negative == null ? [new TextAsset("null")] :
                            [BuildWardrobeClearanceMesh(source, fit, neutral)], null);
                }
                if (data[0] is Mesh fitted && fitted) replacements.Add((skin, current, fitted));
            }
            if (pending.Count != 0)
            {
                var cancellation = new CancellationTokenSource();
                var token = cancellation.Token;
                // Mesh buffers and bind transforms are captured on the owner thread.
                // Only the completed clearance frames enter the renderer transaction.
                var job = Task.Run(async () =>
                {
                    await SurfaceContactWorkers.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        return pending.ToDictionary(entry => entry.Key,
                            entry => WardrobeClearanceFrames(entry.Value, token), StringComparer.Ordinal);
                    }
                    finally { SurfaceContactWorkers.Release(); }
                }, token);
                _wardrobeFitWork = new WardrobeFitWork(job, cancellation, dependencies);
                return false;
            }
            foreach (var (skin, current, fitted) in replacements)
            {
                if (current != null)
                {
                    var restoredSource = current.OriginalSource;
                    current.Release(false);
                    _pieces.Remove(current);
                    // The row was captured while the ordinary body overlay was installed.
                    // The new clearance overlay starts from the source just restored.
                    if (restoredSource != null) skin.Source = restoredSource;
                }
                var replacement = new BodyShapePiece(skin, fitted, (current?.Expansion ?? 0f) + WardrobeReach);
                replacement.Retained();
                _pieces.Add(replacement);
            }
            _wardrobeFitPrepared = true;
            return true;
        }

        private static string WardrobeClearanceKey(BodyShapeRenderer skin, Mesh source,
            List<(BodyShapeRenderer Row, Mesh Mesh, Matrix4x4 ToSkin)> matching, float neutral, bool preview,
            bool[] headBones)
        {
            using var text = new System.IO.StringWriter(System.Globalization.CultureInfo.InvariantCulture);
            if (preview) text.Write(PreviewWardrobeContactKeyPrefix);
            text.Write("wardrobe-clearance:5:");
            using var writer = new JsonTextWriter(text);
            writer.WriteStartArray();
            writer.WriteValue(neutral);
            writer.WriteValue(skin.HeadAttachment);
            writer.WriteStartArray();
            if (headBones != null)
                foreach (var head in headBones) writer.WriteValue(head);
            writer.WriteEndArray();
            writer.WriteValue(source.name);
            var bounds = source.bounds;
            WriteVector(bounds.center);
            WriteVector(bounds.size);
            WriteIdentity(skin, source, true);
            writer.WriteStartArray();
            foreach (var (row, mesh, toSkin) in matching)
            {
                writer.WriteStartArray();
                WriteIdentity(row, mesh, false);
                writer.WriteStartArray();
                for (var index = 0; index < 16; index++) writer.WriteValue(toSkin[index]);
                writer.WriteEndArray();
                writer.WriteEndArray();
            }
            writer.WriteEndArray();
            writer.WriteEndArray();
            writer.Flush();
            return text.ToString();

            void WriteVector(Vector3 value)
            {
                writer.WriteValue(value.x);
                writer.WriteValue(value.y);
                writer.WriteValue(value.z);
            }

            void WriteIdentity(BodyShapeRenderer row, Mesh mesh, bool isSkin)
            {
                writer.WriteStartArray();
                writer.WriteValue(CharacterModelFingerprint(mesh));
                writer.WriteValue(row.UseNativeFrame);
                writer.WriteStartArray();
                foreach (var slot in SurfaceSubMeshes(mesh, row.Renderer, isSkin)) writer.WriteValue(slot);
                writer.WriteEndArray();
                writer.WriteEndArray();
            }
        }

        private void CancelWardrobeFit()
        {
            var work = _wardrobeFitWork;
            _wardrobeFitWork = null;
            if (work == null) return;
            work.Cancellation.Cancel();
            _ = work.Result.ContinueWith(task =>
            {
                _ = task.Exception;
                work.Cancellation.Dispose();
            }, TaskContinuationOptions.ExecuteSynchronously);
        }

        internal void Release(bool destroying) => ReleaseCore(destroying, null);
        internal bool TrySuspendNativeOwner(Action restoreOwner, out CustomModels.SkinMeshSource.SourceGraph graph)
        {
            graph = _sourceGraph;
            if (graph == null)
            {
                // Return ordinary overlays before the caller captures an otherwise
                // unowned native cloth graph. The caller still owns the one logical
                // palette undo callback and its stopped-source/native restart phase.
                ReleaseCore(false, null, false, true);
                return false;
            }
            ReleaseCore(false, restoreOwner, false, true);
            if (_sourceGraph != null)
                throw new InvalidOperationException("A native presentation mutation did not release its previous body graph.");
            return true;
        }
        private void ReleaseCore(bool destroying, Action restoreOwner, bool restartNative = true, bool propagateFailure = false)
        {
            RestorePreview();
            _previewChannels.Clear();
            _previewHasSupplementalTargets = false;
            _refreshPending = false;
            _wardrobeFitPrepared = false;
            CancelWardrobeFit();
            void ReleasePieces()
            {
                foreach (var piece in _pieces) piece.Release(!destroying && restartNative);
                _pieces.Clear();
                foreach (var renderer in _pieceData.Keys.ToArray()) ReleasePieceData(renderer);
                CharacterModelPresentation.ReleaseSourceData(_derivedKeys);
                CharacterModelPresentation.ReleaseSourceData(_wardrobeFitKeys);
            }
            try
            {
                if (restoreOwner == null)
                {
                    _sourceGraph?.Restore(!destroying && restartNative);
                    ReleasePieces();
                }
                else
                {
                    void RestorePresentation() { ReleasePieces(); restoreOwner(); }
                    if (_sourceGraph != null) _sourceGraph.RestoreWithNativeOwner(!destroying && restartNative, RestorePresentation);
                    else RestorePresentation();
                }
                _sourceGraph = null;
                if (_portraitLodGroup) _portraitLodGroup.ForceLOD(-1);
                _portraitLodGroup = null;
            }
            catch (Exception exception)
            {
                ReportBodyShapeError("presentation-restore", exception);
                if (propagateFailure) throw;
                return;
            }
            _baseField = null;
            if (destroying || ApplyingAppearanceEdit(_graphics) == null)
            {
                _field = null;
                _fieldGeometryKey = null;
            }
            _fieldRig = null;
            _fieldAvatar = null;
            _fieldActor = null;
            _fieldSources.Clear();
            _fieldSourcesReady = false;
            _supplemental = false;
            if (!HasSources && _bodyShapesUnloading) BodyShapeOwners.Remove(this);
            SynchronizeCharacterModelRefreshPending();
        }
        private void OnEnable() { if (!_bodyShapesUnloading && _graphics && !_busy) RefreshBodyShape(_graphics); }
        private void OnDisable() { Release(false); }
        private void OnDestroy() { Release(true); if (!HasSources) BodyShapeOwners.Remove(this); }
        private void LateUpdate()
        {
            if (_bodyShapesUnloading || !_graphics || _busy) return;
            if (!_refreshPending && _previewDeadline != 0f && Time.realtimeSinceStartup >= _previewDeadline &&
                (!_previewSlider || !SliderIsPressed(_previewSlider)))
                CommitPreview();
            if (_refreshPending && !DeferCharacterModelRefresh && !CharacterModelCreations.ContainsKey(_graphics) &&
                _graphics.GetComponent<CharacterModelPresentation>() is not { IsPreparingAppearanceFit: true } &&
                !NativePartsRetiring(_graphics)) RefreshPending();
            if (_previewDeadline != 0f) return;
            foreach (var piece in _pieces)
                if (_sourceGraph?.ConsumesPhysicalChannels(piece.Renderer) != true) piece.SetValue(_value, _default);
        }
    }

    private static bool SwitchSkinSource(GraphicsCharacter graphics, SkinnedMeshRenderer renderer,
        CustomModels.SkinMeshSource source, Mesh replacement, bool restart, bool ownedReplacement,
        ref CustomModels.SkinMeshSource capturedSource, ref bool clothSourceInstalled,
        ref CustomModels.SkinMeshSource.SourceGraph graph)
    {
        if (graph != null) throw new InvalidOperationException("A previous native skin transition still has an owner.");
        if (!renderer || !replacement || !source.OwnerCurrent || !source.AcceptsCurrentMesh()) return false;
        var changes = new Dictionary<SkinnedMeshRenderer, (CustomModels.SkinMeshSource Source, Mesh Mesh)>
            { [renderer] = (source, replacement) };
        graph = CustomModels.SkinMeshSource.PrepareMeshes(graphics, changes);
        graph.Apply(restart);
        capturedSource = graph.Installed[renderer];
        clothSourceInstalled = source.ClothOwner && ownedReplacement;
        return true;
    }

    private sealed class BodyShapePiece
    {
        internal readonly SkinnedMeshRenderer Renderer;
        internal readonly Mesh Original;
        private readonly Mesh _owned;
        private readonly Bounds _originalBounds;
        private readonly Bounds _appliedBounds;
        private readonly bool _identity, _headAttachment, _useNativeFrame;
        private readonly Transform[] _bones;
        private CustomModels.SkinMeshSource _source;
        private CustomModels.SkinMeshSource.SourceGraph _graph;
        private bool _installed, _retained;
        private readonly int _positive;
        private readonly int _negative;
        internal CustomModels.SkinMeshSource Source => _source;
        internal Mesh Owned => _owned;
        internal CustomModels.SkinMeshSource OriginalSource => _graph?.OriginalSource(Renderer);
        internal bool IsInstalled => _installed;
        internal bool KeepsCurrent(CustomModels.SkinMeshSource.SourceGraph physical) => _installed && Renderer &&
            _source != null && _source.AcceptsCurrentMesh() && _source.MatchesBones(_bones) &&
            (_source.Original == _owned || physical?.IsPhysicalOverlayOf(Renderer, Original, _source) == true);
        internal bool DependsOnPart(GameObject part, IReadOnlyCollection<Component> components) => !Renderer ||
            components.Contains(Renderer) || part && (Renderer.transform.IsChildOf(part.transform) ||
            _bones.Any(bone => bone && bone.IsChildOf(part.transform))) || _graph?.DependsOnPart(part, components) == true;
        internal readonly float Expansion;
        internal BodyShapePiece(BodyShapeRenderer row, Mesh owned, float expansion)
        {
            Renderer = row.Renderer;
            Original = row.Original;
            _owned = owned;
            Expansion = expansion;
            _source = row.Source;
            _identity = row.Identity;
            _headAttachment = row.HeadAttachment;
            _useNativeFrame = row.UseNativeFrame;
            _bones = row.Renderer.bones;
            _positive = owned.GetBlendShapeIndex(BodyVolumePositive);
            _negative = owned.GetBlendShapeIndex(BodyVolumeNegative);
            _originalBounds = Renderer.localBounds;
            var bounds = _originalBounds;
            bounds.Expand(expansion * 2f);
            _appliedBounds = bounds;
        }
        internal static void Create(BodyShapeRenderer row, bool[] headBones, Func<BodyShapeField> getField,
            Func<BodyShapeSeams> getSeams, List<BodyShapePiece> pieces, Func<Transform, float> boneLength)
        {
            if (row.UseNativeFrame)
            {
                // Keep the authored head at the race default. Add the native change
                // only where the head mesh follows the neck and torso.
                if (headBones != null) CreateHeadAttachment(row, ReadBodyShapeRest(row.Original), headBones, pieces);
                return;
            }
            var rest = ReadBodyShapeRest(row.Original);
            var bones = row.Renderer.bones.Take(rest.BindPoses.Length).ToArray();
            if (bones.Length < rest.BindPoses.Length) throw new InvalidOperationException("The body's original bone mapping is incomplete.");
            var protectedBones = bones.Select(bone => (row.HeadAttachment || !row.UseNativeFrame) && IsProtectedBodyBone(bone)).ToArray();
            if (rest.WeightedBones.All(index => protectedBones[index])) return;
            var field = getField();
            if (field == null) return;
            var names = bones.Select(bone => bone.name).ToArray();
            var lengths = bones.Select(boneLength).ToArray();
            var inverse = rest.BindPoses.Select(matrix => matrix.inverse).ToArray();
            var anchors = new int[bones.Length];
            foreach (var index in rest.WeightedBones)
                if (!protectedBones[index]) anchors[index] = field.ResolveAnchor(bones, index);
            var delta = new Vector3[rest.Vertices.Length];
            var protectedVertices = new bool[rest.Vertices.Length];
            var seamNormals = new Dictionary<int,
                (Vector3 Normal, Vector3 Tangent, Vector3 NegativeNormal, Vector3 NegativeTangent)>();
            // A fixed native frame is part of the input surface. Sampling a garment's
            // unweighted vertices while the body uses its default frame separates layers.
            var baseline = rest.Muscular != null
                ? row.Renderer.GetBlendShapeWeight(NativeBodyShapeFrame(row.Original)) / 100f : 0f;
            var positions = baseline == 0f ? rest.Vertices : rest.Vertices.Select(
                (vertex, index) => vertex + rest.Muscular[index] * baseline).ToArray();
            var totals = new float[positions.Length];
            var cuts = new (int Bone, BodyShapeSeam Seam, bool Owns)[positions.Length];
            BodyShapeSeams seams = null;
            Mesh owned = null;
            try
            {
                // Resolve the live rig and reserve shared cuts in source order.
                // Sampling only reads the captured rest data and the immutable field.
                for (var vertex = 0; vertex < positions.Length; vertex++)
                {
                    var weights = rest.Weights[vertex];
                    protectedVertices[vertex] = BodyShapeBodyWeight(weights, protectedBones, out totals[vertex]) == 0f;
                    if (protectedVertices[vertex] || !rest.Boundary[vertex]) continue;
                    var bone = BodyShapeDominantBone(weights, bones);
                    if (bone < 0) continue;
                    var point = rest.BindPoses[bone].MultiplyPoint3x4(positions[vertex]);
                    seams ??= getSeams();
                    var owns = !seams.TryGet(names[bone], point, out var seam);
                    cuts[vertex] = (bone, owns ? seams.Reserve(names[bone], point) : seam, owns);
                }

                const int parallelVertexThreshold = 512;
                const int samplingWorkerLimit = 8;
                if (positions.Length >= parallelVertexThreshold && Environment.ProcessorCount > 1)
                    Parallel.For(0, positions.Length, new ParallelOptions { MaxDegreeOfParallelism = samplingWorkerLimit }, SampleVertex);
                else
                    for (var vertex = 0; vertex < positions.Length; vertex++) SampleVertex(vertex);

                var changed = false;
                for (var vertex = 0; vertex < cuts.Length; vertex++)
                {
                    var (bone, seam, _) = cuts[vertex];
                    if (seam == null) continue;
                    var basis = rest.BindPoses[bone];
                    var inverseBasis = inverse[bone];
                    delta[vertex] = inverseBasis.MultiplyVector(seam.Delta);
                    var nativeNormal = rest.Normals[vertex] + (baseline == 0f ? Vector3.zero : rest.MuscularNormals[vertex] * baseline);
                    var nativeTangent = rest.Tangents.Length == delta.Length
                        ? (Vector3)rest.Tangents[vertex] + (baseline == 0f ? Vector3.zero : rest.MuscularTangents[vertex] * baseline)
                        : Vector3.zero;
                    var positive = seam.Native
                        ? TransportFrame(seam.PositiveRotation.Value, basis, inverseBasis, nativeNormal, nativeTangent)
                        : SurfaceFrame(seam.Derivative.Value, basis, inverseBasis, nativeNormal, nativeTangent, 1f);
                    var negative = seam.Native
                        ? TransportFrame(seam.NegativeRotation.Value, basis, inverseBasis, nativeNormal, nativeTangent)
                        : SurfaceFrame(seam.Derivative.Value, basis, inverseBasis, nativeNormal, nativeTangent, -1f);
                    seamNormals.Add(vertex, (positive.Normal, positive.Tangent, negative.Normal, negative.Tangent));
                    changed |= positive.Normal.sqrMagnitude > 0f || positive.Tangent.sqrMagnitude > 0f ||
                        negative.Normal.sqrMagnitude > 0f || negative.Tangent.sqrMagnitude > 0f;
                }

                var maximum = 0f;
                foreach (var displacement in delta)
                {
                    if (!BodyShapeFinite(displacement)) throw new InvalidOperationException("A body-shape delta is nonfinite.");
                    maximum = Mathf.Max(maximum, displacement.magnitude);
                    changed |= displacement.sqrMagnitude > 0f;
                }
                if (!changed) return;
                owned = UnityEngine.Object.Instantiate(row.Original);
                owned.name = row.Original.name;
                var normals = BodyShapeNormals(positions, rest.Triangles);
                AddFrame(owned, BodyVolumePositive, rest, positions, normals, delta, protectedVertices, 1f, baseline, seamNormals);
                AddFrame(owned, BodyVolumeNegative, rest, positions, normals, delta, protectedVertices, -1f, baseline, seamNormals);
                pieces.Add(new BodyShapePiece(row, owned, maximum));
            }
            catch
            {
                foreach (var (bone, seam, owns) in cuts)
                    if (owns) seams.Remove(names[bone], seam);
                if (owned) UnityEngine.Object.Destroy(owned);
                throw;
            }
            return;

            void SampleVertex(int vertex)
            {
                if (protectedVertices[vertex]) return;
                var weights = rest.Weights[vertex];
                var total = totals[vertex];
                var cut = cuts[vertex];
                if (cut.Seam != null && !cut.Owns) return;
                var displacement = Evaluate(positions[vertex], weights, total);
                delta[vertex] = displacement;
                if (!cut.Owns) return;

                var basis = rest.BindPoses[cut.Bone];
                var step = lengths[cut.Bone] * 0.001f;
                var derivative = Matrix4x4.zero;
                Vector3 At(Vector3 point) => basis.MultiplyVector(
                    Evaluate(inverse[cut.Bone].MultiplyPoint3x4(point), weights, total));
                for (var axis = 0; axis < 3; axis++)
                {
                    var offset = Vector3.zero;
                    offset[axis] = step;
                    var column = (At(cut.Seam.Point + offset) - At(cut.Seam.Point - offset)) / (2f * step);
                    if (!BodyShapeFinite(column)) throw new InvalidOperationException("A body field has a nonfinite surface derivative.");
                    derivative.SetColumn(axis, new Vector4(column.x, column.y, column.z, 0f));
                }
                cut.Seam.SetSurface(basis.MultiplyVector(displacement), derivative);
            }

            Vector3 Evaluate(Vector3 position, BoneWeight weights, float total)
            {
                var result = Vector3.zero;
                for (var influence = 0; influence < 4; influence++)
                {
                    var weight = BodyShapeWeight(weights, influence);
                    if (weight <= 0f) continue;
                    var index = BodyShapeWeightIndex(weights, influence);
                    if (protectedBones[index]) continue;
                    var anchor = anchors[index];
                    var point = rest.BindPoses[anchor].MultiplyPoint3x4(position) / lengths[anchor];
                    result += inverse[anchor].MultiplyVector(field.Evaluate(names[anchor], point) * lengths[anchor]) * (weight / total);
                }
                return result;
            }
        }

        private static void CreateHeadAttachment(BodyShapeRenderer row, BodyShapeRest rest, bool[] headBones,
            List<BodyShapePiece> pieces)
        {
            if (rest.Muscular == null) return;
            var mobility = WardrobeSkinMobility(row.Original, headBones);
            if (mobility == null) return;
            var welds = EquipmentWelds(rest.Vertices);
            mobility = WeldWardrobeSkinMobility(mobility, welds, rest.Vertices.Length);
            using var frame = CharacterModelMeshData.Frame.Rent(rest.Vertices.Length);
            var maximum = 0f;
            var changed = false;
            for (var vertex = 0; vertex < rest.Vertices.Length; vertex++)
            {
                var weight = mobility[welds[vertex]];
                frame.Positions[vertex] = rest.Muscular[vertex] * weight;
                frame.Normals[vertex] = rest.MuscularNormals[vertex] * weight;
                frame.Tangents[vertex] = rest.MuscularTangents[vertex] * weight;
                maximum = Mathf.Max(maximum, frame.Positions[vertex].magnitude);
                changed |= frame.Positions[vertex] != Vector3.zero || frame.Normals[vertex] != Vector3.zero ||
                           frame.Tangents[vertex] != Vector3.zero;
            }
            if (!changed) return;

            var mesh = CopyReadableSkin(row.Original);
            try
            {
                mesh.AddBlendShapeFrame(BodyVolumePositive, 100f, frame.Positions, frame.Normals, frame.Tangents);
                for (var vertex = 0; vertex < rest.Vertices.Length; vertex++)
                {
                    frame.Positions[vertex] = -frame.Positions[vertex];
                    frame.Normals[vertex] = -frame.Normals[vertex];
                    frame.Tangents[vertex] = -frame.Tangents[vertex];
                }
                mesh.AddBlendShapeFrame(BodyVolumeNegative, 100f, frame.Positions, frame.Normals, frame.Tangents);
                pieces.Add(new BodyShapePiece(row, mesh, maximum));
            }
            catch
            {
                UnityEngine.Object.Destroy(mesh);
                throw;
            }
        }

        private static (Vector3 Normal, Vector3 Tangent) TransportFrame(Quaternion rotation, Matrix4x4 basis,
            Matrix4x4 inverseBasis, Vector3 normal, Vector3 tangent)
        {
            var transformedNormal = rotation * inverseBasis.transpose.MultiplyVector(normal);
            var transformedTangent = rotation * basis.MultiplyVector(tangent);
            return FrameDelta(basis, inverseBasis, normal, tangent, transformedNormal, transformedTangent);
        }

        private static (Vector3 Normal, Vector3 Tangent) SurfaceFrame(Matrix4x4 derivative, Matrix4x4 basis,
            Matrix4x4 inverseBasis, Vector3 normal, Vector3 tangent, float sign)
        {
            var transform = Matrix4x4.identity;
            for (var row = 0; row < 3; row++) for (var column = 0; column < 3; column++)
                transform[row, column] += derivative[row, column] * sign;
            var determinant = transform.determinant;
            if (!BodyShapeFinite(determinant) || determinant == 0f)
                throw new InvalidOperationException("A body field has a singular surface derivative.");
            var transformedNormal = transform.inverse.transpose.MultiplyVector(inverseBasis.transpose.MultiplyVector(normal)).normalized;
            var transformedTangent = transform.MultiplyVector(basis.MultiplyVector(tangent));
            return FrameDelta(basis, inverseBasis, normal, tangent, transformedNormal, transformedTangent);
        }

        private static (Vector3 Normal, Vector3 Tangent) FrameDelta(Matrix4x4 basis, Matrix4x4 inverseBasis,
            Vector3 normal, Vector3 tangent,
            Vector3 transformedNormal, Vector3 transformedTangent)
        {
            transformedNormal.Normalize();
            var targetNormal = basis.transpose.MultiplyVector(transformedNormal).normalized;
            if (!BodyShapeFinite(targetNormal) || targetNormal.sqrMagnitude < 0.99f)
                throw new InvalidOperationException("A body field has an invalid surface normal.");
            if (tangent.sqrMagnitude == 0f) return (targetNormal - normal, Vector3.zero);
            transformedTangent = (transformedTangent - transformedNormal * Vector3.Dot(transformedNormal, transformedTangent)).normalized;
            var targetTangent = inverseBasis.MultiplyVector(transformedTangent);
            targetTangent = (targetTangent - targetNormal * Vector3.Dot(targetNormal, targetTangent)).normalized;
            if (!BodyShapeFinite(targetTangent) || targetTangent.sqrMagnitude < 0.99f)
                throw new InvalidOperationException("A body field has an invalid surface frame.");
            return (targetNormal - normal, targetTangent - tangent);
        }
        internal bool IsOverlayOf(Mesh original, CustomModels.SkinMeshSource source) =>
            _installed && Original == original && Renderer && source != null && source.MatchesBones(_bones) &&
            source.Original == _owned && source.OwnerCurrent && source.AcceptsCurrentMesh();
        internal bool IsCurrent(BodyShapeRenderer row, CustomModels.SkinMeshSource.SourceGraph physical)
        {
            var source = row.Source;
            if (row.Renderer != Renderer || row.Identity != _identity || row.HeadAttachment != _headAttachment ||
                row.UseNativeFrame != _useNativeFrame || source == null ||
                !source.MatchesBones(_bones) || !source.AcceptsCurrentMesh()) return false;
            var matches = _installed
                ? source.Original == _owned || physical?.IsPhysicalOverlayOf(Renderer, Original, source) == true
                : _retained && _graph == null && source.Original == Original;
            if (!matches) return false;
            _source = source;
            return true;
        }

        internal bool TryReturnToSource(CustomModels.SkinMeshSource source)
        {
            // The body channels are reusable across weights for the same source.
            // A distinct lower graph still owns its own restore transaction.
            if (!_installed || !_retained || _graph != null || source == null || source.Original != Original ||
                !source.AcceptsCurrentMesh() || !source.MatchesBones(_bones)) return false;
            Release(true);
            _source = source;
            return true;
        }
        internal void SetValue(float value, float defaultValue)
        {
            if (!_installed || !Renderer || !_owned || !_source.AcceptsCurrentMesh()) return;
            value -= defaultValue;
            SetBlendShapeWeight(Renderer, _positive, Mathf.Max(0f, value));
            SetBlendShapeWeight(Renderer, _negative, Mathf.Max(0f, -value));
        }
        internal void Installed(CustomModels.SkinMeshSource source)
        {
            _source = source;
            _installed = true;
            Renderer.localBounds = _appliedBounds;
        }
        internal CustomModels.SkinMeshSource.SourceGraph PrepareOrdinary(GraphicsCharacter graphics)
        {
            if (_source.ClothOwner)
                throw new InvalidOperationException("A native cloth body piece has no connected physical source transaction.");
            return _graph ??= CustomModels.SkinMeshSource.PrepareMeshes(graphics,
                new Dictionary<SkinnedMeshRenderer, (CustomModels.SkinMeshSource Source, Mesh Mesh)>
                    { [Renderer] = (_source, _owned) });
        }
        internal void Retained() => _retained = true;
        internal void Release(bool restartNative)
        {
            _graph?.Restore(restartNative);
            _graph = null;
            _installed = false;
            if (Renderer && Renderer.localBounds.Equals(_appliedBounds)) Renderer.localBounds = _originalBounds;
            if (!_retained && _owned) UnityEngine.Object.Destroy(_owned);
        }
        private static void AddFrame(Mesh owned, string name, BodyShapeRest rest, Vector3[] source, Vector3[] before,
            Vector3[] delta, bool[] protectedVertices, float sign, float baseline,
            IReadOnlyDictionary<int, (Vector3 Normal, Vector3 Tangent, Vector3 NegativeNormal, Vector3 NegativeTangent)> seamNormals)
        {
            var positions = new Vector3[delta.Length];
            var changes = new Vector3[delta.Length];
            for (var index = 0; index < delta.Length; index++)
            {
                changes[index] = delta[index] * sign;
                positions[index] = source[index] + changes[index];
            }
            var after = BodyShapeNormals(positions, rest.Triangles);
            var normals = new Vector3[delta.Length];
            var tangents = rest.Tangents.Length == delta.Length ? new Vector3[delta.Length] : null;
            for (var index = 0; index < delta.Length; index++)
            {
                if (seamNormals != null && seamNormals.TryGetValue(index, out var seam))
                {
                    normals[index] = sign > 0f ? seam.Normal : seam.NegativeNormal;
                    if (tangents != null) tangents[index] = sign > 0f ? seam.Tangent : seam.NegativeTangent;
                    continue;
                }
                if (protectedVertices[index] || rest.Normals[index].sqrMagnitude < 1e-8f) continue;
                // Shared front/back vertices have no unique area normal. Keep
                // their imported frame instead of normalizing cancellation noise.
                if (before[index].sqrMagnitude == 0f) continue;
                if (after[index].sqrMagnitude == 0f)
                    throw new InvalidOperationException($"A body deformation collapsed a surface frame: {owned.name}, vertex {index}.");
                var nativeNormal = rest.Normals[index] + (baseline == 0f ? Vector3.zero : rest.MuscularNormals[index] * baseline);
                var rotation = Quaternion.FromToRotation(before[index], after[index]);
                var normal = (rotation * nativeNormal).normalized;
                normals[index] = normal - nativeNormal;
                if (tangents == null) continue;
                var tangent = (Vector3)rest.Tangents[index] + (baseline == 0f ? Vector3.zero : rest.MuscularTangents[index] * baseline);
                tangents[index] = rotation * tangent - tangent;
            }
            owned.AddBlendShapeFrame(name, 100f, changes, normals, tangents);
        }
    }

    private static Vector3[] BodyShapeNormals(Vector3[] vertices, int[] triangles)
    {
        var result = new Vector3[vertices.Length];
        var areas = new float[vertices.Length];
        for (var index = 0; index < triangles.Length; index += 3)
        {
            var first = triangles[index];
            var second = triangles[index + 1];
            var third = triangles[index + 2];
            var normal = Vector3.Cross(vertices[second] - vertices[first], vertices[third] - vertices[first]);
            result[first] += normal; result[second] += normal; result[third] += normal;
            var area = normal.magnitude;
            areas[first] += area; areas[second] += area; areas[third] += area;
        }
        for (var index = 0; index < result.Length; index++)
        {
            var normal = result[index];
            if (!BodyShapeFinite(normal)) throw new InvalidOperationException("A body surface has a nonfinite area normal.");
            var scale = Mathf.Max(Mathf.Abs(normal.x), Mathf.Max(Mathf.Abs(normal.y), Mathf.Abs(normal.z)));
            if (scale <= areas[index] * 0.000001f)
            {
                result[index] = Vector3.zero;
                continue;
            }
            // Area depends on triangle size; its direction must not use Unity's
            // absolute Vector3.Normalize threshold for already unit-scale vectors.
            normal /= scale;
            result[index] = normal / Mathf.Sqrt(normal.sqrMagnitude);
        }
        return result;
    }

    private static void LoadRace([NotNull] CharacterRaceDefinition characterRaceDefinition)
    {
        Races.Add(characterRaceDefinition);
        UpdateRaceVisibility(characterRaceDefinition);
    }

    private static void LoadSubrace([NotNull] CharacterRaceDefinition characterRaceDefinition)
    {
        Subraces.Add(characterRaceDefinition);
        UpdateSubraceVisibility(characterRaceDefinition);
    }

    private static void UpdateRaceVisibility([NotNull] CharacterRaceDefinition characterRaceDefinition)
    {
        characterRaceDefinition.GuiPresentation.hidden =
            !Main.Settings.RaceEnabled.Contains(characterRaceDefinition.Name);

        characterRaceDefinition.SubRaces.ForEach(x => x.GuiPresentation.hidden =
            !Main.Settings.RaceEnabled.Contains(characterRaceDefinition.Name));
    }

    private static void UpdateSubraceVisibility([NotNull] CharacterRaceDefinition characterRaceDefinition)
    {
        characterRaceDefinition.GuiPresentation.hidden =
            !Main.Settings.SubraceEnabled.Contains(characterRaceDefinition.Name);

        if (RaceHalfElfBuilder.RaceHalfElfVariant.SubRaces.Contains(characterRaceDefinition))
        {
            var hidden = RaceHalfElfBuilder.RaceHalfElfVariant.SubRaces.All(x => x.GuiPresentation.Hidden);

            RaceHalfElfBuilder.RaceHalfElfVariant.GuiPresentation.hidden = hidden;
        }
        else if (RaceTieflingBuilder.RaceTiefling.SubRaces.Contains(characterRaceDefinition))
        {
            var hidden = RaceTieflingBuilder.RaceTiefling.SubRaces.All(x => x.GuiPresentation.Hidden);

            RaceTieflingBuilder.RaceTiefling.GuiPresentation.hidden = hidden;
        }
    }

    internal static void Switch(CharacterRaceDefinition characterRaceDefinition, bool active)
    {
        var name = characterRaceDefinition.Name;

        if (active)
        {
            Main.Settings.RaceEnabled.TryAdd(name);
        }
        else
        {
            Main.Settings.RaceEnabled.Remove(name);
        }

        UpdateRaceVisibility(characterRaceDefinition);
    }

    internal static void SwitchSubrace(CharacterRaceDefinition characterRaceDefinition, bool active)
    {
        var name = characterRaceDefinition.Name;

        if (active)
        {
            Main.Settings.SubraceEnabled.TryAdd(name);
        }
        else
        {
            Main.Settings.SubraceEnabled.Remove(name);
        }

        UpdateSubraceVisibility(characterRaceDefinition);
    }

    private static void LoadVision()
    {
        if (Main.Settings.DisableSenseDarkVisionFromAllRaces)
        {
            foreach (var featureUnlocks in DatabaseRepository.GetDatabase<CharacterRaceDefinition>()
                         .Select(crd => crd.FeatureUnlocks))
            {
                featureUnlocks.RemoveAll(x => x.FeatureDefinition == SenseDarkvision);
                // Half-orcs have a different darkvision.
                featureUnlocks.RemoveAll(x => x.FeatureDefinition == SenseDarkvision12);
            }
        }

        // ReSharper disable once InvertIf
        if (Main.Settings.DisableSenseSuperiorDarkVisionFromAllRaces)
        {
            foreach (var featureUnlocks in DatabaseRepository.GetDatabase<CharacterRaceDefinition>()
                         .Select(crd => crd.FeatureUnlocks))
            {
                featureUnlocks.RemoveAll(x => x.FeatureDefinition == SenseSuperiorDarkvision);
            }
        }
    }

    internal static void SwitchDarknessPerceptive()
    {
        var races = new List<CharacterRaceDefinition>
        {
            RaceKoboldBuilder.SubraceDarkKobold,
            SubraceDarkelfBuilder.SubraceDarkelf,
            SubraceGrayDwarfBuilder.SubraceGrayDwarf
        };

        if (Main.Settings.AddDarknessPerceptiveToDarkRaces)
        {
            foreach (var characterRaceDefinition in races
                         .Where(a => !a.FeatureUnlocks.Exists(x =>
                             x.Level == 1 && x.FeatureDefinition == AbilityCheckAffinityDarknessPerceptive)))
            {
                characterRaceDefinition.FeatureUnlocks.Add(
                    new FeatureUnlockByLevel(AbilityCheckAffinityDarknessPerceptive, 1));
            }
        }
        else
        {
            foreach (var characterRaceDefinition in races
                         .Where(a => a.FeatureUnlocks.Exists(x =>
                             x.Level == 1 && x.FeatureDefinition == AbilityCheckAffinityDarknessPerceptive)))
            {
                characterRaceDefinition.FeatureUnlocks.RemoveAll(x =>
                    x.Level == 1 && x.FeatureDefinition == AbilityCheckAffinityDarknessPerceptive);
            }
        }
    }

    internal static void SwitchDragonbornElementalBreathUsages()
    {
        var powers = DatabaseRepository.GetDatabase<FeatureDefinitionPower>()
            .Where(x =>
                x.Name.StartsWith("PowerDragonbornBreathWeapon") ||
                x.Name == "PowerFeatDragonFear");

        foreach (var power in powers)
        {
            if (Main.Settings.ChangeDragonbornElementalBreathUsages)
            {
                power.usesAbilityScoreName = AttributeDefinitions.Constitution;
                power.usesDetermination = UsesDetermination.AbilityBonusPlusFixed;
                power.fixedUsesPerRecharge = 0;
            }
            else
            {
                power.usesAbilityScoreName = AttributeDefinitions.Charisma;
                power.usesDetermination = UsesDetermination.Fixed;
                power.fixedUsesPerRecharge = 1;
            }
        }
    }

    internal static void HandleSmallRaces(BattleDefinitions.AttackEvaluationParams evaluationParams)
    {
        if (!Main.Settings.UseOfficialSmallRacesDisWithHeavyWeapons)
        {
            return;
        }

        var rulesetCharacter = evaluationParams.attacker.RulesetCharacter;

        if (IsSmallSizeIdentity(rulesetCharacter) &&
            evaluationParams.attackMode is { SourceDefinition: ItemDefinition { IsWeapon: true } itemDefinition } &&
            ValidatorsWeapon.IsHeavyWeapon(itemDefinition))
        {
            evaluationParams.attackModifier.AttackAdvantageTrends.Add(
                new TrendInfo(-1, FeatureSourceType.Unknown, "Feedback/&SmallRace", null));
        }
    }

    internal static void ApplySpeciesBaseWalkSpeed(RulesetCharacter rulesetCharacter)
    {
        var walkMode = (int)MoveMode.Walk;

        if (!Main.Settings.EnableSpeciesBaseWalkSpeed2024 ||
            rulesetCharacter is not (RulesetCharacterHero or RulesetCharacterSimulacrum) ||
            !HasFiveCellBaseWalkSpeed(rulesetCharacter) ||
            !rulesetCharacter.MoveModes.TryGetValue(walkMode, out var currentSpeed) ||
            currentSpeed >= SpeciesBaseWalkSpeed2024)
        {
            return;
        }

        rulesetCharacter.MoveModes[walkMode] = SpeciesBaseWalkSpeed2024;
        SynchronizeWalkLinkedModes(rulesetCharacter, SpeciesBaseWalkSpeed2024);
    }

    internal static bool TryFormatSpeciesBaseWalkSpeedDescription(
        FeatureDefinition feature,
        out string description,
        out int displayedSpeed)
    {
        description = null;
        displayedSpeed = 0;

        if (feature is not FeatureDefinitionMoveMode
            {
                MoveMode: MoveMode.Walk,
                Speed: 5
            } moveMode)
        {
            return false;
        }

        displayedSpeed = Main.Settings.EnableSpeciesBaseWalkSpeed2024
            ? SpeciesBaseWalkSpeed2024
            : moveMode.Speed;
        description = Gui.Format(
            moveMode.GuiPresentation.Description,
            Gui.FormatDistance(displayedSpeed));

        return true;
    }

    internal static void RefreshSpeciesBaseWalkSpeeds()
    {
        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        if (characterService == null)
        {
            return;
        }

        var rulesetCharacters = characterService.AllValidEntities
            .Select(x => x.RulesetActor)
            .Concat(characterService.PartyCharacters.Select(x => x.RulesetCharacter))
            .Concat(characterService.GuestCharacters.Select(x => x.RulesetCharacter))
            .OfType<RulesetCharacter>()
            .Where(x => x is RulesetCharacterHero or RulesetCharacterSimulacrum)
            .Distinct();

        foreach (var rulesetCharacter in rulesetCharacters)
        {
            rulesetCharacter.RefreshMoveModes();
        }
    }

    private static bool HasFiveCellBaseWalkSpeed(RulesetCharacter rulesetCharacter)
    {
        return TryGetRaceIdentity(rulesetCharacter, out var race, out var subRace) &&
               (DefinesFiveCellWalkSpeed(race) || DefinesFiveCellWalkSpeed(subRace));
    }

    private static bool DefinesFiveCellWalkSpeed(CharacterRaceDefinition race)
    {
        return race?.FeatureUnlocks.Any(x =>
            x.FeatureDefinition is FeatureDefinitionMoveMode moveMode &&
            moveMode.MoveMode == MoveMode.Walk &&
            moveMode.Speed == 5) == true;
    }

    private static bool IsSmallSizeIdentity(RulesetCharacter rulesetCharacter)
    {
        return TryGetRaceIdentity(rulesetCharacter, out var race, out _) &&
               race.SizeDefinition == DatabaseHelper.CharacterSizeDefinitions.Small;
    }

    private static void SynchronizeWalkLinkedModes(
        RulesetCharacter rulesetCharacter,
        int walkSpeed)
    {
        var implementationService =
            ServiceRepository.GetService<IRulesetImplementationService>();

        foreach (var feature in rulesetCharacter.GetMovementModifiers())
        {
            if (feature is not IMovementAffinityProvider provider ||
                !IsMovementAffinityActive(
                    rulesetCharacter,
                    feature,
                    provider,
                    implementationService))
            {
                continue;
            }

            if (provider.CanMoveOnWalls)
            {
                RaiseModeToWalkSpeed(rulesetCharacter, MoveMode.Climb, walkSpeed);
            }

            if (provider.CanFlyWithWalkSpeed)
            {
                RaiseModeToWalkSpeed(rulesetCharacter, MoveMode.Fly, walkSpeed);
            }
        }
    }

    private static bool IsMovementAffinityActive(
        RulesetCharacter rulesetCharacter,
        FeatureDefinition feature,
        IMovementAffinityProvider provider,
        IRulesetImplementationService implementationService)
    {
        if (provider.SituationalContext == SituationalContext.None)
        {
            return true;
        }

        if (implementationService == null)
        {
            return false;
        }

        var contextParams = new RulesetImplementationDefinitions.SituationalContextParams(
            provider.SituationalContext,
            rulesetCharacter,
            null,
            implementationService.FindSourceIdOfFeature(rulesetCharacter, feature),
            null,
            false,
            null);

        return implementationService.IsSituationalContextValid(contextParams);
    }

    private static void RaiseModeToWalkSpeed(
        RulesetCharacter rulesetCharacter,
        MoveMode moveMode,
        int walkSpeed)
    {
        var mode = (int)moveMode;

        if (!rulesetCharacter.MoveModes.TryGetValue(mode, out var currentSpeed) ||
            currentSpeed < walkSpeed)
        {
            rulesetCharacter.MoveModes[mode] = walkSpeed;
        }
    }

    private static bool TryGetRaceIdentity(
        RulesetCharacter rulesetCharacter,
        out CharacterRaceDefinition race,
        out CharacterRaceDefinition subRace)
    {
        if (rulesetCharacter is RulesetCharacterSimulacrum duplicate)
        {
            return SimulacrumBehavior.TryGetHumanoidIdentity(duplicate, out race, out subRace);
        }

        var hero = rulesetCharacter.GetOriginalHero();

        race = hero?.RaceDefinition;
        subRace = hero?.SubRaceDefinition;

        return race != null;
    }
}
