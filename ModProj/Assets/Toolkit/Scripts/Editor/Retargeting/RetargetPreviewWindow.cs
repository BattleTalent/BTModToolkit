using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using CrossLink.Retargeting;

namespace CrossLink.EditorTools.Retargeting
{
    public sealed class RetargetPreviewWindow : EditorWindow
    {
        [SerializeField] RetargetProfile savedProfile;
        [SerializeField] bool referenceMode = true;
        [SerializeField] bool loop = true;
        [SerializeField] bool showMeshes = true, showBones = true, showAxes = true;
        [SerializeField] float time, speed = 1;
        [SerializeField] int selectedMapping = -1;
        [SerializeField] string selectedSource = "", selectedTarget = "";
        RetargetProfile working;
        RetargetPreviewSession session;
        RetargetPreviewRenderer renderer;
        string[] sourcePaths = new[] { "" }, targetPaths = new[] { "" };
        Vector2 mappingScroll, bodyScroll;
        bool playing, dirty, rebuildPending;
        double previousTick, nextRepaint;
        string error, validation;
        internal int RepaintCount { get; private set; }
        int activeUndoGroup = -1;
        int activeUndoControl;
        string activeUndoAction;
        TextAsset parsedDefinitionAsset;
        RetargetSourceDefinition sourceDefinition;
        string definitionError;
        string parsedDefinitionText;
        Vector2 bodyMappingScroll;
        [SerializeField] bool showOptionalParts;
        [SerializeField] bool showAllMappings;

        string DraftKey { get { return "MTK.RetargetPreview.Draft." + Application.dataPath; } }

        [MenuItem("Tools/Mod Toolkit/Generic Retarget Preview")]
        public static void Open()
        {
            GetWindow<RetargetPreviewWindow>("Generic Retarget");
        }

        void OnEnable()
        {
            minSize = new Vector2(850, 760);
            working = CreateInstance<RetargetProfile>();
            working.hideFlags = HideFlags.HideAndDontSave;
            string draft = SessionState.GetString(DraftKey, "");
            if (!string.IsNullOrEmpty(draft))
            {
                try { EditorJsonUtility.FromJsonOverwrite(draft, working); }
                catch { SessionState.EraseString(DraftKey); }
            }
            else if (savedProfile != null) CopyProfile(savedProfile, working);
            dirty = SessionState.GetBool(DraftKey + ".Dirty", false);
            EditorApplication.update += Tick;
            EditorApplication.playModeStateChanged += PlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload += ReleasePreview;
            Undo.undoRedoPerformed += UndoRedo;
            rebuildPending = true;
        }

        void OnDisable()
        {
            EndUndoGroup();
            EditorApplication.update -= Tick;
            EditorApplication.playModeStateChanged -= PlayModeChanged;
            AssemblyReloadEvents.beforeAssemblyReload -= ReleasePreview;
            Undo.undoRedoPerformed -= UndoRedo;
            if (working != null)
            {
                SessionState.SetString(DraftKey, EditorJsonUtility.ToJson(working));
                SessionState.SetBool(DraftKey + ".Dirty", dirty);
            }
            ReleasePreview();
            if (working != null) DestroyImmediate(working);
        }

        void PlayModeChanged(PlayModeStateChange state)
        {
            ReleasePreview();
            if (state == PlayModeStateChange.EnteredEditMode) rebuildPending = true;
        }

        void UndoRedo()
        {
            dirty = true;
            rebuildPending = true;
            Repaint();
        }

        void Tick()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating ||
                EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (rebuildPending)
            {
                rebuildPending = false;
                Rebuild();
            }
            double now = EditorApplication.timeSinceStartup;
            if (playing && session != null && working.previewClip != null)
            {
                float length = working.previewClip.length;
                time += (float)Math.Min(now - previousTick, 0.1) * speed;
                if (time >= length)
                {
                    if (loop && length > 0) time %= length;
                    else { time = length; playing = false; }
                }
                Evaluate();
            }
            previousTick = now;
            if (now >= nextRepaint && (playing || GUIUtility.hotControl != 0))
            {
                nextRepaint = now + 1.0 / 30;
                Repaint();
            }
        }

        void OnGUI()
        {
            if (working == null) return;
            if (Event.current.type == EventType.Repaint) RepaintCount++;
            bool finalizeUndo = Event.current.type == EventType.MouseUp ||
                (Event.current.type == EventType.KeyUp &&
                 (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter ||
                  Event.current.keyCode == KeyCode.Escape));
            try
            {
                DrawProfileBar();
                if (EditorApplication.isPlayingOrWillChangePlaymode)
                {
                    EditorGUILayout.HelpBox("Preview is edit-mode only. Exit Play Mode to continue.", MessageType.Info);
                    return;
                }
                using (var scroll = new EditorGUILayout.ScrollViewScope(bodyScroll))
                {
                    bodyScroll = scroll.scrollPosition;
                    DrawContent();
                }
            }
            finally
            {
                if (finalizeUndo) EndUndoGroup();
            }
        }

