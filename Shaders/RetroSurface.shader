// =============================================================================
// RetroSurface.shader — generic retroreflective surface shader (PLAN §3.0 / Phase 1)
// Target-agnostic: eyes, clothing, props, anything opaque. (Eye textures in
// Materials/ are just the Phase 1 test art.)
// =============================================================================
// Two layers on one unified lighting stack:
//   1. Base   — flat/toon-lite: Lambert main light + unified SH ambient
//               (probes + VRC Light Volumes override), optional emission.
//   2. Retro  — additive MRM overlay: ForwardBase main light + aggregated
//               probe/LV path. _RetroMap (RGB = color, A = mask) × _RetroPower.
// Dark when unlit: no light → no shine (unless _EmissionColor is raised).
//
// Phase 2 status: DONE — ForwardAdd realtime lights (point/spot/cookie +
// shadows via UNITY_LIGHT_ATTENUATION) + per-LV-light retro loop in
// ForwardBase (parametric point/spot volumes, exact per-light direction/color,
// LV shadow; gated by _LVPerLight x _UdonLightVolumeEnabled x LV count/overdraw).
// Phase 3 adds the transparent-additive overlay variant (RetroOverlay.shader)
// for the non-destructive Overlay Builder tool.
// =============================================================================
Shader "Retro Reflective/Surface"
{
    Properties
    {
        _BaseColor ("Base Color", Color) = (0.85, 0.85, 0.88, 1)
        _BaseTex ("Base Texture", 2D) = "white" {}
        [HDR] _EmissionColor ("Emission", Color) = (0, 0, 0, 1)

        [NoScaleOffset] _RetroMap ("Retro Map (RGB = color, A = mask)", 2D) = "white" {}
        [HDR] _RetroTint ("Retro Tint", Color) = (1, 1, 1, 1)
        _RetroPower ("Retro Power", Range(0, 4)) = 1
        _RetroSharpness ("Retro Sharpness", Range(0, 10)) = 5
        _RetroF0 ("Retro F0", Range(0, 1)) = 0.5
        [Enum(Cheap Lobe, 0, Physical MRM, 1)] _RetroModel ("Retro Model", Float) = 1
        [Toggle] _LVPerLight ("LV Per-Light Retro", Float) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }
        LOD 100

        Pass
        {
            Tags { "LightMode" = "ForwardBase" }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_fwdbase

            // Enable the aggregated LV/probe retro path (Phase 1). The core
            // include chain uses the vendored Light Volumes copy bundled with this
            // package (Shaders/LightVolumes), so it is self-contained.
            #define RETRO_USE_VRC_LIGHT_VOLUMES
            #define RETRO_LV_VENDORED

            #include "UnityCG.cginc"
            #include "RetroReflectiveCore.cginc"

            uniform float4 _BaseColor;
            uniform sampler2D _BaseTex;
            uniform float4 _EmissionColor;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos   : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float3 nWS   : TEXCOORD1;
                float2 uv    : TEXCOORD2;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos   = UnityObjectToClipPos(v.vertex);
                o.posWS = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.nWS   = normalize(mul((float3x3)unity_ObjectToWorld, v.normal));
                o.uv    = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 n = normalize(i.nWS);
                float3 p = i.posWS;
                float3 v = RetroViewDir(p);           // stereo-correct (§3.5)

                // Unified SH: unity_SH* probes, overridden by LV when enabled.
                // Feeds both the base ambient and the aggregated retro path.
                RetroInitializeSH(p);

                // ---- Base layer: flat Lambert main light + SH ambient ----
                float3 albedo = _BaseColor.rgb * tex2D(_BaseTex, i.uv).rgb;
                float3 l = RetroMainLightDir(p);
                float NoL = saturate(dot(n, l));
                float3 base = albedo * (_LightColor0.rgb * NoL + RetroShadeSH(n));
                base += _EmissionColor.rgb;

                // ---- Retro layer: MRM, masked + tinted by _RetroMap ----
                float3 retroColor;
                float retroMask;
                RetroSampleMap(i.uv, retroColor, retroMask);

                float3 tintedPower = retroColor * (retroMask * _RetroPower);

                float3 retro = float3(0, 0, 0);
                // (a) ForwardBase main light
                retro += RetroEvaluateLight(n, v, l, _LightColor0.rgb, _RetroF0);
                // (b) Aggregated probes / LV baked volumes (dominant-direction lobe)
                retro += RetroMRMAggregated(n, v, _RetroF0);
                retro *= tintedPower;
                // (c) Per-LV-light loop: parametric point/spot volumes get exact
                // per-light direction + color (and LV shadow), not just aggregated
                retro += RetroLVPerLightRetro(n, v, p, tintedPower, _RetroF0);

                return fixed4(base + retro, 1.0);
            }
            ENDCG
        }

        Pass
        {
            Name "AdditionalLights"
            Tags { "LightMode" = "ForwardAdd" }

            // Additive pass: every additional realtime light (point/spot, plus
            // any light not taken by ForwardBase) contributes its diffuse +
            // MRM retro term on top of the ForwardBase result.
            Blend One One
            ZWrite Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_fwdadd

            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            #include "RetroReflectiveCore.cginc"

            uniform float4 _BaseColor;
            uniform sampler2D _BaseTex;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv     : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos   : SV_POSITION;
                float3 posWS : TEXCOORD0;
                float3 nWS   : TEXCOORD1;
                float2 uv    : TEXCOORD2;
                UNITY_SHADOW_COORDS(3)
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_INITIALIZE_OUTPUT(v2f, o);   // shadow-coord field is macro-managed; silence uninitialized-output warning
                o.pos   = UnityObjectToClipPos(v.vertex);
                o.posWS = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.nWS   = normalize(mul((float3x3)unity_ObjectToWorld, v.normal));
                o.uv    = v.uv;
                UNITY_TRANSFER_SHADOW(o, o.uv);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 n = normalize(i.nWS);
                float3 p = i.posWS;
                float3 v = RetroViewDir(p);          // stereo-correct (§3.5)

                // In ForwardAdd the engine re-sets _WorldSpaceLightPos0 /
                // _LightColor0 per additional light; distance falloff, spot
                // cone and shadows arrive via UNITY_LIGHT_ATTENUATION.
                // (No LV/probe aggregated term here — that lives in ForwardBase
                // only, so nothing is double-counted.)
                float3 l = RetroMainLightDir(p);
                UNITY_LIGHT_ATTENUATION(att, i, p);
                float3 lightIrradiance = _LightColor0.rgb * att;

                float3 albedo = _BaseColor.rgb * tex2D(_BaseTex, i.uv).rgb;
                float3 add = albedo * saturate(dot(n, l)) * lightIrradiance;

                float3 retroColor;
                float retroMask;
                RetroSampleMap(i.uv, retroColor, retroMask);
                float3 retro = RetroEvaluateLight(n, v, l, lightIrradiance, _RetroF0)
                               * retroColor * (retroMask * _RetroPower);

                return fixed4(add + retro, 1.0);
            }
            ENDCG
        }
    }

    // Fallback: flat base color (never used on supported platforms, but keeps
    // the material visible in editors/paths without a ForwardBase pass).
    Fallback "Diffuse"
}