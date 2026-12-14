// =============================================================================
// RetroReflectiveCore.cginc — shared core for the Retro Reflective package
// =============================================================================
// MRM (Minimal Retroreflective Microfacet Model) retroreflective math plus the
// unified-lighting helpers used by RetroSurface.shader / RetroOverlay.shader /
// RetroImpostor.shader. Design references: retroreflection_shader/PLAN.md
// (§3.0 two-layer design, §3.1 MRM math, §3.5 stereo) and
// retroreflection_shader/references/MRM_PAPER_NOTES.md.
//
// MRM: Portsmouth, Raab, Belcour, Liu — "The Minimal Retroreflective
// Microfacet Model" (JCGT 2026, arXiv:2606.08739). One substitution versus a
// standard microfacet BSDF: evaluate it with the REFLECTED view vector (the
// "back vector") instead of the half vector. The lobe then peaks at exact
// retroreflection — light inside a cone around the view axis — and on curved
// surfaces such as eyes the whole surface lights up at once (the GTA6-style
// eye-shine / road-sign look). Reciprocal and energy-conserving (same
// directional albedo as the standard BSDF evaluated at v').
// =============================================================================

#ifndef RETRO_REFLECTIVE_CORE_INCLUDED
#define RETRO_REFLECTIVE_CORE_INCLUDED

#include "UnityCG.cginc"
#include "UnityLightingCommon.cginc"   // _LightColor0 / _WorldSpaceLightPos0 (ForwardBase main light)

// -----------------------------------------------------------------------------
// VRC Light Volumes — aggregated (SH-type) path, Phase 1.
// LightVolumeSH() falls back to unity_SH* probes automatically when
// _UdonLightVolumeEnabled == 0, so probe-only worlds work for free.
// Per-light LV loop (exact per-light colors) arrives in Phase 2; the vendored
// fallback for worlds without the LV package is wired in Phase 5 — setting
// RETRO_LV_VENDORED switches to the bundled copy under Shaders/LightVolumes/.
// -----------------------------------------------------------------------------
#if defined(RETRO_USE_VRC_LIGHT_VOLUMES)
    #if defined(RETRO_LV_VENDORED)
        #include "LightVolumes/LightVolumes.cginc"
    #else
        #include "Packages/red.sim.lightvolumes/Shaders/LightVolumes.cginc"
    #endif

    // Contract check: if the include above is ever skipped/renamed, surface it
    // loudly at compile time instead of silently degrading to probes-only.
    #if !defined(VRC_LIGHT_VOLUMES_INCLUDED)
        #error "RetroReflectiveCore: VRC Light Volumes include failed — check the package path or RETRO_LV_VENDORED."
    #endif
#endif

// -----------------------------------------------------------------------------
// Constants
// -----------------------------------------------------------------------------
#define RETRO_PI       3.141592653589793
#define RETRO_INV_PI   0.3183098861837907
#define RETRO_EPS      1e-6

// -----------------------------------------------------------------------------
// Shared retro uniforms (bound by name from each .shader's Properties block).
// _RetroMap: RGB = retro color tint, A = per-texel intensity/mask.
// -----------------------------------------------------------------------------
uniform sampler2D _RetroMap;
uniform float4    _RetroMap_ST;
uniform float4    _RetroTint;        // color tint applied to _RetroMap RGB (mirrors Base Color tinting albedo)
uniform float     _RetroPower;       // intensity multiplier (0 = off, 1 = authored, >1 = boosted)
uniform float     _RetroSharpness;   // lobe tightness 0..10, default 5 (higher = light must align closer to the view axis)
uniform float     _RetroF0;          // normal-incidence retroreflectance (tape fit ~0.19; eyes/stylized usually higher)
uniform float     _RetroModel;       // 0 = cheap toon lobe, 1 = physical MRM GGX (lerped; enum in practice)

