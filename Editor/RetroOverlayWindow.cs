// =============================================================================
// RetroOverlayWindow.cs — editor UI for the Retro-Overlay Builder (PLAN §3.6, 3.3)
// =============================================================================
// Drives RetroOverlayBuilder by click: pick a source renderer, choose the region
// (Whole / BoneRegion+threshold / UvRect), pick the _RetroMap mask (the PRIMARY
// region mechanism — baked into geometry at build), set bias + overlay material,
// then Build. Source mesh/material/transform are never modified.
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
            _overlayMat = (Material)EditorGUILayout.ObjectField("Overlay material", _overlayMat, typeof(Material), false);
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
                    "Shape texture (star / halo)", _settings.impostorShape, typeof(Texture), false);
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

            // Impostor material: blank -> create a REAL .mat asset beside the overlay
            // material. No second dialog (it's the derived/auto one); it lands next to
            // the overlay material so the pair stays together.
            bool wantsImpostor = _settings.buildMode != RetroBuildMode.Overlay;
            bool impostorCreated = false;
            if (wantsImpostor && _settings.impostorMaterial == null)
            {
                var shader = Shader.Find("Retro Reflective/Impostor");
                if (shader != null)
                {
                    _settings.impostorMaterial = CreateMaterialAsset(shader, src.name + "_RetroImpostor", askUser: false);
                    impostorCreated = true;
                }
            }
            if (impostorCreated)
                notes.Append("Impostor material saved as '" + UnityEditor.AssetDatabase.GetAssetPath(_settings.impostorMaterial) + "'. ");

            try
            {
                SkinnedMeshRenderer smr = src as SkinnedMeshRenderer;
                if (smr != null) _last = RetroOverlayBuilder.Build(smr, _settings);
                else _last = RetroOverlayBuilder.Build((MeshRenderer)src, _settings);

                _status = notes.ToString() + BuildStatusMessage(_last);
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

        // Create a persisted material asset. askUser=true opens a save dialog (the
        // primary overlay material); a cancel or an off-Assets pick falls back to
        // DefaultMaterialFolder. askUser=false (the derived impostor material) skips
        // the dialog and auto-places a uniquely-named asset. Either way the result is
        // a real .mat file on disk, never a transient in-memory material.
        private Material CreateMaterialAsset(Shader shader, string defaultName, bool askUser)
        {
            string assetPath = null;
            if (askUser)
            {
                EnsureAssetFolder(DefaultMaterialFolder);
                string rel = DefaultMaterialFolder.Substring("Assets/".Length)
                    .Replace('/', System.IO.Path.DirectorySeparatorChar);
                string startDir = System.IO.Path.Combine(UnityEngine.Application.dataPath, rel);
                string abs = EditorUtility.SaveFilePanel("Save retro material as", startDir, defaultName, "mat");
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
                EnsureAssetFolder(DefaultMaterialFolder);
                assetPath = DefaultMaterialFolder + "/" + defaultName + ".mat";
                int n = 1;
                while (UnityEditor.AssetDatabase.LoadAssetAtPath<Material>(assetPath) != null)
                    assetPath = DefaultMaterialFolder + "/" + defaultName + "_" + (n++) + ".mat";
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
                _last = null;
            }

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
            _status = removed.Count > 0
                ? "Removed " + string.Join(" + ", removed.ToArray()) + "."
                : "Nothing to remove — build first (or delete the overlay/impostor GOs manually).";
            _last = null;
        }
    }
}