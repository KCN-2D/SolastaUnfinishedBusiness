"""Check the authored hair material against its native property contract."""
import argparse
import hashlib
import json
import math
from pathlib import Path, PurePosixPath
import random
import re
import UnityPy


def read(path):
    return json.loads(Path(path).read_text(encoding="utf-8-sig"))


def reference(path):
    path = Path(path).resolve()
    return {"path": str(path), "sha256": hashlib.sha256(path.read_bytes()).hexdigest()}


def material(path):
    environment = UnityPy.load(str(path))
    values = [obj.read() for obj in environment.objects if obj.type.name == "Material"]
    assert len(values) <= 1
    value = values[0] if values else None
    shaders = [obj.read() for obj in environment.objects if obj.type.name == "Shader"]
    assert value is not None or len(shaders) == 1
    shader = value.m_Shader.deref().read() if value is not None else shaders[0]
    properties = {prop.m_Name: int(prop.m_Type) for prop in shader.m_ParsedForm.m_PropInfo.m_Props}
    return value, shader, properties


def check_fiber_distribution(smoothness, anisotropy=1):
    perceptual = 1 - smoothness
    roughness = perceptual + (max(perceptual ** 2, .002) - perceptual) * anisotropy
    exponent = max(2 / max(roughness * roughness, 1e-6) - 2, 0)
    z = .5 * (exponent + 3)
    inverse = 1 / z
    normalization = math.sqrt(z) * (1 - inverse / 8 + inverse ** 2 / 128
        + 5 * inverse ** 3 / 1024 - 21 * inverse ** 4 / 32768) / (2 * math.sqrt(math.pi))
    exact = math.exp(math.lgamma(z + .5) - math.lgamma(z)) / (2 * math.sqrt(math.pi))
    error = abs(normalization / exact - 1)
    assert error < .0002, error
    # Integrating projected solid angle analytically also covers grazing axes.
    projected_area = normalization / exact
    rng = random.Random(20261109)
    maximum_reciprocity_error = 0.
    for _ in range(4096):
        light_z, view_z = rng.uniform(1e-5, 1), rng.uniform(1e-5, 1)
        light_phi, view_phi = rng.uniform(0, 2 * math.pi), rng.uniform(0, 2 * math.pi)
        light_r, view_r = math.sqrt(1-light_z**2), math.sqrt(1-view_z**2)
        light = (light_r * math.cos(light_phi), light_r * math.sin(light_phi), light_z)
        view = (view_r * math.cos(view_phi), view_r * math.sin(view_phi), view_z)
        half_vector = tuple(a+b for a, b in zip(light, view))
        length = math.sqrt(sum(a*a for a in half_vector))
        half_vector = tuple(a/length for a in half_vector)
        half_light = sum(a*b for a, b in zip(half_vector, light))
        half_view = sum(a*b for a, b in zip(half_vector, view))
        distribution = normalization * max(1-half_vector[0]**2, 0) ** (.5 * exponent)
        def visibility(incident_z, outgoing_z, half_incident):
            mask = min(1, 2*half_vector[2]*incident_z/max(half_incident, 1e-5),
                2*half_vector[2]*outgoing_z/max(half_incident, 1e-5))
            projection = min(1, min(incident_z, outgoing_z) / .50)
            coverage = projection * projection * (3 - 2 * projection)
            return coverage * mask/(4*max(incident_z*outgoing_z, 1e-5))
        first = distribution * visibility(light_z, view_z, half_light)
        reverse = distribution * visibility(view_z, light_z, half_view)
        assert math.isfinite(first) and first >= 0
        maximum_reciprocity_error = max(maximum_reciprocity_error, abs(first-reverse))
    assert maximum_reciprocity_error < 1e-8
    return dict(smoothness=smoothness, anisotropy=anisotropy, fiberProjectedArea=projected_area,
        normalizationRelativeError=error, directionPairs=4096,
        maximumReciprocityError=maximum_reciprocity_error)