        void DrawContent()
        {
            DrawDefinitionSelector();
            DrawModels();
            DrawRoots();
            if (!string.IsNullOrEmpty(error)) EditorGUILayout.HelpBox(error, MessageType.Error);
            if (session == null)
            {
                EditorGUILayout.HelpBox("Select two model assets and build the isolated preview. No scene objects or import settings are changed.",
                    MessageType.Info);
                if (GUILayout.Button("Build / Retry Preview")) rebuildPending = true;
                return;
            }
            DrawPreview();
            DrawPlayback();
            DrawCalibration();
            DrawBodyMappings();
            DrawMappings();
            if (session != null && session.MappingErrors.Count > 0)
                EditorGUILayout.HelpBox(string.Join("\n", session.MappingErrors.ToArray()), MessageType.Error);
            if (!string.IsNullOrEmpty(validation)) EditorGUILayout.HelpBox(validation, MessageType.Info);
        }

        void DrawProfileBar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                var selected = (RetargetProfile)EditorGUILayout.ObjectField(savedProfile, typeof(RetargetProfile),
                    false, GUILayout.MinWidth(180));
                if (selected != savedProfile && ConfirmDiscard())
                {
                    savedProfile = selected;
                    if (selected != null) CopyProfile(selected, working);
                    else ClearWorking();
                    dirty = false;
                    rebuildPending = true;
                }
                GUILayout.Label(dirty ? "Modified draft" : "Saved / new", EditorStyles.miniLabel, GUILayout.Width(90));
                if (GUILayout.Button("New", EditorStyles.toolbarButton, GUILayout.Width(40)) && ConfirmDiscard())
                {
                    savedProfile = null; ClearWorking(); dirty = false; rebuildPending = true;
                }
                if (GUILayout.Button("Save", EditorStyles.toolbarButton, GUILayout.Width(45))) Save(false);
                if (GUILayout.Button("Save As", EditorStyles.toolbarButton, GUILayout.Width(60))) Save(true);
                if (GUILayout.Button("Check", EditorStyles.toolbarButton, GUILayout.Width(45))) ValidateProfile();
                if (GUILayout.Button("Check For Publish", EditorStyles.toolbarButton, GUILayout.Width(110)))
                    ValidateProfile(true);
            }
        }

        void ClearWorking()
        {
            var empty = CreateInstance<RetargetProfile>();
            CopyProfile(empty, working);
            DestroyImmediate(empty);
            selectedMapping = -1;
            selectedSource = selectedTarget = "";
            time = 0;
        }

        void DrawDefinitionSelector()
        {
            var definitionAsset = (TextAsset)EditorGUILayout.ObjectField(
                new GUIContent("Source Definition", "JSON exported from the native ProjSAO character. Editor-only."),
                working.sourceDefinition, typeof(TextAsset), false);
            if (definitionAsset != working.sourceDefinition)
            {
                Record("Change source body definition");
                working.sourceDefinition = definitionAsset;
                parsedDefinitionAsset = null;
            }
            RefreshDefinition();
            if (!string.IsNullOrEmpty(definitionError))
                EditorGUILayout.HelpBox(definitionError, MessageType.Error);
            else if (sourceDefinition != null)
                EditorGUILayout.LabelField("Source Role: " + sourceDefinition.sourceRole +
                    "    Contract: " + sourceDefinition.setupContract, EditorStyles.miniLabel);
        }

        void RefreshDefinition()
        {
            string text = working.sourceDefinition != null ? working.sourceDefinition.text : null;
            if (parsedDefinitionAsset == working.sourceDefinition &&
                parsedDefinitionText == text &&
                (sourceDefinition != null || working.sourceDefinition == null)) return;
            parsedDefinitionAsset = working.sourceDefinition;
            parsedDefinitionText = text;
            sourceDefinition = null;
            definitionError = null;
            if (parsedDefinitionAsset == null) return;
            try { sourceDefinition = RetargetSourceDefinition.Parse(parsedDefinitionAsset.text); }
            catch (Exception exception) { definitionError = "Invalid source definition: " + exception.Message; }
        }

        void DrawBodyMappings()
        {
            if (sourceDefinition == null)
            {
                EditorGUILayout.HelpBox("Assign an exported Source Definition for required body-part guidance. " +
                    "Free animation mapping remains available; physics readiness is not verified.", MessageType.Info);
                return;
            }
            var sourceSet = new HashSet<string>(sourcePaths, StringComparer.Ordinal);
            var targetSet = new HashSet<string>(targetPaths, StringComparer.Ordinal);
            int required = sourceDefinition.parts.Count(p => p.required);
            var problems = sourceDefinition.parts.Where(p => p.required)
                .Select(p => new { part = p, problem = RetargetBodyMappings.Problem(working, p, sourceSet, targetSet) })
                .Where(p => p.problem != null).Select(p => p.part.muscleName + ": " + p.problem).ToArray();
            int ready = required - problems.Length;
            EditorGUILayout.LabelField("Required Body Mappings    " + ready + " / " + required, EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Source is read-only. Choose a Target, or select a target joint and use Assign Selected.",
                EditorStyles.miniLabel);
            bodyMappingScroll = EditorGUILayout.BeginScrollView(bodyMappingScroll,
                GUILayout.Height(Mathf.Min(250, required * 25 + 10)));
            foreach (var part in sourceDefinition.parts.Where(p => p.required))
                DrawBodyRow(part, sourceSet, targetSet);
            EditorGUILayout.EndScrollView();
            showOptionalParts = EditorGUILayout.Foldout(showOptionalParts, "Optional Body Mappings", true);
            if (showOptionalParts)
                foreach (var part in sourceDefinition.parts.Where(p => !p.required))
                    DrawBodyRow(part, sourceSet, targetSet);
            if (ready < required)
                EditorGUILayout.HelpBox(problems.Length + " required body mapping(s) need attention:\n\n" +
                    string.Join("\n\n", problems) +
                    "\n\nDraft saving is allowed; Check For Publish will fail until these are resolved.", MessageType.Warning);
        }

        void DrawBodyRow(RetargetSourcePart part, ISet<string> sourceSet, ISet<string> targetSet)
        {
            var matches = RetargetBodyMappings.Find(working, part);
            var mapping = matches.FirstOrDefault();
            string problem = RetargetBodyMappings.Problem(working, part, sourceSet, targetSet);
            bool missing = sourceSet.Contains(part.sourcePath) && (mapping == null || !mapping.enabled ||
                mapping.targetPath == RetargetBoneMapping.UnassignedPath);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(new GUIContent(problem == null ? "Ready" : missing ? "Missing" : "Invalid",
                    problem ?? "Mapping is valid. Gameplay physics still requires testing."), GUILayout.Width(48));
                if (GUILayout.Button(new GUIContent(part.displayName ?? part.muscleName,
                    part.muscleName + "\n" + part.reason + "\n" + part.sourcePath),
                    EditorStyles.miniButton, GUILayout.Width(130)))
                {
                    selectedSource = part.sourcePath;
                    if (mapping != null && targetSet.Contains(mapping.targetPath)) selectedTarget = mapping.targetPath;
                    selectedMapping = mapping == null ? -1 : working.mappings.IndexOf(mapping);
                    Repaint();
                }
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.TextField(new GUIContent("", part.sourcePath), part.sourcePath,
                        GUILayout.Width(Mathf.Max(140, position.width * 0.25f)));
                string target = mapping != null ? mapping.targetPath ?? RetargetBoneMapping.UnassignedPath :
                    RetargetBoneMapping.UnassignedPath;
                if (GUILayout.Button(new GUIContent(target == RetargetBoneMapping.UnassignedPath ? "<Choose Target>" :
                    string.IsNullOrEmpty(target) ? "<Model Root>" : target.Split('/').Last(), target),
                    EditorStyles.miniButton, GUILayout.MinWidth(110)))
                {
                    var popupRect = GUILayoutUtility.GetLastRect();
                    PopupWindow.Show(popupRect, new RetargetBoneSearchPopup(targetPaths,
                        path => AssignBodyTarget(part, path)));
                }
                using (new EditorGUI.DisabledScope(!targetSet.Contains(selectedTarget ?? "") || matches.Count > 1))
                    if (GUILayout.Button("Assign Selected", GUILayout.Width(105)))
                        AssignBodyTarget(part, selectedTarget);
            }
            if (selectedSource == part.sourcePath)
            {
                EditorGUILayout.LabelField(part.reason, EditorStyles.wordWrappedMiniLabel);
                if (problem != null)
                    EditorGUILayout.HelpBox(part.muscleName + ": " + problem, MessageType.Warning);
            }
        }

        void AssignBodyTarget(RetargetSourcePart part, string path)
        {
            try
            {
                if (RetargetBodyMappings.Find(working, part).Count > 1)
                    throw new InvalidOperationException("Duplicate source mappings: use Show All Mappings to remove the duplicate.");
                EndUndoGroup();
                Record("Assign body target: " + part.muscleName);
                var mapping = RetargetBodyMappings.Assign(working, part, path);
                selectedSource = part.sourcePath;
                if (path != RetargetBoneMapping.UnassignedPath) selectedTarget = path;
                selectedMapping = working.mappings.IndexOf(mapping);
                EndUndoGroup();
                rebuildPending = true;
                Repaint();
            }
            catch (Exception exception) { error = exception.Message; }
        }

        void DrawModels()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawModel(true);
                DrawModel(false);
            }
            EditorGUI.BeginChangeCheck();
            var clip = (AnimationClip)EditorGUILayout.ObjectField("Source Animation", working.previewClip,
                typeof(AnimationClip), false);
            if (EditorGUI.EndChangeCheck())
            {
                Record("Change source animation");
                working.previewClip = clip; time = 0; rebuildPending = true;
            }
        }

        void DrawModel(bool source)
        {
            var old = source ? working.sourceModel : working.targetModel;
            var model = (GameObject)EditorGUILayout.ObjectField(source ? "Source Model" : "Target Model",
                old, typeof(GameObject), false);
            if (model == old) return;
            bool hasConfiguration = working.mappings.Count > 0 ||
                (source ? working.sourcePose.Count : working.targetPose.Count) > 0;
            if (hasConfiguration && !EditorUtility.DisplayDialog("Change model",
                "Changing this model clears its reference pose and all bone mappings in this draft. Original assets are unchanged.",
                "Change Model", "Cancel")) return;
            Record("Change retarget model");
            if (source)
            {
                working.sourceModel = model;
                working.sourcePose.Clear();
                working.sourceSamplingPath = working.sourceSkeletonPath = "";
                selectedSource = "";
            }
            else
            {
                working.targetModel = model; working.targetPose.Clear(); working.targetSkeletonPath = "";
                selectedTarget = "";
            }
            working.mappings.Clear();
            selectedMapping = -1; time = 0; rebuildPending = true;
        }

        void DrawRoots()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                string sampling = PathPopup("Sampling Root", working.sourceSamplingPath, sourcePaths, false);
                if (sampling != working.sourceSamplingPath)
                {
                    Record("Change sampling root"); working.sourceSamplingPath = sampling; rebuildPending = true;
                }
                bool locked = EditorGUILayout.ToggleLeft("In-place source (lock sampling root)", working.lockSourceRoot,
                    GUILayout.Width(260));
                if (locked != working.lockSourceRoot)
                {
                    Record("Change root lock"); working.lockSourceRoot = locked; Evaluate();
                }
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                string source = PathPopup("Source Skeleton", working.sourceSkeletonPath, sourcePaths, false);
                string target = PathPopup("Target Skeleton", working.targetSkeletonPath, targetPaths, false);
                if (source != working.sourceSkeletonPath || target != working.targetSkeletonPath)
                {
                    Record("Change skeleton roots");
                    working.sourceSkeletonPath = source; working.targetSkeletonPath = target; rebuildPending = true;
                }
            }
        }

        void DrawPreview()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                showMeshes = GUILayout.Toggle(showMeshes, "Meshes", EditorStyles.miniButton);
                showBones = GUILayout.Toggle(showBones, "Bones", EditorStyles.miniButton);
                showAxes = GUILayout.Toggle(showAxes, "Selected Axes", EditorStyles.miniButton);
                if (GUILayout.Button("Frame Both", EditorStyles.miniButton)) renderer.ResetView();
                GUILayout.Label("Drag: orbit   Wheel: zoom   Click bone: select", EditorStyles.miniLabel);
            }
            Rect rect = GUILayoutUtility.GetRect(100, Mathf.Clamp(position.height * 0.29f, 180, 340),
                GUILayout.ExpandWidth(true));
            float width = (rect.width - 4) * 0.5f;
            Rect left = new Rect(rect.x, rect.y, width, rect.height);
            Rect right = new Rect(rect.x + width + 4, rect.y, width, rect.height);
            try
            {
                string source = renderer.Draw(left, session, true, working.sourceSkeletonPath,
                    selectedSource, showMeshes, showBones, showAxes);
                string target = renderer.Draw(right, session, false, working.targetSkeletonPath,
                    selectedTarget, showMeshes, showBones, showAxes);
                if (source != null) selectedSource = source;
                if (target != null) selectedTarget = target;
                if (GUI.changed) Repaint();
            }
            catch (Exception exception)
            {
                error = "Preview rendering failed: " + exception.Message;
                playing = false;
            }
            GUI.Label(new Rect(left.x + 8, left.y + 5, 280, 20), "SOURCE: " + working.sourceModel.name,
                EditorStyles.whiteLabel);
            GUI.Label(new Rect(right.x + 8, right.y + 5, 280, 20), "TARGET: " + working.targetModel.name,
                EditorStyles.whiteLabel);
        }

        void DrawPlayback()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                bool mode = GUILayout.Toggle(referenceMode, "Reference Pose", EditorStyles.miniButton, GUILayout.Width(115));
                if (mode != referenceMode)
                {
                    referenceMode = mode; playing = false;
                    if (!mode) Rebuild();
                    Evaluate();
                }
                using (new EditorGUI.DisabledScope(working.previewClip == null || referenceMode))
                {
                    if (GUILayout.Button(playing ? "Pause" : "Play", GUILayout.Width(55)))
                    {
                        playing = !playing; previousTick = EditorApplication.timeSinceStartup;
                    }
                    if (GUILayout.Button("-1", GUILayout.Width(30))) Step(-1);
                    if (GUILayout.Button("+1", GUILayout.Width(30))) Step(1);
                    float length = working.previewClip != null ? working.previewClip.length : 1;
                    EditorGUI.BeginChangeCheck();
                    float next = GUILayout.HorizontalSlider(time, 0, Mathf.Max(0.001f, length));
                    if (EditorGUI.EndChangeCheck()) { time = next; playing = false; Evaluate(); }
                    GUILayout.Label(time.ToString("F3") + " s", GUILayout.Width(62));
                }
                loop = GUILayout.Toggle(loop, "Loop", GUILayout.Width(50));
                speed = EditorGUILayout.Slider(speed, 0.1f, 2, GUILayout.Width(115));
            }
        }

        void DrawCalibration()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                DrawCalibrationSide(true);
                DrawCalibrationSide(false);
            }
            EditorGUILayout.LabelField(referenceMode ?
                "Edit preview positions / rotations, then Capture. Position edits may change bone lengths and deformation." :
                "Fixed position offsets are supported. Animated position transfer, IK and game integration are not included.",
                EditorStyles.miniLabel);
        }

        void DrawCalibrationSide(bool source)
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                string selected = source ? selectedSource : selectedTarget;
                string[] paths = source ? sourcePaths : targetPaths;
                selected = PathPopup(source ? "Source Bone" : "Target Bone", selected, paths, false);
                if (source) selectedSource = selected;
                else selectedTarget = selected;
                var index = source ? session.SourceIndex : session.TargetIndex;
                Transform bone;
                using (new EditorGUI.DisabledScope(!referenceMode))
                {
                    if (index.TryGetValue(selected ?? "", out bone))
                    {
                        EditorGUI.BeginChangeCheck();
                        Vector3 position = EditorGUILayout.Vector3Field(new GUIContent("Local Position",
                            "Reference position in the bone parent's coordinates. May change bone length and deformation. Capture this side to keep it."),
                            bone.localPosition);
                        Vector3 euler = EditorGUILayout.Vector3Field("Local Rotation", bone.localEulerAngles);
                        if (EditorGUI.EndChangeCheck())
                        {
                            Record(source ? "Edit source reference pose" : "Edit target reference pose");
                            session.SetReferencePose(source, selected, position, euler);
                            Repaint();
                        }
                    }
                    EditorGUI.BeginChangeCheck();
                    Vector3 orientation = EditorGUILayout.Vector3Field("Character Orientation",
                        source ? working.sourceOrientation : working.targetOrientation);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Record("Change character orientation");
                        if (source) working.sourceOrientation = orientation;
                        else working.targetOrientation = orientation;
                        rebuildPending = true;
                    }
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button(source ? "Capture Source Pose" : "Capture Target Pose"))
                        {
                            Record("Capture reference pose");
                            session.CapturePose(source);
                            Evaluate();
                        }
                        if (GUILayout.Button("Imported Pose", GUILayout.Width(105)) &&
                            EditorUtility.DisplayDialog("Reset reference pose",
                                "Reset this draft's reference pose to the imported model? Original assets are unchanged.",
                                "Reset Pose", "Cancel"))
                        {
                            Record("Reset reference pose");
                            if (source) working.sourcePose.Clear();
                            else working.targetPose.Clear();
                            rebuildPending = true;
                        }
                    }
                }
            }
        }

        void DrawMappings()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.LabelField(sourceDefinition == null ? "Bone Mappings (" + working.mappings.Count + ")" :
                    "Additional Animation Mappings", EditorStyles.boldLabel);
                if (GUILayout.Button("Add Selected Pair", GUILayout.Width(130)))
                {
                    var bodyPart = sourceDefinition != null ?
                        sourceDefinition.parts.FirstOrDefault(p => p.sourcePath == selectedSource) : null;
                    if (bodyPart != null) AssignBodyTarget(bodyPart, selectedTarget);
                    else
                    {
                        Record("Add bone mapping");
                        working.mappings.Add(new RetargetBoneMapping
                        {
                            label = session.TargetIndex.ContainsKey(selectedTarget ?? "") ?
                                session.TargetIndex[selectedTarget ?? ""].name : "Bone",
                            sourcePath = selectedSource, targetPath = selectedTarget
                        });
                        selectedMapping = working.mappings.Count - 1; rebuildPending = true;
                    }
                }
                if (GUILayout.Button("Suggest Names", GUILayout.Width(110))) SuggestMappings();
            }
            if (sourceDefinition != null)
                showAllMappings = EditorGUILayout.ToggleLeft("Show All Mappings (Advanced / Duplicate Repair)", showAllMappings);
            mappingScroll = EditorGUILayout.BeginScrollView(mappingScroll, GUILayout.MinHeight(85),
                GUILayout.MaxHeight(Mathf.Max(100, position.height - 660)));
            int remove = -1;
            for (int i = 0; i < working.mappings.Count; i++)
            {
                var mapping = working.mappings[i];
                if (mapping == null) continue;
                bool fixedSource = sourceDefinition != null &&
                    sourceDefinition.parts.Any(p => p.sourcePath == mapping.sourcePath);
                if (fixedSource && !showAllMappings) continue;
                using (new EditorGUILayout.HorizontalScope())
                {
                    bool enabled = GUILayout.Toggle(mapping.enabled, "", GUILayout.Width(18));
                    bool wasSelected = selectedMapping == i;
                    bool nowSelected = GUILayout.Toggle(wasSelected, mapping.label, EditorStyles.miniButton,
                        GUILayout.Width(110));
                    if (nowSelected != wasSelected)
                    {
                        selectedMapping = nowSelected ? i : -1;
                        if (nowSelected)
                        {
                            selectedSource = mapping.sourcePath ?? ""; selectedTarget = mapping.targetPath ?? "";
                        }
                    }
                    string source;
                    using (new EditorGUI.DisabledScope(fixedSource))
                        source = PathPopup("", mapping.sourcePath, sourcePaths, true);
                    GUILayout.Label("->", GUILayout.Width(18));
                    string target = PathPopup("", mapping.targetPath, targetPaths, true);
                    float weight = EditorGUILayout.Slider(mapping.weight, 0, 1, GUILayout.Width(130));
                    if (enabled != mapping.enabled || source != mapping.sourcePath ||
                        target != mapping.targetPath || !Mathf.Approximately(weight, mapping.weight))
                    {
                        Record("Edit bone mapping");
                        mapping.enabled = enabled; mapping.sourcePath = source;
                        mapping.targetPath = target; mapping.weight = weight; rebuildPending = true;
                        if (selectedMapping == i)
                        {
                            selectedSource = source ?? ""; selectedTarget = target ?? "";
                        }
                    }
                    if (GUILayout.Button("X", GUILayout.Width(22))) remove = i;
                }
            }
            EditorGUILayout.EndScrollView();
            if (remove >= 0)
            {
                Record("Remove bone mapping"); working.mappings.RemoveAt(remove);
                selectedMapping = -1; rebuildPending = true;
            }
            if (selectedMapping >= 0 && selectedMapping < working.mappings.Count)
            {
                var mapping = working.mappings[selectedMapping];
                EditorGUI.BeginChangeCheck();
                string label;
                Vector3 offset;
                using (new EditorGUILayout.HorizontalScope())
                {
                    label = EditorGUILayout.TextField("Mapping Label", mapping.label);
                    offset = EditorGUILayout.Vector3Field("Target Rotation Offset", mapping.rotationOffset);
                }
                Vector3 positionOffset = EditorGUILayout.Vector3Field(new GUIContent("Target Local Position Offset",
                    "Fixed correction relative to the calibrated target position, in the target bone parent's coordinates. Multiplied by the mapping weight; not world-space or source animation translation."),
                    mapping.positionOffset);
                if (EditorGUI.EndChangeCheck())
                {
                    Record("Edit mapping calibration");
                    mapping.label = label; mapping.rotationOffset = offset;
                    mapping.positionOffset = positionOffset; rebuildPending = true;
                }
                EditorGUILayout.LabelField("Position offset uses target-parent axes and mapping weight. It does not accumulate between frames.",
                    EditorStyles.miniLabel);
            }
        }

        void SuggestMappings()
        {
            var targets = session.TargetIndex.Where(p => p.Key.Length > 0 &&
                RetargetPreviewSession.Under(p.Key, working.targetSkeletonPath))
                .GroupBy(p => Normalize(p.Value.name)).ToDictionary(g => g.Key, g => g.ToList());
            var sources = session.SourceIndex.Where(p => p.Key.Length > 0 &&
                RetargetPreviewSession.Under(p.Key, working.sourceSkeletonPath))
                .GroupBy(p => Normalize(p.Value.name));
            var used = new HashSet<string>(working.mappings.Where(m => m != null).Select(m => m.targetPath));
            var usedSources = new HashSet<string>(working.mappings.Where(m => m != null).Select(m => m.sourcePath));
            Record("Suggest bone mappings");
            int count = 0;
            foreach (var group in sources)
            {
                List<KeyValuePair<string, Transform>> candidates;
                if (group.Count() != 1 || !targets.TryGetValue(group.Key, out candidates) || candidates.Count != 1)
                    continue;
                var target = candidates[0];
                if (usedSources.Contains(group.First().Key)) continue;
                if (!used.Add(target.Key)) continue;
                var source = group.First();
                working.mappings.Add(new RetargetBoneMapping
                {
                    label = target.Value.name, sourcePath = source.Key, targetPath = target.Key
                });
                count++;
            }
            validation = count + " unambiguous name suggestions added. Review every pair; this is not semantic auto-rigging.";
            rebuildPending = true;
        }

        static string Normalize(string name)
        {
            int colon = name.LastIndexOf(':');
            if (colon >= 0) name = name.Substring(colon + 1);
            return new string(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
        }

        static string PathPopup(string label, string path, string[] paths, bool allowNone)
        {
            var values = new List<string>();
            var labels = new List<string>();
            if (allowNone) { values.Add(RetargetBoneMapping.UnassignedPath); labels.Add("<Unassigned>"); }
            foreach (var item in paths)
            {
                values.Add(item);
                labels.Add(item.Length == 0 ? "<Model Root>" : item);
            }
            int current = values.FindIndex(p => p == path);
            if (current < 0)
            {
                current = values.Count;
                values.Add(path);
                labels.Add("<Missing> " + path);
            }
            int next = string.IsNullOrEmpty(label) ?
                EditorGUILayout.Popup(current, labels.ToArray(), GUILayout.MinWidth(70)) :
                EditorGUILayout.Popup(label, current, labels.ToArray());
            return values[next];
        }

        void Step(int direction)
        {
            playing = false;
            float rate = working.previewClip != null ? Mathf.Max(1, working.previewClip.frameRate) : 30;
            float length = working.previewClip != null ? working.previewClip.length : 0;
            time = Mathf.Clamp(time + direction / rate, 0, length);
            Evaluate();
        }

        void Rebuild()
        {
            bool resume = playing;
            playing = false;
            if (session != null) { session.Dispose(); session = null; }
            error = null;
            try
            {
                sourcePaths = Paths(working.sourceModel);
                targetPaths = Paths(working.targetModel);
                if (working.sourceModel == null || working.targetModel == null)
                {
                    if (renderer != null) { renderer.Dispose(); renderer = null; }
                    return;
                }
                if (renderer == null)
                {
                    renderer = new RetargetPreviewRenderer();
                    renderer.BoneSelected += (source, path) =>
                    {
                        if (source) selectedSource = path;
                        else selectedTarget = path;
                        Repaint();
                    };
                }
                session = new RetargetPreviewSession(working, renderer.Scene);
                Evaluate();
                playing = resume && !referenceMode;
            }
            catch (Exception exception)
            {
                ReleasePreview();
                error = exception.Message;
            }
            Repaint();
        }

        static string[] Paths(GameObject model)
        {
            return model == null ? new[] { "" } : RetargetHierarchy.Index(model.transform).Keys
                .OrderBy(p => p, StringComparer.Ordinal).ToArray();
        }

        void Evaluate()
        {
            if (session == null) return;
            try { session.Evaluate(time, referenceMode); error = null; }
            catch (Exception exception) { error = exception.Message; playing = false; }
            Repaint();
        }

        void ReleasePreview()
        {
            playing = false;
            if (session != null) { session.Dispose(); session = null; }
            if (renderer != null) { renderer.Dispose(); renderer = null; }
        }

        void Record(string action)
        {
            int control = GUIUtility.hotControl;
            bool sameGesture = activeUndoGroup >= 0 &&
                string.Equals(activeUndoAction, action, StringComparison.Ordinal) &&
                (control == 0 || activeUndoControl == 0 || control == activeUndoControl);
            if (!sameGesture)
            {
                EndUndoGroup();
                Undo.IncrementCurrentGroup();
                activeUndoGroup = Undo.GetCurrentGroup();
                activeUndoAction = action;
                activeUndoControl = control;
                Undo.SetCurrentGroupName(action);
                Undo.RegisterCompleteObjectUndo(working, action);
            }
            dirty = true;
            EditorUtility.SetDirty(working);
        }

        void EndUndoGroup()
        {
            if (activeUndoGroup < 0) return;
            Undo.CollapseUndoOperations(activeUndoGroup);
            activeUndoGroup = -1;
            activeUndoControl = 0;
            activeUndoAction = null;
        }

        bool ConfirmDiscard()
        {
            return !dirty || EditorUtility.DisplayDialog("Unsaved retarget draft",
                "Discard changes to the current draft?", "Discard", "Cancel");
        }

        void Save(bool saveAs)
        {
            try
            {
                if (session != null)
                {
                    Record("Capture reference poses");
                    if (!referenceMode) session.Evaluate(time, true);
                    session.CapturePose(true);
                    session.CapturePose(false);
                    Evaluate();
                }
                RetargetProfile destination = savedProfile;
                if (saveAs || destination == null)
                {
                    string path = EditorUtility.SaveFilePanelInProject("Save Retarget Profile", "RetargetProfile",
                        "asset", "Save mapping and reference poses. No model assets will be modified.");
                    if (string.IsNullOrEmpty(path)) return;
                    if (AssetDatabase.LoadMainAssetAtPath(path) != null)
                        throw new InvalidOperationException("Choose a new path; Save As does not overwrite existing assets.");
                    destination = CreateInstance<RetargetProfile>();
                    CopyProfile(working, destination);
                    destination.name = Path.GetFileNameWithoutExtension(path);
                    AssetDatabase.CreateAsset(destination, path);
                }
                else
                {
                    Undo.RecordObject(destination, "Save retarget profile");
                    string name = destination.name;
                    CopyProfile(working, destination);
                    destination.name = name;
                    EditorUtility.SetDirty(destination);
                }
                AssetDatabase.SaveAssets();
                savedProfile = destination;
                dirty = false;
                SessionState.SetBool(DraftKey + ".Dirty", false);
                validation = "Profile saved. Source models, scales, scenes, and Addressables are unchanged.";
            }
            catch (Exception exception) { error = exception.Message; }
        }

        static void CopyProfile(RetargetProfile source, RetargetProfile target)
        {
            HideFlags flags = target.hideFlags;
            EditorUtility.CopySerialized(source, target);
            target.hideFlags = flags;
        }

        void ValidateProfile()
        {
            ValidateProfile(false);
        }

        void ValidateProfile(bool forPublish)
        {
            RefreshDefinition();
            Rebuild();
            if (session == null) return;
            int enabled = working.mappings.Count(m => m != null && m.enabled);
            if (sourceDefinition != null)
            {
                var sourceSet = new HashSet<string>(sourcePaths, StringComparer.Ordinal);
                var targetSet = new HashSet<string>(targetPaths, StringComparer.Ordinal);
                var problems = sourceDefinition.parts.Where(p => p.required)
                    .Select(p => new { part = p, problem = RetargetBodyMappings.Problem(working, p, sourceSet, targetSet) })
                    .Where(p => p.problem != null).Select(p => p.part.muscleName + ": " + p.problem).ToArray();
                if (problems.Length > 0)
                {
                    validation = (forPublish ? "Publish check FAILED:\n" : "Required body mappings incomplete:\n") +
                        string.Join("\n", problems);
                    return;
                }
            }
            else if (forPublish)
            {
                validation = "Publish check FAILED: assign a valid exported Source Definition first.";
                return;
            }
            if (session.MappingErrors.Count > 0)
            {
                validation = (forPublish ? "Publish check FAILED:\n" : "Mapping check FAILED:\n") +
                    string.Join("\n", session.MappingErrors.ToArray());
                return;
            }
            validation = "Preview valid. " + enabled + " enabled mappings; " +
                session.SourceIndex.Count + " source transforms, " + session.TargetIndex.Count + " target transforms.\n" +
                (sourceDefinition == null ? "No source definition: physics readiness is not verified.\n" :
                    "Required body mappings are valid. Physics and gameplay remain unverified.\n") +
                string.Join("\n", session.Warnings.Distinct().ToArray());
        }
    }
}
