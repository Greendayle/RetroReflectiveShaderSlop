// =============================================================================
// RetroOverlay.shader — retro-only transparent-additive overlay (PLAN §3.6 step 4)
// =============================================================================
// Composites NOTHING of its own: it renders only the MRM retro term and ADDS it
// over an untouched source material (UCTS / lilToon / Poiyomi / standard). The
// Overlay Builder tool (§3.6) pairs this shader with a duplicated mesh so the
// source shading is preserved 100%.
//
//   no retro situation (light off-axis, or mask = 0)  -> contribution 0
//   -> fully transparent -> original base shows through. Additive can never
//   darken: retroreflectivity only returns light, it never subtracts.
//
// Same core as RetroSurface.shader (MRM lobe, unified SH with LV override,
// stereo-correct view vector, per-LV-light loop) — they differ only in
// compositing: Surface = base+retro opaque; Overlay = retro-only additive.
// Dark-when-unlit holds: no light -> no shine (unless _OverlayEmission is
// raised via _RetroEmissionMix, the stylized knob).
//
// Depth: ZWrite Off + ZTest LEqual + a normal push (_OverlayBias, ~0.2-0.5 mm)
// keeps the overlay in front of the source so it reliably passes the depth
// test — no z-fighting. No ShadowCaster pass: an additive glow must not
// occlude anything.
// =============================================================================
Shader "Retro Reflective/Overlay"
{
    Properties
    {
        [NoScaleOffset] _RetroMap ("Retro Map (RGB = color, A = mask)", 2D) = "white" {}
        [HDR] _RetroTint ("Retro Tint", Color) = (1, 1, 1, 1)
        _RetroPower ("Retro Power", Range(0, 4)) = 1
        _RetroSharpness ("Retro Sharpness", Range(0, 10)) = 5
        _RetroF0 ("Retro F0", Range(0, 1)) = 0.5
        [Enum(Cheap Lobe, 0, Physical MRM, 1)] _RetroModel ("Retro Model", Float) = 1
        [Toggle] _LVPerLight ("LV Per-Light Retro", Float) = 1

        _OverlayBias ("Overlay Normal Bias (m)", Range(0, 0.005)) = 0.0003
        [HDR] _OverlayEmission ("Overlay Emission", Color) = (0, 0, 0, 1)
        _RetroEmissionMix ("Emission Mix (stylized)", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "RenderType" = "Transparent"
            "IgnoreProjector" = "True"
        }
        LOD 100

        // Retro-only additive layer: src.rgb added over the destination.
        // Alpha 1.0 + SrcAlpha One == plain additive for RGB; the alpha write
        // only touches the (unused-in-opaque-worlds) destination alpha.
        Blend SrcAlpha One
        ZWrite Off
        ZTest LEqual
        Cull Back

        Pass
        {
            Name "ForwardBase"
            Tags { "LightMode" = "ForwardBase" }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_fwdbase

            #define RETRO_USE_VRC_LIGHT_VOLUMES
            #define RETRO_LV_VENDORED

            #include "UnityCG.cginc"
            #include "RetroReflectiveCore.cginc"

            uniform float _OverlayBias;
            uniform float4 _OverlayEmission;
            uniform float _RetroEmissionMix;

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
                float3 n = normalize(mul((float3x3)unity_ObjectToWorld, v.normal));
                float4 wp = mul(unity_ObjectToWorld, v.vertex);
                // Normal push keeps the overlay in front of the source surface
                // (no z-fighting); see PLAN §3.6 step 4.
                wp.xyz += n * _OverlayBias;
                o.pos   = mul(UNITY_MATRIX_VP, wp);
                o.posWS = wp.xyz;
                o.nWS   = n;
                o.uv    = v.uv;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 n = normalize(i.nWS);
                float3 p = i.posWS;
                float3 v = RetroViewDir(p);           // stereo-correct (§3.5)

                RetroInitializeSH(p);

                float3 retroColor;
                float retroMask;
                RetroSampleMap(i.uv, retroColor, retroMask);
                float3 tintedPower = retroColor * (retroMask * _RetroPower);

                // (a) ForwardBase main light
                float3 l = RetroMainLightDir(p);
                float3 retro = RetroEvaluateLight(n, v, l, _LightColor0.rgb, _RetroF0) * tintedPower;
                // (b) Aggregated probes / LV baked volumes
                retro += RetroMRMAggregated(n, v, _RetroF0) * tintedPower;
                // (c) Per-LV-light loop (parametric point/spot volumes)
                retro += RetroLVPerLightRetro(n, v, p, tintedPower, _RetroF0);
                // (d) Stylized emission floor (artistic; off by default)
                retro += _OverlayEmission.rgb * (retroMask * _RetroEmissionMix);

                return fixed4(retro, 1.0);
            }
            ENDCG
        }

        Pass
        {
            Name "AdditionalLights"
            Tags { "LightMode" = "ForwardAdd" }

            Blend SrcAlpha One
            ZWrite Off
            ZTest LEqual
            Cull Back

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_fwdadd

            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            #include "RetroReflectiveCore.cginc"

            uniform float _OverlayBias;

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
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                float3 n = normalize(mul((float3x3)unity_ObjectToWorld, v.normal));
                float4 wp = mul(unity_ObjectToWorld, v.vertex);
                wp.xyz += n * _OverlayBias;
                o.pos   = mul(UNITY_MATRIX_VP, wp);
                o.posWS = wp.xyz;
                o.nWS   = n;
                o.uv    = v.uv;
                UNITY_TRANSFER_SHADOW(o, o.uv);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 n = normalize(i.nWS);
                float3 p = i.posWS;
                float3 v = RetroViewDir(p);

                // Retro-only: no diffuse term — the overlay adds light, never
                // replaces it. Per-additional-light MRM with full attenuation.
                float3 l = RetroMainLightDir(p);
                UNITY_LIGHT_ATTENUATION(att, i, p);
                float3 lightIrradiance = _LightColor0.rgb * att;

                float3 retroColor;
                float retroMask;
                RetroSampleMap(i.uv, retroColor, retroMask);
                float3 retro = RetroEvaluateLight(n, v, l, lightIrradiance, _RetroF0)
                               * retroColor * (retroMask * _RetroPower);

                return fixed4(retro, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}