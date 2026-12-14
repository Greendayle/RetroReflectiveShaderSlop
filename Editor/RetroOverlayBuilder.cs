// =============================================================================
// RetroOverlayBuilder.cs — generic Retro-Overlay Builder core (PLAN §3.6)
// =============================================================================
// Applies the retro look to ANY mesh/material non-destructively: duplicates
// geometry (never shading), limits it to a region, optionally culls triangles
// whose retro mask is ~0 (build-time mask bake), and attaches a rig-sharing
// overlay renderer with the retro-only additive material. The source mesh,
// material and transform are never modified.
//
// Pipeline (PLAN §3.6 steps 2-5):
//   1. Instantiate(sourceMesh) — verified to preserve skin weights + bind
//      poses. Filtering then runs on the COPY and only rewrites the triangle
//      list, so every vertex (and its weights/bind pose) stays valid by
//      construction (PLAN: triangle filtering keeps all vertices).
//   2. Region limiting:
//        BoneRegion — keep triangles with any vertex whose dominant bone is in
//                     a target bone-name set (eyes/attachments). Dominant-bone
//                     membership is the discrete form of bone proximity. A mesh
//                     that merely references the bone (e.g. a dress that lists
//                     the avatar's eye bones) but never weights a vertex to it
//                     yields an EMPTY region — correct "no effect" behaviour.
//        UvRect     — keep triangles whose centroid UV (channel 0) falls in a
//                     rect (clothing/props).
//        Whole      — no region limiting.
//   3. Mask-bake cull (optional): sample the overlay material's _RetroMap at
//      each triangle CENTROID uv (average of the three vertex uvs) and drop
//      triangles below threshold. Pure performance: with additive + ZWrite Off
//      those triangles could only ever add nothing.
//   4. Attach: new SkinnedMeshRenderer (shares bones/root bone/bind poses) or
//      MeshRenderer, retro-only additive material, local transform copied from
//      the source. shadowCastingMode Off on the static path (glow must not
//      occlude).
//
// Non-readable source meshes (VRChat shipping optimization): filtering needs
// readable geometry; when absent the overlay falls back to the WHOLE mesh and
// lets the shader-side _RetroMap mask do the region work (additive mask=0 adds
// nothing). RegionInfo then stays default and the tool logs a warning.
//
// RegionInfo (center/radius/dominant bone) is reported for the distance
// impostor tooling (§3.7), which parents billboards to that bone.
// =============================================================================
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace RetroReflective
{
    /// <summary>Region geometry, reported for impostor spawn tooling (§3.7).</summary>
    public struct RetroRegionInfo
    {
        public Vector3 centerObjectSpace;
        public float radius;
        public int dominantBoneIndex;    // index into source bones (-1 = none)
        public string dominantBoneName;
        public int keptTriangles;
        public int totalTriangles;
        public bool filtered;            // false = mesh unreadable, whole-mesh fallback
    }

    public class RetroOverlayBuildResult
    {
        public GameObject overlayGO;
        public Mesh overlayMesh;
        public RetroRegionInfo region;
        public bool skinned;
        public List<GameObject> impostorGOs;   // distance-impostor billboards (§3.7), null if not spawned
        public List<string> meshAssetPaths;    // generated mesh .asset paths (window workflow); null = in-memory (NDMF)
    }

    public static class RetroOverlayBuilder
    {
        /// <summary>Build a retro overlay for a skinned source renderer. Generated
        /// meshes stay in-memory (NDMF build-time behaviour).</summary>
        public static RetroOverlayBuildResult Build(SkinnedMeshRenderer source, RetroOverlaySettings s)
        {
            return Build(source, s, null);
        }

        /// <summary>Build with generated meshes persisted as .asset files inside
        /// <paramref name="meshAssetFolder"/> (authoring window). Null/empty folder =
        /// in-memory meshes, identical to the two-argument overload.</summary>
        public static RetroOverlayBuildResult Build(SkinnedMeshRenderer source, RetroOverlaySettings s, string meshAssetFolder)
        {
            if (source == null) throw new System.ArgumentNullException("source");
            if (s == null) throw new System.ArgumentNullException("settings");
            if (s.overlayMaterial == null)
                throw new System.ArgumentException("overlayMaterial required", "settings");
            return BuildCore(source.sharedMesh, source.transform, source.bones, source.rootBone,
                             source.updateWhenOffscreen, source.quality, s, true, meshAssetFolder);
        }

        /// <summary>Build a retro overlay for a static source renderer. Generated
        /// meshes stay in-memory (NDMF build-time behaviour).</summary>
        public static RetroOverlayBuildResult Build(MeshRenderer source, RetroOverlaySettings s)
        {
            return Build(source, s, null);
        }

        /// <summary>Build with generated meshes persisted as .asset files inside
        /// <paramref name="meshAssetFolder"/> (authoring window). Null/empty folder =
        /// in-memory meshes, identical to the two-argument overload.</summary>
        public static RetroOverlayBuildResult Build(MeshRenderer source, RetroOverlaySettings s, string meshAssetFolder)
        {
            if (source == null) throw new System.ArgumentNullException("source");
            if (s == null) throw new System.ArgumentNullException("settings");
            if (s.overlayMaterial == null)
                throw new System.ArgumentException("overlayMaterial required", "settings");
            MeshFilter mf = source.GetComponent<MeshFilter>();
            if (mf == null || mf.sharedMesh == null)
                throw new System.ArgumentException("source renderer has no mesh", "source");
            return BuildCore(mf.sharedMesh, source.transform, null, null, false, SkinQuality.Bone4, s, false, meshAssetFolder);
        }

        static RetroOverlayBuildResult BuildCore(Mesh srcMesh, Transform srcXform, Transform[] bones,
                                                 Transform rootBone, bool updateWhenOffscreen, SkinQuality quality,
                                                 RetroOverlaySettings s, bool skinned, string meshAssetFolder)
        {
            // --- Step 2: duplicate geometry (weights + bind poses ride along) ---
            Mesh overlayMesh = Object.Instantiate(srcMesh);
            overlayMesh.name = srcMesh.name + "_RetroOverlay";

            RetroRegionInfo region;
            int[][] keptPerSub = FilterTriangles(srcMesh, bones, s, out region);

            // --- Step 3: commit kept triangles, preserving submesh layout ---
            if (keptPerSub != null) CommitTriangles(overlayMesh, keptPerSub);

            bool wantOverlay = s.buildMode == RetroBuildMode.Overlay || s.buildMode == RetroBuildMode.Both;
            bool wantImpostor = s.buildMode == RetroBuildMode.Impostor || s.buildMode == RetroBuildMode.Both;

            // --- Step 4: attach rig-sharing overlay renderer (Overlay / Both) ---
            GameObject go = null;
            if (wantOverlay)
            {
                go = new GameObject(srcMesh.name + "_RetroOverlay");
                go.transform.SetParent(srcXform.parent);
                go.transform.localRotation = srcXform.localRotation;
                go.transform.localScale = srcXform.localScale;
                go.transform.localPosition = srcXform.localPosition;

                if (skinned)
                {
                    var smr = go.AddComponent<SkinnedMeshRenderer>();
                    smr.sharedMesh = overlayMesh;
                    smr.bones = bones;              // rig shared, not copied
                    smr.rootBone = rootBone;
                    smr.sharedMaterials = new Material[] { s.overlayMaterial };
                    smr.updateWhenOffscreen = updateWhenOffscreen;
                    smr.quality = quality;
                }
                else
                {
                    var mf = go.AddComponent<MeshFilter>();
                    mf.sharedMesh = overlayMesh;
                    var mr = go.AddComponent<MeshRenderer>();
                    mr.sharedMaterial = s.overlayMaterial;
                    // An additive glow must not occlude anything.
                    mr.shadowCastingMode = ShadowCastingMode.Off;
                }
            }

            // --- mesh persistence (authoring-window workflow only) ---
            // The window passes an output folder: every generated mesh becomes a
            // real .asset file beside the materials. In-memory meshes have no
            // fileID, so scene/prefab saves, reloads and the SDK's asset pipeline
            // silently drop their references (the "overlay vanished after upload"
            // failure). The NDMF pass passes no folder: build-time-only meshes are
            // correct there — regenerated inside every avatar build, never persisted.
            List<string> meshAssetPaths = string.IsNullOrEmpty(meshAssetFolder) ? null : new List<string>();
            if (wantOverlay && meshAssetPaths != null)
                meshAssetPaths.Add(PersistMeshAsset(overlayMesh, meshAssetFolder, srcXform.name + "_RetroOverlay"));

            var result = new RetroOverlayBuildResult {
                overlayGO = go,
                overlayMesh = overlayMesh,
                region = region,
                skinned = skinned,
                meshAssetPaths = meshAssetPaths,
            };
            // §3.7 distance impostor (Impostor / Both): one billboard per connected
            // shine region, bone-parented. Reads the culled overlay mesh above.
            if (wantImpostor)
                result.impostorGOs = RetroImpostorSpawner.Spawn(overlayMesh, srcXform, bones, region, s,
                                                                meshAssetFolder, meshAssetPaths);

            // Impostor-only: the culled overlay mesh was purely the spawner's scratch
            // input — nothing owns it, so drop it (the billboard quads are independent
            // meshes and survive on their own). Only ever an in-memory mesh: a
            // persisted overlay exists solely in Overlay/Both mode (wantOverlay), so
            // this can never delete a .asset file.
            if (!wantOverlay)
            {
                if (Application.isPlaying) Object.Destroy(overlayMesh);
                else Object.DestroyImmediate(overlayMesh);
                result.overlayMesh = null;
            }
            return result;
        }

        // ---------------------------------------------------------------------
        // Triangle filtering
        // ---------------------------------------------------------------------

        /// <summary>
        /// Returns per-submesh kept triangle vertex-index lists, or null when the
        /// source mesh is unreadable (whole-mesh fallback: the copy already holds
        /// every triangle and the shader-side mask does the region work).
        /// </summary>
        static int[][] FilterTriangles(Mesh srcMesh, Transform[] bones, RetroOverlaySettings s,
                                       out RetroRegionInfo region)
        {
            region = default(RetroRegionInfo);
            int subCount = srcMesh.subMeshCount;

            if (!srcMesh.isReadable)
            {
                Debug.LogWarning("[RetroOverlayBuilder] source mesh '" + srcMesh.name +
                                 "' is not readable — region limiting and mask cull unavailable; " +
                                 "overlay falls back to the whole mesh (shader-side _RetroMap mask " +
                                 "still confines the shine).");
                region.filtered = false;
                region.totalTriangles = -1;
                region.dominantBoneIndex = -1;
                return null;
            }

            Vector3[] verts = srcMesh.vertices;
            int vertCount = verts.Length;

            // Bone region: per-vertex "influenced by a target bone?" test.
            // Uses a WEIGHT THRESHOLD, not strict dominance: avatar eye areas are
            // often only partially weighted to the eye bone (the head bone still
            // dominates each eye-area vertex), so a dominance test keeps nothing.
            bool[] inRegion = null;
            int[] regionBone = null;   // strongest target bone per vertex (-1 none)
            var wanted = new HashSet<int>();
            if (bones != null && s.regionMode == RetroRegionMode.BoneRegion)
            {
                if (s.boneNames == null || s.boneNames.Count == 0)
                {
                    Debug.LogWarning("[RetroOverlayBuilder] BoneRegion mode with empty boneNames — " +
                                     "region falls back to Whole.");
                }
                else
                {
                    var weights = new List<BoneWeight>(vertCount);
                    srcMesh.GetBoneWeights(weights);
                    if (weights.Count != vertCount)
                    {
                        Debug.LogWarning("[RetroOverlayBuilder] bone weight count mismatch (" +
                                         weights.Count + " vs " + vertCount + ") — BoneRegion falls back to Whole.");
                    }
                    else
                    {
                        wanted = ResolveBoneSet(bones, s.boneNames);
                        if (wanted.Count == 0)
                        {
                            Debug.LogWarning("[RetroOverlayBuilder] none of the boneNames matched this mesh's " +
                                             "bone array — BoneRegion falls back to Whole.");
                        }
                        else
                        {
                            inRegion = new bool[vertCount];
                            regionBone = new int[vertCount];
                            for (int i = 0; i < vertCount; i++)
                            {
                                BoneWeight w = weights[i];
                                int[] idxs = new int[] { w.boneIndex0, w.boneIndex1, w.boneIndex2, w.boneIndex3 };
                                float[] wts = new float[] { w.weight0, w.weight1, w.weight2, w.weight3 };
                                float bestW = s.boneWeightThreshold;
                                int bestIdx = -1;
                                for (int k = 0; k < 4; k++)
                                {
                                    if (wanted.Contains(idxs[k]) && wts[k] > s.boneWeightThreshold)
                                    {
                                        inRegion[i] = true;
                                        if (wts[k] > bestW) { bestW = wts[k]; bestIdx = idxs[k]; }
                                    }
                                }
                                regionBone[i] = bestIdx;
                            }
                        }
                    }
                }
            }

            // UV0: needed for UvRect region and/or mask bake on channel 0.
            List<Vector2> uv0 = null;
            bool needUv0 = (s.regionMode == RetroRegionMode.UvRect) ||
                           (s.cullByMask && s.maskUvChannel == 0);
            if (needUv0)
            {
                uv0 = new List<Vector2>(vertCount);
                srcMesh.GetUVs(0, uv0);
                if (uv0.Count != vertCount)
                {
                    Debug.LogWarning("[RetroOverlayBuilder] UV0 read returned " + uv0.Count +
                                     " entries for " + vertCount + " verts — UV-based paths disabled.");
                    uv0 = null;
                }
            }
            // Mask on a non-zero channel reads that channel separately.
            List<Vector2> uvMask = uv0;
            if (s.cullByMask && s.maskUvChannel != 0)
            {
                uvMask = new List<Vector2>(vertCount);
                srcMesh.GetUVs(s.maskUvChannel, uvMask);
                if (uvMask.Count != vertCount) uvMask = null;
            }

            Texture2D maskTex = null;
            if (s.cullByMask && s.overlayMaterial != null)
                maskTex = s.overlayMaterial.GetTexture("_RetroMap") as Texture2D;
            bool doMaskCull = s.cullByMask && maskTex != null && uvMask != null;

            var keptPerSub = new List<int>[subCount];
            for (int i = 0; i < subCount; i++) keptPerSub[i] = new List<int>();

            Vector3 centerSum = Vector3.zero;
            int centerCount = 0;
            var boneHits = new Dictionary<int, int>();
            int keptTotal = 0;

            for (int sub = 0; sub < subCount; sub++)
            {
                int[] tris = srcMesh.GetTriangles(sub);
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int a = tris[t], b = tris[t + 1], c = tris[t + 2];

                    // --- region predicate ---
                    bool keep = true;
                    if (inRegion != null)
                    {
                        // ANY vertex meaningfully influenced by a target bone
                        // (weight above threshold): captures partially-weighted
                        // regions like avatar eyes. The additive mask confines
                        // the actual shine.
                        keep = inRegion[a] || inRegion[b] || inRegion[c];
                    }
                    if (keep && s.regionMode == RetroRegionMode.UvRect && uv0 != null)
                    {
                        Vector2 uv = (uv0[a] + uv0[b] + uv0[c]) / 3f;
                        keep = uv.x >= s.uvRect.x && uv.x <= s.uvRect.z &&
                               uv.y >= s.uvRect.y && uv.y <= s.uvRect.w;
                    }

                    // --- mask-bake cull (centroid uv = average of the 3 vertex uvs) ---
                    if (keep && doMaskCull)
                    {
                        Vector2 uv = (uvMask[a] + uvMask[b] + uvMask[c]) / 3f;
                        uv.x -= Mathf.Floor(uv.x);
                        uv.y -= Mathf.Floor(uv.y);
                        float mask = SampleMask(maskTex, uv, s.maskChannel);
                        keep = mask >= s.maskThreshold;
                    }

                    if (!keep) continue;

                    keptPerSub[sub].Add(a);
                    keptPerSub[sub].Add(b);
                    keptPerSub[sub].Add(c);
                    keptTotal++;

                    Vector3 ctr = (verts[a] + verts[b] + verts[c]) / 3f;
                    centerSum += ctr;
                    centerCount++;
                    if (regionBone != null)
                    {
                        RecordBoneHit(boneHits, regionBone[a]);
                        RecordBoneHit(boneHits, regionBone[b]);
                        RecordBoneHit(boneHits, regionBone[c]);
                    }
                }
            }

            // --- RegionInfo (reported for impostor tooling) ---
            region.filtered = true;
            region.totalTriangles = CountTriangles(srcMesh, subCount);
            region.keptTriangles = keptTotal;
            if (centerCount > 0)
            {
                region.centerObjectSpace = centerSum / centerCount;
                // radius = furthest KEPT vertex from the region center (not the
                // whole mesh) — this is what the impostor billboard needs.
                float r2 = 0f;
                for (int sub = 0; sub < subCount; sub++)
                {
                    List<int> kept = keptPerSub[sub];
                    for (int k = 0; k < kept.Count; k++)
                    {
                        float d = (verts[kept[k]] - region.centerObjectSpace).magnitude;
                        if (d > r2) r2 = d;
                    }
                }
                region.radius = r2;
            }
            if (boneHits.Count > 0)
            {
                int bestIdx = -1, bestN = -1;
                foreach (KeyValuePair<int, int> kv in boneHits)
                {
                    if (kv.Value > bestN) { bestN = kv.Value; bestIdx = kv.Key; }
                }
                region.dominantBoneIndex = bestIdx;
                region.dominantBoneName = (bones != null && bestIdx >= 0 && bestIdx < bones.Length && bones[bestIdx] != null)
                    ? bones[bestIdx].name : null;
            }
            else
            {
                region.dominantBoneIndex = -1;
            }

            if (keptTotal == 0 && inRegion != null)
            {
                Debug.LogWarning("[RetroOverlayBuilder] BoneRegion kept 0 of " + region.totalTriangles +
                                 " triangles — no vertex of '" + srcMesh.name + "' carries target-bone weight " +
                                 "above " + s.boneWeightThreshold + " for (" + string.Join(", ", s.boneNames.ToArray()) +
                                 "). The mesh references those bones but never weights geometry to them; the " +
                                 "overlay will be empty (correct: this is not the eye/region mesh).");
            }

            var result = new int[subCount][];
            for (int i = 0; i < subCount; i++) result[i] = keptPerSub[i].ToArray();
            return result;
        }

        static void RecordBoneHit(Dictionary<int, int> boneHits, int boneIndex)
        {
            if (boneIndex < 0) return;
            int n;
            boneHits.TryGetValue(boneIndex, out n);
            boneHits[boneIndex] = n + 1;
        }

        static int CountTriangles(Mesh srcMesh, int subCount)
        {
            int n = 0;
            for (int i = 0; i < subCount; i++) n += srcMesh.GetTriangles(i).Length / 3;
            return n;
        }

        static float SampleMask(Texture2D tex, Vector2 uv, RetroMaskChannel channel)
        {
            Color c = tex.GetPixelBilinear(uv.x, uv.y);
            switch (channel)
            {
                case RetroMaskChannel.RgbMax: return Mathf.Max(c.r, Mathf.Max(c.g, c.b));
                default: return c.a;
            }
        }

        static HashSet<int> ResolveBoneSet(Transform[] bones, List<string> names)
        {
            var set = new HashSet<int>();
            if (bones == null || names == null) return set;
            for (int i = 0; i < bones.Length; i++)
            {
                Transform b = bones[i];
                if (b == null) continue;
                foreach (string n in names)
                {
                    if (!string.IsNullOrEmpty(n) && b.name == n) { set.Add(i); break; }
                }
            }
            return set;
        }

        static void CommitTriangles(Mesh overlayMesh, int[][] keptPerSub)
        {
            int subCount = keptPerSub.Length;
            overlayMesh.subMeshCount = subCount;
            for (int i = 0; i < subCount; i++)
            {
                // Per-submesh index rewrite; vertices (and their skin weights /
                // bind poses) are untouched, so skinning stays valid by construction.
                overlayMesh.SetTriangles(keptPerSub[i], i);
            }
        }

        // ---------------------------------------------------------------------
        // Asset persistence (authoring-window workflow; NDMF passes no folder)
        // ---------------------------------------------------------------------

        /// <summary>
        /// Saves a generated mesh as a .asset file inside <paramref name="folder"/>
        /// and returns its asset path. An existing asset at the same path is
        /// replaced (rebuilds regenerate deterministically named output). The mesh
        /// instance is unchanged — it simply becomes persistent, so renderer
        /// references survive scene/prefab saves, reloads and the SDK's asset
        /// pipeline.
        /// </summary>
        internal static string PersistMeshAsset(Mesh mesh, string folder, string assetName)
        {
            EnsureAssetFolder(folder);
            string path = folder.TrimEnd('/') + "/" + assetName + ".asset";
            if (UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path) != null)
                UnityEditor.AssetDatabase.DeleteAsset(path);
            UnityEditor.AssetDatabase.CreateAsset(mesh, path);
            return path;
        }

        /// <summary>Ensures an Assets-relative folder exists (creates any missing
        /// intermediate folders). Idempotent.</summary>
        internal static void EnsureAssetFolder(string assetFolder)
        {
            if (string.IsNullOrEmpty(assetFolder)) return;
            if (UnityEditor.AssetDatabase.IsValidFolder(assetFolder)) return;
            string parent = "Assets";
            foreach (string part in assetFolder.Split('/'))
            {
                string next = (parent == "Assets") ? ("Assets/" + part) : (parent + "/" + part);
                if (!UnityEditor.AssetDatabase.IsValidFolder(next))
                    UnityEditor.AssetDatabase.CreateFolder(parent, part);
                parent = next;
            }
        }
    }
}