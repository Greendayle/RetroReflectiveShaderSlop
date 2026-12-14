// =============================================================================
// RetroOverlayWindow.cs — editor UI for the Retro-Overlay Builder (PLAN §3.6, 3.3)
// =============================================================================
// Drives RetroOverlayBuilder by click: pick a source renderer, choose the region
// (Whole / BoneRegion+threshold / UvRect), pick the _RetroMap mask (the PRIMARY
// region mechanism — baked into geometry at build), set bias + overlay material,
// then Build. Source mesh/material/transform are never modified.
//
// Everything a Build generates is PERSISTED as real assets in the overlay
// material's folder (the folder its save dialog chose): the derived impostor
// material, the overlay mesh and the impostor quad meshes (.mat/.asset files).
// In-memory meshes have no fileID — scene/prefab saves, reloads and the SDK's
// asset pipeline silently drop their references (the overlay "vanishing" after
// upload). The NDMF build pass stays in-memory/build-time-only by design.
//
// Menu: Retro Reflective > Overlay Builder
// =============================================================================
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace RetroReflective
{
    public class RetroOverlayWindow : EditorWindow
    {
        private GameObject _sourceGO;
        private readonly RetroOverlaySettings _settings = new RetroOverlaySettings();
        private string _boneNamesText = "LeftEye, RightEye";
        private Vector4 _uvRect = new Vector4(0f, 0f, 1f, 1f);
        private Texture2D _maskTex;
        private Material _overlayMat;
        private float _bias = 0.0003f;
        private string _status = "";
        private RetroOverlayBuildResult _last;
        // Fallback home for auto-created material assets (used when the user
        // cancels the save dialog, or picks a location outside Assets/).
        private const string DefaultMaterialFolder = "Assets/RetroReflective/Materials";

        [MenuItem("Retro Reflective/Overlay Builder")]
        public static void Open()
        {
            var w = GetWindow<RetroOverlayWindow>();
            w.titleContent = new GUIContent("Retro Overlay Builder");
            w.minSize = new Vector2(360f, 460f);
        }

        private void OnEnable()
        {
            // Pre-load the bundled diamond-star template into the impostor shape
            // field so it never starts empty. The spawner falls back to the same
            // texture at build time anyway; this just makes it visible and
            // swappable from the first moment.
            if (_settings.impostorShape == null)
                _settings.impostorShape = RetroImpostorSpawner.LoadDefaultStarTemplate();
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("Retro Overlay Builder", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Duplicates the source mesh, bakes the _RetroMap mask into geometry (mask≈0 triangles " +
                "discarded), and attaches a rig-sharing retro overlay. Source untouched.", MessageType.Info);

            // --- source ---
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Source", EditorStyles.boldLabel);
            _sourceGO = (GameObject)EditorGUILayout.ObjectField("Source GameObject", _sourceGO, typeof(GameObject), true);
            Renderer src = ResolveSourceRenderer();
            EditorGUILayout.LabelField("  resolved renderer",
                src != null ? src.GetType().Name + "  (" + src.name + ")" : "— none —");

            // --- region (optional pre-filter) ---
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Region pre-filter (optional)", EditorStyles.boldLabel);
            _settings.regionMode = (RetroRegionMode)EditorGUILayout.EnumPopup("Mode", _settings.regionMode);
            if (_settings.regionMode == RetroRegionMode.BoneRegion)
            {
                _boneNamesText = EditorGUILayout.TextField("Bone names (comma-separated)", _boneNamesText);
                _settings.boneWeightThreshold = EditorGUILayout.Slider("Bone weight threshold",
                    _settings.boneWeightThreshold, 0f, 1f);
            }
            else if (_settings.regionMode == RetroRegionMode.UvRect)
            {
                _uvRect = EditorGUILayout.Vector4Field("UV rect (x0, y0, x1, y1)", _uvRect);
            }

            // --- mask (primary region mechanism) ---
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Mask — primary region", EditorStyles.boldLabel);
            _settings.cullByMask = EditorGUILayout.Toggle("Bake mask into geometry", _settings.cullByMask);
            if (_settings.cullByMask)
            {
                _maskTex = (Texture2D)EditorGUILayout.ObjectField("_RetroMap (mask + tint)", _maskTex, typeof(Texture2D), false);
                _settings.maskChannel = (RetroMaskChannel)EditorGUILayout.EnumPopup("Mask channel", _settings.maskChannel);
                _settings.maskUvChannel = EditorGUILayout.IntField("Mask UV channel", _settings.maskUvChannel);
                _settings.maskThreshold = EditorGUILayout.Slider("Mask threshold", _settings.maskThreshold, 0f, 1f);
            }

            // --- output ---
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Output", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "The overlay material's folder is this build's OUTPUT FOLDER: every asset the Build generates " +
                "(derived impostor material, overlay mesh, impostor quad meshes) is saved there as real " +
                ".mat/.asset files. The save dialog picks that folder when the window creates the material; " +
                "an already-assigned material's folder is used the same way.",
                MessageType.Info);
            _overlayMat = (Material)EditorGUILayout.ObjectField(
                new GUIContent("Overlay material",
                    "Its folder receives EVERY asset this build generates (meshes + the derived impostor material) — see the note above."),
                _overlayMat, typeof(Material), false);
            _bias = EditorGUILayout.Slider("Overlay normal bias (m)", _bias, 0f, 0.005f);

            // --- build mode (what does Build produce?) ---
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Build mode", EditorStyles.boldLabel);
            string[] modeNames = { "Overlay", "Impostor", "Both" };
            int modeIdx = GUILayout.Toolbar((int)_settings.buildMode, modeNames);
            if (modeIdx >= 0 && modeIdx < modeNames.Length && modeIdx != (int)_settings.buildMode)
                _settings.buildMode = (RetroBuildMode)modeIdx;
            bool wantsImpostor = _settings.buildMode != RetroBuildMode.Overlay;

            // --- distance impostor (§3.7) knobs — Impostor / Both only ---
            if (wantsImpostor)
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Distance impostor (§3.7)", EditorStyles.boldLabel);
                _settings.impostorMaterial = (Material)EditorGUILayout.ObjectField(
                    "Impostor material (blank = auto)", _settings.impostorMaterial, typeof(Material), false);
                _settings.impostorShape = (Texture)EditorGUILayout.ObjectField(
                    new GUIContent("Shape texture (star / halo)",
                        "Glint shape — pre-loaded with the package's bundled diamond-star template; " +
                        "the baked tint supplies the colour. Assign any star/halo texture to swap it " +
                        "(clearing it falls back to the bundled template at build time)."),
                    _settings.impostorShape, typeof(Texture), false);
                // Retro-look knobs — baked into the impostor material (incl. the
                // auto-created one), so the distant glint is tunable on its own.
                _settings.impostorPower = EditorGUILayout.Slider(
                    new GUIContent("Intensity (_RetroPower)", "Impostor glint intensity (mirrors the overlay's _RetroPower)."),
                    _settings.impostorPower, 0f, 4f);
                _settings.impostorSharpness = EditorGUILayout.Slider(
                    new GUIContent("Sharpness (_RetroSharpness)", "Impostor lobe tightness (mirrors the overlay's _RetroSharpness)."),
                    _settings.impostorSharpness, 0f, 10f);
                _settings.impostorF0 = EditorGUILayout.Slider(
                    new GUIContent("F0 (_RetroF0)", "Normal-incidence retroreflectance (mirrors the overlay's _RetroF0)."),
                    _settings.impostorF0, 0f, 1f);
                if (GUILayout.Button("Copy knobs from overlay material", GUILayout.Height(20)))
                {
                    if (_overlayMat == null)
                        _status = "Assign the overlay material first — its knobs are the source.";
                    else
                    {
                        _settings.impostorPower = _overlayMat.GetFloat("_RetroPower");
                        _settings.impostorSharpness = _overlayMat.GetFloat("_RetroSharpness");
                        _settings.impostorF0 = _overlayMat.GetFloat("_RetroF0");
                        _status = "Copied overlay knobs to impostor sliders (power " + _settings.impostorPower +
                                  ", sharpness " + _settings.impostorSharpness + ", F0 " + _settings.impostorF0 + ").";
                    }
                }
                _settings.impostorMinDeg = EditorGUILayout.Slider("Min angular diam (deg)", _settings.impostorMinDeg, 0.05f, 45.0f);
                _settings.impostorMinPx = EditorGUILayout.Slider("Pixel safety floor (px)", _settings.impostorMinPx, 0f, 8f);
                _settings.impostorFadeDeg = EditorGUILayout.Slider("Cross-fade angle (deg)", _settings.impostorFadeDeg, 0.1f, 8.0f);
                _settings.impostorBias = EditorGUILayout.Slider("Camera-ward bias (m)", _settings.impostorBias, 0f, 0.3f);
                _settings.impostorFacingGate = EditorGUILayout.Slider(
                    new GUIContent("Facing gate (1 = no shine-through-head)",
                        "1 = hard-kill the glint when the region faces away (eyes/face). " +
                        "0 = keep glinting from every side (all-direction region, e.g. a reflective belt)."),
                    _settings.impostorFacingGate, 0f, 1f);
            }

            // --- actions ---
            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Build", GUILayout.Height(28))) Build();
                if (GUILayout.Button("Remove", GUILayout.Height(28))) Remove();
            }

            // --- status ---
            if (!string.IsNullOrEmpty(_status))
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField("Status", EditorStyles.boldLabel);
                EditorGUILayout.TextArea(_status, GUI.skin.box, GUILayout.Height(90));
            }
        }

        private Renderer ResolveSourceRenderer()
        {
            if (_sourceGO == null) return null;
            Renderer r = _sourceGO.GetComponent<SkinnedMeshRenderer>();
            if (r == null) r = _sourceGO.GetComponent<MeshRenderer>();
            return r;
        }

        private static List<string> ParseBones(string text)
        {
            var list = new List<string>();
            if (string.IsNullOrEmpty(text)) return list;
            foreach (string part in text.Split(','))
            {
                string t = part.Trim();
                if (t.Length > 0) list.Add(t);
            }
            return list;
        }

        private void Build()
        {
            _settings.uvRect = _uvRect;
            _settings.boneNames = ParseBones(_boneNamesText);

            Renderer src = ResolveSourceRenderer();
            if (src == null)
            {
                _status = "Pick a source GameObject that has a SkinnedMeshRenderer or MeshRenderer.";
                return;
            }

            // Rebuild must be idempotent: the impostor radius is baked into each
            // billboard at build time, so any previously-built or orphaned retro GOs
            // for this source have to be destroyed first. Otherwise stale quads linger
            // carrying a wrong, never-re-baked regionR.
            CleanupStaleRetroGOs(src);

            var notes = new System.Text.StringBuilder();

            // Overlay material: blank -> create a REAL .mat asset (ask where; fall
            // back to the default folder). Never a transient in-memory material —
            // those have no file and are awkward to manage/edit.
            bool overlayCreated = false;
            if (_overlayMat == null)
            {
                var shader = Shader.Find("Retro Reflective/Overlay");
                if (shader == null) { _status = "Shader 'Retro Reflective/Overlay' not found."; return; }
                _overlayMat = CreateMaterialAsset(shader, src.name + "_RetroOverlay", askUser: true);
                overlayCreated = true;
            }
            // The mask drives BOTH the build-time cull and the shader shine.
            if (_maskTex != null) _overlayMat.SetTexture("_RetroMap", _maskTex);
            _overlayMat.SetFloat("_OverlayBias", _bias);
            _settings.overlayMaterial = _overlayMat;
            if (overlayCreated)
                notes.Append("Overlay material saved as '" + UnityEditor.AssetDatabase.GetAssetPath(_overlayMat) + "'. ");

            // EVERY asset this build generates (derived impostor material, overlay
            // mesh, impostor quad meshes) lands in the overlay material's folder —
            // the folder its save dialog chose when the window asked, otherwise the
            // assigned material's folder. Meshes MUST be real assets: in-memory
            // meshes have no fileID, so scene/prefab saves, reloads and the SDK's
            // asset pipeline silently drop their references (the overlay "vanishing"
            // after upload). The NDMF pass never persists — it rebuilds in-memory
            // inside every avatar build.
            string outputFolder = ResolveOutputFolder();

            // Impostor material: blank -> create a REAL .mat asset in the SAME folder
            // as the overlay material (the build's output folder). No second dialog
            // (it's the derived/auto one); it lands beside the overlay material so
            // the pair stays together.
            bool wantsImpostor = _settings.buildMode != RetroBuildMode.Overlay;
            bool impostorCreated = false;
            if (wantsImpostor && _settings.impostorMaterial == null)
            {
                var shader = Shader.Find("Retro Reflective/Impostor");
                if (shader != null)
                {
                    _settings.impostorMaterial = CreateMaterialAsset(shader, src.name + "_RetroImpostor", askUser: false, folder: outputFolder);
                    impostorCreated = true;
                }
            }
            if (impostorCreated)
                notes.Append("Impostor material saved as '" + UnityEditor.AssetDatabase.GetAssetPath(_settings.impostorMaterial) + "'. ");

            try
            {
                SkinnedMeshRenderer smr = src as SkinnedMeshRenderer;
                if (smr != null) _last = RetroOverlayBuilder.Build(smr, _settings, outputFolder);
                else _last = RetroOverlayBuilder.Build((MeshRenderer)src, _settings, outputFolder);

                _status = notes.ToString() + BuildStatusMessage(_last);
                if (_last.meshAssetPaths != null && _last.meshAssetPaths.Count > 0)
                    _status += " Generated meshes saved as " + _last.meshAssetPaths.Count +
                               " .asset file(s) under '" + outputFolder + "'.";
                _status += " The overlay/impostor GameObjects are scene-side and upload as-is" +
                           " (the SDK bundles the live hierarchy); save the scene (Ctrl+S) or apply" +
                           " to the prefab only to keep them across sessions.";
                GameObject focus = _last.overlayGO != null
                    ? _last.overlayGO
                    : (_last.impostorGOs != null && _last.impostorGOs.Count > 0 ? _last.impostorGOs[0] : null);
                if (focus != null)
                {
                    Selection.activeGameObject = focus;
                    EditorGUIUtility.PingObject(focus);
                }

                // Persist knob changes to the material assets. CreateAsset wrote
                // defaults; the window (overlay _RetroMap/_OverlayBias) and the
                // spawner (impostor knobs/tint) then set the real values in memory.
                // Mark dirty + save so they land in the .mat files — memory-only
                // changes would reset on reload / domain swap.
                if (_overlayMat != null) UnityEditor.EditorUtility.SetDirty(_overlayMat);
                if (_settings.impostorMaterial != null) UnityEditor.EditorUtility.SetDirty(_settings.impostorMaterial);
                UnityEditor.AssetDatabase.SaveAssets();
            }
            catch (System.Exception e)
            {
                _status = "Build failed: " + e.Message;
            }
        }

        // Human-readable result line, null-safe for Impostor-only builds (no overlay GO).
        private string BuildStatusMessage(RetroOverlayBuildResult r)
        {
            var sb = new System.Text.StringBuilder();
            if (r.overlayGO != null)
                sb.Append("Built '" + r.overlayGO.name + "': kept " + r.region.keptTriangles + "/" +
                          r.region.totalTriangles + " triangles.");
            else
                sb.Append("Impostor-only build (region kept " + r.region.keptTriangles + "/" +
                          r.region.totalTriangles + " triangles; overlay mesh not kept).");
            if (!string.IsNullOrEmpty(r.region.dominantBoneName))
                sb.Append(" Dominant bone: " + r.region.dominantBoneName + ".");
            if (r.impostorGOs != null && r.impostorGOs.Count > 0)
                sb.Append(" Impostors: " + r.impostorGOs.Count + ".");
            return sb.ToString();
        }

        // Folder receiving EVERY asset a build generates (overlay material when the
        // window creates it, derived impostor material, overlay mesh, impostor quad
        // meshes): the overlay material's own folder — the save dialog's location
        // when the window asked, or the assigned material asset's folder — falling
        // back to the default folder.
        private string ResolveOutputFolder()
        {
            string matPath = UnityEditor.AssetDatabase.GetAssetPath(_overlayMat);
            if (!string.IsNullOrEmpty(matPath))
            {
                int slash = matPath.LastIndexOf('/');
                if (slash > 0) return matPath.Substring(0, slash);
            }
            EnsureAssetFolder(DefaultMaterialFolder);
            return DefaultMaterialFolder;
        }

        // Create a persisted material asset. askUser=true opens a save dialog (the
        // primary overlay material); a cancel or an off-Assets pick falls back to
        // DefaultMaterialFolder. askUser=false (the derived impostor material) skips
        // the dialog and auto-places a uniquely-named asset in `folder` (or the
        // default folder). Either way the result is a real .mat file on disk, never
        // a transient in-memory material.
        private Material CreateMaterialAsset(Shader shader, string defaultName, bool askUser, string folder = null)
        {
            string assetPath = null;
            if (askUser)
            {
                EnsureAssetFolder(DefaultMaterialFolder);
                string rel = DefaultMaterialFolder.Substring("Assets/".Length)
                    .Replace('/', System.IO.Path.DirectorySeparatorChar);
                string startDir = System.IO.Path.Combine(UnityEngine.Application.dataPath, rel);
                string abs = EditorUtility.SaveFilePanel(
                    "Save retro material — ALL assets this build generates (meshes, impostor material) are saved to the chosen folder",
                    startDir, defaultName, "mat");
                if (!string.IsNullOrEmpty(abs))
                {
                    string dataPath = UnityEngine.Application.dataPath.Replace('\\', '/');
                    string absNorm = abs.Replace('\\', '/');
                    if (absNorm.StartsWith(dataPath, System.StringComparison.OrdinalIgnoreCase))
                        assetPath = "Assets/" + absNorm.Substring(dataPath.Length).TrimStart('/');
                }
            }
            if (string.IsNullOrEmpty(assetPath))
            {
                string targetFolder = !string.IsNullOrEmpty(folder) ? folder : DefaultMaterialFolder;
                EnsureAssetFolder(targetFolder);
                assetPath = targetFolder + "/" + defaultName + ".mat";
                int n = 1;
                while (UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(assetPath) != null)
                    assetPath = targetFolder + "/" + defaultName + "_" + (n++) + ".mat";
            }
            else
            {
                int slash = assetPath.LastIndexOf('/');
                if (slash > 0) EnsureAssetFolder(assetPath.Substring(0, slash));
            }
            if (!assetPath.ToLower().EndsWith(".mat")) assetPath += ".mat";

            var mat = new Material(shader);
            mat.name = System.IO.Path.GetFileNameWithoutExtension(assetPath);
            UnityEditor.AssetDatabase.CreateAsset(mat, assetPath);
            UnityEditor.AssetDatabase.SaveAssets();
            UnityEditor.AssetDatabase.Refresh();
            return mat;
        }

        // Ensure an Assets-relative folder exists (creates any missing intermediate
        // folders). Idempotent.
        private static void EnsureAssetFolder(string assetFolder)
        {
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

        /// <summary>
        /// Destroys any retro GOs left over for the given source: the ones tracked in
        /// _last plus any scene orphans whose name begins with the source name + "_Retro".
        /// Also deletes the mesh .asset files previous builds generated (tracked paths
        /// plus a prefix sweep of the output folder, so orphans from builds whose result
        /// was lost — e.g. after a domain reload — are cleaned too).
        /// Returns the count destroyed. Editor-only. Prefab/asset objects are never touched.
        /// </summary>
        int CleanupStaleRetroGOs(Renderer src)
        {
            int n = 0;
            if (_last != null)
            {
                if (_last.overlayGO != null) { DestroyImmediate(_last.overlayGO); n++; }
                if (_last.impostorGOs != null)
                    foreach (GameObject g in _last.impostorGOs)
                        if (g != null) { DestroyImmediate(g); n++; }
            }
            n += DeleteGeneratedMeshAssets(src, _last);
            _last = null;

            // Orphans _last never tracked (e.g. an earlier build whose result was
            // overwritten): any scene object named source-name + "_Retro...".
            string prefix = src.name + "_Retro";
            foreach (GameObject go in Resources.FindObjectsOfTypeAll<GameObject>())
            {
                if (go == null) continue;
                if (EditorUtility.IsPersistent(go)) continue;   // prefab/asset: never delete
                if (go.name.StartsWith(prefix, System.StringComparison.Ordinal) &&
                    go.name.Length > prefix.Length)
                {
                    DestroyImmediate(go); n++;
                }
            }
            return n;
        }

        /// <summary>
        /// Deletes the mesh .asset files previous builds generated: the tracked paths
        /// from the given result, plus a prefix sweep of the output folder. Generated
        /// names are "&lt;source GO name&gt;_Retro...", so the sweep can only ever hit
        /// this tool's own output. Null-safe (either argument may be null).
        /// </summary>
        private int DeleteGeneratedMeshAssets(Renderer src, RetroOverlayBuildResult last)
        {
            var paths = new List<string>();
            if (last != null && last.meshAssetPaths != null) paths.AddRange(last.meshAssetPaths);
            if (src != null)
            {
                string prefix = src.name + "_Retro";
                string folder = ResolveOutputFolder();
                foreach (string guid in UnityEditor.AssetDatabase.FindAssets("t:Mesh", new[] { folder }))
                {
                    string p = UnityEditor.AssetDatabase.GUIDToAssetPath(guid);
                    string name = System.IO.Path.GetFileNameWithoutExtension(p);
                    if (name.Length > prefix.Length &&
                        name.StartsWith(prefix, System.StringComparison.Ordinal) &&
                        !paths.Contains(p))
                        paths.Add(p);
                }
            }
            int n = 0;
            foreach (string p in paths)
            {
                if (UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(p) != null)
                {
                    UnityEditor.AssetDatabase.DeleteAsset(p);
                    n++;
                }
            }
            if (n > 0) UnityEditor.AssetDatabase.SaveAssets();
            return n;
        }

        private void Remove()
        {
            if (_last == null)
            {
                _status = "Nothing to remove — build first (or delete the overlay/impostor GOs manually).";
                return;
            }
            var removed = new List<string>();
            if (_last.overlayGO != null)
            {
                removed.Add("'" + _last.overlayGO.name + "'");
                DestroyImmediate(_last.overlayGO);
            }
            if (_last.impostorGOs != null)
            {
                int n = 0;
                foreach (GameObject g in _last.impostorGOs)
                    if (g != null) { DestroyImmediate(g); n++; }
                if (n > 0) removed.Add(n + " impostor(s)");
            }
            int meshAssets = DeleteGeneratedMeshAssets(ResolveSourceRenderer(), _last);
            if (meshAssets > 0) removed.Add(meshAssets + " mesh asset(s)");
            _status = removed.Count > 0
                ? "Removed " + string.Join(" + ", removed.ToArray()) + "."
                : "Nothing to remove — build first (or delete the overlay/impostor GOs manually).";
            _last = null;
        }
    }
}