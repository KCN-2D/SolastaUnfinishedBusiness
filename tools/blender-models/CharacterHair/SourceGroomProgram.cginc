        #include "UnityCG.cginc"
        #include "UnityPBSLighting.cginc"
        #include "SourceGroom.cginc"
        #include "NativeFamilyFx.cginc"

        sampler2D _MainTex, _BumpMap, _Mask, _Aniso, _GroomColor, _GroomNormal;
        float4 _MainTex_ST, _BumpMap_ST, _Mask_ST, _texcoord_ST;
        float4 _MainTex_TexelSize;
        float4 _Color, _Spec_Color, _EmissionColor, _DisolveGlowColor;
        float _Cutoff, _Smoothness, _HP_Normal_Intensity, _Normal_Intensity;
        float _DisolveValue, _DisolveNoiseScale, _CharacterHeight, _CharacterPosY;
        float _DisolveColorWidth, _DisolveHueScale, _DisolveVertexOffset;
        float _FiberSmoothness, _FiberAnisotropy, _MacroNormalStrength;
        float _BakedColorDetail, _BakedColorMipBias, _FiberColorStrength;
        float _FiberAlphaCutoff, _CoreFineStrength, _CoreResponse, _AiryVisibility, _AiryDensity;
        float _CoreAnisotropyScale, _CoreSmoothnessScale;
        float _FineAlphaCutoff, _CoreReliefStrength, _FineReliefStrength, _CoreGroomPigmentStrength, _NativeGrooveStrength;
        float _NativeCoreCull, _CullMode, _NativePigmentMean;
        float _SupportInVertexFrame, _FlowInVertexFrame;
        sampler2D _UBGroomWardrobeProfile;
        float _UBGroomWardrobe;
        float _UBGroomWardrobeBeard;
        float _UBGroomWardrobeDrape, _UBGroomWardrobeNapeTuck, _UBGroomWardrobeNapeInset, _UBGroomWardrobeShoulderLift;
        float4x4 _UBGroomWardrobeFromWorld, _UBGroomWardrobeToWorld;
        float4x4 _UBGroomWardrobeHeadFromWorld;
        float4 _UBGroomWardrobeRange, _UBGroomWardrobeProfile_TexelSize;
        float _UBGroomWardrobeHasRadial;
        float4 _UBGroomTempleRange, _UBGroomTempleLeft, _UBGroomTempleRight;
        float _UBGroomFitStart;
        #ifdef SOURCE_GROOM_ROLE_PROOF
        float _RoleDebug, _RoleOnly;
        #endif

        struct SurfaceOutputSourceGroom
        {
            fixed3 Albedo;
            float3 Normal;
            half3 Emission;
            half Metallic;
            half Smoothness;
            half Occlusion;
            fixed Alpha;
            float3 FiberDirection;
            half FiberAnisotropy;
            half FiberVariation;
        };




        SurfaceOutputStandard SourceGroomStandard(SurfaceOutputSourceGroom s)
        {
            SurfaceOutputStandard o;
            o.Albedo=s.Albedo; o.Normal=s.Normal; o.Emission=s.Emission;
            o.Metallic=s.Metallic; o.Smoothness=s.Smoothness;
            o.Occlusion=s.Occlusion; o.Alpha=s.Alpha;
            return o;
        }

        half4 LightingSourceGroom(SurfaceOutputSourceGroom s,float3 viewDir,UnityGI gi)
        {
            // Emission is added by the generated forward surface pass. No F0,
            // ambient term or extra light may contaminate the role signal.
            #ifdef SOURCE_GROOM_ROLE_PROOF
            if(_RoleDebug>0.5)
            {
                #if defined(UNITY_PASS_FORWARDADD)
                    return half4(0,0,0,0);
                #else
                    return half4(0,0,0,1);
                #endif
            }
            #endif
            SurfaceOutputStandard surface=SourceGroomStandard(s);
            // Metallic clips and ornaments keep the native Standard response.
            if(s.Metallic>0.5)return LightingStandard(surface,viewDir,gi);


            surface.Normal=normalize(surface.Normal);
            float3 n=surface.Normal;
            float3 tangent=s.FiberDirection-n*dot(n,s.FiberDirection);
            if(dot(tangent,tangent)<1e-8)
                tangent=cross(n,abs(n.z)<0.99?float3(0,0,1):float3(0,1,0));
            float3 t=SourceGroomSafeNormal(tangent);
            float3 l=gi.light.dir;
            float3 h=Unity_SafeNormalize(l+viewDir);
            float nl=saturate(dot(n,l)),nv=max(abs(dot(n,viewDir)),1e-4);
            float nh=saturate(dot(n,h)),lh=saturate(dot(l,h));
            float perceptualRoughness=1-s.Smoothness;
            float roughness=max(perceptualRoughness*perceptualRoughness,0.002);
            // Every nonmetal hair surface represents fibers. Flow coherence
            // broadens their longitudinal distribution; it must not mix a
            // solid-surface GGX lobe back into the opaque lock underneath them.
            float fiberRoughness=lerp(perceptualRoughness,roughness,saturate(s.FiberAnisotropy));
            // Small changes in fiber tilt stagger the highlight along a lock.
            // The filtered strand signal keeps the shift stable at a distance.
            float fiberHalfAngle=dot(t,h)+0.11*s.FiberVariation*s.FiberAnisotropy;
            float fiberDistribution=SourceGroomFiberDistribution(fiberHalfAngle,fiberRoughness);
            float internalDistribution=SourceGroomFiberDistribution(
                abs(fiberHalfAngle)-0.11,min(fiberRoughness+0.23,1));
            float fiberMask=min(1,min(2*nh*nv/max(lh,1e-5),2*nh*nl/max(lh,1e-5)));
            float fiberVisibility=fiberMask/(4*max(nv*nl,1e-5));
            // Oblique rays expose less of the layered fibers.
            float fiberCoverage=smoothstep(0,0.50,min(nv,nl));
            float specularTerm=max(fiberVisibility*UNITY_PI*nl,0)*fiberCoverage;
            #if defined(_SPECULARHIGHLIGHTS_OFF)
                specularTerm=0;
            #endif
            half oneMinusReflectivity;
            half3 specular;
            half3 diffuse=DiffuseAndSpecularFromMetallic(s.Albedo,s.Metallic,specular,oneMinusReflectivity);
            // Native gloss colours remain selectable within the dielectric
            // range. Their reflected light is evaluated by this BRDF once.
            specular=lerp(specular,0.03+0.02*saturate(_Spec_Color.rgb),_CoreResponse);
            diffuse=EnergyConservationBetweenDiffuseAndSpecular(s.Albedo,specular,oneMinusReflectivity);
            UnityGI indirect=gi;indirect.light.color=0;
            // The environment's isotropic lobe covers whole cards. Let directional
            // fiber reflections carry the shine where the groom has measured flow.
            indirect.indirect.specular*=lerp(1,0.53,saturate(_CoreResponse*s.FiberAnisotropy));


            SurfaceOutputStandardSpecular environmentSurface;
            environmentSurface.Albedo=surface.Albedo;environmentSurface.Normal=surface.Normal;
            environmentSurface.Emission=surface.Emission;environmentSurface.Specular=specular;
            environmentSurface.Smoothness=surface.Smoothness;environmentSurface.Occlusion=surface.Occlusion;
            environmentSurface.Alpha=surface.Alpha;
            half4 color=LightingStandardSpecular(environmentSurface,viewDir,indirect);
            half diffuseTerm=DisneyDiffuse(nv,nl,lh,perceptualRoughness)*nl;
            // Use a broader, pigment-filtered reflection for light scattered
            // within the fibers. Absolute angle keeps the axis sign independent of UV seams.
            float internalWeight=0.24*_CoreResponse*s.FiberAnisotropy;
            half3 fiberReflection=lerp(fiberDistribution,
                internalDistribution*sqrt(saturate(s.Albedo)),internalWeight);
            color.rgb+=gi.light.color*(diffuse*diffuseTerm
                +FresnelTerm(specular,lh)*specularTerm*fiberReflection);
            return color;
        }

        void LightingSourceGroom_GI(SurfaceOutputSourceGroom s,UnityGIInput data,inout UnityGI gi)
        {
            #ifdef SOURCE_GROOM_ROLE_PROOF
            if(_RoleDebug>0.5){gi=(UnityGI)0;return;}
            #endif
            if(s.Metallic>0.5){LightingStandard_GI(SourceGroomStandard(s),data,gi);return;}
            float3 n=normalize(s.Normal);
            float3 t=SourceGroomSafeNormal(s.FiberDirection-n*dot(n,s.FiberDirection));
            float3 radialView=data.worldViewDir-t*dot(t,data.worldViewDir);
            float square=dot(radialView,radialView);
            float3 fiberNormal=square>1e-8 ? radialView*rsqrt(square) : n;
            float3 reflectionNormal=SourceGroomSafeNormal(lerp(n,fiberNormal,_CoreResponse*s.FiberAnisotropy));
            float3 f0=lerp(unity_ColorSpaceDielectricSpec.rgb,0.03+0.02*saturate(_Spec_Color.rgb),_CoreResponse);
            // Keep diffuse GI on the actual surface. Probe reflection follows
            // the same fiber axis as direct light, with one existing probe lookup.
            Unity_GlossyEnvironmentData glossy=UnityGlossyEnvironmentSetup(s.Smoothness,
                data.worldViewDir,reflectionNormal,f0);
            gi=UnityGlobalIllumination(data,s.Occlusion,n,glossy);
        }



        struct SourceGroomVertex
        {
            float4 vertex : POSITION;
            float4 tangent : TANGENT;
            float3 normal : NORMAL;
            float4 texcoord : TEXCOORD0;
            float4 texcoord1 : TEXCOORD1;
            float4 texcoord2 : TEXCOORD2;
            float4 texcoord3 : TEXCOORD3;
            float4 texcoord4 : TEXCOORD4;
            fixed4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Input
        {
            float sourceFacing : VFACE;
            float4 sourceAndGroom;
            float4 groomRoleAndSign;
            float3 worldFiberFirst;
            float3 worldFiberSecond;
            float3 worldPos;
            float3 worldNormal;
            INTERNAL_DATA
        };

        float2 WardrobeFieldUV(float side, float height)
        {
            float2 texel = _UBGroomWardrobeProfile_TexelSize.xy;
            float lateral = clamp(.5 + side / (2 * _UBGroomWardrobeRange.z), .5 * texel.x, 1 - .5 * texel.x);
            float fraction = saturate((height - _UBGroomWardrobeRange.x) /
                (_UBGroomWardrobeRange.y - _UBGroomWardrobeRange.x));
            float vertical = lerp(.5 * texel.y, 1 - .5 * texel.y, fraction);
            return float2(lateral, vertical);
        }

        float WardrobeBack(float side, float height)
        {
            return tex2Dlod(_UBGroomWardrobeProfile, float4(WardrobeFieldUV(side, height), 0, 0)).r;
        }

        float RearCollarCover(float side)
        {
            float depth = max(WardrobeBack(side, .105), WardrobeBack(0, .105));
            return (1 - _UBGroomWardrobeRange.w) * smoothstep(.045, .075, depth);
        }

        float2 GroomClearanceBlend(float value, float start, float width)
        {
            float t = saturate((value - start) / width);
            return float2(t * t * (3 - 2 * t), 6 * t * (1 - t) / width);
        }

        void FitGarmentProjection(float3 position, float drop, float3 dropSlope, bool radial, inout float3 offset,
            inout float3 columnX, inout float3 columnY, inout float3 columnZ)
        {
            float3 fitted = position + offset;
            if (drop <= .014 ||
                fitted.y <= _UBGroomWardrobeRange.x || fitted.y >= _UBGroomWardrobeRange.y) return;


            float distance = radial ? length(fitted.xz) : fitted.z;
            if (distance <= .014 || (!radial && abs(fitted.x) >= _UBGroomWardrobeRange.z)) return;
            const float turn = 6.28318530718;
            float2 texel = _UBGroomWardrobeProfile_TexelSize.xy;
            float2 uv = WardrobeFieldUV(fitted.x, fitted.y);
            float3 direction = radial ? float3(fitted.x, 0, fitted.z) / distance : float3(0, 0, 1);
            float3 tangent = radial ? float3(-direction.z, 0, direction.x) : float3(1, 0, 0);
            if (radial) uv.x = frac(atan2(fitted.z, fitted.x) / turn + .5 * texel.x);
            float4 contour = tex2Dlod(_UBGroomWardrobeProfile, float4(uv, 0, 0));
            float depth = radial ? contour.b : contour.g;
            float gap = depth + .0045 - distance;
            if (depth < .025 || gap <= 0) return;

            float2 hanging = GroomClearanceBlend(drop, .014, .034);
            float2 bottom = GroomClearanceBlend(fitted.y, _UBGroomWardrobeRange.x, .027);
            float2 top = GroomClearanceBlend(_UBGroomWardrobeRange.y - fitted.y, 0, .022);
            float height = bottom.x * top.x;
            float weight = hanging.x * height;
            // Follow the nearby garment surface without pulling a whole lock to the outside of a plate.
            float2 rear = GroomClearanceBlend(-direction.z, .20, .45);
            const float outerLimit = .019;
            const float rearLimit = .009;
            float maximum = lerp(outerLimit, rearLimit, rear.x);
            const float contactBand = .006;
            float contact = saturate(gap / contactBand);
            float movement = min(gap, maximum) * contact * (2 - contact);
            offset += direction * (weight * movement);

            float3 heightSlope = (bottom.y * top.x - bottom.x * top.y) *
                float3(columnX.y, columnY.y, columnZ.y);
            float3 weightSlope = hanging.y * height * dropSlope + hanging.x * heightSlope;
            float3 adjustment = movement * weightSlope;
            float3 tangentSlope = float3(dot(tangent, columnX), dot(tangent, columnY), dot(tangent, columnZ));
            if (gap < maximum)
            {
                float4 nextColumn = tex2Dlod(_UBGroomWardrobeProfile, float4(uv + float2(texel.x, 0), 0, 0));
                float4 nextRow = tex2Dlod(_UBGroomWardrobeProfile, float4(uv + float2(0, texel.y), 0, 0));
                float width = (radial ? turn * distance : 2 * _UBGroomWardrobeRange.z) * texel.x;
                float rowHeight = (_UBGroomWardrobeRange.y - _UBGroomWardrobeRange.x) /
                    max(_UBGroomWardrobeProfile_TexelSize.w - 1, 1);
                float acrossSlope = ((radial ? nextColumn.b : nextColumn.g) - depth) / width;
                float heightDifference = ((radial ? nextRow.b : nextRow.g) - depth) / rowHeight;
                float3 contourSlope = tangent * acrossSlope + float3(0, heightDifference, 0) - direction;
                float contactSlope = contact * (4 - 3 * contact);
                adjustment += weight * contactSlope * float3(dot(contourSlope, columnX), dot(contourSlope, columnY),
                    dot(contourSlope, columnZ));
            }
            else if (radial)
                adjustment += weight * (outerLimit - rearLimit) * rear.y * (tangent.z / distance) * tangentSlope;
            float turnAmount = radial ? weight * movement / distance : 0;
            columnX += direction * adjustment.x + tangent * (turnAmount * tangentSlope.x);
            columnY += direction * adjustment.y + tangent * (turnAmount * tangentSlope.y);
            columnZ += direction * adjustment.z + tangent * (turnAmount * tangentSlope.z);
        }

        void FitGarmentContact(float3 position, float drop, float3 dropSlope, bool beard, inout float3 offset,
            inout float3 columnX, inout float3 columnY, inout float3 columnZ)
        {
            if (beard || _UBGroomWardrobeHasRadial <= .5)
            {
                FitGarmentProjection(position, drop, dropSlope, false, offset, columnX, columnY, columnZ);
                return;
            }

            // Follow the front of the chest for the front locks and the local shoulder contour at the sides and back.
            float2 front = GroomClearanceBlend(position.z + offset.z, .014, .022);
            if (front.x == 0 || front.x == 1)
            {
                FitGarmentProjection(position, drop, dropSlope, front.x == 0, offset, columnX, columnY, columnZ);
                return;
            }

            // The derivatives include the blend so a single lock keeps its shading across the transition.
            float3 transition = front.y * float3(columnX.z, columnY.z, columnZ.z);
            float3 frontOffset = offset;
            float3 frontX = columnX, frontY = columnY, frontZ = columnZ;
            FitGarmentProjection(position, drop, dropSlope, false, frontOffset, frontX, frontY, frontZ);
            FitGarmentProjection(position, drop, dropSlope, true, offset, columnX, columnY, columnZ);
            float3 offsetStep = frontOffset - offset;
            offset = lerp(offset, frontOffset, front.x);
            columnX = lerp(columnX, frontX, front.x) + transition.x * offsetStep;
            columnY = lerp(columnY, frontY, front.x) + transition.y * offsetStep;
            columnZ = lerp(columnZ, frontZ, front.x) + transition.z * offsetStep;
        }

        void FitHangingGroom(inout SourceGroomVertex groom, float3 position, float headY, bool beard)
        {
            // Keep the hairline and beard attachment fixed. Scale the free length and ease
            // the ends toward the garment opening in chest space.
            float3 headHeight = mul(_UBGroomWardrobeHeadFromWorld[1].xyz, (float3x3)_UBGroomWardrobeToWorld);
            float metres = rsqrt(max(dot(headHeight, headHeight), 1e-6));
            float drop = metres * (_UBGroomFitStart - headY);
            if (drop <= 0) return;

            const float start = .018;
            const float rise = .062;
            const float core = .047;
            float2 rear = GroomClearanceBlend(-position.z, .015, .055);
            float rearLength = .155 + .035 * saturate(_UBGroomWardrobeDrape) +
                .025 * saturate(_UBGroomWardrobeShoulderLift);
            float lengthScale = beard ? .10 : .045 + rearLength * rear.x;
            float reach = (beard ? .154 : .168) - start;
            float fraction = saturate((drop - start) / reach);
            float coverage = fraction * fraction * (3 - 2 * fraction);
            float coverageSlope = 6 * fraction * (1 - fraction) / reach;
            float inverseRadius = rsqrt(dot(position.xz, position.xz) + core * core);
            float retreat = beard ? .002 : .006 + .011 * rear.x;
            float inset = retreat * coverage * inverseRadius;
            float lengthCurve = drop < rise ? .5 * drop * drop / rise : drop - .5 * rise;
            float lift = lengthScale * lengthCurve;
            float3 across = float3(.76 * position.x, 0, position.z);
            float3 offset = float3(-across.x * inset, lift, -across.z * inset);

            // Transform the shading frame with the same local changes in length and width.
            float3 dropSlope = -metres * headHeight;
            float3 insetSlope = retreat * inverseRadius *
                (coverageSlope * dropSlope - coverage * inverseRadius * inverseRadius * float3(position.x, 0, position.z));
            float3 liftSlope = lengthScale * min(1, drop / rise) * dropSlope;
            if (!beard)
            {
                insetSlope.z -= .011 * rear.y * coverage * inverseRadius;
                liftSlope.z -= rearLength * rear.y * lengthCurve;
            }
            float3 columnX = float3(1 - .76 * inset, liftSlope.x, 0) - across * insetSlope.x;
            float3 columnY = float3(0, 1 + liftSlope.y, 0) - across * insetSlope.y;
            float3 columnZ = float3(0, liftSlope.z, 1 - inset) - across * insetSlope.z;
            FitGarmentContact(position, drop, dropSlope, beard, offset, columnX, columnY, columnZ);
            groom.vertex.xyz += mul((float3x3)unity_WorldToObject,
                mul((float3x3)_UBGroomWardrobeToWorld, offset));
            float3 normal = mul(UnityObjectToWorldNormal(groom.normal), (float3x3)_UBGroomWardrobeToWorld);
            float3 tangent = mul((float3x3)_UBGroomWardrobeFromWorld, UnityObjectToWorldDir(groom.tangent.xyz));
            normal = normal.x * cross(columnY, columnZ) + normal.y * cross(columnZ, columnX) +
                normal.z * cross(columnX, columnY);
            tangent = tangent.x * columnX + tangent.y * columnY + tangent.z * columnZ;
            normal = mul(normal, (float3x3)_UBGroomWardrobeFromWorld);
            tangent = mul((float3x3)_UBGroomWardrobeToWorld, tangent);
            groom.normal = SourceGroomSafeNormal(mul(normal, (float3x3)unity_ObjectToWorld));
            groom.tangent.xyz = SourceGroomSafeNormal(mul((float3x3)unity_WorldToObject, tangent));
        }

        void FitTempleRoot(inout SourceGroomVertex groom, float3 head)
        {
            float side = head.x < 0 ? -1 : 1;
            float4 surface = side < 0 ? _UBGroomTempleLeft : _UBGroomTempleRight;
            if (surface.x <= 0 || abs(head.x) < 1.6) return;
            float4 range = _UBGroomTempleRange;
            float cover = smoothstep(range.x - .18, range.x + .19, head.y) *
                (1 - smoothstep(range.y + .12, range.y + .48, head.y)) *
                smoothstep(range.z - .33, range.z + .02, head.z) *
                (1 - smoothstep(range.w - .09, range.w + .19, head.z));
            if (cover <= 0) return;

            float y = saturate((head.y - range.x) / (range.y - range.x));
            float z = saturate((head.z - range.z) / (range.w - range.z));
            float skin = lerp(lerp(surface.x, surface.y, z), lerp(surface.z, surface.w, z), y);
            float gap = side * head.x - skin;
            // Shape the attachment in the live head frame, including free cloth vertices near the root.
            float lift = clamp(.074 - gap, 0, .19) * smoothstep(-.29, -.13, gap);
            float seat = clamp(gap - .24, 0, .18) * (1 - smoothstep(.59, .81, gap));
            float3 axis = _UBGroomWardrobeHeadFromWorld[0].xyz;
            float3 delta = axis * (side * cover * (lift - seat) / max(dot(axis, axis), 1e-6));
            groom.vertex.xyz += mul((float3x3)unity_WorldToObject, delta);
        }

        void FitEquipment(inout SourceGroomVertex groom)
        {
            bool fitTemple = _UBGroomTempleLeft.x > 0 || _UBGroomTempleRight.x > 0;
            bool fitWardrobe = _UBGroomWardrobe != 0 && _UBGroomFitStart < 0;
            if (!fitTemple && !fitWardrobe) return;
            float4 world = mul(unity_ObjectToWorld, groom.vertex);
            float3 head = mul(_UBGroomWardrobeHeadFromWorld, world).xyz;
            if (fitTemple) FitTempleRoot(groom, head);
            if (!fitWardrobe) return;
            float3 position = mul(_UBGroomWardrobeFromWorld, world).xyz;
            FitHangingGroom(groom, position, head.y, _UBGroomWardrobeBeard > .5);
        }

        float3 SourceGroomBackFaceNormal(float3 normal, float3 support, float3 view, float facing)
        {
            // A loose card can show either side while it bends over the equipment.
            if (facing < 0 && dot(support, view) < -.20) return -normal;
            return normal;
        }

        void HideTuckedEnds(float3 worldPosition)
        {
            if (_UBGroomWardrobe == 0 || _UBGroomWardrobeBeard > .5) return;
            float4 world = float4(worldPosition, 1);
            float3 position = mul(_UBGroomWardrobeFromWorld, world).xyz;
            if (position.y >= (_UBGroomWardrobeNapeTuck > 0 ? _UBGroomWardrobeRange.y : .13)) return;
            float3 head = mul(_UBGroomWardrobeHeadFromWorld, world).xyz;
            float inset = saturate(_UBGroomWardrobeNapeInset);
            float tuckDepth = lerp(-5.25, -4.88, inset);
            if (_UBGroomWardrobeNapeTuck > 0 && position.z < -.020 && head.z < tuckDepth)
            {
                // Tuck the rear tips inside the rim while keeping the hair above the rim visible.
                float collar = smoothstep(.023, .052, WardrobeBack(position.x, .145));
                float back = WardrobeBack(position.x, position.y);
                float overlap = back + position.z + .030 * inset * collar;
                float coverage = collar * smoothstep(.022, .065, back) *
                    smoothstep(-.027, .004, overlap) * (1 - smoothstep(-6.8, tuckDepth, head.z));
                clip(.45 - _UBGroomWardrobeNapeTuck * coverage);
            }
            if (position.y >= .13) return;
            if (position.z < -.035 && head.z < -5.15)
            {
                float penetration = WardrobeBack(position.x, position.y) + position.z;
                float shortNape = RearCollarCover(position.x) *
                    (1 - smoothstep(.028, .080, position.y)) * (1 - smoothstep(-6.5, -5.15, head.z)) *
                    smoothstep(.009, .029, penetration);
                clip(.43 - shortNape);
            }
        }

        void vert(inout SourceGroomVertex v, out Input o)
        {
            UNITY_INITIALIZE_OUTPUT(Input, o);
            #if defined(UB_NATIVE_SURFACE) && defined(SHADER_API_D3D11)
            UBApplySurface(v.texcoord3.x, v.vertex, v.normal, v.tangent);
            #endif
            FitEquipment(v);
            float worldY = mul(unity_ObjectToWorld, v.vertex).y;
            float dissolve = SGNativeDissolveMask(worldY, _DisolveValue, _CharacterHeight, _CharacterPosY);
            v.vertex.xyz += v.normal * (_DisolveVertexOffset * dissolve);
            o.sourceAndGroom.xy = v.texcoord.xy * _texcoord_ST.xy + _texcoord_ST.zw;
            o.sourceAndGroom.zw = v.texcoord2.xy;
            o.groomRoleAndSign.xy = v.texcoord2.zw;
            o.groomRoleAndSign.zw = _FlowInVertexFrame>1.5 ? SourceGroomUnpackSignedPair(v.texcoord.z) : v.texcoord.zw;
            float3 frameN=SourceGroomSafeNormal(v.normal);
            float3 frameT=SourceGroomSafeNormal(v.tangent.xyz-frameN*dot(frameN,v.tangent.xyz));
            float3 frameB=cross(frameN,frameT)*v.tangent.w;
            float2 vertexFlow=_FlowInVertexFrame>1.5 ? SourceGroomUnpackSignedPair(v.texcoord.w) : v.texcoord4.xy;
            float3 flow=UnityObjectToWorldDir(frameT*vertexFlow.x+frameB*vertexFlow.y);
            o.worldFiberFirst=float3(flow.x*flow.x,flow.x*flow.y,flow.x*flow.z);
            o.worldFiberSecond=float3(flow.y*flow.y,flow.y*flow.z,flow.z*flow.z);
        }





        void surf(Input i, inout SurfaceOutputSourceGroom o)
        {
            float2 cardUV=i.sourceAndGroom.zw;
            float2 cardDx=ddx(cardUV),cardDy=ddy(cardUV);
            float3 dPdx=ddx(i.worldPos),dPdy=ddy(i.worldPos);
            float2 sourceSampleUV=i.sourceAndGroom.xy*_MainTex_ST.xy+_MainTex_ST.zw;
            float2 sourceDx=ddx(sourceSampleUV),sourceDy=ddy(sourceSampleUV);
            float2 normalUV=i.sourceAndGroom.xy*_BumpMap_ST.xy+_BumpMap_ST.zw;
            float2 nativeDx=ddx(normalUV),nativeDy=ddy(normalUV);
            float2 maskUV=i.sourceAndGroom.xy*_Mask_ST.xy+_Mask_ST.zw;
            float2 maskDx=ddx(maskUV),maskDy=ddy(maskUV);
            HideTuckedEnds(i.worldPos);
            float role=i.groomRoleAndSign.x;
            bool sourceRoot=role>=96.5;
            float4 source=0;
            float mask=0;
            if(role<64.5 || sourceRoot)
            {
                source=tex2Dgrad(_MainTex,sourceSampleUV,sourceDx,sourceDy);
                mask=tex2Dgrad(_Mask,maskUV,maskDx,maskDy).r;
            }
            o.Emission=SGNativeEmission(mul(unity_WorldToObject,float4(i.worldPos,1)).xyz,i.worldPos.y,_DisolveValue,
                _CharacterHeight,_CharacterPosY,_DisolveNoiseScale,_EmissionColor.rgb,
                _DisolveGlowColor.rgb,_DisolveHueScale,_DisolveColorWidth);
            if(role>=64.5 && mask<=0.5)
            {
                bool undercoat=role>=80.5;
                float3 strand=SourceGroomStrandSample(cardUV,role,cardDx,cardDy);
                if(sourceRoot)SourceGroomClip(source.a,_Cutoff);
                if(!undercoat)
                {
                    clip(_AiryVisibility-0.5);
                    clip(_AiryDensity-(abs(i.groomRoleAndSign.y)-1));
                    clip(strand.y-0.24);
                }
                float3 renderN=normalize(WorldNormalVector(i,float3(0,0,1)));
                float3 renderT=normalize(WorldNormalVector(i,float3(1,0,0)));
                float3 renderB=normalize(WorldNormalVector(i,float3(0,1,0)));
                float coherence;
                o.FiberDirection=SourceGroomInterpolatedAxis(i.worldFiberFirst,i.worldFiberSecond,
                    renderN,renderT,renderB,renderB,coherence);
                float pigment=_NativePigmentMean>0 ? clamp(0.12+0.82*_NativePigmentMean,0.29,0.66) : 0.45;
                float root=smoothstep(0,0.59,cardUV.y);
                o.Albedo=_Color.rgb*pigment*lerp(undercoat ? 0.65 : 0.76,1,root)*(1+0.41*strand.x);
                o.Normal=SourceGroomSafeNormal(float3((undercoat ? 0.12 : 0.26)*strand.z,0.045*strand.x,1));
                if(sourceRoot)
                {
                    float3 native=SourceGroomUnpack(tex2Dgrad(_BumpMap,normalUV,nativeDx,nativeDy));
                    native.y*=i.groomRoleAndSign.y<0 ? -1 : 1;
                    float localValue=dot(source.rgb,float3(0.2126,0.7152,0.0722));
                    o.Albedo=_Color.rgb*lerp(pigment,clamp(localValue,0.20,0.67),0.24)*(0.94+0.52*strand.x);
                    o.Normal=SourceGroomWhiteout(SourceGroomNativeIntensity(native,0.34),o.Normal);
                }
                o.Normal=SourceGroomBackFaceNormal(o.Normal,renderN,normalize(_WorldSpaceCameraPos.xyz-i.worldPos),i.sourceFacing);
                o.Metallic=0;
                o.Smoothness=(sourceRoot ? lerp(0.28,0.34,root) : lerp(0.31,0.40,root))+0.07*strand.x;
                o.Occlusion=lerp(0.75,1,root);
                o.Alpha=1;
                o.FiberAnisotropy=coherence*_FiberAnisotropy*(undercoat ? 0.62 : 1);
                o.FiberVariation=0.25*strand.x;
                #ifdef SOURCE_GROOM_ROLE_PROOF
                o.Emission+=0.1*_RoleDebug;
                #endif
                return;
            }
            if(sourceRoot)role=0; // The native metallic surface keeps its original material.
            // Gradients are evaluated before clip and outside the role branch. The
            // branch therefore never asks a divergent quad for derivatives.
            float2 dUVdx=cardDx,dUVdy=cardDy;
            // Optical classification only. Source role IDs, alpha/clip,
            // geometry, native core culling and fine17..48 stay unchanged.

            if(_NativeCoreCull>0.5 && role<0.5)
            {
                // Unity CullMode:0 Off,1 Front,2 Back. Do not alter the source
                // material value or apply it to newly owned fine surfaces.
                if(_CullMode>0.5 && _CullMode<1.5)clip(-i.sourceFacing);
                else if(_CullMode>=1.5)clip(i.sourceFacing);
            }
            // Roles: 0=source, 1..16=legacy tufts, 17..48=individual fibers,
            // 49..64=layered cards using the atlas's full strand alpha/normal.
            // Local XY remain independent, physically scaled coordinates.
            bool airy=role>=16.5 && role<48.5;
            bool edgeFiber=airy && role>=32.5;
            bool atlasCard=role>=48.5;
            // Only new roles carry hierarchy rank in abs(W)-1; its sign is retained.
            if(airy || atlasCard){clip(_AiryVisibility-.5);clip(_AiryDensity-(abs(i.groomRoleAndSign.y)-1));}
            float tile=fmod(max(0,floor(role)-1),16);
            float2 origin=float2(fmod(tile,4),floor(tile/4))*0.25;
            float2 groomSampleScale=float2(0.92,0.95)*0.25;
            // Differentiate the continuous coordinates before tile-local Repeat.
            float2 groomCoordinates=atlasCard?saturate(i.sourceAndGroom.zw):frac(i.sourceAndGroom.zw);
            float2 groomSampleUV=origin+float2(0.04,0.025)*0.25+groomCoordinates*groomSampleScale;
            float3 renderN=normalize(WorldNormalVector(i,float3(0,0,1)));
            float3 renderT=normalize(WorldNormalVector(i,float3(1,0,0)));
            float3 renderB=normalize(WorldNormalVector(i,float3(0,1,0)));
            float groomDet=dUVdx.x*dUVdy.y-dUVdx.y*dUVdy.x;
            bool sourceCore=role<0.5;
            bool authoredFlow=_FlowInVertexFrame>0.5;
            // Older opaque meshes carry native atlas coordinates here. Those
            // islands already contain their own strand color and direction.
            bool fineCoordinates=!sourceCore || (authoredFlow && _CoreFineStrength>0 && abs(groomDet)>1e-20);
            float fineWeight=sourceCore ? _CoreFineStrength : 1;
            float strandVariation=0;
            float strandOcclusion=1;
            float4 groom = float4(1,1,1,1);
            float3 fine = float3(0,0,1);
            if (fineCoordinates && mask <= 0.5)
            {
                groom = tex2Dgrad(_GroomColor, groomSampleUV, dUVdx*groomSampleScale, dUVdy*groomSampleScale);
                // The opaque support represents strand bundles. Its normal
                // bands stay resolvable at portrait size; separate transparent
                // fibers retain the atlas's individual-strand coordinates.
                float normalFrequency=sourceCore ? .45 : 1;
                float2 normalScale=normalFrequency;
                float2 normalCoordinates=atlasCard?groomCoordinates:frac(i.sourceAndGroom.zw*normalScale);
                float2 normalUV=origin+float2(0.04,0.025)*0.25+normalCoordinates*groomSampleScale;
                float2 normalDx=dUVdx*normalScale,normalDy=dUVdy*normalScale;
                fine = SourceGroomUnpack(tex2Dgrad(_GroomNormal, normalUV, normalDx*groomSampleScale, normalDy*groomSampleScale));
                fine = lerp(float3(0,0,1),SourceGroomFineInRender(fine,dPdx,dPdy,normalDx,normalDy,renderN,renderT,renderB),fineWeight);
                float reliefStrength=(airy || atlasCard) ? _FineReliefStrength : (sourceCore ? _CoreReliefStrength : 1);
                if(reliefStrength<1 && !airy)fine=SourceGroomNativeIntensity(fine,reliefStrength);
                if(airy)
                {
                    // One resolvable width cross-section; no microscopic cycle
                    // or optical-model selection is shipped with fine32.
                    float visibleHalfWidth=sqrt(max(1-_FineAlphaCutoff,0.001));
                    float transverse=clamp((2*i.sourceAndGroom.zw.x-1)/visibleHalfWidth,-1,1)*_FineReliefStrength;
                    float3 crossSection=float3(transverse,0,sqrt(saturate(1-transverse*transverse)));
                    fine=SourceGroomFineWidthInRender(crossSection,dPdx,dPdy,dUVdx,dUVdy,renderN,renderT,renderB);
                }


            }
            SourceGroomClip(source.a, _Cutoff);
            if(role >= 0.5 && !airy && !atlasCard && mask <= 0.5 && _FiberAlphaCutoff > 0)
            {
                clip(groom.a - _FiberAlphaCutoff);
            }
            // Atlas alpha represents fractional strand coverage. Use its
            // midpoint at each mip so thin ends retain their authored width.
            if(atlasCard && mask<=0.5)clip(groom.a-0.5);
            // New fine32 sheets own measured alpha; native core and legacy scalp
            // coverage retain their original alpha rule and separate cutoff.
            if(airy && mask<=0.5)
            {
                float fineCoverage=edgeFiber ? saturate(4*i.sourceAndGroom.zw.x*(1-i.sourceAndGroom.zw.x)) : groom.a;
                if(!edgeFiber)
                {
                    float endCoverage=smoothstep(0,0.08,i.sourceAndGroom.zw.y)*smoothstep(0,0.08,1-i.sourceAndGroom.zw.y);
                    fineCoverage=saturate(4*i.sourceAndGroom.zw.x*(1-i.sourceAndGroom.zw.x))*endCoverage;
                }
                clip(fineCoverage-_FineAlphaCutoff);
            }
            float proofRole=mask>0.5 ? 4 : (role<0.5 ? 0 : (edgeFiber ? 3 : (airy ? 2 : 1)));
            #ifdef SOURCE_GROOM_ROLE_PROOF
            if(_RoleOnly>=0)clip(0.25-abs(proofRole-_RoleOnly));
            #endif
            float3 macro = SourceGroomUnpack(tex2Dgrad(_BumpMap,normalUV,nativeDx,nativeDy));
            macro.y *= i.groomRoleAndSign.y < 0 ? -1 : 1;
            // Native locks describe broad volume; their deep grooves must not
            // amplify the independent fine-fiber relief. Ornaments keep native N.
            float3 shadingMacro = (airy || atlasCard) && mask<=0.5 ? float3(0,0,1) : (mask <= 0.5 ? SourceGroomNativeIntensity(macro, lerp(_MacroNormalStrength,_MacroNormalStrength*0.5,_CoreResponse)) : macro);
            if(!airy && !atlasCard && mask<=0.5 && _CoreResponse>0)
            {
                // Retain the source's strand grooves separately from its broad
                // sculpted volumes. Scaling the complete native normal down
                // erased those grooves as well, especially on sparse grooms.
                float3 broad=SourceGroomUnpack(tex2Dgrad(_BumpMap,normalUV,nativeDx*4,nativeDy*4));
                float grooveStrength=_CoreResponse*_NativeGrooveStrength*(sourceCore ? lerp(1,.48,_CoreResponse) : 1);
                float3 grooves=SourceGroomSafeNormal(float3((macro.xy-broad.xy)*grooveStrength,1));
                shadingMacro=SourceGroomWhiteout(SourceGroomNativeIntensity(broad,
                    lerp(_MacroNormalStrength,_MacroNormalStrength*0.5,_CoreResponse)),grooves);
            }
            float3 combined = fineCoordinates && mask <= 0.5 ? SourceGroomWhiteout(shadingMacro,fine) : shadingMacro;
            float3 normal = SourceGroomNativeIntensity(combined, _HP_Normal_Intensity);
            // Support normals use the standard vertex interpolator. The inverse
            // carry restores the original frame for metallic source pixels.
            // Older catalogs retain their original tangent-space carry layout.
            bool applyCarry=_SupportInVertexFrame>0.5 ? mask>0.5 : mask<=0.5;
            if(applyCarry && dot(i.groomRoleAndSign.zw,i.groomRoleAndSign.zw)>1e-12)
            {
                float2 xy=i.groomRoleAndSign.zw;
                float3 support=float3(xy,sqrt(saturate(1-dot(xy,xy))));
                float3 axis=float3(-support.y,support.x,0);
                normal=normalize(normal+cross(axis,normal)+cross(axis,cross(axis,normal))/max(1+support.z,1e-4));
            }
            // The modern lookup follows the smooth support. Sculpted normal
            // detail belongs to the fiber BRDF, rather than a second albedo lobe.
            float3 nativeNormal = SourceGroomNativeIntensity(macro, _HP_Normal_Intensity);
            float3 view = normalize(_WorldSpaceCameraPos.xyz - i.worldPos);
            float3 lookupNormal=lerp(nativeNormal,float3(0,0,1),_CoreResponse);
            float3 specNormal = normalize(WorldNormalVector(i, lerp(float3(0,0,1), lookupNormal, _Normal_Intensity)));
            float3 lookup = tex2D(_Aniso, reflect(-view, specNormal).xy).rgb;
            float nativeNv=saturate(dot(normalize(WorldNormalVector(i,lookupNormal)),view));
            float nativeFresnel=0.033736+0.966264*pow(1-nativeNv,5);
            float3 nativeLookupPigment=lookup*_Spec_Color.rgb*(1-nativeFresnel);
            float3 pigment=source.rgb;
            if(mask<=0.5)
            {
                // Native diffuse atlases contain sculpted highlight/shadow pairs.
                // Reduce that baked relief at the sampler's actual mip level;
                // its lower-frequency pigment and the native dye still own hue.
                float filterScale=exp2(_BakedColorMipBias+1.5*_CoreResponse);
                bool separateNativePigment=sourceCore && !authoredFlow && _CoreResponse>0;
                if(separateNativePigment)
                {
                    float2 dimensions=_MainTex_TexelSize.zw;
                    float footprint=max(length(sourceDx*dimensions),length(sourceDy*dimensions));
                    filterScale=max(filterScale,3/max(footprint,1e-4));
                }
                float3 filtered=tex2Dgrad(_MainTex,sourceSampleUV,
                    sourceDx*filterScale,sourceDy*filterScale).rgb;
                float3 luminanceWeights=float3(0.2126,0.7152,0.0722);
                float luminance=dot(pigment,luminanceWeights);
                float filteredLuminance=dot(filtered,luminanceWeights);
                float localLuminance=filteredLuminance;
                // De-light the broad painted volumes while retaining the
                // native strand contrast above that local spatial frequency.
                // The two samples use the actual projected mip footprint.
                if(_NativePigmentMean>0)filteredLuminance=_NativePigmentMean;
                float pigmentDetail=_BakedColorDetail*(sourceCore ? lerp(1,.47,_CoreResponse) : 1);
                float legacyLuminance=lerp(filteredLuminance,luminance,pigmentDetail);
                float nativeStrandRatio=clamp(luminance/max(localLuminance,1e-4),0.25,4);
                strandOcclusion=1-0.22*_CoreResponse*saturate(1-nativeStrandRatio);
                float strandLuminance=filteredLuminance*lerp(1,nativeStrandRatio,pigmentDetail);
                float modernWeight=_NativePigmentMean>0 ? _CoreResponse : 0;
                float reflectedPigment=lerp(legacyLuminance,strandLuminance,modernWeight);
                if(separateNativePigment)
                {
                    // Dense native atlases carry painted shadows across several
                    // strands. Keep pigment at the broad scale and the narrow
                    // residual while attenuating the intermediate bands.
                    float4 broad=tex2Dgrad(_MainTex,sourceSampleUV,
                        sourceDx*(5*filterScale),sourceDy*(5*filterScale));
                    float broadPigment=lerp(dot(broad.rgb,luminanceWeights),filteredLuminance,modernWeight);
                    float finePigment=clamp((luminance-localLuminance)/max(localLuminance,0.04),-0.4,0.4);
                    // Fade where the broad sample leaves a cutout island.
                    float coverage=smoothstep(_Cutoff,_Cutoff+0.2,broad.a);
                    reflectedPigment=lerp(reflectedPigment,broadPigment*(1+0.9*finePigment),_CoreResponse*coverage);
                }
                float gain=reflectedPigment/max(luminance,1e-4);

                // Filter brightness only: adjacent coloured atlas regions must
                // not change this strand's native pigment chromaticity.
                gain=min(gain,1/max(max(pigment.r,max(pigment.g,pigment.b)),1e-4));
                pigment*=gain*_Color.rgb;
                if(fineCoordinates)
                {
                    float variation=SourceGroomStrandSample(groomCoordinates,tile,dUVdx,dUVdy).x;
                    strandVariation=variation;
                    strandOcclusion*=1-0.19*_CoreResponse*fineWeight*saturate(-strandVariation);
                    float3 groomPigment=sourceCore
                        ? lerp(1,groom.rgb,_CoreGroomPigmentStrength*fineWeight)
                        : groom.rgb;
                    pigment*=groomPigment*(1+_FiberColorStrength*fineWeight*variation);
                }
            }
            // The legacy fake reflection is already represented by the modern
            // fiber BRDF. Adding it to pigment would wash out dark dyes and
            // turn pale hair into opaque sculpted highlights.
            o.Albedo = pigment+(mask<=0.5 ? nativeLookupPigment*(1-_CoreResponse) : 0);
            o.Normal = mask<=0.5 ? SourceGroomBackFaceNormal(normal,renderN,view,i.sourceFacing) : normal;


            o.Metallic = mask;
            // The same source-flow field changes the microscopic luster in both
            // forward passes. It is filtered before minification and never
            // changes native pigment alpha, geometry, native dye or metal masks.
            float lusterScale=sourceCore ? _CoreSmoothnessScale : 1;
            float strandLuster=saturate(_FiberSmoothness*lusterScale+0.12*strandVariation
                +(sourceCore ? 0 : 0.035*(groom.a-0.5)));
            o.Smoothness = mask <= 0.5 ? lerp(_FiberSmoothness,strandLuster,_CoreResponse) : _Smoothness;
            o.Occlusion = strandOcclusion;
            o.Alpha = 1;
            float2 flowDx=sourceCore && !authoredFlow ? sourceDx : dUVdx;
            float2 flowDy=sourceCore && !authoredFlow ? sourceDy : dUVdy;
            float det=flowDx.x*flowDy.y-flowDx.y*flowDy.x;
            float3 alongV=(-dPdx*flowDy.x+dPdy*flowDx.x)*(det<0?-1:1);
            alongV-=renderN*dot(renderN,alongV);
            o.FiberDirection=abs(det)>1e-20&&dot(alongV,alongV)>1e-20
                ? SourceGroomSafeNormal(alongV) : renderB;
            float axisCoherence=1;
            if(authoredFlow)
                o.FiberDirection=SourceGroomInterpolatedAxis(i.worldFiberFirst,i.worldFiberSecond,
                    renderN,renderT,renderB,o.FiberDirection,axisCoherence);
            // The measured groom coordinates supply the fiber direction on both
            // the opaque support and the individual sheets.
            o.FiberAnisotropy=axisCoherence*_FiberAnisotropy*(sourceCore ? _CoreAnisotropyScale : 1);
            o.FiberVariation=strandVariation*_CoreResponse;

            #ifdef SOURCE_GROOM_ROLE_PROOF
            if(_RoleDebug>0.5)
            {
                float3 color=proofRole<0.5 ? float3(0,0,1) : (proofRole<1.5 ? float3(1,0,0) :
                    (proofRole<2.5 ? float3(0,1,0) : (proofRole<3.5 ? float3(1,0,1) : float3(1,1,0))));
                o.Albedo=0;o.Metallic=0;o.Smoothness=0;o.Occlusion=1;o.Emission=color;
                // A custom surface lighting model also evaluates surf in each
                // ForwardAdd pass. The role is emitted once by ForwardBase.
                #if defined(UNITY_PASS_FORWARDADD)
                    o.Emission=0;
                #endif
            }


            #endif
        }
