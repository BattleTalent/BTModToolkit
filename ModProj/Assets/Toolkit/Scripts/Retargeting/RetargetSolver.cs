using System;
using System.Collections.Generic;
using UnityEngine;

namespace CrossLink.Retargeting
{
    public static class RetargetHierarchy
    {
        public static string PathOf(Transform root, Transform bone)
        {
            if (root == null || bone == null || (bone != root && !bone.IsChildOf(root)))
                throw new ArgumentException("Bone is outside the selected model.");
            if (root == bone) return "";
            string path = bone.name;
            while (bone.parent != root)
            {
                bone = bone.parent;
                path = bone.name + "/" + path;
            }
            return path;
        }

        public static Dictionary<string, Transform> Index(Transform root)
        {
            if (root == null) throw new ArgumentNullException(nameof(root));
            var index = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (var bone in root.GetComponentsInChildren<Transform>(true))
            {
                string path = PathOf(root, bone);
                if (bone.name.Contains("/"))
                    throw new InvalidOperationException("Bone names containing '/' are not supported: " + bone.name);
                if (index.ContainsKey(path))
                    throw new InvalidOperationException("Ambiguous bone path (duplicate sibling names): " + path);
                index.Add(path, bone);
            }
            return index;
        }

        public static List<RetargetBonePose> Capture(Transform root)
        {
            var result = new List<RetargetBonePose>();
            foreach (var pair in Index(root))
            {
                var bone = pair.Value;
                result.Add(new RetargetBonePose
                {
                    path = pair.Key,
                    localPosition = bone.localPosition,
                    localRotation = bone.localRotation,
                    localScale = bone.localScale
                });
            }
            result.Sort((a, b) => string.CompareOrdinal(a.path, b.path));
            return result;
        }

        public static void Restore(Transform root, IList<RetargetBonePose> pose)
        {
            var index = Index(root);
            foreach (var item in pose)
            {
                Transform bone;
                if (item == null || item.path == null || !index.TryGetValue(item.path, out bone))
                    throw new InvalidOperationException("Reference pose contains a missing bone.");
                bone.localPosition = item.localPosition;
                bone.localRotation = item.localRotation;
                bone.localScale = item.localScale;
            }
        }
    }

    // Source and target poses are calibrated in stable character frames, not bone-local axes.
    public sealed class RetargetSolver
    {
        sealed class Binding
        {
            public Transform source, target;
            public Quaternion sourceReference, targetReference, sampledSource, offset;
            public Vector3 targetReferencePosition, positionOffset;
            public float weight;
            public int depth;
        }

        readonly Transform sourceFrame;
        readonly Transform targetFrame;
        readonly Binding[] bindings;

        public int BindingCount { get { return bindings.Length; } }

        public RetargetSolver(Transform sourceRoot, Transform targetRoot,
            Transform sourceFrame, Transform targetFrame, IList<RetargetBoneMapping> mappings)
        {
            if (sourceRoot == null || targetRoot == null || sourceFrame == null || targetFrame == null || mappings == null)
                throw new ArgumentException("Both model roots, character frames, and a mapping list are required.");
            if (sourceRoot == targetRoot || sourceRoot.IsChildOf(targetRoot) || targetRoot.IsChildOf(sourceRoot))
                throw new ArgumentException("Source and target hierarchies must be independent.");
            this.sourceFrame = sourceFrame;
            this.targetFrame = targetFrame;
            var sourceIndex = RetargetHierarchy.Index(sourceRoot);
            var targetIndex = RetargetHierarchy.Index(targetRoot);
            var targetPaths = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<Binding>();
            foreach (var mapping in mappings)
            {
                if (mapping == null || !mapping.enabled) continue;
                Transform source, target;
                if (mapping.sourcePath == null || !sourceIndex.TryGetValue(mapping.sourcePath, out source))
                    throw new InvalidOperationException("Missing source mapping: " + mapping.label);
                if (mapping.targetPath == null || !targetIndex.TryGetValue(mapping.targetPath, out target))
                    throw new InvalidOperationException("Missing target mapping: " + mapping.label);
                if (!targetPaths.Add(mapping.targetPath))
                    throw new InvalidOperationException("Multiple mappings write the same target: " + mapping.targetPath);
                int depth = 0;
                for (var parent = target; parent != targetRoot; parent = parent.parent) depth++;
                result.Add(new Binding
                {
                    source = source,
                    target = target,
                    sourceReference = Quaternion.Inverse(sourceFrame.rotation) * source.rotation,
                    targetReference = Quaternion.Inverse(targetFrame.rotation) * target.rotation,
                    offset = Quaternion.Euler(mapping.rotationOffset),
                    targetReferencePosition = target.localPosition,
                    positionOffset = mapping.positionOffset,
                    weight = Mathf.Clamp01(mapping.weight),
                    depth = depth
                });
            }
            result.Sort((a, b) => a.depth.CompareTo(b.depth));
            bindings = result.ToArray();
        }

        public void Evaluate()
        {
            Quaternion sourceInverse = Quaternion.Inverse(sourceFrame.rotation);
            foreach (var binding in bindings)
                binding.sampledSource = sourceInverse * binding.source.rotation;

            foreach (var binding in bindings)
            {
                Quaternion delta = binding.sampledSource * Quaternion.Inverse(binding.sourceReference);
                Quaternion desired = targetFrame.rotation * delta * binding.targetReference * binding.offset;
                binding.target.rotation = Quaternion.Slerp(binding.target.rotation, desired, binding.weight);
                // Use the calibrated parent-local position, never the preceding frame's result.
                binding.target.localPosition = binding.targetReferencePosition + binding.positionOffset * binding.weight;
            }
        }
    }
}