// -----------------------------------------------------------------------------
// §3.5 — stereo-correct camera position / view vector
//
// Built-in RP ground truth (verified in Unity 2022.3.22f1
// UnityShaderVariables.cginc):
//   - unity_StereoWorldSpaceCameraPos is float3[2];
//   - under UNITY_SINGLE_PASS_STEREO, unity_StereoEyeIndex is a cbuffer int
//     (safe to read in the fragment stage);
//   - under ANY stereo-matrix mode (single-pass / instancing / multiview),
//     _WorldSpaceCameraPos is #defined by Unity to
//     unity_StereoWorldSpaceCameraPos[unity_StereoEyeIndex], so the fallback
//     branch is already per-eye; in mono/multi-pass it is the normal per-pass
//     uniform.
// Never average the two eyes for the view vector — that would shimmer between
// eyes in VR.
// -----------------------------------------------------------------------------
float3 RetroCameraPos()
{
#if defined(UNITY_SINGLE_PASS_STEREO)
    return unity_StereoWorldSpaceCameraPos[unity_StereoEyeIndex];
#else
    return _WorldSpaceCameraPos;
#endif
}

float3 RetroViewDir(float3 positionWS)
{
    return normalize(RetroCameraPos() - positionWS);
}

// ForwardBase main-light direction. _WorldSpaceLightPos0.w == 0 → directional
// (direction only); w == 1 → point/spot (position, direction = toLight).
float3 RetroMainLightDir(float3 positionWS)
{
    float3 dir = _WorldSpaceLightPos0.xyz;
    dir = lerp(dir, normalize(_WorldSpaceLightPos0.xyz - positionWS), step(0.5, _WorldSpaceLightPos0.w));
    return normalize(dir);
}

// -----------------------------------------------------------------------------
// Unified SH base (PLAN §3.0 — the OpenLit pattern, simplified to one sample).
//
// Coefficient layout verified against Unity's own SHEvalLinearL0L1 /
// SHEvalLinearL2 (UnityCG.cginc) and the LV package's LV_SampleLightProbe:
//   shA = float4(L1.rgb, L0) per color channel;  shB = L2;  shC = L2 (x²−y²).
// With LV enabled, LightVolumeSH() overrides with volume SH (baked +
// parametric aggregated + probe fallback); otherwise unity_SH* (probes /
// baked lighting) is used directly — exactly how a lilToon avatar behaves.
// -----------------------------------------------------------------------------
static float4 retroSHAr = float4(0, 0, 0, 0);
static float4 retroSHAg = float4(0, 0, 0, 0);
static float4 retroSHAb = float4(0, 0, 0, 0);
static float4 retroSHBr = float4(0, 0, 0, 0);
static float4 retroSHBg = float4(0, 0, 0, 0);
static float4 retroSHBb = float4(0, 0, 0, 0);
static float4 retroSHC  = float4(0, 0, 0, 0);

void RetroInitializeSH(float3 positionWS)
{
    retroSHAr = unity_SHAr;
    retroSHAg = unity_SHAg;
    retroSHAb = unity_SHAb;
    retroSHBr = unity_SHBr;
    retroSHBg = unity_SHBg;
    retroSHBb = unity_SHBb;
    retroSHC  = unity_SHC;

#if defined(VRC_LIGHT_VOLUMES_INCLUDED)
    if (_UdonLightVolumeEnabled != 0)
    {
        float3 L0 = float3(0, 0, 0);
        float3 L1r = float3(0, 0, 0);
        float3 L1g = float3(0, 0, 0);
        float3 L1b = float3(0, 0, 0);
        LightVolumeSH(positionWS, L0, L1r, L1g, L1b);
        // OpenLit mapping (verified against LV_SampleLightProbe's layout):
        // L1 → .rgb, L0 → .w. Volume SH is L0/L1-only → zero the L2 terms.
        retroSHAr = float4(L1r, L0.r);
        retroSHAg = float4(L1g, L0.g);
        retroSHAb = float4(L1b, L0.b);
        retroSHBr = float4(0, 0, 0, 0);
        retroSHBg = float4(0, 0, 0, 0);
        retroSHBb = float4(0, 0, 0, 0);
        retroSHC  = float4(0, 0, 0, 0);
    }
#endif
}

