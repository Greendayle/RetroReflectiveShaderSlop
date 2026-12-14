// =============================================================================
// RetroImpostor.shader — distant-glint billboard (PLAN §3.7)
// =============================================================================
// A bone-parented quad that guarantees a retro region stays a visible glint at
// distance (sub-pixel aliasing / "the dot should still glare"). It reuses the
// SAME core as RetroSurface/RetroOverlay (MRM lobe, unified SH + LV override,
// per-eye view vector, per-LV-light loop) so the glint IS the same retro look —
// just rendered on a camera-facing billboard instead of the source geometry.
//
// Vertex stage does three jobs (§3.7):
//   1. BILLBOARD — offsets the quad's corners along camera right/up (world) so
//      it always faces the player regardless of bone rotation. Per-eye under
//      stereo (UNITY_MATRIX_V / _WorldSpaceCameraPos resolve per-eye).
//   2. SIZE CLAMP — radius = max(regionRadius, radAng, radPx):
//        radAng = d·tan(radians(_ImpostorMinDeg)/2)  ← angular PRIMARY
//                 (device-independent: the "always at least a dot" guarantee)
//        radPx  = world radius of _ImpostorMinPx pixels at distance d ← safety
//                 floor (backstop for low-PPD headsets); 0 disables it.
//      d = distance(center, camera). tan(fov/2) comes from
//      unity_CameraInvProjection[1][1] (verified = tan(fovY/2)).
//   3. ZBIAS — nudges the billboard toward the camera (_ImpostorBias) so it sits
//      cleanly in front of the source region; ZTest LEqual clips it where closer
//      geometry overlaps. NOTE: ZTest alone does NOT stop a large (up to 45°)
//      halo from spilling AROUND the head's silhouette — the FACING GATE (4) is
//      the robust, size-independent behind-kill.
//   4. FACING GATE (frag) — multiply the glint by saturate(n·v): a hard, uniform
//      object-wide zero when the region faces away (seen from behind). n and v
//      are constant across the rigid billboard, so the whole halo dies together,
//      regardless of _ImpostorMinDeg or cheap-vs-physical lobe.
//   5. STANDALONE FALLBACK — meshes without the spawner's baked UV streams (a
//      plain Unity plane / quad / any static mesh) read TEXCOORD1/TEXCOORD2 back
//      as zero or garbage, which used to kill the glint (zero normal -> facing
//      gate -> 0; garbage radius -> cross-fade closed). The vertex stage now
//      VALIDATES the contract instead of trusting it: corners at exactly [-1,1]
//      AND a unit-length baked normal => contract path (bit-identical to before);
//      otherwise standalone path — radius -> 0 (the size clamp still guarantees
//      a dot and the cross-fade stays open), normal -> the mesh's own NORMAL then
//      the object's +Y axis, and the corner template + star shape come from the
//      host mesh's uv0 remapped to [-1,1] (a Unity plane is a 121-vertex grid;
//      per-vertex position normalization would collapse it onto the square's
//      boundary). Meshes without uv0 get a degenerate corner and draw nothing.
//
// CROSS-FADE — fades OUT as the real region's angular diameter grows (close-up),
// so impostor-when-far / real-geometry-when-near and the two never double-bright.
// _ImpostorFade = the angular diameter (degrees) at which the hand-off completes.
//
// COLOUR — the glint is a NEUTRAL WHITE STAR TEMPLATE (_ImpostorTex) tinted by a
// SINGLE BAKED colour (_ImpostorTint). The Overlay tooling bakes that tint as the
// ALPHA-WEIGHTED AVERAGE of the _RetroMap's RGB — Σ(rgb·a)/Σ(a) — so the black /
// transparent background (a≈0) contributes nothing and the result is the dominant
// retro colour (e.g. the eye green), never diluted toward black. No per-texel
// _RetroMap sampling here: one clean representative colour per region.
//
// LIGHTING — the MRM lobe is evaluated with the region's surface normal (baked
// per-component, bone-local so it follows gaze) × the per-eye view vector, using
// the main light + aggregated probes/LV + the per-LV-light loop. Stays DARK WHEN
// UNLIT (only glows when a light excites the lobe) — no cheat glow. The lobe
// knobs (_RetroPower/Sharpness/F0/Model) match the overlay, so the glint is the
// same retro look as the real shine.
// =============================================================================
Shader "Retro Reflective/Impostor"
{
    Properties
    {
        // Retro lobe knobs — shared with the overlay so the glint IS the same
        // retro look. The map/tint are NOT sampled here; the glint's colour is a
        // single baked average (see _ImpostorTint) over the white star shape.
        _RetroPower ("Retro Power", Range(0, 4)) = 1
        _RetroSharpness ("Retro Sharpness", Range(0, 10)) = 5
        _RetroF0 ("Retro F0", Range(0, 1)) = 0.5
        [Enum(Cheap Lobe, 0, Physical MRM, 1)] _RetroModel ("Retro Model", Float) = 1
        [Toggle] _LVPerLight ("LV Per-Light Retro", Float) = 1

        // Glint colour = white star template × this tint. The tool bakes the tint
        // as the ALPHA-WEIGHTED AVERAGE of the _RetroMap's RGB (background a=0
        // contributes nothing -> the dominant retro colour, never diluted to
        // black). [HDR] lets an authored tint exceed 1 for a hotter glint.
        [HDR] _ImpostorTint ("Impostor Tint (baked avg retro colour)", Color) = (1, 1, 1, 1)
        [NoScaleOffset] _ImpostorTex ("Impostor Shape (white star template)", 2D) = "white" {}
        _RetroImpostor ("Impostor Master", Float) = 1
        _ImpostorMinDeg ("Min Angular Diameter (deg)", Range(0.05, 45.0)) = 2
        _ImpostorMinPx ("Pixel Safety Floor (px)", Range(0, 8)) = 2
        _ImpostorFade ("Cross-Fade Angular Size (deg)", Range(0.1, 8.0)) = 2.0
        _ImpostorBias ("Camera-Ward Bias (m)", Range(0, 0.3)) = 0.002
        // Facing gate: 1 = hard-kill the glint when the region faces away (eyes /
        // face — no shine-through-head from behind). 0 = no gate, so an all-direction
        // region (e.g. a reflective belt) keeps glinting from every side. In-between
        // softly blends. Default 1 (eye-safe).
        _ImpostorFacingGate ("Facing Gate (1 = kill when facing away)", Range(0, 1)) = 1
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

        // Additive glint over the untouched source. Cull Off: the billboard's
        // screen winding depends on the camera basis, so never rely on facing.
        Blend SrcAlpha One
        ZWrite Off
        ZTest LEqual
        Cull Off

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

            uniform float4 _ImpostorTint;
            uniform sampler2D _ImpostorTex;
            uniform float _RetroImpostor;
            uniform float _ImpostorMinDeg;
            uniform float _ImpostorMinPx;
            uniform float _ImpostorFade;
            uniform float _ImpostorBias;
            uniform float _ImpostorFacingGate;

            struct appdata
            {
                float4 vertex : POSITION;   // quad corner in [-1,1] (culling proxy)
                float3 normal : NORMAL;     // mesh normal — standalone fallback only
                float2 uv     : TEXCOORD0;  // 0..1 across the quad -> _ImpostorTex
                float4 rect   : TEXCOORD1;  // region mask-uv rect (unused: colour is baked)
                float4 data   : TEXCOORD2;  // x = regionRadiusWS, yzw = region normal (bone-local)
            };

            struct v2f
            {
                float4 pos    : SV_POSITION;
                float3 posWS  : TEXCOORD0;  // region centre (world)
                float3 nWS    : TEXCOORD1;  // region normal (world)
                float2 shapeUV: TEXCOORD2;
                float2 maskUV : TEXCOORD3;  // (carried but unused — colour is baked)
                float  fade   : TEXCOORD4;
            };

            v2f vert(appdata v)
            {
                v2f o;
                // Region centre = the GO's world origin (translation column).
                float3 centerWS = mul(unity_ObjectToWorld, float4(0, 0, 0, 1)).xyz;
                float3 camPos   = _WorldSpaceCameraPos;          // per-eye under stereo
                float3 toCam    = camPos - centerWS;
                float  d        = length(toCam);

                // Camera right/up in world = view-matrix rows (per-eye under stereo).
                float3 camRight = UNITY_MATRIX_V[0].xyz;
                float3 camUp    = UNITY_MATRIX_V[1].xyz;

                // --- spawner-contract validation + standalone fallback ---
                // Builder quads carry corners at EXACTLY [-1,1] and a
                // unit-length baked region normal in TEXCOORD2. A mesh without
                // those streams (a plain plane / quad / static mesh) reads them
                // back as zero or arbitrary garbage (unbound DX slots), which
                // fails this validation, so the standalone path takes over:
                //   radius -> 0 (the size clamp still guarantees a dot; the
                //            cross-fade stays fully open — there is no real
                //            region to hand off to)
                //   normal -> the mesh's own NORMAL, then the object's +Y axis
                //   corner + star shape -> the host mesh's uv0 remapped to
                //            [-1,1] (see the corner template below)
                // Spawner quads pass through this path bit-identical.
                float2 absXY  = abs(v.vertex.xy);
                float  ext    = max(absXY.x, absXY.y);
                float3 nLocal = v.data.yzw;
                bool contract = (abs(ext - 1.0) < 1e-3)
                             && (abs(dot(nLocal, nLocal) - 1.0) < 1e-3);

                // --- size clamp: angular primary + pixel safety floor ---
                float regionR = contract ? v.data.x : 0.0;
                regionR = (regionR > 1e-6) ? regionR : 0.0;              // NaN-safe
                float tanHalfFov = unity_CameraInvProjection[1][1];      // = tan(fovY/2)
                float radAng    = d * tan(radians(_ImpostorMinDeg) * 0.5);
                float radPx     = _ImpostorMinPx * 2.0 * d * tanHalfFov / _ScreenParams.y;
                float radius    = max(regionR, max(radAng, radPx));

                // --- cross-fade: real region angular diameter vs threshold ---
                float regionAngDeg = degrees(2.0 * atan(regionR / max(d, 1e-4)));
                float half = max(_ImpostorFade * 0.5, 1e-4);
                float t    = saturate((regionAngDeg - half) / half);      // 0 far .. 1 near
                float fade = 1.0 - t * t * (3.0 - 2.0 * t);               // smoothstep out

                // --- region normal: baked (contract) -> mesh NORMAL -> object +Y.
                // The !(dot > eps) guard also catches NaN (NaN compares false). ---
                float3x3 o2w = (float3x3)unity_ObjectToWorld;
                float3 nObj;
                if (contract)
                {
                    nObj = mul(o2w, float4(nLocal, 0.0));
                }
                else
                {
                    nObj = mul(o2w, float4(v.normal, 0.0));
                    if (!(dot(nObj, nObj) > 1e-8))
                        nObj = mul(o2w, float4(0.0, 1.0, 0.0, 0.0));
                }

                // --- corner template: contract quads use [-1,1] as-is; any
                // other mesh takes its corners from its own uv0 remapped to
                // [-1,1] (affine per triangle, tiles the square exactly once —
                // a Unity plane is a 121-vertex grid, and per-vertex position
                // normalization would collapse it onto the square's boundary).
                // Meshes without uv0 get a degenerate corner and draw nothing.
                float2 corner;
                if (contract)
                {
                    corner = v.vertex.xy;
                }
                else
                {
                    corner = v.uv * 2.0 - 1.0;
                }

                // --- billboard: bias toward camera, expand along right/up ---
                float3 biasDir = (d > 1e-4) ? (toCam / d) : float3(0, 0, 1);
                float3 centerP = centerWS + biasDir * _ImpostorBias;
                float3 worldP  = centerP + (camRight * corner.x + camUp * corner.y) * radius;

                o.pos     = mul(UNITY_MATRIX_VP, float4(worldP, 1.0));
                o.posWS   = centerWS;
                o.nWS     = normalize(nObj);
                // Star shape mapped from the BILLBOARD corner: smooth per
                // fragment for any host mesh, and identical to the spawner
                // quad's uv0 on the contract path (corner == vertex position).
                o.shapeUV = corner * 0.5 + 0.5;
                o.maskUV  = lerp(v.rect.xy, v.rect.zw, v.uv);
                o.fade    = fade;
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 n = normalize(i.nWS);
                float3 p = i.posWS;
                float3 v = RetroViewDir(p);           // stereo-correct (§3.5)

                RetroInitializeSH(p);

                // Facing gate — hard-kill the ENTIRE glint when the region faces
                // away from the camera (seen from behind the head). n (region
                // normal) and v (view dir) are constant across the rigid
                // billboard, so this is a uniform object-wide kill: size- and
                // model-independent, unlike per-fragment ZTest (which only clips
                // where the head overlaps). _ImpostorFacingGate blends between no
                // gate (1.0) and the full behind-kill: 1 = eyes/face (no shine-
                // through-head), 0 = keeps glinting from every side (a belt).
                float facing = lerp(1.0, saturate(dot(n, v)), _ImpostorFacingGate);

                // Glint colour = white star template × baked average retro colour.
                float3 shape = tex2D(_ImpostorTex, i.shapeUV).rgb;
                float3 tintedPower = _ImpostorTint * (shape * _RetroPower * i.fade * _RetroImpostor) * facing;

                // (a) ForwardBase main light
                float3 l = RetroMainLightDir(p);
                float3 retro = RetroEvaluateLight(n, v, l, _LightColor0.rgb, _RetroF0) * tintedPower;
                // (b) Aggregated probes / LV baked volumes
                retro += RetroMRMAggregated(n, v, _RetroF0) * tintedPower;
                // (c) Per-LV-light loop (parametric point/spot volumes)
                retro += RetroLVPerLightRetro(n, v, p, tintedPower, _RetroF0);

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
            Cull Off

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_fwdadd

            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            #include "RetroReflectiveCore.cginc"

            uniform float4 _ImpostorTint;
            uniform sampler2D _ImpostorTex;
            uniform float _RetroImpostor;
            uniform float _ImpostorMinDeg;
            uniform float _ImpostorMinPx;
            uniform float _ImpostorFade;
            uniform float _ImpostorBias;
            uniform float _ImpostorFacingGate;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;     // mesh normal — standalone fallback only
                float2 uv     : TEXCOORD0;
                float4 rect   : TEXCOORD1;
                float4 data   : TEXCOORD2;
            };

            struct v2f
            {
                float4 pos    : SV_POSITION;
                float3 posWS  : TEXCOORD0;
                float3 nWS    : TEXCOORD1;
                float2 shapeUV: TEXCOORD2;
                float2 maskUV : TEXCOORD3;
                float  fade   : TEXCOORD4;
                UNITY_SHADOW_COORDS(5)
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                float3 centerWS = mul(unity_ObjectToWorld, float4(0, 0, 0, 1)).xyz;
                float3 camPos   = _WorldSpaceCameraPos;
                float3 toCam    = camPos - centerWS;
                float  d        = length(toCam);
                float3 camRight = UNITY_MATRIX_V[0].xyz;
                float3 camUp    = UNITY_MATRIX_V[1].xyz;

                // Contract validation + standalone fallback (see ForwardBase).
                float2 absXY  = abs(v.vertex.xy);
                float  ext    = max(absXY.x, absXY.y);
                float3 nLocal = v.data.yzw;
                bool contract = (abs(ext - 1.0) < 1e-3)
                             && (abs(dot(nLocal, nLocal) - 1.0) < 1e-3);

                float regionR = contract ? v.data.x : 0.0;
                regionR = (regionR > 1e-6) ? regionR : 0.0;
                float tanHalfFov = unity_CameraInvProjection[1][1];
                float radAng     = d * tan(radians(_ImpostorMinDeg) * 0.5);
                float radPx      = _ImpostorMinPx * 2.0 * d * tanHalfFov / _ScreenParams.y;
                float radius     = max(regionR, max(radAng, radPx));

                float regionAngDeg = degrees(2.0 * atan(regionR / max(d, 1e-4)));
                float half = max(_ImpostorFade * 0.5, 1e-4);
                float t    = saturate((regionAngDeg - half) / half);
                float fade = 1.0 - t * t * (3.0 - 2.0 * t);

                float3x3 o2w = (float3x3)unity_ObjectToWorld;
                float3 nObj;
                if (contract)
                {
                    nObj = mul(o2w, float4(nLocal, 0.0));
                }
                else
                {
                    nObj = mul(o2w, float4(v.normal, 0.0));
                    if (!(dot(nObj, nObj) > 1e-8))
                        nObj = mul(o2w, float4(0.0, 1.0, 0.0, 0.0));
                }

                float2 corner;
                if (contract)
                {
                    corner = v.vertex.xy;
                }
                else
                {
                    corner = v.uv * 2.0 - 1.0;   // uv0 remapped (see ForwardBase)
                }

                float3 biasDir = (d > 1e-4) ? (toCam / d) : float3(0, 0, 1);
                float3 centerP = centerWS + biasDir * _ImpostorBias;
                float3 worldP  = centerP + (camRight * corner.x + camUp * corner.y) * radius;

                o.pos     = mul(UNITY_MATRIX_VP, float4(worldP, 1.0));
                o.posWS   = centerWS;
                o.nWS     = normalize(nObj);
                o.shapeUV = corner * 0.5 + 0.5;   // billboard-corner mapped (see ForwardBase)
                o.maskUV  = lerp(v.rect.xy, v.rect.zw, v.uv);
                o.fade    = fade;
                UNITY_TRANSFER_SHADOW(o, o.shapeUV);
                return o;
            }

            fixed4 frag(v2f i) : SV_Target
            {
                float3 n = normalize(i.nWS);
                float3 p = i.posWS;
                float3 v = RetroViewDir(p);

                float3 l = RetroMainLightDir(p);
                UNITY_LIGHT_ATTENUATION(att, i, p);
                float3 lightIrradiance = _LightColor0.rgb * att;

                // Facing gate (see ForwardBase) — optional object-wide behind-kill.
                float facing = lerp(1.0, saturate(dot(n, v)), _ImpostorFacingGate);

                // Glint colour = white star template × baked average retro colour.
                float3 shape = tex2D(_ImpostorTex, i.shapeUV).rgb;
                float3 tintedPower = _ImpostorTint * (shape * _RetroPower * i.fade * _RetroImpostor) * facing;

                float3 retro = RetroEvaluateLight(n, v, l, lightIrradiance, _RetroF0) * tintedPower;
                return fixed4(retro, 1.0);
            }
            ENDCG
        }
    }

    Fallback Off
}