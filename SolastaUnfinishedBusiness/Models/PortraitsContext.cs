using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.CustomUI;
using UnityEngine;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.Models;

public static class PortraitsContext
{
    private static readonly ConditionalWeakTable<CharacterViewport, ViewportFraming> ViewportFramingTargets = new();
    private static readonly ConditionalWeakTable<GraphicsCharacter, HashSet<Component>> ViewportClothResets = new();
    private const float PortraitShadowStrength = .38f;
    private static ConditionalWeakTable<CharacterViewport, PortraitLighting> _viewportLights = new();
    private static readonly Dictionary<Light, PortraitShadow> PortraitShadows = [];

    private sealed class ViewportFraming(GraphicsCharacter character)
    {
        internal readonly GraphicsCharacter Character = character;
        internal Transform Target;
        internal Pose? InitialHead;
    }

    private sealed class PortraitShadow(Light light, LightShadows shadows, float strength)
    {
        private readonly LightShadows _originalShadows = light.shadows;
        private readonly float _originalStrength = light.shadowStrength;
        internal int Owners = 1;

        internal void Apply(Light light)
        {
            if (_originalShadows != shadows) light.shadows = shadows;
            if (_originalStrength != strength) light.shadowStrength = strength;
        }

        internal void Restore(Light light)
        {
            if (!light) return;
            if (_originalShadows != shadows && light.shadows == shadows) light.shadows = _originalShadows;
            if (_originalStrength != strength && light.shadowStrength == strength)
                light.shadowStrength = _originalStrength;
        }
    }

    private sealed class PortraitLighting : IDisposable
    {
        private readonly List<Light> _adjusted = [];

        internal PortraitLighting(Transform rig, Camera camera)
        {
            var lights = rig.GetComponentsInChildren<Light>();
            var cameraMask = camera.cullingMask;
            var directionalMask = 0;
            foreach (var light in lights)
                if (light.enabled && light.type == LightType.Directional && light.shadows != LightShadows.None)
                    directionalMask |= light.cullingMask;

            foreach (var light in lights)
            {
                var mask = light.cullingMask & cameraMask;
                if (!light.enabled || mask == 0) continue;
                if (PortraitShadows.TryGetValue(light, out var state))
                {
                    state.Owners++;
                }
                else
                {
                    if (light.shadows == LightShadows.None) continue;
                    if (light.type == LightType.Point && (mask & directionalMask) == mask)
                        state = new PortraitShadow(light, LightShadows.None, light.shadowStrength);
                    else if (light.type == LightType.Directional && light.shadowStrength > PortraitShadowStrength)
                        state = new PortraitShadow(light, light.shadows, PortraitShadowStrength);
                    else continue;

                    // The key light supplies contact shadows. A nearby point fill can cast opaque bands across the face.
                    PortraitShadows.Add(light, state);
                    state.Apply(light);
                }
                _adjusted.Add(light);
            }
        }

        public void Dispose()
        {
            foreach (var light in _adjusted)
            {
                if (!PortraitShadows.TryGetValue(light, out var state) || --state.Owners != 0) continue;
                state.Restore(light);
                PortraitShadows.Remove(light);
            }
            _adjusted.Clear();
        }
    }

    internal static void BindViewportLighting(CharacterViewport viewport)
    {
        ReleaseViewportLighting(viewport);
        var rig = viewport.portraitLighting;
        var camera = viewport.portraitCamera;
        if (rig && camera) _viewportLights.Add(viewport, new PortraitLighting(rig, camera));
    }

    internal static void ReleaseViewportLighting(CharacterViewport viewport)
    {
        if (!_viewportLights.TryGetValue(viewport, out var lighting)) return;
        _viewportLights.Remove(viewport);
        lighting.Dispose();
    }

    internal static void RestoreViewportLighting()
    {
        foreach (var pair in PortraitShadows) pair.Value.Restore(pair.Key);
        PortraitShadows.Clear();
        _viewportLights = new ConditionalWeakTable<CharacterViewport, PortraitLighting>();
    }

    internal static void RenderPhoto(Camera camera, IEnumerator request)
    {
        var rig = RenderRequests.TryGetValue(request, out var render) && render.Manager
            ? render.Manager.PortraitLightingRoots[(int)CharacterViewport.Mode.Photo]
            : null;
        using var lighting = rig && camera ? new PortraitLighting(rig, camera) : null;
        camera.Render();
    }

    internal static void PrepareViewportClothForRotation(GraphicsCharacter graphics)
    {
        if (!graphics) return;

        // A hairstyle or outfit can replace cloth owners while the viewport is open.
        var changed = ViewportClothResets.GetValue(graphics, static _ => []);
        CustomModels.SkinMeshSource.SourceGraph.EnableTurntableClothReset(graphics.gameObject, changed);
    }

    internal static void ReleaseViewportCloth(GraphicsCharacter graphics)
    {
        if (!graphics || !ViewportClothResets.TryGetValue(graphics, out var changed)) return;

        ViewportClothResets.Remove(graphics);
        CustomModels.SkinMeshSource.SourceGraph.RestoreTurntableClothReset(changed);
    }

    internal static void UnbindViewportForRebind(CharacterViewport viewport, bool unbindAll)
    {
        // Bind immediately reuses the same square target. Keep it within this viewport's
        // lifetime instead of returning and recreating a 2048-square GPU allocation.
        var texture = viewport.renderTexture;
        viewport.renderTexture = null;
        try
        {
            viewport.Unbind(unbindAll);
        }
        finally
        {
            viewport.renderTexture = texture;
        }
    }

    internal static void StabilizeViewportFraming(CharacterViewport viewport)
    {
        var character = viewport.GraphicsCharacter;
        var camera = viewport.virtualCamera;
        if (!character || !camera || viewport.mode == CharacterViewport.Mode.Bestiary ||
            character.CharacterType is not (GraphicsCharacterDefinitions.CharacterType.Inventory or
                GraphicsCharacterDefinitions.CharacterType.ActiveCharacter) || !camera.Follow ||
            camera.LookAt != camera.Follow)
        {
            ReleaseViewportFraming(viewport);
            return;
        }

        var source = FramingSource(camera.Follow);

        var framing = GetViewportFraming(viewport, character);
        if (!framing.Target)
        {
            framing.Target = new GameObject("UB_CharacterViewportFraming").transform;
        }

        var target = framing.Target;
        // Root parenting keeps the framing aligned with user rotation.
        target.SetParent(character.transform, false);
        var customizationCloseUp = viewport.mode == CharacterViewport.Mode.CharacterCustomization &&
                                   viewport.target == CharacterViewport.Target.HeadSlowLerp;
        if (customizationCloseUp && framing.InitialHead is { } headPose)
        {
            target.localPosition = headPose.position;
            target.localRotation = headPose.rotation;
        }
        else
        {
            target.SetPositionAndRotation(source.position, source.rotation);
        }

        if (customizationCloseUp && camera.GetCinemachineComponent<Cinemachine.CinemachineTransposer>() is { } transposer)
        {
            // The bone is below the visible center of the face. Offset by a fraction
            // of the camera's view height so the adjustment scales with its lens.
            var halfViewHeight = Mathf.Abs(transposer.m_FollowOffset.z) *
                                 Mathf.Tan(camera.m_Lens.FieldOfView * 0.5f * Mathf.Deg2Rad);
            target.position += character.transform.up * (0.2f * halfViewHeight);
        }

        camera.Follow = target;
        camera.LookAt = target;
    }