// Evaluate the unified SH along a direction (normalized). Mirrors ShadeSH9:
// L0+L1 via dot(sh, float4(N,1)), L2 via the vB basis + the SHC term.
// Skinned avatar meshes never carry lightmaps, so no LIGHTMAP_ON gate (Phase 1).
float3 RetroShadeSH(float3 N)
{
    float4 n4 = float4(N, 1.0);
    float3 res = float3(dot(retroSHAr, n4), dot(retroSHAg, n4), dot(retroSHAb, n4));
    float4 vB = N.xyzz * N.yzzx;
    res += float3(dot(retroSHBr, vB), dot(retroSHBg, vB), dot(retroSHBb, vB));
    res += retroSHC.rgb * (N.x * N.x - N.y * N.y);
#if defined(UNITY_COLORSPACE_GAMMA)
    res = LinearToGammaSpace(res);
#endif
    return max(res, float3(0, 0, 0));
}

// -----------------------------------------------------------------------------
// MRM retroreflective lobes (PLAN §3.1 / MRM notes §3.1)
//
// Physical GGX variant — the paper's Listing 1 in compact real-time form:
//   vp = reflect(v, n)        (== 2(n·v)n − v, the reflected view)
//   b  = normalize(vp + l)    back vector (microfacet normal selector)
//   D  = GGX(NoB)             peaks at 1/(π·a2) at exact retro (l ≈ v)
//   F  = Schlick(LoB),  LoB = l·b  (== v'·b per the paper)
//   × saturate(n·l)           front-face gate (l·n ≤ 0 → 0)
// a2 uses the notes' convention (a2 = roughness²); peak D = 1/(π·a2).
// -----------------------------------------------------------------------------
float3 RetroMRMPhysical(float3 n, float3 v, float3 l, float3 irradiance, float a2, float f0)
{
    float NoL = saturate(dot(n, l));
    float3 vp = 2.0 * dot(n, v) * n - v;
    float3 bb = vp + l;
    // normalize guard: vp + l ≈ 0 happens when the light sits exactly opposite
    // the reflected view; rsqrt(max(·,ε)) keeps b finite (NoB → 0 → D → small).
    float3 b  = bb * rsqrt(max(dot(bb, bb), RETRO_EPS));
    float NoB = saturate(dot(n, b));
    float LoB = saturate(dot(l, b));
    float denom = NoB * NoB * (a2 - 1.0) + 1.0;
    float D = a2 * RETRO_INV_PI / (denom * denom);
    float fresnel = f0 + (1.0 - f0) * pow(1.0 - LoB, 5.0);
    return D * fresnel * irradiance * NoL;
}

// Cheap toon-friendly variant — same lobe behavior (back-vector NoB), no D
// normalization: lobe = pow(NoB, exponent). Normal-map data is preserved, and
// the exponent keeps it stable under stereo (no screen-space derivatives).
float3 RetroLobeCheap(float3 n, float3 v, float3 l, float3 irradiance, float f0)
{
    float NoL = saturate(dot(n, l));
    float3 vp = 2.0 * dot(n, v) * n - v;
    float3 bb = vp + l;
    float3 b  = bb * rsqrt(max(dot(bb, bb), RETRO_EPS));
    float NoB = saturate(dot(n, b));
    float exponent = exp2(lerp(3.0, 11.0, saturate(_RetroSharpness)) + max(_RetroSharpness - 1.0, 0.0) * 0.75);
    float lobe = pow(NoB, exponent);
    return lobe * f0 * irradiance * NoL;
}

