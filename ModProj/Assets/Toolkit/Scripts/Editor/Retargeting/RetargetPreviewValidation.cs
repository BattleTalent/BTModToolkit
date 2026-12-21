using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor.SceneManagement;
using CrossLink.Retargeting;

namespace CrossLink.EditorTools.Retargeting
{
    [InitializeOnLoad]
    public static class RetargetPreviewValidation
    {
        [Serializable]
        sealed class Request
        {
            public string id;
            public bool graphics;
        }

        static double nextRequestCheck;
        static string requestId;

        static RetargetPreviewValidation()
        {
            EditorApplication.update += CheckRequest;
        }

        static void CheckRequest()
        {
            if (EditorApplication.timeSinceStartup < nextRequestCheck || EditorApplication.isCompiling ||
                EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
            nextRequestCheck = EditorApplication.timeSinceStartup + 1;
            string path = Path.GetFullPath(Path.Combine(Application.dataPath, "../../work/retarget-preview/request.json"));
            if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddMinutes(-15)) return;
            Request request;
            try { request = JsonUtility.FromJson<Request>(File.ReadAllText(path)); }
            catch { return; }
            const string key = "MTK.RetargetPreview.LastValidationRequest";
            if (request == null || string.IsNullOrEmpty(request.id) ||
                SessionState.GetString(key, "") == request.id) return;
            SessionState.SetString(key, request.id);
            requestId = request.id;
            try { RunChecks(false, request.graphics); }
            catch (Exception exception) { Debug.LogError("Retarget validation failed: " + exception.Message); }
            finally { requestId = null; }
        }

        [Serializable]
        sealed class Report
        {
            public string requestId;
            public string unityVersion;
            public string status;
            public string error;
            public List<string> checks = new List<string>();
        }

        [MenuItem("Tools/Mod Toolkit/Retargeting/Run Validation")]
        public static void Run()
        {
            RunChecks(false);
        }

        public static void RunBatch()
        {
            RunChecks(true);
        }

        public static void RunGraphicsBatch()
        {
            RunChecks(true, true);
        }