    internal static void CaptureCustomizationHeadFraming(CharacterViewport viewport, GraphicsCharacter character)
    {
        if (viewport.mode != CharacterViewport.Mode.CharacterCustomization || !character ||
            !character.TryGetBoneTransform(AnimationDefinitions.BoneType.HeadSlowLerp, out var head) || !head)
        {
            return;
        }

        // The model's initial framing serves both creation and the saved-character editor.
        // Keep it through body and face changes while this viewport owns the same model.
        var root = character.transform;
        head = FramingSource(head);
        GetViewportFraming(viewport, character).InitialHead ??=
            new Pose(root.InverseTransformPoint(head.position), Quaternion.Inverse(root.rotation) * head.rotation);
    }

    // A slow-follow proxy may still be converging when a close-up starts.
    private static Transform FramingSource(Transform source) =>
        source.TryGetComponent<FollowIKTarget>(out var follow) && follow.FollowTransform ? follow.FollowTransform : source;

    private static ViewportFraming GetViewportFraming(CharacterViewport viewport, GraphicsCharacter character)
    {
        if (ViewportFramingTargets.TryGetValue(viewport, out var framing))
        {
            if (framing.Character == character) return framing;
            ReleaseViewportFraming(viewport);
        }

        framing = new ViewportFraming(character);
        ViewportFramingTargets.Add(viewport, framing);
        return framing;
    }

    internal static void ReleaseFailedViewportBinding(CharacterViewport viewport)
    {
        try
        {
            viewport.Unbind(true);
        }
        finally
        {
            // Unbind can itself fail while services are shutting down. A retained target
            // still belongs to this viewport and must be returned in that path too.
            var texture = viewport.renderTexture;
            viewport.renderTexture = null;
            if (viewport.rawImage)
            {
                viewport.rawImage.texture = null;
            }

            if (texture)
            {
                texture.DiscardContents();
                texture.Release();
                RenderTexture.ReleaseTemporary(texture);
            }
        }
    }

    internal static void ReleaseViewportFraming(CharacterViewport viewport)
    {
        if (!ViewportFramingTargets.TryGetValue(viewport, out var framing))
        {
            return;
        }

        ViewportFramingTargets.Remove(viewport);
        var target = framing.Target;
        if (!target)
        {
            return;
        }

        var camera = viewport.virtualCamera;
        if (camera)
        {
            if (camera.Follow == target)
            {
                camera.Follow = null;
            }

            if (camera.LookAt == target)
            {
                camera.LookAt = null;
            }
        }

        UnityEngine.Object.Destroy(target.gameObject);
    }

    private const float SeamAngleThresholdDegrees = 5;
    private const float StablePoseToleranceDegrees = 0.1f;
    private const float SeamSampleFrames = 3;
    private const float MaximumFrameGapSeconds = 0.25f;
    private const float LayerWeightTolerance = 0.0001f;
    private const float SingleClipWeightTolerance = 0.999f;

    private static readonly ConditionalWeakTable<GraphicsCharacter, InventoryHandPose> InventoryHandPoses = new();

    internal static void StabilizeInventoryHands(
        GraphicsCharacter character,
        Transform rightIk,
        Transform leftIk,
        int rightClosedLayer,
        int leftClosedLayer)
    {
        // Inventory uses the portrait controller. Its looping idle can briefly emit a different
        // finger pose at the clip boundary before returning to the same relaxed pose.
        if (character.CharacterType != GraphicsCharacterDefinitions.CharacterType.Inventory)
        {
            return;
        }

        var animator = character.Animator;

        if (!character.gameObject.activeInHierarchy || !animator || !animator.enabled ||
            !animator.isHuman || !animator.avatar || !animator.avatar.isValid ||
            !animator.runtimeAnimatorController || animator.layerCount == 0 || animator.speed <= 0)
        {
            InventoryHandPoses.Remove(character);
            return;
        }

        var items = character.WieldedRulesetItems;

        if (items == null)
        {
            InventoryHandPoses.Remove(character);
            return;
        }

        items.TryGetValue(EquipmentDefinitions.SlotTypeMainHand, out var mainHand);
        items.TryGetValue(EquipmentDefinitions.SlotTypeOffHand, out var offHand);
        var twoHanded = UsesBothHands(mainHand) || UsesBothHands(offHand);
        var rightFree = mainHand == null && !twoHanded && !rightIk &&
                        !HasWeightedLayer(animator, rightClosedLayer) &&
                        !HasWeightedLayer(animator, character.TorchRightLayerIndex);
        var leftFree = offHand == null && !twoHanded && !leftIk &&
                       !HasWeightedLayer(animator, leftClosedLayer) &&
                       !HasWeightedLayer(animator, character.TorchLeftLayerIndex);

        if (!rightFree && !leftFree)
        {
            InventoryHandPoses.Remove(character);
            return;
        }

        InventoryHandPoses.GetValue(character, _ => new InventoryHandPose())
            .Update(character, animator, rightFree, leftFree);
    }

    private static bool HasWeightedLayer(Animator animator, int index)
    {
        return index >= 0 && index < animator.layerCount && animator.GetLayerWeight(index) > LayerWeightTolerance;
    }

    private static bool UsesBothHands(RulesetItem item)
    {
        return item?.ItemDefinition is { IsWeapon: true } definition &&
               definition.WeaponDescription.WeaponTags.Contains(TagsDefinitions.WeaponTagTwoHanded);
    }

