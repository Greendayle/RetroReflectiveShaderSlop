// =============================================================================
// RetroOverlayTarget.cs — build-time marker (RUNTIME MonoBehaviour)
// =============================================================================
// Place this on an avatar GameObject (or the target renderer's GameObject) to
// declare "apply a retro overlay here at build/upload time." NDMF reads these
// markers during the avatar build and applies overlays on the build-time copy,
// so the SOURCE prefab's mesh/material are never modified. The marker itself is
// config, not shading; it is stripped from the built avatar (removeAtBuild).
// =============================================================================
using UnityEngine;

namespace RetroReflective
{
    [DisallowMultipleComponent]
    public class RetroOverlayTarget : MonoBehaviour
    {
        [Tooltip("Overlay configuration — APPLIED BY THE NDMF BUILD PASS at Build & Test time. " +
                 "This component is pure configuration: inert in the editor and at runtime, and " +
                 "without NDMF use the menu Retro Reflective → Overlay Builder instead. " +
                 "The _RetroMap MASK is the primary region mechanism.")]
        public RetroOverlaySettings settings = new RetroOverlaySettings();

        [Tooltip("Renderer to overlay. If left empty, uses this GameObject's own SkinnedMeshRenderer / MeshRenderer.")]
        public Renderer target;

        [Tooltip("Strip this marker from the built avatar at build time (recommended).")]
        public bool removeAtBuild = true;

        /// <summary>Resolve the renderer to overlay: explicit target, else this GO's renderer.</summary>
        public Renderer ResolveTarget()
        {
            if (target != null) return target;
            Renderer r = GetComponent<SkinnedMeshRenderer>();
            if (r == null) r = GetComponent<MeshRenderer>();
            return r;
        }
    }
}