using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using CrossLink.Retargeting;

namespace CrossLink.EditorTools.Retargeting
{
    public sealed class RetargetPreviewSession : IDisposable
    {
        sealed class PoseEntry
        {
            public Transform bone;
            public Vector3 position, scale;
            public Quaternion rotation;
        }

        readonly RetargetProfile profile;
        readonly GameObject sourceFrameObject, targetFrameObject;
        readonly List<PoseEntry> sourcePose;
        readonly List<PoseEntry> targetPose;
        RetargetSolver solver;

        public Transform Source { get; private set; }
        public Transform Target { get; private set; }
        public Dictionary<string, Transform> SourceIndex { get; private set; }
        public Dictionary<string, Transform> TargetIndex { get; private set; }
        public Bounds SourceBounds { get; private set; }
        public Bounds TargetBounds { get; private set; }
        public bool IsDisposed { get; private set; }
        public List<string> Warnings { get; private set; }
        public List<string> MappingErrors { get; private set; }

        public RetargetPreviewSession(RetargetProfile profile, Scene scene)
        {
            this.profile = profile;
            Warnings = new List<string>();
            MappingErrors = new List<string>();
            if (profile == null || profile.sourceModel == null || profile.targetModel == null)
                throw new InvalidOperationException("Select both source and target model assets.");
            if (!EditorUtility.IsPersistent(profile.sourceModel) || !EditorUtility.IsPersistent(profile.targetModel))
                throw new InvalidOperationException("Use Project assets, not objects from the open scene.");
            if (profile.previewClip != null && profile.previewClip.isHumanMotion)
                throw new InvalidOperationException("This preview supports Generic transform clips, not Humanoid clips.");
            sourceFrameObject = new GameObject("Retarget Source Preview");
            targetFrameObject = new GameObject("Retarget Target Preview");
            sourceFrameObject.hideFlags = targetFrameObject.hideFlags = HideFlags.HideAndDontSave;
            SceneManager.MoveGameObjectToScene(sourceFrameObject, scene);
            SceneManager.MoveGameObjectToScene(targetFrameObject, scene);
            try
            {
                var sourceAlignment = new GameObject("Source Orientation").transform;
                sourceAlignment.gameObject.hideFlags = HideFlags.HideAndDontSave;
                sourceAlignment.SetParent(sourceFrameObject.transform, false);
                sourceAlignment.localRotation = Quaternion.Euler(profile.sourceOrientation);
                var targetAlignment = new GameObject("Target Orientation").transform;
                targetAlignment.gameObject.hideFlags = HideFlags.HideAndDontSave;
                targetAlignment.SetParent(targetFrameObject.transform, false);
                targetAlignment.localRotation = Quaternion.Euler(profile.targetOrientation);
                Source = CloneVisual(profile.sourceModel, sourceAlignment);
                Target = CloneVisual(profile.targetModel, targetAlignment);
                SourceIndex = RetargetHierarchy.Index(Source);
                TargetIndex = RetargetHierarchy.Index(Target);
                RequireRoot(SourceIndex, profile.sourceSkeletonPath, "Source skeleton");
                RequireRoot(TargetIndex, profile.targetSkeletonPath, "Target skeleton");
                RequireRoot(SourceIndex, profile.sourceSamplingPath, "Animation sampling");
                sourcePose = BindPose(SourceIndex, profile.sourcePose, RetargetHierarchy.Capture(Source));
                targetPose = BindPose(TargetIndex, profile.targetPose, RetargetHierarchy.Capture(Target));
                Restore(sourcePose);
                Restore(targetPose);
                Rebind();
                SourceBounds = Measure(Source);
                TargetBounds = Measure(Target);
                float separation = Mathf.Max(0.5f, SourceBounds.extents.x + TargetBounds.extents.x + 0.3f);
                sourceFrameObject.transform.position = new Vector3(-separation * 0.5f - SourceBounds.center.x, 0, 0);
                targetFrameObject.transform.position = new Vector3(separation * 0.5f - TargetBounds.center.x, 0, 0);
                SourceBounds = Measure(Source);
                TargetBounds = Measure(Target);
                CheckAnimationBindings();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Rebind()
        {
            Restore(sourcePose);
            Restore(targetPose);
            MappingErrors.Clear();
            Warnings.Clear();
            var enabledMappings = new List<RetargetBoneMapping>();
            var written = new HashSet<string>(StringComparer.Ordinal);
            foreach (var mapping in profile.mappings.Where(m => m != null && m.enabled))
            {
                if (!Under(mapping.sourcePath, profile.sourceSkeletonPath) ||
                    !Under(mapping.targetPath, profile.targetSkeletonPath))
                {
                    MappingErrors.Add("Mapping is unassigned or outside its selected skeleton: " + mapping.label);
                    continue;
                }
                if (!SourceIndex.ContainsKey(mapping.sourcePath) || !TargetIndex.ContainsKey(mapping.targetPath))
                {
                    MappingErrors.Add("Mapping contains a missing bone: " + mapping.label);
                    continue;
                }
                if (!written.Add(mapping.targetPath))
                {
                    MappingErrors.Add("Multiple mappings write the same target: " + mapping.targetPath);
                    continue;
                }
                enabledMappings.Add(mapping);
            }
            solver = new RetargetSolver(Source, Target, sourceFrameObject.transform,
                targetFrameObject.transform, enabledMappings);
            if (solver.BindingCount == 0) Warnings.Add("No enabled mappings. Add a mapping or suggest name matches.");
            Warnings.Add("Reference positions and fixed offsets are supported; no animated position transfer, leg IK, foot locking, or export.");
        }

        public void Evaluate(float time, bool referenceMode)
        {
            if (IsDisposed) return;
            Restore(sourcePose);
            Restore(targetPose);
            if (referenceMode) return;
            if (profile.previewClip != null)
            {
                var samplingRoot = SourceIndex[profile.sourceSamplingPath ?? ""];
                profile.previewClip.SampleAnimation(samplingRoot.gameObject,
                    Mathf.Clamp(time, 0, profile.previewClip.length));
                if (profile.lockSourceRoot)
                {
                    var rootPose = sourcePose.First(p => p.bone == samplingRoot);
                    samplingRoot.localPosition = rootPose.position;
                    samplingRoot.localRotation = rootPose.rotation;
                    samplingRoot.localScale = rootPose.scale;
                }
                // Curves are not allowed to change model or bone scale in this prototype.
                foreach (var entry in sourcePose) entry.bone.localScale = entry.scale;
            }
            solver.Evaluate();
        }

        public void CapturePose(bool source)
        {
            var root = source ? Source : Target;
            var pose = RetargetHierarchy.Capture(root);
            if (source) profile.sourcePose = pose;
            else profile.targetPose = pose;
            var entries = BindPose(source ? SourceIndex : TargetIndex, pose, pose);
            var destination = source ? sourcePose : targetPose;
            destination.Clear();
            destination.AddRange(entries);
            Rebind();
        }

        public void SetReferenceRotation(bool source, string path, Vector3 euler)
        {
            var entries = source ? sourcePose : targetPose;
            var index = source ? SourceIndex : TargetIndex;
            Transform bone;
            if (!index.TryGetValue(path, out bone)) return;
            var entry = entries.First(p => p.bone == bone);
            SetReferencePose(source, path, entry.position, Quaternion.Euler(euler));
        }

        public void SetReferencePosition(bool source, string path, Vector3 position)
        {
            var entries = source ? sourcePose : targetPose;
            var index = source ? SourceIndex : TargetIndex;
            Transform bone;
            if (!index.TryGetValue(path, out bone)) return;
            var entry = entries.First(p => p.bone == bone);
            SetReferencePose(source, path, position, entry.rotation);
        }

        public void SetReferencePose(bool source, string path, Vector3 position, Vector3 euler)
        {
            SetReferencePose(source, path, position, Quaternion.Euler(euler));
        }

        public void SetReferencePose(bool source, string path, Vector3 position, Quaternion rotation)
        {
            var entries = source ? sourcePose : targetPose;
            var index = source ? SourceIndex : TargetIndex;
            Transform bone;
            if (!index.TryGetValue(path, out bone)) return;
            var entry = entries.First(p => p.bone == bone);
            entry.position = position;
            entry.rotation = rotation;
            Restore(entries);

            var profilePose = source ? profile.sourcePose : profile.targetPose;
            if (profilePose == null || profilePose.Count != entries.Count)
            {
                profilePose = RetargetHierarchy.Capture(source ? Source : Target);
                if (source) profile.sourcePose = profilePose;
                else profile.targetPose = profilePose;
            }

            var saved = profilePose.FirstOrDefault(p => p != null && p.path == path);
            if (saved == null)
                throw new InvalidOperationException("Reference pose contains a missing bone: " + path);
            saved.localPosition = position;
            saved.localRotation = entry.rotation;
        }

        public static bool Under(string path, string root)
        {
            root = root ?? "";
            return path != null && (root.Length == 0 || path == root ||
                path.StartsWith(root + "/", StringComparison.Ordinal));
        }

        public Bounds CombinedBounds()
        {
            var bounds = SourceBounds;
            bounds.Encapsulate(TargetBounds);
            return bounds;
        }

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            if (sourceFrameObject != null) UnityEngine.Object.DestroyImmediate(sourceFrameObject);
            if (targetFrameObject != null) UnityEngine.Object.DestroyImmediate(targetFrameObject);
        }

        void CheckAnimationBindings()
        {
            if (profile.previewClip == null)
            {
                Warnings.Add("No animation selected. Reference-pose mapping can still be configured.");
                return;
            }
            var samplingRoot = SourceIndex[profile.sourceSamplingPath ?? ""];
            var index = RetargetHierarchy.Index(samplingRoot);
            var bindings = AnimationUtility.GetCurveBindings(profile.previewClip);
            int transforms = 0, missing = 0;
            foreach (var binding in bindings)
            {
                if (binding.type != typeof(Transform)) continue;
                transforms++;
                if (!index.ContainsKey(binding.path)) missing++;
            }
            if (transforms == 0)
                throw new InvalidOperationException("Clip has no Transform curves. Select a Generic bone animation.");
            if (missing > 0)
                throw new InvalidOperationException(missing + " Transform curve paths are missing. Fix Source Sampling Root.");
        }

        static void RequireRoot(Dictionary<string, Transform> index, string path, string label)
        {
            if (!index.ContainsKey(path ?? ""))
                throw new InvalidOperationException(label + " root does not exist: " + path);
        }

        static List<PoseEntry> BindPose(Dictionary<string, Transform> index,
            List<RetargetBonePose> saved, List<RetargetBonePose> fallback)
        {
            var poses = saved != null && saved.Count > 0 ? saved : fallback;
            if (poses.Count != index.Count)
                throw new InvalidOperationException("Saved reference pose no longer matches this model. Reset its reference pose.");
            var result = new List<PoseEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pose in poses)
            {
                Transform bone;
                if (pose == null || pose.path == null || !index.TryGetValue(pose.path, out bone) || !seen.Add(pose.path))
                    throw new InvalidOperationException("Reference pose contains missing or duplicate bone paths.");
                result.Add(new PoseEntry
                {
                    bone = bone, position = pose.localPosition,
                    rotation = pose.localRotation, scale = pose.localScale
                });
            }
            return result;
        }

