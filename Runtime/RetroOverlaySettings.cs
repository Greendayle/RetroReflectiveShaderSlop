// =============================================================================
// RetroOverlaySettings.cs — shared overlay config types (RUNTIME assembly)
// =============================================================================
// Lives outside any Editor/ folder so the RetroOverlayTarget marker (a runtime
// MonoBehaviour) can serialize these on avatars/prefabs, and so NDMF build-time
// code (editor assembly) can read them. The builder/window (editor) reference
// these types; editor assemblies reference runtime assemblies by default.
// =============================================================================
using System.Collections.Generic;
using UnityEngine;

namespace RetroReflective
{
    /// <summary>How the overlay region is limited (optional pre-filter).</summary>
    public enum RetroRegionMode
    {
        Whole = 0,
        BoneRegion = 1,
        UvRect = 2,
    }

    /// <summary>Which channel of the retro map carries the mask.</summary>
    public enum RetroMaskChannel
    {
        Alpha = 0,
        RgbMax = 1,
    }

    /// <summary>What a Build produces: the overlay mesh, the distance-impostor
    /// billboards, or both. Respected by the editor window AND the NDMF build-time
    /// processor (both drive RetroOverlayBuilder with these settings).</summary>
    public enum RetroBuildMode
    {
        Overlay = 0,
        Impostor = 1,
        Both = 2,
    }

    /// <summary>Per-overlay parameters. The `_RetroMap` MASK is the primary
    /// region mechanism (baked into geometry at build); region modes are optional
    /// pre-filters.</summary>
    [System.Serializable]
    public class RetroOverlaySettings
    {
        // Default is Whole + cullByMask: the mask alone defines the region
        // (mask-primary). Bone/UV modes are optional pre-filters.
        public RetroRegionMode regionMode = RetroRegionMode.Whole;
        public List<string> boneNames = new List<string>();
        // A vertex is "in the bone region" when ANY target bone carries weight
        // strictly above this threshold — NOT when the bone is dominant (avatar
        // eye areas are only partially weighted to the eye bone). 0 = any nonzero.
        public float boneWeightThreshold = 0.0f;
        public Vector4 uvRect = new Vector4(0f, 0f, 1f, 1f);
        public bool cullByMask = true;
        public int maskUvChannel = 0;
        public RetroMaskChannel maskChannel = RetroMaskChannel.Alpha;
        public float maskThreshold = 0.02f;
        public Material overlayMaterial;

        // --- Build mode + Distance impostor (§3.7) ---
        // buildMode selects what a Build produces: the overlay mesh only, the
        // impostor billboards only, or both. One camera-facing billboard per
        // connected shine region (two eyes -> two dots), bone-parented so it
        // follows gaze, angular-size clamped so the glint survives distance.
        // Source geometry untouched.
        public RetroBuildMode buildMode = RetroBuildMode.Both;
        public Material impostorMaterial;   // null = auto-created (copies the retro look from overlayMaterial)
        public Texture impostorShape;       // _ImpostorTex: star / halo / diamond shape (null = plain quad)
        // Impostor retro-look knobs (window sliders). The impostor's own
        // _RetroPower / _RetroSharpness / _RetroF0 — applied in ApplyKnobs to the
        // impostor material (auto-created AND assigned) and persisted to the .mat.
        // Defaults match the shader defaults so the glint starts consistent.
        public float impostorPower = 1f;       // _RetroPower    (shader Range 0..4)
        public float impostorSharpness = 5f;   // _RetroSharpness (shader Range 0..10)
        public float impostorF0 = 0.5f;        // _RetroF0        (shader Range 0..1)
        public float impostorMinDeg = 2f;   // min angular diameter (deg) — the distance guarantee (primary)
        public float impostorMinPx = 2f;      // pixel safety floor (0 = off) — backstop for low-PPD headsets
        public float impostorFadeDeg = 2.0f;  // real-region angular diameter (deg) where the hand-off completes
        public float impostorBias = 0.002f;   // billboard push toward camera (m); ZTest LEqual occludes it behind
        public float impostorFacingGate = 1f; // 1 = kill the glint when the region faces away (eyes/face);
                                              // 0 = keep glinting from every side (all-direction region, e.g. belt)
    }
}