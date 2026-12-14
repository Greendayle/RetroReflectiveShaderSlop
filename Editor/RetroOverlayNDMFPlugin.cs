// =============================================================================
// RetroOverlayNDMFPlugin.cs — NDMF build-time integration (PLAN §3.6, 3.4)
// =============================================================================
// Registers an NDMF pass that, during the avatar build, finds every
// RetroOverlayTarget marker on the (cloned) avatar and applies the retro overlay
// via RetroOverlayBuilder on the build-time copy. The SOURCE prefab's mesh /
// material / transform are never modified; the marker component is stripped from
// the built avatar. Editor-only (runs in the build pipeline, never in-game).
//
// OPTIONAL integration: this whole file compiles only when the NDMF package is
// installed — the editor asmdef defines RETRO_NDMF (versionDefines) when
// "nadena.dev.ndmf" resolves. In projects without NDMF/Modular Avatar (e.g.
// VRChat worlds) it compiles to nothing; the standalone Overlay Builder is
// unaffected and the console stays clean.
// =============================================================================
#if RETRO_NDMF
using nadena.dev.ndmf;
using UnityEngine;

[assembly: ExportsPlugin(typeof(RetroReflective.RetroOverlayPlugin))]

namespace RetroReflective
{
    public class RetroOverlayPlugin : Plugin<RetroOverlayPlugin>
    {
        protected override void Configure()
        {
            // Transforming = general-purpose phase where avatar transforms run;
            // we generate the overlay renderers here on the build-time copy.
            InPhase(BuildPhase.Transforming).Run("Retro Reflective Overlay Build", ctx =>
            {
                GameObject root = ctx.AvatarRootObject;
                if (root == null) return;
                RetroOverlayTarget[] markers = root.GetComponentsInChildren<RetroOverlayTarget>(true);
                foreach (RetroOverlayTarget marker in markers)
                {
                    try
                    {
                        ApplyMarker(marker);
                    }
                    catch (System.Exception e)
                    {
                        Debug.LogError("[RetroOverlay] build pass failed on marker '" + marker.name + "': " + e.Message);
                    }
                    finally
                    {
                        if (marker.removeAtBuild)
                            UnityEngine.Object.DestroyImmediate(marker);
                    }
                }
            });
        }

        private static void ApplyMarker(RetroOverlayTarget marker)
        {
            if (marker.settings == null) marker.settings = new RetroOverlaySettings();
            if (marker.settings.overlayMaterial == null)
            {
                Debug.LogWarning("[RetroOverlay] marker '" + marker.name +
                                 "' has no overlayMaterial assigned; skipped (assign a Retro Reflective/Overlay material).");
                return;
            }
            Renderer target = marker.ResolveTarget();
            if (target == null)
            {
                Debug.LogWarning("[RetroOverlay] marker '" + marker.name +
                                 "' has no target renderer (set 'target' or put a renderer on its GameObject); skipped.");
                return;
            }

            RetroOverlayBuildResult res;
            SkinnedMeshRenderer smr = target as SkinnedMeshRenderer;
            if (smr != null) res = RetroOverlayBuilder.Build(smr, marker.settings);
            else res = RetroOverlayBuilder.Build((MeshRenderer)target, marker.settings);

            Debug.Log("[RetroOverlay] built overlay for '" + target.name + "': kept " +
                      res.region.keptTriangles + "/" + res.region.totalTriangles + " triangles.");
        }
    }
}
#endif // RETRO_NDMF