        static void RunChecks(bool batch, bool graphics = false)
        {
            var report = new Report { requestId = requestId, unityVersion = Application.unityVersion, status = "FAILED" };
            Scene scene = EditorSceneManager.NewPreviewScene();
            try
            {
                var sourceFrame = Node("SourceFrame", null, scene);
                var targetFrame = Node("TargetFrame", null, scene);
                sourceFrame.rotation = Quaternion.Euler(0, 35, 0);
                targetFrame.rotation = Quaternion.Euler(0, -70, 0);
                sourceFrame.position = new Vector3(-4, 0, 0);
                targetFrame.position = new Vector3(5, 0, 0);
                var source = Node("Source", sourceFrame, scene);
                var target = Node("Target", targetFrame, scene);
                var sourceHip = Node("Hip", source, scene);
                var sourceLeg = Node("Leg", sourceHip, scene);
                var targetHip = Node("DifferentHip", target, scene);
                var targetLeg = Node("DifferentLeg", targetHip, scene);
                var unmapped = Node("ExtraBone", targetLeg, scene);
                sourceLeg.localPosition = new Vector3(0, -1, 0);
                targetLeg.localPosition = new Vector3(0, -2, 0);
                sourceHip.localRotation = Quaternion.Euler(0, 0, 15);
                targetHip.localRotation = Quaternion.Euler(0, 40, 0);
                targetLeg.localRotation = Quaternion.Euler(25, 0, 30);
                unmapped.localRotation = Quaternion.Euler(12, 7, 0);
                var sourcePose = RetargetHierarchy.Capture(source);
                var targetPose = RetargetHierarchy.Capture(target);
                Quaternion targetHipReference = Quaternion.Inverse(targetFrame.rotation) * targetHip.rotation;
                Quaternion targetLegReference = Quaternion.Inverse(targetFrame.rotation) * targetLeg.rotation;
                Quaternion sourceLegReference = Quaternion.Inverse(sourceFrame.rotation) * sourceLeg.rotation;
                Quaternion extraReference = unmapped.localRotation;
                var mappings = new List<RetargetBoneMapping>
                {
                    new RetargetBoneMapping { label = "Leg", sourcePath = "Hip/Leg",
                        targetPath = "DifferentHip/DifferentLeg" },
                    new RetargetBoneMapping { label = "Hip", sourcePath = "Hip", targetPath = "DifferentHip" }
                };
                var solver = new RetargetSolver(source, target, sourceFrame, targetFrame, mappings);
                solver.Evaluate();
                Near(targetHip.rotation, targetFrame.rotation * targetHipReference, "Reference hip identity");
                Near(targetLeg.rotation, targetFrame.rotation * targetLegReference, "Reference leg identity");
                report.checks.Add("Different names and joint reference axes preserve the target reference pose");

                Quaternion motion = Quaternion.Euler(30, 12, -8);
                sourceHip.rotation = sourceFrame.rotation * motion *
                    Quaternion.Inverse(sourceFrame.rotation) * sourceHip.rotation;
                solver.Evaluate();
                Near(targetHip.rotation, targetFrame.rotation * motion * targetHipReference, "Character-space delta");
                Quaternion sourceLegNow = Quaternion.Inverse(sourceFrame.rotation) * sourceLeg.rotation;
                Near(targetLeg.rotation, targetFrame.rotation * sourceLegNow *
                    Quaternion.Inverse(sourceLegReference) * targetLegReference, "Parent-first absolute solve");
                Near(unmapped.localRotation, extraReference, "Unmapped local pose");
                Require(Vector3.Distance(targetLeg.localPosition, new Vector3(0, -2, 0)) < 0.00001f,
                    "Target bone length changed.");
                report.checks.Add("Parent-first mapping, target bone lengths, and unmapped local poses");

                Quaternion expected = targetLeg.rotation;
                for (int i = 0; i < 100; i++)
                {
                    RetargetHierarchy.Restore(target, targetPose);
                    solver.Evaluate();
                    Near(targetLeg.rotation, expected, "Repeated evaluation drift");
                }
                report.checks.Add("100 restored evaluations are deterministic and drift-free");

                RetargetHierarchy.Restore(source, sourcePose);
                RetargetHierarchy.Restore(target, targetPose);
                sourceFrame.rotation = Quaternion.Euler(10, 140, 0);
                targetFrame.rotation = Quaternion.Euler(-5, 50, 0);
                solver.Evaluate();
                Near(targetHip.rotation, targetFrame.rotation * targetHipReference, "Display frame rotation");
                Near(targetLeg.rotation, targetFrame.rotation * targetLegReference, "Display frame rotation leg");
                report.checks.Add("Independent display frame rotations do not leak into the result");

                mappings[0].weight = 0;
                RetargetHierarchy.Restore(source, sourcePose);
                RetargetHierarchy.Restore(target, targetPose);
                solver = new RetargetSolver(source, target, sourceFrame, targetFrame, mappings);
                sourceLeg.localRotation = Quaternion.Euler(70, 5, 15);
                Quaternion before = targetLeg.rotation;
                solver.Evaluate();
                Near(targetLeg.rotation, before, "Zero weight");
                report.checks.Add("Zero-weight mapping does not move the target");

                ValidatePositionOffsets(source, target, sourceFrame, targetFrame, scene, report);
                mappings.Add(new RetargetBoneMapping { sourcePath = "Hip", targetPath = "DifferentHip" });
                MustThrow(() => new RetargetSolver(source, target, sourceFrame, targetFrame, mappings));
                mappings.RemoveAt(mappings.Count - 1);
                mappings[0].sourcePath = "Missing";
                MustThrow(() => new RetargetSolver(source, target, sourceFrame, targetFrame, mappings));
                Node("Hip", source, scene);
                MustThrow(() => RetargetHierarchy.Index(source));
                report.checks.Add("Missing bones, duplicate target writes, and ambiguous paths are rejected");

                ValidateSession(scene, report);
                report.checks.AddRange(RetargetSourceDefinitionValidation.Run());
                if (graphics) ValidateRendering(report);
                report.status = "PASSED";
                Debug.Log("Retarget preview validation PASSED (" + report.checks.Count + " checks).");
            }
            catch (Exception exception)
            {
                report.error = exception.ToString();
                Debug.LogException(exception);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
                string directory = Path.GetFullPath(Path.Combine(Application.dataPath, "../../work/retarget-preview"));
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "validation.json"), JsonUtility.ToJson(report, true));
            }
            if (report.status != "PASSED")
            {
                if (batch) EditorApplication.Exit(1);
                else throw new InvalidOperationException(report.error);
            }
        }

        static Transform Node(string name, Transform parent, Scene scene)
        {
            var go = new GameObject(name);
            if (parent != null) go.transform.SetParent(parent, false);
            else SceneManager.MoveGameObjectToScene(go, scene);
            return go.transform;
        }

        static void ValidatePositionOffsets(Transform source, Transform target,
            Transform sourceFrame, Transform targetFrame, Scene scene, Report report)
        {
            var parent = Node("PositionParent", target, scene);
            parent.localRotation = Quaternion.Euler(18, 47, 73);
            var child = Node("PositionChild", parent, scene);
            child.localPosition = new Vector3(0.12f, -0.55f, 0.08f);
            var extra = Node("PositionExtra", child, scene);
            extra.localPosition = new Vector3(0, -0.2f, 0);
            Vector3 childReference = child.localPosition;
            Vector3 extraReference = extra.localPosition;
            var mappings = new List<RetargetBoneMapping>
            {
                new RetargetBoneMapping
                {
                    sourcePath = "", targetPath = "PositionParent/PositionChild", weight = 0.5f,
                    positionOffset = new Vector3(0.02f, 0.3f, -0.04f)
                },
                new RetargetBoneMapping
                {
                    sourcePath = "", targetPath = "PositionParent",
                    positionOffset = new Vector3(0.05f, 0.1f, 0.02f)
                }
            };
            var solver = new RetargetSolver(source, target, sourceFrame, targetFrame, mappings);
            Vector3 expected = childReference + mappings[0].positionOffset * mappings[0].weight;
            for (int i = 0; i < 100; i++)
            {
                solver.Evaluate();
                Near(child.localPosition, expected, "Position offset accumulated");
                Near(parent.localPosition, mappings[1].positionOffset, "Parent offset accumulated");
                Near(extra.localPosition, extraReference, "Unmapped child position changed");
                Near(child.position, parent.TransformPoint(expected), "Offset must use parent-local coordinates");
            }
            report.checks.Add("Weighted parent-local position offsets are drift-free across 100 evaluations");
            mappings[0].weight = 0;
            mappings[1].positionOffset = Vector3.zero;
            child.localPosition = childReference;
            parent.localPosition = Vector3.zero;
            solver = new RetargetSolver(source, target, sourceFrame, targetFrame, mappings);
            solver.Evaluate();
            Near(child.localPosition, childReference, "Zero-weight position offset");
            Near(parent.localPosition, Vector3.zero, "Zero position offset compatibility");
            mappings[0].enabled = false;
            mappings[1].enabled = false;
            solver = new RetargetSolver(source, target, sourceFrame, targetFrame, mappings);
            Vector3 untouched = childReference + Vector3.one * 0.03f;
            child.localPosition = untouched;
            solver.Evaluate();
            Near(child.localPosition, untouched, "Disabled mapping wrote a position");
            report.checks.Add("Zero offsets retain legacy behavior; zero weights and disabled mappings do not apply offsets");
        }

        static void ValidateSession(Scene scene, Report report)
        {
            const string modelPath = "Assets/Toolkit/Prefabs/Skin/Warrior_Rig.fbx";
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(modelPath);
            Require(model != null, "Validation fixture not found: " + modelPath);
            string assetBefore = FileFingerprint(modelPath);
            string metaBefore = FileFingerprint(modelPath + ".meta");
            string hierarchyBefore = JsonUtility.ToJson(new PoseArchive { pose = RetargetHierarchy.Capture(model.transform) });
            Scene activeScene = SceneManager.GetActiveScene();
            bool dirtyBefore = activeScene.isDirty;
            var profile = ScriptableObject.CreateInstance<RetargetProfile>();
            var roundTrip = ScriptableObject.CreateInstance<RetargetProfile>();
            var clip = new AnimationClip { name = "RetargetSyntheticWalk", legacy = true, frameRate = 30 };
            RetargetPreviewSession preview = null;
            try
            {
                var index = RetargetHierarchy.Index(model.transform);
                string animatedPath = index.Keys.Where(p => p.Length > 0 && index[p].childCount > 0)
                    .OrderByDescending(p => p.Count(c => c == '/')).First();
                Quaternion initial = index[animatedPath].localRotation;
                Quaternion animated = initial * Quaternion.Euler(35, 12, -7);
                string[] components = { "x", "y", "z", "w" };
                for (int i = 0; i < 4; i++)
                    clip.SetCurve(animatedPath, typeof(Transform), "m_LocalRotation." + components[i],
                        AnimationCurve.Linear(0, initial[i], 1, animated[i]));
                clip.SetCurve("", typeof(Transform), "m_LocalPosition.x", AnimationCurve.Linear(0, 0, 1, 5));
                profile.sourceModel = profile.targetModel = model;
                profile.previewClip = clip;
                profile.mappings.Add(new RetargetBoneMapping
                {
                    label = "Animated joint", sourcePath = animatedPath, targetPath = animatedPath
                });
                preview = new RetargetPreviewSession(profile, scene);
                Require(preview.Source.GetComponentsInChildren<MonoBehaviour>(true).Length == 0 &&
                    preview.Source.GetComponentsInChildren<Animator>(true).Length == 0 &&
                    preview.Source.GetComponentsInChildren<Collider>(true).Length == 0,
                    "Gameplay components leaked into the preview.");
                foreach (var skin in preview.Target.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                    Require(skin.bones.All(b => b == preview.Target || b.IsChildOf(preview.Target)),
                        "A copied renderer still references asset bones.");
                report.checks.Add("Real imported FBX is cloned as visual-only geometry with remapped skin bones");

                preview.Evaluate(0, false);
                Vector3 sourceRootPosition = preview.Source.localPosition;
                Quaternion atZero = preview.TargetIndex[animatedPath].localRotation;
                preview.Evaluate(0.75f, false);
                Quaternion atThreeQuarters = preview.TargetIndex[animatedPath].localRotation;
                Require(Quaternion.Angle(atZero, atThreeQuarters) > 1, "Synthetic clip did not animate the target.");
                Near(preview.TargetIndex[animatedPath].rotation, preview.SourceIndex[animatedPath].rotation,
                    "Same-rig animation equality");
                preview.Evaluate(0.15f, false);
                preview.Evaluate(0.75f, false);
                Near(preview.TargetIndex[animatedPath].localRotation, atThreeQuarters, "Scrub determinism");
                Require(Vector3.Distance(preview.Source.localPosition, sourceRootPosition) < 0.0001f,
                    "In-place root lock failed.");
                report.checks.Add("Generic clip sampling, backward scrubbing, and in-place root lock");

                preview.Evaluate(0, true);
                Vector3 calibrated = preview.TargetIndex[animatedPath].localEulerAngles + new Vector3(5, 10, 2);
                Vector3 calibratedPosition = preview.TargetIndex[animatedPath].localPosition + new Vector3(0.03f, 0.12f, -0.02f);
                Vector3 sourcePosition = preview.SourceIndex[animatedPath].localPosition + new Vector3(0.01f, 0.04f, 0);
                Vector3 positionOffset = new Vector3(0, 0.08f, 0.01f);
                preview.SetReferencePosition(false, animatedPath, calibratedPosition);
                preview.SetReferenceRotation(false, animatedPath, calibrated);
                preview.SetReferencePosition(true, animatedPath, sourcePosition);
                preview.CapturePose(false);
                preview.CapturePose(true);
                profile.mappings[0].positionOffset = positionOffset;
                profile.mappings.Add(new RetargetBoneMapping { enabled = false });
                EditorJsonUtility.FromJsonOverwrite(EditorJsonUtility.ToJson(profile), roundTrip);
                Require(roundTrip.sourceModel == model && roundTrip.targetModel == model &&
                    roundTrip.sourcePose.Count == index.Count && roundTrip.targetPose.Count == index.Count,
                    "Profile model references or reference poses did not survive serialization.");
                Require(roundTrip.mappings[1].sourcePath == RetargetBoneMapping.UnassignedPath,
                    "Unassigned mapping became the model root.");
                Near(roundTrip.mappings[0].positionOffset, positionOffset, "Position offset serialization");
                preview.Dispose();
                preview = new RetargetPreviewSession(roundTrip, scene);
                preview.Evaluate(0, true);
                Near(preview.TargetIndex[animatedPath].localRotation, Quaternion.Euler(calibrated), "Restored calibration");
                Near(preview.TargetIndex[animatedPath].localPosition, calibratedPosition, "Restored target reference position");
                Near(preview.SourceIndex[animatedPath].localPosition, sourcePosition, "Restored source reference position");
                report.checks.Add("Profile serialization round-trip preserves assets, calibration, and unassigned mappings");

                preview.Evaluate(0.75f, false);
                Near(preview.TargetIndex[animatedPath].localPosition, calibratedPosition + positionOffset,
                    "Animated target position correction");
                preview.Evaluate(0.15f, false);
                preview.Evaluate(0.75f, false);
                Near(preview.TargetIndex[animatedPath].localPosition, calibratedPosition + positionOffset,
                    "Position correction changed after scrubbing");
                // This is the same reference-only capture sequence used by the window's Save action.
                preview.Evaluate(0.75f, true);
                preview.CapturePose(true);
                preview.CapturePose(false);
                Near(roundTrip.targetPose.First(p => p.path == animatedPath).localPosition, calibratedPosition,
                    "Saving baked the position offset into the reference pose");
                preview.Dispose();
                preview = new RetargetPreviewSession(roundTrip, scene);
                preview.Evaluate(0.75f, false);
                Near(preview.TargetIndex[animatedPath].localPosition, calibratedPosition + positionOffset,
                    "Position correction was applied twice after save/reload");
                report.checks.Add("Edited reference positions persist; scrubbing and save/reload apply fixed offsets exactly once");

                roundTrip.mappings.Add(new RetargetBoneMapping { sourcePath = "Missing", targetPath = animatedPath });
                preview.Dispose();
                preview = new RetargetPreviewSession(roundTrip, scene);
                Require(preview.MappingErrors.Count > 0, "Invalid mappings were not reported for interactive repair.");
                report.checks.Add("Incomplete mappings remain editable instead of destroying the preview");
            }
            finally
            {
                if (preview != null) preview.Dispose();
                UnityEngine.Object.DestroyImmediate(profile);
                UnityEngine.Object.DestroyImmediate(roundTrip);
                UnityEngine.Object.DestroyImmediate(clip);
            }
            Require(FileFingerprint(modelPath) == assetBefore && FileFingerprint(modelPath + ".meta") == metaBefore,
                "Preview modified the source model or importer metadata.");
            Require(JsonUtility.ToJson(new PoseArchive { pose = RetargetHierarchy.Capture(model.transform) }) == hierarchyBefore,
                "Preview modified the asset hierarchy.");
            Require(SceneManager.GetActiveScene() == activeScene && activeScene.isDirty == dirtyBefore,
                "Preview changed or dirtied the active scene.");
            report.checks.Add("Asset bytes, importer metadata, hierarchy, and active scene remain unchanged");
        }

        [Serializable]
        sealed class PoseArchive
        {
            public List<RetargetBonePose> pose;
        }

        static string FileFingerprint(string assetPath)
        {
            using (var hash = System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(File.ReadAllBytes(assetPath)));
        }

        static void ValidateRendering(Report report)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Toolkit/Prefabs/Skin/Warrior_Rig.fbx");
            var profile = ScriptableObject.CreateInstance<RetargetProfile>();
            profile.sourceModel = profile.targetModel = model;
            Texture2D source = null, target = null, combined = null;
            try
            {
                using (var renderer = new RetargetPreviewRenderer())
                using (var session = new RetargetPreviewSession(profile, renderer.Scene))
                {
                    session.Evaluate(0, true);
                    source = renderer.Snapshot(session, true);
                    target = renderer.Snapshot(session, false);
                    Require(source != null && target != null, "Preview renderer returned no texture.");
                    var pixels = source.GetPixels32();
                    Color32 background = pixels[0];
                    int changed = pixels.Count(p => Math.Abs(p.r - background.r) +
                        Math.Abs(p.g - background.g) + Math.Abs(p.b - background.b) > 15);
                    Require(changed > 100, "Preview texture contains no visible model.");
                    combined = new Texture2D(source.width + target.width, source.height, TextureFormat.RGBA32, false);
                    combined.SetPixels(0, 0, source.width, source.height, source.GetPixels());
                    combined.SetPixels(source.width, 0, target.width, target.height, target.GetPixels());
                    combined.Apply();
                    string directory = Path.GetFullPath(Path.Combine(Application.dataPath, "../../work/retarget-preview"));
                    Directory.CreateDirectory(directory);
                    File.WriteAllBytes(Path.Combine(directory, "source-target.png"), combined.EncodeToPNG());
                }
                report.checks.Add("Both preview cameras render real skinned geometry (source-target.png)");
            }
            finally
            {
                if (source != null) UnityEngine.Object.DestroyImmediate(source);
                if (target != null) UnityEngine.Object.DestroyImmediate(target);
                if (combined != null) UnityEngine.Object.DestroyImmediate(combined);
                UnityEngine.Object.DestroyImmediate(profile);
            }
        }

        static void Near(Quaternion actual, Quaternion expected, string message)
        {
            Require(Quaternion.Angle(actual, expected) < 0.05f, message + ": " + Quaternion.Angle(actual, expected));
        }

        static void Near(Vector3 actual, Vector3 expected, string message)
        {
            Require(Vector3.Distance(actual, expected) < 0.00001f,
                message + ": " + actual + " instead of " + expected);
        }

        static void MustThrow(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Expected validation failure was not raised.");
        }

        static void Require(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
