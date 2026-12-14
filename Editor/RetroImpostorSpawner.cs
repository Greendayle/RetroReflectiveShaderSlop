// =============================================================================
// RetroImpostorSpawner.cs — distance-impostor tooling (PLAN §3.7, increment 3.5)
// =============================================================================
// Consumes the Overlay Builder's culled mesh and spawns one camera-facing
// billboard quad per CONNECTED SHINE REGION (two eyes -> two quads -> two dots,
// cat-eye-shine style). Each quad is parented to the region's dominant bone so it
// follows gaze/movement for free, and carries everything the RetroImpostor
// vertex/fragment stages need in its UV channels:
//
//   uv0 (TEXCOORD0) : quad corner 0..1            -> samples _ImpostorTex (the
//                     neutral WHITE STAR TEMPLATE; colour comes from the tint)
//   uv1 (TEXCOORD1) : region mask-uv rect — VESTIGIAL. The glint colour is a
//                     single baked average tint (_ImpostorTint), so the shader
//                     no longer samples _RetroMap per-texel; the rect is carried
//                     but unused.
//   uv2 (TEXCOORD2) : x = region radius (world m), yzw = region surface normal
//                     in BONE-LOCAL space (so the lobe follows gaze)
//
// Material colour: the tool bakes _ImpostorTint = the ALPHA-WEIGHTED AVERAGE of
// the overlay _RetroMap's RGB (Σ(rgb·a)/Σ(a)), so the black background never
// drags the glint toward black — it gets the dominant retro colour (eye green).
//
// The quad's own vertices sit at +/-1 purely as a frustum-culling proxy; the
// rendered size is the distance-clamped radius computed in the shader. Source
// mesh / material / transform are never modified. Editor-only (build-time tool).
// =============================================================================
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RetroReflective
{
    public static class RetroImpostorSpawner
    {
        /// <summary>Spawn one billboard per connected shine region. Returns the GOs.
        /// Quad meshes stay in-memory (NDMF build-time behaviour).</summary>
        public static List<GameObject> Spawn(Mesh overlayMesh, Transform srcXform,
                                             Transform[] bones, RetroRegionInfo region,
                                             RetroOverlaySettings s)
        {
            return Spawn(overlayMesh, srcXform, bones, region, s, null, null);
        }

        /// <summary>Spawn with each billboard quad persisted as a .asset file inside
        /// <paramref name="meshAssetFolder"/> (authoring window). Null/empty folder =
        /// in-memory quads. <paramref name="createdMeshAssetPaths"/>, when non-null,
        /// receives the persisted quad asset paths.</summary>
        public static List<GameObject> Spawn(Mesh overlayMesh, Transform srcXform,
                                             Transform[] bones, RetroRegionInfo region,
                                             RetroOverlaySettings s,
                                             string meshAssetFolder, List<string> createdMeshAssetPaths)
        {
            var result = new List<GameObject>();
            if (overlayMesh == null || srcXform == null) return result;
            if (!overlayMesh.isReadable)
            {
                Debug.LogWarning("[RetroImpostorSpawner] overlay mesh is not readable — impostor skipped " +
                                 "(region limiting/mask bake were unavailable).");
                return result;
            }

            Vector3[] verts = overlayMesh.vertices;

            // Mask-channel UVs (same channel the builder cull / shader sample use).
            List<Vector2> uvMask = new List<Vector2>(verts.Length);
            overlayMesh.GetUVs(s.maskUvChannel, uvMask);
            bool hasUv = uvMask.Count == verts.Length;
            if (!hasUv)
            {
                Debug.LogWarning("[RetroImpostorSpawner] UV channel " + s.maskUvChannel +
                                 " unreadable — impostor mask rect falls back to full 0..1.");
            }

            // Gather kept triangles (all submeshes) as vertex-index triples.
            var tris = new List<int[]>();
            int subCount = overlayMesh.subMeshCount;
            for (int sub = 0; sub < subCount; sub++)
            {
                int[] t = overlayMesh.GetTriangles(sub);
                for (int k = 0; k + 2 < t.Length; k += 3)
                    tris.Add(new int[] { t[k], t[k + 1], t[k + 2] });
            }
            if (tris.Count == 0)
            {
                Debug.LogWarning("[RetroImpostorSpawner] no kept triangles — nothing to spawn.");
                return result;
            }

            // --- connected components (union-find over triangles sharing a vertex) ---
            int n = tris.Count;
            int[] uf = new int[n];
            for (int i = 0; i < n; i++) uf[i] = i;
            var vertToTris = new Dictionary<int, List<int>>();
            for (int ti = 0; ti < n; ti++)
                for (int k = 0; k < 3; k++)
                {
                    List<int> lst;
                    if (!vertToTris.TryGetValue(tris[ti][k], out lst))
                    { lst = new List<int>(); vertToTris[tris[ti][k]] = lst; }
                    lst.Add(ti);
                }
            foreach (KeyValuePair<int, List<int>> kv in vertToTris)
                for (int a = 1; a < kv.Value.Count; a++)
                    Union(uf, kv.Value[0], kv.Value[a]);

            var compTris = new Dictionary<int, List<int>>();
            for (int ti = 0; ti < n; ti++)
            {
                int r = Find(uf, ti);
                List<int> lst;
                if (!compTris.TryGetValue(r, out lst)) { lst = new List<int>(); compTris[r] = lst; }
                lst.Add(ti);
            }

            // Bone weights for per-component dominant-bone voting.
            List<BoneWeight> weights = null;
            if (bones != null && bones.Length > 0)
            {
                weights = new List<BoneWeight>(verts.Length);
                overlayMesh.GetBoneWeights(weights);
                if (weights.Count != verts.Length) weights = null;
            }

            Material mat = ResolveMaterial(s);
            if (mat == null)
            {
                Debug.LogWarning("[RetroImpostorSpawner] could not resolve an impostor material — skipped.");
                return result;
            }

            Matrix4x4 l2w = srcXform.localToWorldMatrix;
            int compIndex = 0;
            foreach (KeyValuePair<int, List<int>> comp in compTris)
            {
                List<int> triList = comp.Value;

                // Unique vertices of this component.
                var vset = new HashSet<int>();
                foreach (int ti in triList)
                    for (int k = 0; k < 3; k++) vset.Add(tris[ti][k]);

                // Centroid + radius (object space) and the world-space radius.
                Vector3 cSum = Vector3.zero;
                foreach (int vi in vset) cSum += verts[vi];
                Vector3 centerObj = cSum / Mathf.Max(1, vset.Count);
                Vector3 centerWS = l2w.MultiplyPoint(centerObj);
                float radiusWS = 0f;
                foreach (int vi in vset)
                {
                    float d = (l2w.MultiplyPoint(verts[vi]) - centerWS).sqrMagnitude;
                    if (d > radiusWS) radiusWS = d;
                }
                radiusWS = Mathf.Sqrt(radiusWS);

                // Area-weighted average normal (object space) -> world.
                Vector3 nSum = Vector3.zero;
                foreach (int ti in triList)
                {
                    int a = tris[ti][0], b = tris[ti][1], c = tris[ti][2];
                    nSum += Vector3.Cross(verts[b] - verts[a], verts[c] - verts[a]);
                }
                Vector3 normalObj = nSum.sqrMagnitude > 1e-12f ? nSum.normalized : Vector3.forward;
                Vector3 normalWS = l2w.MultiplyVector(normalObj);
                if (normalWS.sqrMagnitude < 1e-9f) normalWS = Vector3.forward;
                normalWS.Normalize();

                // Mask-uv rect = bbox of the component's triangle vertex UVs.
                Vector4 rect = new Vector4(0f, 0f, 1f, 1f);
                if (hasUv)
                {
                    float minX = float.MaxValue, minY = float.MaxValue;
                    float maxX = float.MinValue, maxY = float.MinValue;
                    foreach (int ti in triList)
                        for (int k = 0; k < 3; k++)
                        {
                            Vector2 uv = uvMask[tris[ti][k]];
                            if (uv.x < minX) minX = uv.x;
                            if (uv.y < minY) minY = uv.y;
                            if (uv.x > maxX) maxX = uv.x;
                            if (uv.y > maxY) maxY = uv.y;
                        }
                    rect = new Vector4(minX, minY, maxX, maxY);
                }

                // Dominant bone for this component (vote among its vertices).
                int domIdx = VoteDominantBone(weights, vset);
                Transform parent = (domIdx >= 0 && bones != null && domIdx < bones.Length && bones[domIdx] != null)
                    ? bones[domIdx] : srcXform.parent;

                // Normal into the parent's (bone's) local space so it follows gaze.
                Vector3 normalLocal = normalWS;
                if (parent != null && domIdx >= 0 && bones != null && domIdx < bones.Length && bones[domIdx] != null)
                {
                    Matrix4x4 boneInv = bones[domIdx].worldToLocalMatrix;
                    Vector3 nl = boneInv.MultiplyVector(normalWS);
                    if (nl.sqrMagnitude > 1e-9f) normalLocal = nl.normalized;
                }

                // --- build the billboard quad GO ---
                string goName = srcXform.name + "_RetroImpostor" + (compTris.Count > 1 ? ("_" + compIndex) : "");
                Mesh quad = BuildQuadMesh(radiusWS, normalLocal, rect);
                // Persist the quad as a real asset (window workflow) so the
                // MeshFilter reference survives saves/reloads/uploads. In-memory
                // quads (NDMF) are fine — the build bundles them immediately.
                if (!string.IsNullOrEmpty(meshAssetFolder))
                {
                    string quadPath = RetroOverlayBuilder.PersistMeshAsset(quad, meshAssetFolder, goName);
                    if (createdMeshAssetPaths != null) createdMeshAssetPaths.Add(quadPath);
                }
                var go = new GameObject(goName);
                go.transform.SetParent(parent, false);
                go.transform.localRotation = Quaternion.identity;
                go.transform.localScale = Vector3.one;
                go.transform.position = centerWS;

                var mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = quad;
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = ShadowCastingMode.Off;   // a glow must not occlude
                mr.receiveShadows = false;
                mr.probeAnchor = go.transform;

                result.Add(go);
                compIndex++;
            }

            Debug.Log("[RetroImpostorSpawner] spawned " + result.Count + " impostor billboard(s) for '" +
                      srcXform.name + "' (" + tris.Count + " kept triangles, " + compTris.Count + " region(s)).");
            return result;
        }

        // ---------------------------------------------------------------------

        static Mesh BuildQuadMesh(float radiusWS, Vector3 normalLocal, Vector4 rect)
        {
            var m = new Mesh { name = "RetroImpostorQuad" };
            // Corner vertices at +/-1 (culling proxy); the shader billboards from the
            // GO origin using these as [-1,1] offsets scaled by the clamped radius.
            m.vertices = new Vector3[]
            {
                new Vector3(-1f, -1f, 0f),
                new Vector3( 1f, -1f, 0f),
                new Vector3( 1f,  1f, 0f),
                new Vector3(-1f,  1f, 0f),
            };
            m.SetUVs(0, new List<Vector3>
            {
                new Vector3(0f, 0f, 0f), new Vector3(1f, 0f, 0f),
                new Vector3(1f, 1f, 0f), new Vector3(0f, 1f, 0f),
            });
            var rect4 = new List<Vector4>();
            var data4 = new List<Vector4>();
            for (int i = 0; i < 4; i++)
            {
                rect4.Add(rect);
                data4.Add(new Vector4(radiusWS, normalLocal.x, normalLocal.y, normalLocal.z));
            }
            m.SetUVs(1, rect4);
            m.SetUVs(2, data4);
            m.triangles = new int[] { 0, 1, 2, 0, 2, 3 };
            return m;
        }

        static Material ResolveMaterial(RetroOverlaySettings s)
        {
            Material mat;
            if (s.impostorMaterial != null)
            {
                mat = s.impostorMaterial;
            }
            else
            {
                Shader shader = Shader.Find("Retro Reflective/Impostor");
                if (shader == null) return null;
                mat = new Material(shader);
                mat.name = (s.overlayMaterial != null ? s.overlayMaterial.name : "Retro") + "_Impostor";
                // Carry the MODEL + LV gate over from the overlay material. The
                // retro-LOOK knobs (power/sharpness/F0) are NOT copied here — they
                // come from the window sliders via ApplyKnobs, so the impostor's
                // glint is tunable independently of the overlay. The colour is not
                // copied either — it is baked below as the average tint.
                // NOTE: deliberately NOT CopyPropertiesFromMaterial — that replaces the
                // destination's whole property set with the overlay's, which wipes
                // impostor-only properties (_ImpostorTex -> null, _ImpostorFacingGate
                // -> 0) and afterwards makes SetTexture silently stop sticking on the
                // material. Explicit per-knob copies avoid both failures.
                if (s.overlayMaterial != null)
                {
                    mat.SetFloat("_RetroModel", s.overlayMaterial.GetFloat("_RetroModel"));
                    mat.SetFloat("_LVPerLight", s.overlayMaterial.GetFloat("_LVPerLight"));
                }
            }
            ApplyKnobs(mat, s);
            return mat;
        }

        static void ApplyKnobs(Material mat, RetroOverlaySettings s)
        {
            // NEUTRAL WHITE STAR TEMPLATE — its colour comes entirely from the
            // baked tint below, never from the shape texture. Default to the
            // bundled diamond-star when none is assigned (so an unconfigured
            // impostor still renders a star, tinted by the mask's average colour).
            Texture shape = s.impostorShape;
            if (shape == null) shape = LoadDefaultStarTemplate();
            if (shape != null) mat.SetTexture("_ImpostorTex", shape);

            // Glint colour = ALPHA-WEIGHTED AVERAGE of the retro map's RGB:
            //     avg = Σ(rgb·a) / Σ(a)
            // Weighting by alpha makes the black / transparent background (a≈0)
            // contribute nothing, so the result is the dominant retro colour (the
            // eye green) instead of being diluted toward black by the empty area.
            Color avg = ComputeAverageRetroColor(s.overlayMaterial);
            mat.SetColor("_ImpostorTint", avg);
            Debug.Log("[RetroImpostorSpawner] baked impostor tint (alpha-weighted avg retro colour) = " + avg);

            // Retro-look knobs from the window sliders (authoritative for the
            // impostor, auto-created OR assigned). The window persists these to
            // the .mat asset via SetDirty + SaveAssets after the build.
            mat.SetFloat("_RetroPower", s.impostorPower);
            mat.SetFloat("_RetroSharpness", s.impostorSharpness);
            mat.SetFloat("_RetroF0", s.impostorF0);

            mat.SetFloat("_ImpostorMinDeg", s.impostorMinDeg);
            mat.SetFloat("_ImpostorMinPx", s.impostorMinPx);
            mat.SetFloat("_ImpostorFade", s.impostorFadeDeg);
            mat.SetFloat("_ImpostorBias", s.impostorBias);
            // Behind-kill: eye-safe by default (1); all-direction regions (belt) opt
            // out via the settings/window slider. Never left at the shader default
            // only — a shipped impostor must be explicitly behind-safe.
            mat.SetFloat("_ImpostorFacingGate", s.impostorFacingGate);
            mat.SetFloat("_RetroImpostor", 1f);
        }

        // Bundled neutral (white/grey, no hue) star template so the glint reads as
        // a star even when impostorShape is unassigned; the tint supplies colour.
        // The template ships inside this package. Resolve it from the package path,
        // falling back to a legacy project path, then a name-based search, so the
        // impostor still gets a template even if the bundled asset is relocated.
        // internal: the Overlay Builder window pre-loads the same texture into its
        // shape field so the field never starts empty.
        internal static Texture LoadDefaultStarTemplate()
        {
            string[] candidates = new string[] {
                "Packages/com.retrorefleciveslop.shaders/Textures/Impostor_DiamondStar.png",
                "Assets/RetroReflective/Textures/Impostor_DiamondStar.png",
            };
            foreach (string path in candidates)
            {
                Texture t = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture>(path);
                if (t != null) return t;
            }
            // Last resort: locate by name anywhere in the project or packages.
            string[] guids = UnityEditor.AssetDatabase.FindAssets("Impostor_DiamondStar t:Texture2D");
            if (guids.Length > 0)
                return UnityEditor.AssetDatabase.LoadAssetAtPath<Texture>(
                    UnityEditor.AssetDatabase.GUIDToAssetPath(guids[0]));
            return null;
        }

        static Color ComputeAverageRetroColor(Material overlayMat)
        {
            if (overlayMat == null) return Color.white;
            return ComputeAverageRetroColor(overlayMat.GetTexture("_RetroMap") as Texture2D);
        }

        // Alpha-weighted average colour of a retro mask: background (a=0) is
        // skipped, so the mean reflects the shining region, not the empty area.
        // double accumulators keep precision on large masks (e.g. 2048²/4096²).
        static Color ComputeAverageRetroColor(Texture2D map)
        {
            if (map == null) return Color.white;
            Color32[] px;
            try { px = map.GetPixels32(); }
            catch (System.Exception) { px = null; }   // texture not readable
            if (px == null || px.Length == 0)
            {
                Debug.LogWarning("[RetroImpostorSpawner] retro map '" + map.name +
                                 "' is not readable — impostor tint falls back to white. " +
                                 "Enable Read/Write on the texture to bake its average colour.");
                return Color.white;
            }
            const float inv = 1f / 255f;
            double sr = 0, sg = 0, sb = 0, sa = 0;
            for (int i = 0; i < px.Length; i++)
            {
                Color32 c = px[i];
                float a = c.a * inv;
                if (a <= 0f) continue;                 // background contributes nothing
                sr += c.r * inv * a;
                sg += c.g * inv * a;
                sb += c.b * inv * a;
                sa += a;
            }
            if (sa <= 1e-9) return Color.white;        // fully transparent mask
            Color avg = new Color((float)(sr / sa), (float)(sg / sa), (float)(sb / sa), 1f);
            // The mask is an sRGB (Color) texture. In a LINEAR project the overlay
            // samples it through the sampler's automatic sRGB->linear decode, so its
            // shine is the LINEAR green. Convert the baked tint the same way and the
            // glint matches the real shine EXACTLY — seamless cross-fade, no
            // brightness pop at the hand-off. (Gamma projects pass values through
            // unchanged, so no conversion there.)
            if (UnityEditor.PlayerSettings.colorSpace == ColorSpace.Linear)
                avg = new Color(SrgbToLinear(avg.r), SrgbToLinear(avg.g), SrgbToLinear(avg.b), 1f);
            return avg;
        }

        // sRGB -> linear, matching the texture-sampler decode in a linear project.
        static float SrgbToLinear(float c)
        {
            return c <= 0.04045f ? c / 12.92f : Mathf.Pow((c + 0.055f) / 1.055f, 2.4f);
        }

        static int VoteDominantBone(List<BoneWeight> weights, HashSet<int> vset)
        {
            if (weights == null) return -1;
            var votes = new Dictionary<int, int>();
            foreach (int vi in vset)
            {
                if (vi < 0 || vi >= weights.Count) continue;
                BoneWeight w = weights[vi];
                int[] idx = new int[] { w.boneIndex0, w.boneIndex1, w.boneIndex2, w.boneIndex3 };
                float[] wt = new float[] { w.weight0, w.weight1, w.weight2, w.weight3 };
                float best = -1f; int bestIdx = -1;
                for (int k = 0; k < 4; k++)
                    if (wt[k] > best) { best = wt[k]; bestIdx = idx[k]; }
                if (bestIdx >= 0)
                {
                    int c;
                    votes.TryGetValue(bestIdx, out c);
                    votes[bestIdx] = c + 1;
                }
            }
            int dominant = -1, most = -1;
            foreach (KeyValuePair<int, int> kv in votes)
                if (kv.Value > most) { most = kv.Value; dominant = kv.Key; }
            return dominant;
        }

        static int Find(int[] parent, int x)
        {
            while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; }
            return x;
        }

        static void Union(int[] parent, int a, int b)
        {
            int ra = Find(parent, a), rb = Find(parent, b);
            if (ra != rb) parent[ra] = rb;
        }
    }
}