    private sealed class InventoryHandPose
    {
        private readonly List<AnimatorClipInfo> _clips = new(1);
        private readonly InventoryFingerPose _right = new(
        [
            HumanBodyBones.RightThumbProximal, HumanBodyBones.RightThumbIntermediate, HumanBodyBones.RightThumbDistal,
            HumanBodyBones.RightIndexProximal, HumanBodyBones.RightIndexIntermediate, HumanBodyBones.RightIndexDistal,
            HumanBodyBones.RightMiddleProximal, HumanBodyBones.RightMiddleIntermediate, HumanBodyBones.RightMiddleDistal,
            HumanBodyBones.RightRingProximal, HumanBodyBones.RightRingIntermediate, HumanBodyBones.RightRingDistal,
            HumanBodyBones.RightLittleProximal, HumanBodyBones.RightLittleIntermediate, HumanBodyBones.RightLittleDistal
        ]);
        private readonly InventoryFingerPose _left = new(
        [
            HumanBodyBones.LeftThumbProximal, HumanBodyBones.LeftThumbIntermediate, HumanBodyBones.LeftThumbDistal,
            HumanBodyBones.LeftIndexProximal, HumanBodyBones.LeftIndexIntermediate, HumanBodyBones.LeftIndexDistal,
            HumanBodyBones.LeftMiddleProximal, HumanBodyBones.LeftMiddleIntermediate, HumanBodyBones.LeftMiddleDistal,
            HumanBodyBones.LeftRingProximal, HumanBodyBones.LeftRingIntermediate, HumanBodyBones.LeftRingDistal,
            HumanBodyBones.LeftLittleProximal, HumanBodyBones.LeftLittleIntermediate, HumanBodyBones.LeftLittleDistal
        ]);
        private Animator _animator;
        private Avatar _avatar;
        private RuntimeAnimatorController _controller;
        private RulesetCharacter _character;
        private AnimationClip _clip;
        private int _state;
        private int _frame = -1;
        private float _normalized;
        private float _time;
        private float _length;
        private float _speed;
        private float _multiplier;
        private float _animatorSpeed;
        private bool _initialized;

        internal void Update(GraphicsCharacter character, Animator animator, bool rightFree, bool leftFree)
        {
            if (_frame == Time.frameCount)
            {
                return;
            }

            var state = animator.GetCurrentAnimatorStateInfo(0);
            animator.GetCurrentAnimatorClipInfo(0, _clips);
            var valid = state.loop && state.length > 0 && state.speed > 0 && state.speedMultiplier > 0 &&
                        !float.IsNaN(state.normalizedTime) && !float.IsInfinity(state.normalizedTime) &&
                        !animator.IsInTransition(0) && _clips.Count == 1 &&
                        _clips[0].weight >= SingleClipWeightTolerance &&
                        _clips[0].clip && _clips[0].clip.isLooping && _clips[0].clip.frameRate > 0;
            var sameRig = _animator == animator && _avatar == animator.avatar &&
                          _controller == animator.runtimeAnimatorController &&
                          ReferenceEquals(_character, character.RulesetCharacter);

            if (!sameRig || (rightFree && _right.HasDestroyedBone) || (leftFree && _left.HasDestroyedBone))
            {
                _animator = animator;
                _avatar = animator.avatar;
                _controller = animator.runtimeAnimatorController;
                _character = character.RulesetCharacter;
                _right.Bind(animator);
                _left.Bind(animator);
                _initialized = false;
            }

            var clip = valid ? _clips[0].clip : null;
            var delta = state.normalizedTime - _normalized;
            var continuous = _initialized && sameRig && valid && _clip == clip &&
                             _state == state.fullPathHash && _length == state.length &&
                             _speed == state.speed && _multiplier == state.speedMultiplier &&
                             _animatorSpeed == animator.speed && _frame + 1 == Time.frameCount &&
                             Time.unscaledTime - _time <= MaximumFrameGapSeconds && delta > 0 &&
                             delta * state.length <= MaximumFrameGapSeconds;
            var loopBoundary = continuous && Mathf.Floor(state.normalizedTime) > Mathf.Floor(_normalized);
            var clipDelta = continuous ? delta * clip.length : 0;
            var window = valid ? SeamSampleFrames / clip.frameRate : 0;

            _right.Update(rightFree && valid, continuous, loopBoundary, clipDelta, window);
            _left.Update(leftFree && valid, continuous, loopBoundary, clipDelta, window);
            _initialized = valid;
            _clip = clip;
            _state = state.fullPathHash;
            _normalized = state.normalizedTime;
            _length = state.length;
            _speed = state.speed;
            _multiplier = state.speedMultiplier;
            _animatorSpeed = animator.speed;
            _frame = Time.frameCount;
            _time = Time.unscaledTime;
        }
    }

    private sealed class InventoryFingerPose(HumanBodyBones[] boneTypes)
    {
        private readonly Transform[] _bones = new Transform[boneTypes.Length];
        private readonly Quaternion[] _raw = new Quaternion[boneTypes.Length];
        private readonly Quaternion[] _stable = new Quaternion[boneTypes.Length];
        private readonly bool[] _affected = new bool[boneTypes.Length];
        private bool _initialized;
        private float _elapsed;