// Sharpness → lobe width. _RetroSharpness 0..10 (default 5): 0..1 is the
// familiar band (roughness 0.60..0.02); 1..5 tightens to a needle (0.02..0.006);
// 5..10 keeps squeezing to an ultra-needle (0.006..0.002). a2 = roughness²
// (MRM notes §3.1). Peak D = 1/(π·a2): ~0.9 at 0, ~12 at 0.75, ~796 at 1,
// ~8800 at 5 (the good default), ~79600 at 10 — the tightening is what kills
// the "shine when the light is off-axis" leak.
float RetroAlpha2()
{
    float s = _RetroSharpness;
    float rBand = lerp(0.60, 0.02, saturate(s));                     // 0..1 band
    float rMid  = lerp(0.02, 0.006, saturate((s - 1.0) * 0.25));     // 1..5 needle
    float rHigh = lerp(0.006, 0.002, saturate((s - 5.0) * 0.2));     // 5..10 ultra
    float roughness = lerp(rBand, rMid, step(1.0, s));
    roughness = lerp(roughness, rHigh, step(5.0, s));
    return roughness * roughness;
}

// One light source through the selected retro model. irradiance = light color ×
// intensity (realtime light) or aggregated SH energy (probes / LV baked).
float3 RetroEvaluateLight(float3 n, float3 v, float3 l, float3 irradiance, float f0)
{
    float a2 = RetroAlpha2();
    float3 physical = RetroMRMPhysical(n, v, l, irradiance, a2, f0);
    float3 cheap = RetroLobeCheap(n, v, l, irradiance, f0);
    return lerp(cheap, physical, saturate(_RetroModel));
}

// -----------------------------------------------------------------------------
// _RetroMap sampling — RGB = retro color, A = per-texel intensity/mask.
// (Alpha is always linear in Unity textures; RGB is sRGB-decoded on import.)
// -----------------------------------------------------------------------------
void RetroSampleMap(float2 uv, out float3 color, out float mask)
{
    float4 m = tex2D(_RetroMap, TRANSFORM_TEX(uv, _RetroMap));
    // _RetroTint colors the retro layer the same way Base Color tints albedo
    // (default white = the map's own RGB passes through unchanged).
    color = m.rgb * _RetroTint.rgb;
    mask  = m.a;
}

// -----------------------------------------------------------------------------
// Aggregated (SH-type) retro path — probes / LV baked volumes (MRM notes §3.2).
// No per-light direction exists: use the L1 dominant direction plus L0 energy.
// Reads the same retroSH* set RetroInitializeSH() filled (LV override or probes).
// A perfectly uniform environment yields no directional sheen by design.
// -----------------------------------------------------------------------------
float3 RetroMRMAggregated(float3 n, float3 v, float f0)
{
    float3 L0   = float3(retroSHAr.w, retroSHAg.w, retroSHAb.w);
    float3 Ldom = retroSHAr.rgb + retroSHAg.rgb + retroSHAb.rgb;
    float3 Ldir = Ldom * rsqrt(max(dot(Ldom, Ldom), RETRO_EPS));
    float3 irradiance = L0 + length(Ldom);
    return RetroMRMPhysical(n, v, Ldir, irradiance, RetroAlpha2(), f0);
}

// -----------------------------------------------------------------------------
// Per-LV-light retro loop (Phase 2) — parametric point/spot light volumes.
// LV lights are NOT Unity lights: the engine never dispatches them through
// ForwardBase/ForwardAdd, so we traverse them ourselves. The traversal mirrors
// LV's own LV_PointLightVolumeSHSpecular (cluster-mask load, additive-overdraw
// cap, VRCLV_DYNAMIC_LOOP), but the per-light body is our MRM lobe instead of
// LV's GGX specular. Per-light shadow comes from LV (EVSM/mask) via the shadow
// out of LV_PointLightVolumeContribution; out-of-range lights don't consume an
// overdraw slot (same rule as LV).
//
// Gates are uniform reads only — zero cost when off:
//   _LVPerLight (per-material toggle)
//   x _UdonLightVolumeEnabled (LV runtime)
//   x LV's own point-count / overdraw guards.
// Baked LV volumes and probe-only worlds keep using the aggregated path above;
// this loop adds exact per-light direction + color for parametric lights on
// top. (Quest keyword slimming of this loop is a Phase 4 item.)
// -----------------------------------------------------------------------------
uniform float _LVPerLight;   // per-material toggle (shader Properties)