def compiled_passes(shader):
    result=[]
    for subshader in shader.m_ParsedForm.m_SubShaders:
        for shader_pass in subshader.m_Passes:
            state=shader_pass.m_State;tags=dict(state.m_Tags.tags);blend=state.rtBlend0
            result.append(dict(name=state.m_Name,lightMode=tags.get('LIGHTMODE'),cull=float(state.culling.val),zWrite=float(state.zWrite.val),zTest=float(state.zTest.val),alphaToMask=float(state.alphaToMask.val),blend=[float(getattr(blend,k).val)for k in ('srcBlend','destBlend','srcBlendAlpha','destBlendAlpha','blendOp','blendOpAlpha','colMask')]))
    return result


def validate_float_ownership(original_properties, properties, original_floats, floats, owned):
    assert all(properties.get(name) == kind for name, kind in original_properties.items()), "A native shader property or type changed."
    assert set(properties)-set(original_properties)==set(owned)-set(original_properties), "A new shader property was not explicitly declared by the recipe."
    assert set(floats)-set(original_floats)<=set(owned), "An undeclared saved scalar was added."
    for name,value in original_floats.items():
        if name not in owned:
            assert name in floats and floats[name]==value, "An unowned native scalar default changed."
    for name,value in owned.items():
        assert properties[name] in (2,3) and abs(floats[name]-value)<1e-6, "A declared float differs from its intended recipe value."


