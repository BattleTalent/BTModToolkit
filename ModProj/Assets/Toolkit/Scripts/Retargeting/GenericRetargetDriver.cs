using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace CrossLink.Retargeting
{
    [DisallowMultipleComponent]
    public sealed class GenericRetargetDriver : MonoBehaviour
    {
        sealed class Binding
        {
            public Transform source;
            public Transform target;
            public Quaternion sourceReference;
            public Quaternion targetReference;
            public Vector3 targetReferencePosition;
            public Quaternion rotationOffset;
            public Vector3 positionOffset;
            public float weight;
            public int depth;
        }

        readonly List<Binding> bindings = new List<Binding>();
        readonly Dictionary<string, Transform> sourceIndex = new Dictionary<string, Transform>(StringComparer.Ordinal);
        readonly Dictionary<string, Transform> targetIndex = new Dictionary<string, Transform>(StringComparer.Ordinal);
        readonly Dictionary<string, RetargetBonePose> sourcePose = new Dictionary<string, RetargetBonePose>(StringComparer.Ordinal);
        readonly Dictionary<string, RetargetBonePose> targetPose = new Dictionary<string, RetargetBonePose>(StringComparer.Ordinal);
        Transform sourceRoot;
        Transform targetRoot;
        RetargetProfile profile;
        bool initialized;
        bool loggedFailure;

        public bool IsInitialized { get { return initialized; } }
        public RetargetProfile Profile { get { return profile; } }
        public string LastError { get; private set; }
        public Transform SourceRoot { get { return sourceRoot; } }
        public Transform TargetRoot { get { return targetRoot; } }

        public bool Initialize(RetargetProfile retargetProfile, Transform sourceModelRoot, Transform targetModelRoot)
        {
            initialized = false;
            loggedFailure = false;
            LastError = null;
            bindings.Clear();
            sourceIndex.Clear();
            targetIndex.Clear();
            sourcePose.Clear();
            targetPose.Clear();
            profile = retargetProfile;
            sourceRoot = sourceModelRoot;
            targetRoot = targetModelRoot;

            if (profile == null || sourceRoot == null || targetRoot == null)
                return Fail("Profile, source model root, and target model root are required.");
            if (sourceRoot == targetRoot || sourceRoot.IsChildOf(targetRoot) || targetRoot.IsChildOf(sourceRoot))
                return Fail("Source and target model roots must be independent.");

            Index(sourceRoot, sourceIndex);
            Index(targetRoot, targetIndex);
            if (!TryGet(sourceIndex, profile.sourceSkeletonPath, out Transform sourceSkeletonRoot))
                return Fail("Source skeleton root is missing: " + profile.sourceSkeletonPath);
            if (!TryGet(targetIndex, profile.targetSkeletonPath, out Transform targetSkeletonRoot))
                return Fail("Target skeleton root is missing: " + profile.targetSkeletonPath);

            LoadPose(profile.sourcePose, sourcePose);
            LoadPose(profile.targetPose, targetPose);
            if (sourcePose.Count == 0 || targetPose.Count == 0)
                return Fail("Reference poses are missing from the RetargetProfile.");

            var currentSource = CaptureLocalPose(sourceIndex);
            var currentTarget = CaptureLocalPose(targetIndex);
            RestoreLocalPose(sourceIndex, sourcePose);
            RestoreLocalPose(targetIndex, targetPose);

            try
            {
                var targetWriters = new HashSet<string>(StringComparer.Ordinal);
                foreach (var mapping in profile.mappings ?? new List<RetargetBoneMapping>())
                {
                    if (mapping == null || !mapping.enabled)
                        continue;
                    if (!Under(mapping.sourcePath, profile.sourceSkeletonPath) ||
                        !Under(mapping.targetPath, profile.targetSkeletonPath))
                        continue;
                    if (!TryGet(sourceIndex, mapping.sourcePath, out Transform source) ||
                        !TryGet(targetIndex, mapping.targetPath, out Transform target) ||
                        !targetWriters.Add(mapping.targetPath))
                        continue;

                    int depth = 0;
                    for (Transform parent = target; parent != null && parent != targetRoot; parent = parent.parent)
                        depth++;

                    bindings.Add(new Binding
                    {
                        source = source,
                        target = target,
                        sourceReference = Quaternion.Inverse(sourceRoot.rotation) * source.rotation,
                        targetReference = Quaternion.Inverse(targetRoot.rotation) * target.rotation,
                        targetReferencePosition = target.localPosition,
                        rotationOffset = Quaternion.Euler(mapping.rotationOffset),
                        positionOffset = mapping.positionOffset,
                        weight = Mathf.Clamp01(mapping.weight),
                        depth = depth
                    });
                }
                bindings.Sort((left, right) => left.depth.CompareTo(right.depth));
                initialized = bindings.Count > 0;
                if (!initialized)
                    return Fail("RetargetProfile has no valid enabled mappings.");
                return true;
            }
            finally
            {
                RestoreLocalPose(sourceIndex, currentSource);
                RestoreLocalPose(targetIndex, currentTarget);
            }
        }

        public void Evaluate()
        {
            if (!initialized)
                return;

            Quaternion sourceFrameInverse = Quaternion.Inverse(sourceRoot.rotation);
            foreach (var binding in bindings)
            {
                Quaternion sourceCurrent = sourceFrameInverse * binding.source.rotation;
                Quaternion delta = sourceCurrent * Quaternion.Inverse(binding.sourceReference);
                Quaternion desired = targetRoot.rotation * delta * binding.targetReference * binding.rotationOffset;
                binding.target.rotation = Quaternion.Slerp(binding.target.rotation, desired, binding.weight);
                binding.target.localPosition =
                    binding.targetReferencePosition + binding.positionOffset * binding.weight;
            }
        }

        public void Clear()
        {
            initialized = false;
            bindings.Clear();
            sourceIndex.Clear();
            targetIndex.Clear();
            sourcePose.Clear();
            targetPose.Clear();
            profile = null;
            sourceRoot = null;
            targetRoot = null;
        }

        bool Fail(string message)
        {
            LastError = message;
            if (!loggedFailure)
            {
                Debug.LogWarning("GenericRetargetDriver: " + message, this);
                loggedFailure = true;
            }
            return false;
        }

        static void Index(Transform root, Dictionary<string, Transform> result)
        {
            foreach (Transform child in root.GetComponentsInChildren<Transform>(true))
            {
                string path = PathOf(root, child);
                if (!result.ContainsKey(path))
                    result.Add(path, child);
            }
        }

        static Dictionary<string, RetargetBonePose> CaptureLocalPose(
            Dictionary<string, Transform> index)
        {
            var result = new Dictionary<string, RetargetBonePose>(StringComparer.Ordinal);
            foreach (var pair in index)
            {
                result[pair.Key] = new RetargetBonePose
                {
                    path = pair.Key,
                    localPosition = pair.Value.localPosition,
                    localRotation = pair.Value.localRotation,
                    localScale = pair.Value.localScale
                };
            }
            return result;
        }

        static void LoadPose(List<RetargetBonePose> pose,
            Dictionary<string, RetargetBonePose> destination)
        {
            foreach (var item in pose ?? new List<RetargetBonePose>())
            {
                if (item != null && item.path != null)
                    destination[item.path] = item;
            }
        }

        static void RestoreLocalPose(Dictionary<string, Transform> index,
            Dictionary<string, RetargetBonePose> pose)
        {
            foreach (var item in pose)
            {
                if (!index.TryGetValue(item.Key, out Transform bone))
                    continue;
                bone.localPosition = item.Value.localPosition;
                bone.localRotation = item.Value.localRotation;
                bone.localScale = item.Value.localScale;
            }
        }

        static bool TryGet(Dictionary<string, Transform> index, string path, out Transform value)
        {
            return index.TryGetValue(path ?? string.Empty, out value);
        }

        static bool Under(string path, string root)
        {
            root = root ?? string.Empty;
            return path != null && (root.Length == 0 || path == root ||
                path.StartsWith(root + "/", StringComparison.Ordinal));
        }

        static string PathOf(Transform root, Transform bone)
        {
            if (bone == root)
                return string.Empty;
            var parts = new Stack<string>();
            for (Transform current = bone; current != null && current != root; current = current.parent)
                parts.Push(current.name);
            return string.Join("/", parts.ToArray());
        }
    }
}
