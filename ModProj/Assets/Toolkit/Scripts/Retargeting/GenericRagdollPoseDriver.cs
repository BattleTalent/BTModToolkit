using System;
using System.Collections.Generic;
using UnityEngine;

namespace CrossLink.Retargeting
{
    [DisallowMultipleComponent]
    public sealed class GenericRagdollPoseDriver : MonoBehaviour
    {
        struct Pair
        {
            public Transform animationBone;
            public Transform physicsBone;
        }

        readonly List<Pair> pairs = new List<Pair>();
        public bool IsInitialized { get; private set; }

        public bool Initialize(Transform animationRoot, Transform physicsRoot)
        {
            pairs.Clear();
            IsInitialized = false;
            if (animationRoot == null || physicsRoot == null)
                return false;

            var physicsIndex = new Dictionary<string, Transform>(StringComparer.Ordinal);
            foreach (Transform bone in physicsRoot.GetComponentsInChildren<Transform>(true))
                physicsIndex[PathOf(physicsRoot, bone)] = bone;

            foreach (Transform bone in animationRoot.GetComponentsInChildren<Transform>(true))
            {
                if (physicsIndex.TryGetValue(PathOf(animationRoot, bone), out Transform physicsBone))
                    pairs.Add(new Pair { animationBone = bone, physicsBone = physicsBone });
            }

            IsInitialized = pairs.Count > 0;
            return IsInitialized;
        }

        public void Evaluate()
        {
            if (!IsInitialized)
                return;
            foreach (var pair in pairs)
            {
                pair.physicsBone.localPosition = pair.animationBone.localPosition;
                pair.physicsBone.localRotation = pair.animationBone.localRotation;
                pair.physicsBone.localScale = pair.animationBone.localScale;
            }
        }

        public void Clear()
        {
            pairs.Clear();
            IsInitialized = false;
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