def retired_groom_properties(baseline_shader, original_properties, properties, ownership):
    compiler_bundle = ownership['bundle']
    assert (ownership['status'] == 'PASS_SHADER_MATERIAL_AND_BRDF_CONTRACTS'
            and reference(compiler_bundle['path']) == compiler_bundle), 'The prior compiler output changed.'
    original_material, compiled_shader, _ = material(compiler_bundle['path'])
    # Adoption changes the bundle and object ID while preserving the compiled program bytes.
    adopted_reader, compiled_reader = baseline_shader.object_reader, compiled_shader.object_reader
    assert (original_material is not None and ownership['shader'] == baseline_shader.m_ParsedForm.m_Name
            and adopted_reader is not None and compiled_reader is not None
            and adopted_reader.get_raw_data() == compiled_reader.get_raw_data()), (
        'The compiler output does not identify the baseline shader.')
    authored = ownership['candidateFloats']
    saved = dict(original_material.m_SavedProperties.m_Floats)
    return {name for name in original_properties.keys() - properties.keys()
            if name.startswith('_UBGroom') and original_properties[name] in (2, 3)
            and name in authored and name in saved and abs(saved[name] - authored[name]) < 1e-6}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--report", required=True, type=Path)
    parser.add_argument("--baseline", required=True, type=Path)
    parser.add_argument('--baseline-validation', type=Path)
    parser.add_argument("--recipe", type=Path, default=Path(__file__).with_name('materials.json'))
    parser.add_argument("--output", required=True, type=Path)
    args = parser.parse_args()
    report = read(args.report)
    assert report["success"] and report["stage"] == "complete"
    assert report["validationScope"] == "materials"
    assert report["requestedColorSpace"] == report["actualColorSpace"] == "Linear"
    bundle = Path(report["bundlePath"])
    recipe = read(args.recipe)
    assert report['inputSha256'] == reference(args.recipe)['sha256']
    assert report["bundleSha256"] == reference(bundle)["sha256"]
    original, original_shader, original_properties = material(args.baseline)
    baseline = reference(args.baseline)
    current, shader, properties = material(bundle)
    assert len(recipe['materials'])==1, 'One material contract is required.'
    declared=recipe['materials'][0]
    assert current is not None and current.m_Name == declared['name']
    for asset in recipe['assets']:
        assert reference(args.recipe.parent/asset['path'])['sha256']==asset['sha256'], 'A declared shader source changed.'
    source=args.recipe.parent/declared['shader']
    shader_names=re.findall(r'\bShader\s+"([^"]+)"',source.read_text('utf-8-sig'))
    assert len(shader_names)==1 and shader.m_ParsedForm.m_Name==shader_names[0], 'The compiled shader differs from its source declaration.'
    colors=lambda m:{k:(v.r,v.g,v.b,v.a) for k,v in m.m_SavedProperties.m_Colors}
    textures=lambda m:{k:(v.m_Texture.m_FileID,v.m_Texture.m_PathID,v.m_Scale.x,v.m_Scale.y,v.m_Offset.x,v.m_Offset.y) for k,v in m.m_SavedProperties.m_TexEnvs}
    authored_floats = {item['name']: item['value'] for item in recipe['materials'][0]['properties'] if item['kind'] == 'float'}
    floats = dict(current.m_SavedProperties.m_Floats)
    if original is not None:
        assert colors(current)==colors(original), "Material color defaults changed."
        assert textures(current)==textures(original), "Material texture defaults or sampler ST changed."
    original_floats = dict(original.m_SavedProperties.m_Floats) if original is not None else floats
    retired = set() if args.baseline_validation is None else retired_groom_properties(
        original_shader, original_properties, properties, read(args.baseline_validation))
    retained_properties = {name: kind for name, kind in original_properties.items() if name not in retired}
    retained_floats = {name: value for name, value in original_floats.items() if name not in retired}
    validate_float_ownership(retained_properties, properties, retained_floats, floats, authored_floats)
    assert report["materials"][0]["passes"] == ["FORWARD", "FORWARD", "ShadowCaster"]
    # The native shader renders both sides independently of its saved _CullMode.
    # Checking only property preservation admitted a scalp-coverage regression.
    baseline_passes=compiled_passes(original_shader);actual_passes=compiled_passes(shader)
    required={'FORWARDBASE','FORWARDADD','SHADOWCASTER'}
    assert required <= {p['lightMode'] for p in baseline_passes}
    native_count=len(baseline_passes)
    assert native_count and len(actual_passes)%native_count==0
    variants=len(actual_passes)//native_count
    assert variants in (1,2) and all(actual_passes[i*native_count:(i+1)*native_count]==baseline_passes
                                   for i in range(variants)), 'The saved shader changed adopted pass/state ownership.'
    if variants==2:
        tags=dict(shader.m_ParsedForm.m_SubShaders[0].m_Tags.tags)
        assert tags.get('UBNativeSurface','').lower()=='true' and tags.get('UBGeometrySurface','').lower()=='true'
        assert authored_floats.get('_UBSurfaceProjection')==0, 'Projection must start disabled and be owned by the recipe.'
    culling=[(p['name'],'<compiled>',p['cull']) for p in actual_passes]
    assert all(p['cull']==0 and p['alphaToMask']==0 for p in actual_passes)
    assert report["materials"][0]["shaderSupported"] and report["materials"][0]["renderQueue"] == 2450
    material_assets=[name for name in report['assetNames']if PurePosixPath(name).suffix.casefold()=='.mat'and PurePosixPath(name).stem.casefold()==declared['name'].casefold()]
    assert len(material_assets)==1, 'The recipe material has no unique compiled asset address.'
    asset=material_assets[0]
    result = {"status": "PASS_SHADER_MATERIAL_AND_BRDF_CONTRACTS", "bundle": reference(bundle),
              "baselineBundle": baseline, "report": reference(args.report),
              "recipe": reference(args.recipe),
              "materialAsset": asset, "shader": shader.m_ParsedForm.m_Name,
              "nativePropertiesRetained": retained_properties, "retiredAuthoredFloats": sorted(retired),
              "newProperties": {name: properties[name] for name in properties.keys()-original_properties.keys()},
              "candidateFloats": {name: floats[name] for name in authored_floats},
              "passes": report["materials"][0]["passes"],
              "culling": culling, "compiledPasses": actual_passes, "baselineCompiledPasses": baseline_passes,
              "fiberNumericalContracts": [check_fiber_distribution(value, anisotropy) for value in
                  (0, authored_floats['_FiberSmoothness']*authored_floats.get('_CoreSmoothnessScale',1),
                   authored_floats['_FiberSmoothness'], .95) for anisotropy in
                  (0, authored_floats['_FiberAnisotropy']*authored_floats.get('_CoreAnisotropyScale',1), 1)],
              "nativeRenderedAcceptance": "pending"}
    args.output.parent.mkdir(parents=True, exist_ok=True)
    assert not args.output.exists()
    args.output.write_text(json.dumps(result, ensure_ascii=False, indent=2)+"\n", encoding="utf-8")
    print(json.dumps({"status": result["status"], "output": str(args.output), "bundle": result["bundle"], "materialAsset": asset}, indent=2))


if __name__ == "__main__":
    main()