#if defined(VRC_LIGHT_VOLUMES_INCLUDED)
// One parametric LV light through the selected retro model. tintedPower =
// _RetroMap RGB × (mask × _RetroPower), precomputed by the caller.
inline bool RetroLVOneLight(uint pid, float3 n, float3 v, float3 worldPos,
                            float3 shadingNormal, float shadingBias,
                            float3 tintedPower, float f0, inout float3 retro)
{
    float3 l0, l1, lightDir;
    float spreadSq, shadow;
    if (!LV_PointLightVolumeContribution(pid, worldPos, shadingNormal, shadingBias,
                                         l0, l1, lightDir, spreadSq, shadow))
        return false;

    l0 *= shadow;
    [branch] if (any(l0) && dot(lightDir, lightDir) > RETRO_EPS)
    {
        retro += RetroEvaluateLight(n, v, lightDir, l0, f0) * tintedPower;
    }
    return true;
}

float3 RetroLVPerLightRetro(float3 n, float3 v, float3 worldPos, float3 tintedPower, float f0)
{
    float3 retro = float3(0, 0, 0);
    if (_LVPerLight < 0.5) return retro;
    if (_UdonLightVolumeEnabled < 0.5) return retro;

    uint pointCount  = min((uint) _UdonPointLightVolumeCount, VRCLV_MAX_LIGHTS_COUNT);
    uint maxOverdraw = min((uint) _UdonLightVolumeAdditiveMaxOverdraw, pointCount);
    [branch] if (maxOverdraw == 0) return retro;

#if VRCLV_CLUSTERING_SUPPORTED
    uint4 clusterMask = uint4(0u, 0u, 0u, 0u);
    bool useClustering = false;
    LV_LoadClusterMask(worldPos, clusterMask, useClustering);
    [branch] if (useClustering && (clusterMask.x | clusterMask.y | clusterMask.z | clusterMask.w) == 0u)
        return retro;
#endif

    // Mirrors the ASE reference shader's _PointLightVolumesShading default (2):
    // shading normal = N, bias 0.5 for the shadow-mask ramp.
    float3 shadingNormal = n;
    float  shadingBias   = 0.5;

    uint pcount = 0;
#if VRCLV_CLUSTERING_SUPPORTED
    uint traversalIndex = 0u;
    uint maskBits = clusterMask.x;
    uint sequentialEnd = useClustering ? 0u : pointCount;
    VRCLV_DYNAMIC_LOOP while (pcount < maxOverdraw)
    {
        uint pid;
        [branch] if (traversalIndex < sequentialEnd)
        {
            pid = traversalIndex++;
        }
        else
        {
            if (!LV_NextClusteredLight(clusterMask, traversalIndex, maskBits, pid)) break;
        }
        if (RetroLVOneLight(pid, n, v, worldPos, shadingNormal, shadingBias, tintedPower, f0, retro))
            pcount++;
    }
#else
    VRCLV_DYNAMIC_LOOP for (uint pid = 0u; pid < pointCount && pcount < maxOverdraw; pid++)
    {
        if (RetroLVOneLight(pid, n, v, worldPos, shadingNormal, shadingBias, tintedPower, f0, retro))
            pcount++;
    }
#endif
    return retro;
}
#endif // VRC_LIGHT_VOLUMES_INCLUDED

#endif // RETRO_REFLECTIVE_CORE_INCLUDED