        static void Restore(List<PoseEntry> pose)
        {
            foreach (var entry in pose)
            {
                entry.bone.localPosition = entry.position;
                entry.bone.localRotation = entry.rotation;
                entry.bone.localScale = entry.scale;
            }
        }

        static Transform CloneVisual(GameObject asset, Transform parent)
        {
            // Rebuild only visual components; never instantiate prefab MonoBehaviours or physics.
            var transforms = new Dictionary<Transform, Transform>();
            foreach (var original in asset.GetComponentsInChildren<Transform>(true))
            {
                var copy = new GameObject(original.name);
                copy.hideFlags = HideFlags.HideAndDontSave;
                copy.transform.SetParent(original == asset.transform ? parent : transforms[original.parent], false);
                copy.transform.localPosition = original.localPosition;
                copy.transform.localRotation = original.localRotation;
                copy.transform.localScale = original.localScale;
                copy.SetActive(original.gameObject.activeSelf);
                transforms.Add(original, copy.transform);
            }
            foreach (var original in asset.GetComponentsInChildren<MeshFilter>(true))
                transforms[original.transform].gameObject.AddComponent<MeshFilter>().sharedMesh = original.sharedMesh;
            foreach (var original in asset.GetComponentsInChildren<MeshRenderer>(true))
            {
                var copy = transforms[original.transform].gameObject.AddComponent<MeshRenderer>();
                copy.sharedMaterials = original.sharedMaterials;
                copy.enabled = original.enabled;
            }
            foreach (var original in asset.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                var copy = transforms[original.transform].gameObject.AddComponent<SkinnedMeshRenderer>();
                copy.sharedMesh = original.sharedMesh;
                copy.sharedMaterials = original.sharedMaterials;
                copy.enabled = original.enabled;
                copy.localBounds = original.localBounds;
                copy.updateWhenOffscreen = true;
                copy.bones = original.bones.Select(b => b != null && transforms.ContainsKey(b) ? transforms[b] : null).ToArray();
                copy.rootBone = original.rootBone != null && transforms.ContainsKey(original.rootBone) ?
                    transforms[original.rootBone] : null;
                if (copy.bones.Any(b => b == null))
                    throw new InvalidOperationException("Skinned mesh contains bones outside its model: " + original.name);
                if (copy.sharedMesh != null)
                    for (int i = 0; i < copy.sharedMesh.blendShapeCount; i++)
                        copy.SetBlendShapeWeight(i, original.GetBlendShapeWeight(i));
            }
            return transforms[asset.transform];
        }

        static Bounds Measure(Transform root)
        {
            bool found = false;
            Bounds bounds = new Bounds(root.position, Vector3.zero);
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                if (!found) { bounds = renderer.bounds; found = true; }
                else bounds.Encapsulate(renderer.bounds);
            }
            if (!found)
                foreach (var bone in root.GetComponentsInChildren<Transform>(true))
                    bounds.Encapsulate(bone.position);
            if (bounds.size.sqrMagnitude < 0.000001f) bounds = new Bounds(root.position, Vector3.one * 0.2f);
            return bounds;
        }
    }
}