        internal bool HasDestroyedBone
        {
            get
            {
                for (var i = 0; i < _bones.Length; i++)
                {
                    if (!ReferenceEquals(_bones[i], null) && !_bones[i])
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        internal void Bind(Animator animator)
        {
            for (var i = 0; i < _bones.Length; i++)
            {
                _bones[i] = animator.GetBoneTransform(boneTypes[i]);
            }

            _initialized = false;
        }

        internal void Update(bool free, bool continuous, bool loopBoundary, float delta, float window)
        {
            if (!free)
            {
                if (_initialized)
                {
                    Array.Clear(_affected, 0, _affected.Length);
                }

                _initialized = false;
                _elapsed = 0;
                return;
            }

            if (!continuous || !_initialized)
            {
                for (var i = 0; i < _bones.Length; i++)
                {
                    _affected[i] = false;

                    if (_bones[i])
                    {
                        _raw[i] = _bones[i].localRotation;
                    }
                }

                _initialized = true;
                _elapsed = 0;
                return;
            }

            _elapsed += delta;

            if (loopBoundary)
            {
                _elapsed = 0;
            }

            for (var i = 0; i < _bones.Length; i++)
            {
                var bone = _bones[i];

                if (!bone)
                {
                    _affected[i] = false;
                    continue;
                }

                var raw = bone.localRotation;

                if (loopBoundary && Quaternion.Angle(_raw[i], raw) > SeamAngleThresholdDegrees)
                {
                    _stable[i] = _raw[i];
                    _affected[i] = true;
                }

                // Keep the native sample separate from the displayed correction. A later seam
                // must be detected from animation output, not from our previous corrected pose.
                _raw[i] = raw;

                if (!_affected[i])
                {
                    continue;
                }

                // Seam samples can briefly cross the stable pose before settling.
                if ((_elapsed >= window &&
                     Quaternion.Angle(_stable[i], raw) <= StablePoseToleranceDegrees) || _elapsed >= window * 2)
                {
                    _affected[i] = false;
                    continue;
                }

                // Defective opening samples normally return within two clip frames. If another
                // clip keeps moving, release smoothly to its live pose rather than snap at timeout.
                var blend = Mathf.Clamp01((_elapsed - window) / window);
                bone.localRotation = Quaternion.Slerp(_stable[i], raw, blend);
            }
        }
    }

    private static readonly ConditionalWeakTable<RawImage, PortraitRequest> Requests = new();
    private static readonly ConditionalWeakTable<Image, RawImage> PortraitOverlays = new();
    private static readonly Dictionary<RawImage, NpcPortraitBinding> NpcPortraits = new();
    private const int PortraitWidth = 256;
    private const int PortraitHeight = 384;
    private static int _npcModelRevision;

    internal static void BeginBinding(GuiCharacter character, RawImage image)
    {
        if (!image)
        {
            return;
        }

        Release(image);
        Requests.Add(image, new PortraitRequest(character));
    }

    internal static void Release(RawImage image)
    {
        if (image)
        {
            Requests.Remove(image);
            NpcPortraits.Remove(image);
        }
    }

    internal static void RequestCharacterPortrait(
        IGraphicsCharacterPhotoService service,
        RulesetCharacter character,
        Action<Texture> response,
        bool useOnlyExisting,
        int width,
        int height,
        GraphicsCharacterPhotoManager.PhotoParameters parameters,
        RawImage image)
    {
        RequestCompletedPhoto(
            service,
            character,
            false,
            GuardResponse(image, response),
            useOnlyExisting,
            width,
            height,
            parameters);
    }

    internal static bool TryAssignModelPortrait(
        GuiCharacter character,
        RawImage image,
        RectTransform group,
        RectTransform back,
        Action response)
    {
        var monster = character?.RulesetCharacterMonster;
        if (!image || monster?.MonsterDefinition == null ||
            !HasAuthoredMonsterModel(monster) && GetNpcPortraitReference(monster)?.RuntimeKeyIsValid() == true)
        {
            return false;
        }

        // The native monster path dereferences a sprite even for a model without one.
        ShowPortraitPlaceholder(image, group, back);
        BindNpcPortrait(character, image, group, back, response);
        return true;
    }

    private static void ShowPortraitPlaceholder(RawImage image, RectTransform group, RectTransform back)
    {
        image.texture = null;
        image.gameObject.SetActive(false);

        if (group)
        {
            group.gameObject.SetActive(false);
        }

        if (back)
        {
            back.gameObject.SetActive(true);
        }
    }

    internal static void BindNpcPortrait(GuiCharacter character, RawImage image, RectTransform group,
        RectTransform back, Action response)
    {
        if (!image || character?.RulesetCharacterMonster is not { } monster) return;

        var originalTexture = image.texture;
        var originalVisible = image.gameObject.activeSelf;
        var originalGroup = group && group.gameObject.activeSelf;
        var originalBack = back && back.gameObject.activeSelf;
        var responsePending = true;
        Requests.TryGetValue(image, out var owner);
        BindNpcPortrait(monster, image, () => ShowPortraitPlaceholder(image, group, back), texture =>
        {
            image.texture = texture ? texture : originalTexture;
            if (texture)
            {
                var notify = responsePending ? response : null;
                responsePending = false;
                CompletePortraitBinding(image, group, back, null, notify);
            }
            else
            {
                if (group) group.gameObject.SetActive(originalGroup);
                if (back) back.gameObject.SetActive(originalBack);
                image.gameObject.SetActive(originalVisible);
            }

            if (IsCurrentRequest(image, owner))
                ChangePortrait(character, image);
        });
    }

    private static UnityEngine.AddressableAssets.AssetReferenceSprite GetNpcPortraitReference(
        RulesetCharacterMonster monster) => (monster?.HumanoidMonsterPresentationDefinition as BaseDefinition ??
            monster?.MonsterDefinition)?.GuiPresentation?.SpriteReference;

    private static bool HasAuthoredMonsterModel(RulesetCharacterMonster monster) =>
        monster?.MonsterDefinition?.GetFirstSubFeatureOfType<CustomModels.MonsterModel>() != null;

    internal static RawImage GetPortraitOverlay(Image image, Transform parent)
    {
        if (PortraitOverlays.TryGetValue(image, out var overlay) && overlay) return overlay;

        var child = new GameObject("UB_Portrait", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage),
            typeof(AspectRatioFitter));
        overlay = child.GetComponent<RawImage>();
        var rect = overlay.rectTransform;
        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        overlay.raycastTarget = false;
        var fitter = child.GetComponent<AspectRatioFitter>();
        fitter.aspectRatio = (float)PortraitWidth / PortraitHeight;
        fitter.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        child.SetActive(false);
        PortraitOverlays.Remove(image);
        PortraitOverlays.Add(image, overlay);
        return overlay;
    }

    internal static void ReleasePortraitOverlay(Image image)
    {
        if (!image || !PortraitOverlays.TryGetValue(image, out var overlay) || !overlay) return;

        NpcPortraits.TryGetValue(overlay, out var binding);
        Release(overlay);
        binding?.Display(null);
        SimulacrumPortraits.Release(overlay);
        overlay.texture = null;
        overlay.gameObject.SetActive(false);
        if (binding == null) image.enabled = true;
    }

    internal static void BindNpcPortrait(RulesetCharacterMonster monster, Image image, Transform parent = null)
    {
        if (monster == null || !image) return;

        var overlay = GetPortraitOverlay(image, parent ? parent : image.rectTransform);
        var fitter = overlay.GetComponent<AspectRatioFitter>();
        var originalVisible = image.gameObject.activeSelf;
        var originalEnabled = image.enabled;
        BindNpcPortrait(monster, overlay, () =>
        {
            overlay.texture = null;
            overlay.gameObject.SetActive(false);
            image.enabled = false;
        }, texture =>
        {
            if (!image) return;
            overlay.texture = texture;
            overlay.color = image.color;
            if (texture) fitter.aspectRatio = (float)texture.width / texture.height;
            overlay.gameObject.SetActive(texture);
            image.enabled = !texture && originalEnabled;
            image.gameObject.SetActive(texture || originalVisible);
        });
    }

    private static void BindNpcPortrait(
        RulesetCharacterMonster monster, RawImage image, Action showPlaceholder, Action<Texture> display)
    {
        var binding = new NpcPortraitBinding(monster, image, showPlaceholder, display);
        NpcPortraits[image] = binding;
        binding.Refresh();
    }

    internal static void RefreshNpcPortraits()
    {
        _npcModelRevision++;
        if (ServiceRepository.GetService<IGraphicsCharacterPhotoService>() is GraphicsCharacterPhotoManager manager)
        {
            foreach (var npc in manager.activeCharacterPhotoByRulesetCharacter.Keys.OfType<RulesetCharacterMonster>().ToArray())
                manager.RefreshActiveCharacterPhoto(npc, null);
        }

        foreach (var pair in NpcPortraits.ToArray())
        {
            if (pair.Key) pair.Value.Refresh();
            else NpcPortraits.Remove(pair.Key);
        }
    }

    internal static void ReleaseNpcPortrait(RulesetCharacterMonster monster)
    {
        foreach (var pair in NpcPortraits.ToArray())
        {
            if (pair.Value.Character != monster) continue;
            NpcPortraits.Remove(pair.Key);
            if (pair.Key) pair.Value.Display(null);
        }

        if (ServiceRepository.GetService<IGraphicsCharacterPhotoService>() is GraphicsCharacterPhotoManager manager &&
            PhotoServices.TryGetValue(manager, out var state) && state.NpcRevisions.Remove(monster))
        {
            manager.ReleaseCharacterPhoto(monster);
        }
    }

    internal static void ReleaseNpcPortraits(GraphicsCharacterPhotoManager manager)
    {
        if (PhotoServices.TryGetValue(manager, out var state)) state.NpcRevisions.Clear();
        var bindings = NpcPortraits.ToArray();
        NpcPortraits.Clear();
        foreach (var pair in bindings)
            if (pair.Key) pair.Value.Display(null);
    }

    private sealed class NpcPortraitBinding(
        RulesetCharacterMonster monster, RawImage image, Action showPlaceholder, Action<Texture> display)
    {
        private int _request;
        internal RulesetCharacterMonster Character => monster;
        internal void Display(Texture texture) => display(texture);

        internal void Refresh()
        {
            var request = ++_request;
            if (!(HasAuthoredMonsterModel(monster) || RacesContext.UsesNpcModelPortrait(monster)) ||
                ServiceRepository.GetService<IGraphicsCharacterPhotoService>() is not { } service)
            {
                display(null);
                return;
            }

            if (service is GraphicsCharacterPhotoManager manager)
            {
                var revisions = PhotoServices.GetValue(manager, _ => new PhotoServiceState()).NpcRevisions;
                if (!revisions.TryGetValue(monster, out var revision) || revision != _npcModelRevision)
                {
                    revisions[monster] = _npcModelRevision;
                    if (manager.photoByRulesetCharacter.ContainsKey(monster))
                        manager.RefreshCharacterPhoto(monster, default, null);
                }
            }

            var completed = false;
            RequestCompletedPhoto(service, monster, false, texture =>
            {
                completed = true;
                if (image && request == _request && NpcPortraits.TryGetValue(image, out var current) &&
                    ReferenceEquals(current, this)) display(texture);
            });
            if (!completed) showPlaceholder();
        }
    }

    internal static void CompletePortraitBinding(
        RawImage image,
        RectTransform group,
        RectTransform back,
        Image alternateImage,
        Action response)
    {
        if (back)
        {
            back.gameObject.SetActive(false);
        }

        if (group)
        {
            group.gameObject.SetActive(true);
        }

        if (image)
        {
            image.gameObject.SetActive(true);
        }

        if (alternateImage)
        {
            alternateImage.gameObject.SetActive(false);
        }

        response?.Invoke();
    }

    internal static void RequestSnapshotPortrait(
        IGraphicsCharacterPhotoService service,
        RulesetCharacterHero.Snapshot snapshot,
        Action<Texture> response,
        Action error,
        RawImage image)
    {
        if (!image)
        {
            service.RequestCharacterPhoto(snapshot, response, error);
            return;
        }

        Requests.TryGetValue(image, out var request);
        service.RequestCharacterPhoto(snapshot, GuardResponse(image, response), () =>
        {
            if (IsCurrentRequest(image, request))
            {
                error?.Invoke();
            }
        });
    }

    internal static void RequestActivePortrait(
        IGraphicsCharacterPhotoService service,
        RulesetCharacter character,
        Action<Texture> response,
        RawImage image)
    {
        RequestCompletedPhoto(service, character, true, GuardResponse(image, response));
    }

    private static Action<Texture> GuardResponse(
        RawImage image,
        Action<Texture> response)
    {
        if (!image)
        {
            return response;
        }

        Requests.TryGetValue(image, out var request);

        return texture =>
        {
            // A pooled image can be rebound even to the same character before this callback runs.
            // Ownership belongs to this binding, not to the character name or the texture identity.
            if (!IsCurrentRequest(image, request))
            {
                return;
            }

            response?.Invoke(texture);

            // Native response handlers can trigger another Bind/Unbind themselves.
            if (IsCurrentRequest(image, request))
            {
                ChangePortrait(request.Character, image);
            }
        };
    }

    private static bool IsCurrentRequest(RawImage image, PortraitRequest request)
    {
        return image && request != null && Requests.TryGetValue(image, out var current) &&
               ReferenceEquals(current, request);
    }

    private static readonly ConditionalWeakTable<GraphicsCharacterPhotoManager, PhotoServiceState> PhotoServices = new();
    private static readonly ConditionalWeakTable<IEnumerator, PhotoRenderRequest> RenderRequests = new();

    internal static void RequestCompletedPhoto(
        IGraphicsCharacterPhotoService service,
        RulesetCharacter character,
        bool activePortrait,
        Action<Texture> response,
        bool useOnlyExisting = false,
        int width = PortraitWidth,
        int height = PortraitHeight,
        GraphicsCharacterPhotoManager.PhotoParameters parameters = default,
        bool forceRefresh = false)
    {
        var manager = service as GraphicsCharacterPhotoManager;
        var completed = false;
        var refreshStarted = false;
        var refreshCache = !useOnlyExisting && (forceRefresh ||
            (!activePortrait && character is RulesetCharacterHero && manager != null &&
             !manager.photoByRulesetCharacter.ContainsKey(character)));

        void Respond(Texture texture)
        {
            if (completed)
            {
                return;
            }

            completed = true;
            response?.Invoke(texture);
        }

        void Refresh(Texture texture)
        {
            if (!texture)
            {
                Respond(null);
                return;
            }

            refreshCache = false;
            refreshStarted = true;
            if (activePortrait)
            {
                service.RefreshActiveCharacterPhoto(character, NativeResponse);
            }
            else
            {
                service.RefreshCharacterPhoto(character, parameters, NativeResponse);
            }

            if (!completed)
            {
                TryWaitForPhoto(manager, character, activePortrait, Respond);
            }
        }

        // A render already in progress may have captured data before an explicit replacement.
        var pendingResponse = forceRefresh && !useOnlyExisting ? (Action<Texture>)Refresh : Respond;
        if (TryWaitForPhoto(manager, character, activePortrait, pendingResponse))
        {
            return;
        }

        void NativeResponse(Texture texture)
        {
            // Native cache hits can return an unfinished render target. A newly rendered photo's
            // callback also runs before its pending flag is cleared; finish both at the render boundary.
            if (completed || (manager != null && manager.pendingRequests.Contains(texture as RenderTexture)))
            {
                return;
            }

            // Snapshot fallback matches names and ancestry, not the live hero's appearance.
            if (refreshCache)
            {
                Refresh(texture);
                return;
            }

            Respond(texture);
        }

        if (activePortrait)
        {
            service.RequestActiveCharacterPhoto(character, NativeResponse);
        }
        else
        {
            service.RequestCharacterPhoto(character, NativeResponse, useOnlyExisting, width, height, parameters);
        }

        if (!completed && !refreshStarted)
        {
            TryWaitForPhoto(manager, character, activePortrait, Respond);
        }
    }

    private static bool TryWaitForPhoto(
        GraphicsCharacterPhotoManager manager,
        RulesetCharacter character,
        bool activePortrait,
        Action<Texture> response)
    {
        if (manager == null || !PhotoServices.TryGetValue(manager, out var state) ||
            !state.Requests.TryGetValue((character, activePortrait), out var request))
        {
            return false;
        }

        request.Responses.Add(response);
        return true;
    }

    internal static PhotoRenderRequest BeginPhotoRequest(
        GraphicsCharacterPhotoManager manager,
        RulesetCharacter character,
        RenderTexture texture,
        bool activePortrait,
        ref Action<Texture> response)
    {
        var state = PhotoServices.GetValue(manager, _ => new PhotoServiceState());
        var key = (character, activePortrait);
        var request = new PhotoRenderRequest(manager, character, texture, activePortrait);

        if (state.Requests.TryGetValue(key, out var previous))
        {
            // A refresh replaces this character's render, but its bound UI still awaits a photo.
            request.Responses.AddRange(previous.Responses);
            request.NativeResponses.AddRange(previous.NativeResponses);
            previous.Responses.Clear();
            previous.NativeResponses.Clear();
        }

        if (response != null)
        {
            request.NativeResponses.Add(response);
        }

        // Keep native callers (including character snapshot saving) attached across refreshes.
        // The native active-photo guard still decides whether its original callbacks may run.
        response = _ => request.NativeResponseAllowed = true;
        state.Requests[key] = request;
        // The native factory can advance before this iterator's next coroutine tick.
        previous?.TryAbortObsoleteFactoryRequest();

        return request;
    }

    internal static int CreatePhotoGraphicsCharacterRequest(
        IGraphicsCharacterFactoryService factory,
        GraphicsCharacterDefinitions.CharacterType characterType,
        RulesetCharacter character,
        int layerIndex,
        Action<GraphicsCharacter> created,
        bool forceDestroyClothes,
        bool dontLoadWieldedItems,
        IEnumerator values)
    {
        if (!RenderRequests.TryGetValue(values, out var request))
            return factory.CreateGraphicsCharacterRequest(characterType, character, layerIndex, created,
                forceDestroyClothes, dontLoadWieldedItems);

        var id = factory.CreateGraphicsCharacterRequest(characterType, character, layerIndex, request.GraphicsReady,
            forceDestroyClothes, dontLoadWieldedItems);
        request.AttachFactory(factory, id, created);
        return id;
    }

    internal static IEnumerator ObservePhotoRequest(IEnumerator values, PhotoRenderRequest request)
    {
        RenderRequests.Add(values, request);
        return CompletePhotoRequest(values, request);
    }

    internal static bool IsPendingPhotoRequest(
        HashSet<RenderTexture> pending,
        RenderTexture texture,
        IEnumerator values)
    {
        return pending.Contains(texture) &&
               (!RenderRequests.TryGetValue(values, out var request) || request.IsCurrent());
    }

    private static IEnumerator CompletePhotoRequest(IEnumerator values, PhotoRenderRequest request)
    {
        var completed = false;

        try
        {
            // A newer request owns the transferred callbacks before native work begins.
            // Started requests retain the native abort and resource cleanup path.
            // Load accepted appearance requests while the editor prepares its
            // own mesh. Wait for this portrait's fit before capture.
            while (request.IsCurrent() && RacesContext.ShouldDelayAppearancePortrait(request.Character))
                yield return null;
            if (!request.IsCurrent()) yield break;
            while (true)
            {
                if (request.IsCurrent())
                {
                    if (!request.TryBeginCapture())
                    {
                        yield return null;
                        continue;
                    }
                }
                else if (request.OwnsCapture || request.TryAbortObsoleteFactoryRequest())
                {
                    yield break;
                }

                if (!values.MoveNext()) break;
                yield return values.Current;
            }

            completed = true;
        }
        finally
        {
            RenderRequests.Remove(values);
            try
            {
                (values as IDisposable)?.Dispose();
            }
            finally
            {
                request.EndCapture(completed);
                if (request.IsCurrent())
                {
                    PhotoServices.GetValue(request.Manager, _ => new PhotoServiceState()).Requests
                        .Remove((request.Character, request.Active));
                    if (!completed) request.TryAbortObsoleteFactoryRequest();
                    var photos = request.Active
                        ? request.Manager.activeCharacterPhotoByRulesetCharacter
                        : request.Manager.photoByRulesetCharacter;
                    var ownsPhoto = photos.TryGetValue(request.Character, out var photo) &&
                                    ReferenceEquals(photo, request.Texture);
                    var texture = completed && ownsPhoto && !request.Manager.pendingRequests.Contains(photo)
                        ? photo
                        : null;

                    // Native iterator disposal does not release an unfinished cached target.
                    // Release only this request's photo, before cancellation can request a replacement.
                    if (texture == null && ownsPhoto && request.Manager.pendingRequests.Contains(photo))
                    {
                        if (request.Active)
                        {
                            request.Manager.ReleaseActiveCharacterPhoto(request.Character);
                        }
                        else
                        {
                            request.Manager.ReleaseCharacterPhoto(request.Character);
                        }
                    }

                    request.Respond(texture);
                }
                else if (!completed)
                {
                    request.TryAbortObsoleteFactoryRequest();
                }
            }
        }
    }

    internal sealed class PhotoReleaseState(PhotoRenderRequest[] requests, RenderTexture[] activeTargets)
    {
        internal readonly PhotoRenderRequest[] Requests = requests;
        internal readonly RenderTexture[] ActiveTargets = activeTargets;
    }

    internal static PhotoReleaseState CaptureActivePhotoRelease(
        GraphicsCharacterPhotoManager manager, RulesetCharacter character)
    {
        var requests = Array.Empty<PhotoRenderRequest>();
        if (PhotoServices.TryGetValue(manager, out var state) &&
            state.Requests.TryGetValue((character, true), out var request))
        {
            requests = [request];
        }

        return new PhotoReleaseState(requests,
            manager.activeCharacterPhotoByRulesetCharacter.TryGetValue(character, out var target)
                ? [target]
                : Array.Empty<RenderTexture>());
    }

    internal static PhotoReleaseState CaptureAllPhotoRelease(GraphicsCharacterPhotoManager manager)
    {
        return new PhotoReleaseState(
            PhotoServices.TryGetValue(manager, out var state)
                ? state.Requests.Values.ToArray()
                : Array.Empty<PhotoRenderRequest>(),
            manager.activeCharacterPhotoByRulesetCharacter.Values.ToArray());
    }

    internal static void CompletePhotoRelease(GraphicsCharacterPhotoManager manager, PhotoReleaseState released)
    {
        if (ReferenceEquals(manager, null) || released == null) return;
        PhotoServices.TryGetValue(manager, out var state);

        // Native release removes the cache and regular pending marker, but leaves the
        // active marker. A pooled target can already belong to another current request.
        foreach (var target in released.ActiveTargets)
        {
            if (ReferenceEquals(target, null) || manager.pendingRequests.Contains(target) ||
                HasCachedPhotoTarget(manager, target)) continue;
            var currentOwner = false;
            if (state != null)
            {
                foreach (var request in state.Requests.Values)
                {
                    if (ReferenceEquals(request.Texture, target) &&
                        Array.IndexOf(released.Requests, request) < 0)
                    {
                        currentOwner = true;
                        break;
                    }
                }
            }

            if (!currentOwner) manager.pendingActivePhotoRequests.Remove(target);
        }

        if (state == null) return;
        var cancelled = new List<PhotoRenderRequest>(released.Requests.Length);
        foreach (var request in released.Requests)
        {
            var key = (request.Character, request.Active);
            var photos = request.Active
                ? manager.activeCharacterPhotoByRulesetCharacter
                : manager.photoByRulesetCharacter;
            if (!state.Requests.TryGetValue(key, out var current) || !ReferenceEquals(current, request) ||
                photos.TryGetValue(request.Character, out var target) && ReferenceEquals(target, request.Texture))
            {
                continue;
            }

            state.Requests.Remove(key);
            cancelled.Add(request);
        }

        // Detach the whole released batch before callbacks can reenter either photo mode.
        if (state.Requests.Count == 0 && state.NpcRevisions.Count == 0 && state.CaptureOwner == null)
            PhotoServices.Remove(manager);
        try
        {
            foreach (var request in cancelled) request.TryAbortObsoleteFactoryRequest();
        }
        finally
        {
            foreach (var request in cancelled) request.Respond(null);
        }
    }

    private static bool HasCachedPhotoTarget(GraphicsCharacterPhotoManager manager, RenderTexture target)
    {
        foreach (var cached in manager.photoByRulesetCharacter.Values)
            if (ReferenceEquals(cached, target)) return true;
        foreach (var cached in manager.activeCharacterPhotoByRulesetCharacter.Values)
            if (ReferenceEquals(cached, target)) return true;
        return false;
    }

    internal static void CancelPhotoRequest(
        GraphicsCharacterPhotoManager manager,
        RulesetCharacter character,
        bool activePortrait)
    {
        if (!PhotoServices.TryGetValue(manager, out var state) ||
            !state.Requests.TryGetValue((character, activePortrait), out var request))
        {
            return;
        }

        state.Requests.Remove((character, activePortrait));
        try
        {
            request.TryAbortObsoleteFactoryRequest();
        }
        finally
        {
            request.Respond(null);
        }
    }

    private sealed class PhotoServiceState
    {
        internal readonly Dictionary<(RulesetCharacter, bool), PhotoRenderRequest> Requests = new();
        internal readonly Dictionary<RulesetCharacterMonster, int> NpcRevisions = new();
        internal PhotoRenderRequest CaptureOwner;
    }

    private sealed class PhotoCaptureRig
    {
        private readonly GraphicsCharacterPhotoManager _manager;
        private readonly Transform _root;
        private readonly Transform _lighting;
        private readonly Cinemachine.CinemachineVirtualCamera _virtualCamera;
        private readonly Camera _camera;
        private readonly bool _rootActive;
        private readonly bool _lightingActive;
        private readonly Vector3 _lightingPosition;
        private readonly Transform _follow;
        private readonly Transform _lookAt;
        private readonly float _fieldOfView;
        private readonly Vector3 _followOffset;
        private readonly Vector2 _screenOffset;
        private readonly RenderTexture _target;
        private readonly CameraClearFlags _clearFlags;

        internal PhotoCaptureRig(GraphicsCharacterPhotoManager manager)
        {
            var mode = (int)CharacterViewport.Mode.Photo;
            _manager = manager;
            _root = manager.PortraitRoots[mode];
            _lighting = manager.PortraitLightingRoots[mode];
            _virtualCamera = manager.PortraitVirtualCameras[mode].Cameras[0];
            _camera = manager.PortraitCameras[mode];
            _rootActive = _root.gameObject.activeSelf;
            _lightingActive = _lighting.gameObject.activeSelf;
            _lightingPosition = _lighting.position;
            _follow = _virtualCamera.Follow;
            _lookAt = _virtualCamera.LookAt;
            _fieldOfView = _virtualCamera.m_Lens.FieldOfView;
            _followOffset = manager.photoTransposer.m_FollowOffset;
            _screenOffset = new Vector2(manager.photoComposer.m_ScreenX, manager.photoComposer.m_ScreenY);
            _target = _camera.targetTexture;
            _clearFlags = _camera.clearFlags;
        }

        internal void Restore()
        {
            if (!_manager) return;
            _root.gameObject.SetActive(_rootActive);
            _lighting.gameObject.SetActive(_lightingActive);
            _lighting.position = _lightingPosition;
            _virtualCamera.Follow = _follow;
            _virtualCamera.LookAt = _lookAt;
            _virtualCamera.m_Lens.FieldOfView = _fieldOfView;
            _manager.photoTransposer.m_FollowOffset = _followOffset;
            _manager.photoComposer.m_ScreenX = _screenOffset.x;
            _manager.photoComposer.m_ScreenY = _screenOffset.y;
            var temporary = _camera.targetTexture;
            _camera.targetTexture = _target;
            _camera.clearFlags = _clearFlags;
            if (temporary && temporary != _target) RenderTexture.ReleaseTemporary(temporary);
        }
    }

    internal sealed class PhotoRenderRequest(
        GraphicsCharacterPhotoManager manager,
        RulesetCharacter character,
        RenderTexture texture,
        bool active)
    {
        private GraphicsCharacterFactoryManager _factory;
        private int _factoryRequest = -1;
        private bool _factoryStopped;
        private GraphicsCharacter _graphics;
        private Action<GraphicsCharacter> _created;
        private PhotoServiceState _captureState;
        private PhotoCaptureRig _captureRig;
        private LODGroup _captureLod;
        internal readonly List<Action<Texture>> Responses = [];
        internal readonly List<Action<Texture>> NativeResponses = [];
        internal bool NativeResponseAllowed;
        internal GraphicsCharacterPhotoManager Manager { get; } = manager;
        internal RulesetCharacter Character { get; } = character;
        internal RenderTexture Texture { get; } = texture;
        internal bool Active { get; } = active;
        internal bool OwnsCapture => _captureState != null;

        internal bool TryBeginCapture()
        {
            if (OwnsCapture || !_graphics) return true;
            var state = PhotoServices.GetValue(Manager, _ => new PhotoServiceState());
            if (state.CaptureOwner != null || RacesContext.HasPendingAppearanceFit(_graphics)) return false;

            // Native capture shares the photo rig across requests and keeps it active across a yield.
            // Resource preparation can overlap, but only the current subject may enter the rig.
            _captureRig = new PhotoCaptureRig(Manager);
            _captureState = state;
            state.CaptureOwner = this;
            _captureLod = RacesContext.CompleteModelPortraitLod(_graphics);
            if (_captureLod && _captureLod.enabled && _captureLod.gameObject.activeInHierarchy) _captureLod.ForceLOD(0);
            _created(_graphics);
            return true;
        }

        internal void EndCapture(bool completed)
        {
            if (!OwnsCapture) return;
            try
            {
                if (_captureLod && _captureLod.enabled && _captureLod.gameObject.activeInHierarchy) _captureLod.ForceLOD(-1);
                if (!completed) _captureRig.Restore();
            }
            finally
            {
                _captureLod = null;
                _captureRig = null;
                _captureState.CaptureOwner = null;
                _captureState = null;
            }
        }

        internal void GraphicsReady(GraphicsCharacter graphics) => _graphics = graphics;

        internal void AttachFactory(IGraphicsCharacterFactoryService factory, int requestId, Action<GraphicsCharacter> created)
        {
            _factory = factory as GraphicsCharacterFactoryManager;
            _factoryRequest = requestId;
            _created = created;
            _factoryStopped = false;
        }

        internal bool TryAbortObsoleteFactoryRequest()
        {
            if (IsCurrent() || OwnsCapture) return false;
            if (_factoryStopped) return true;
            if (ReferenceEquals(_factory, null) || _factoryRequest < 0) return false;
            var id = _factoryRequest;
            // Only this iterator's captured native factory request is eligible. An existing
            // abort owns its callbacks already; native AbortOrDestroy is not idempotent.
            if (!_factory || _factory.pendingAbortRequests.Contains(id) ||
                _factory.pendingDestroyedCallbacks.ContainsKey(id) ||
                !_factory.pendingRequests.Contains(id) && !_factory.characterPerRequestId.ContainsKey(id))
            {
                _factoryStopped = true;
                _factoryRequest = -1;
                return true;
            }
            if (_factory.characterPerRequestId.TryGetValue(id, out var graphics) &&
                (!graphics || !ReferenceEquals(graphics.RulesetCharacter, Character)))
            {
                _factoryStopped = true;
                _factoryRequest = -1;
                return true;
            }
            // Remember the terminal result after clearing the ID so a later iterator
            // tick exits instead of waiting for the aborted native creation callback.
            _factoryStopped = true;
            _factoryRequest = -1;
            _factory.AbortOrDestroyGraphicsCharacter(id, null, null);
            return true;
        }

        internal bool IsCurrent()
        {
            return PhotoServices.TryGetValue(Manager, out var state) &&
                   state.Requests.TryGetValue((Character, Active), out var current) &&
                   ReferenceEquals(current, this);
        }

        internal void Respond(Texture photo)
        {
            // A response can rebind a surface or request another photo. Complete this batch
            // before invoking callers, and do not strand the other surfaces if one fails.
            var responses = Responses.ToArray();
            var nativeResponses = NativeResponses.ToArray();
            Responses.Clear();
            NativeResponses.Clear();

            // Our subscribers need the completed cache even when another active portrait
            // suppressed its native callback. Take their snapshots before native callers
            // can release the cached target while updating a character snapshot or binding.
            Notify(responses, photo);

            if (NativeResponseAllowed && photo)
            {
                Notify(nativeResponses, photo);
            }
        }

        private static void Notify(Action<Texture>[] responses, Texture photo)
        {
            foreach (var response in responses)
            {
                try
                {
                    response(photo);
                }
                catch (Exception exception)
                {
                    Main.Error(exception);
                }
            }
        }
    }

    private sealed class PortraitRequest(GuiCharacter character)
    {
        internal GuiCharacter Character { get; } = character;
    }

    #region Custom Portraits Helpers

    private static readonly Dictionary<string, Texture2D> CustomHeroPortraits = new();
    private static readonly Dictionary<string, Texture2D> CustomMonsterPortraits = new();

    internal static readonly string PortraitsFolder = $"{Main.ModFolder}/Portraits";
    private static readonly string PreGenFolder = $"{PortraitsFolder}/PreGen";
    private static readonly string PersonalFolder = $"{PortraitsFolder}/Personal";
    private static readonly string MonstersFolder = $"{PortraitsFolder}/Monsters";

    internal static void EnsureFolderExists()
    {
        Main.EnsureFolderExists(PortraitsFolder);
        Main.EnsureFolderExists(PreGenFolder);
        Main.EnsureFolderExists(PersonalFolder);
        Main.EnsureFolderExists(MonstersFolder);
    }

    internal static bool HasCustomPortrait(RulesetCharacter rulesetCharacter)
    {
        return (rulesetCharacter is RulesetCharacterHero &&
                CustomHeroPortraits.ContainsKey(rulesetCharacter.Name)) ||
               (rulesetCharacter is RulesetCharacterMonster rulesetCharacterMonster &&
                CustomMonsterPortraits.ContainsKey(rulesetCharacterMonster.MonsterDefinition.Name));
    }

    internal static void ChangePortrait(GuiCharacter __instance, RawImage rawImage)
    {
        if (!Main.Settings.EnableCustomPortraits || ToolsContext.FunctorRespec.IsRespecing)
        {
            return;
        }

        if (__instance.RulesetCharacterMonster != null)
        {
            if (TryGetMonsterPortrait(__instance.RulesetCharacterMonster.MonsterDefinition.Name, rawImage,
                    out var texture))
            {
                rawImage.texture = texture;
            }
        }
        else if (__instance.BuiltIn)
        {
            if (TryGetPreGenHeroPortrait(__instance.Name, rawImage, out var texture))
            {
                rawImage.texture = texture;
            }
        }
        else
        {
            if (TryGetHeroPortrait(__instance.Name, rawImage, out var texture))
            {
                rawImage.texture = texture;
            }
        }
    }

    private static bool TryGetHeroPortrait(string name, RawImage original, out Texture2D texture)
    {
        var filename = $"{PersonalFolder}/{name}.png";

        return TryGetPortrait(CustomHeroPortraits, name, filename, original, out texture);
    }

    private static bool TryGetPreGenHeroPortrait(string name, RawImage original, out Texture2D texture)
    {
        var filename = $"{PreGenFolder}/{name}.png";

        return TryGetPortrait(CustomHeroPortraits, name, filename, original, out texture);
    }

    private static bool TryGetMonsterPortrait(string name, RawImage original, out Texture2D texture)
    {
        var filename = $"{MonstersFolder}/{name}.png";

        return TryGetPortrait(CustomMonsterPortraits, name, filename, original, out texture);
    }

    // ReSharper disable once SuggestBaseTypeForParameter
    private static bool TryGetPortrait(
        Dictionary<string, Texture2D> dict, string name, string filename, RawImage original, out Texture2D texture)
    {
        if (original is not { texture: not null })
        {
            texture = null;
            return false;
        }

        if (dict.TryGetValue(name, out texture))
        {
            return true;
        }

        if (!File.Exists(filename))
        {
            return false;
        }

        var fileData = File.ReadAllBytes(filename);

        texture = new Texture2D(original.texture.width, original.texture.height, TextureFormat.ARGB32, false)
        {
            wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear
        };
        texture.LoadImage(fileData);
        dict.Add(name, texture);

        return true;
    }

    #endregion
}
