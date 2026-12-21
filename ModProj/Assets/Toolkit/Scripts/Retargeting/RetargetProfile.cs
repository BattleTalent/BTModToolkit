using System;
using System.Collections.Generic;
using UnityEngine;

namespace CrossLink.Retargeting
{
    [Serializable]
    public sealed class RetargetBonePose
    {
        public string path;
        public Vector3 localPosition;
        public Quaternion localRotation = Quaternion.identity;
        public Vector3 localScale = Vector3.one;
    }

    [Serializable]
    public sealed class RetargetBoneMapping
    {
        public const string UnassignedPath = "<Unassigned>";
        public string label = "Bone";
        public bool enabled = true;
        public string sourcePath = UnassignedPath;
        public string targetPath = UnassignedPath;
        [Range(0, 1)] public float weight = 1;
        public Vector3 rotationOffset;
        public Vector3 positionOffset;
    }

    [CreateAssetMenu(menuName = "Generic Retarget Profile", fileName = "RetargetProfile")]
    public sealed class RetargetProfile : ScriptableObject
    {
        public int version = 1;
#if UNITY_EDITOR
        public GameObject sourceModel;
        public GameObject targetModel;
        public AnimationClip previewClip;
        public TextAsset sourceDefinition;
#endif
        public string sourceSamplingPath = "";
        public string sourceSkeletonPath = "";
        public string targetSkeletonPath = "";
        public Vector3 sourceOrientation;
        public Vector3 targetOrientation;
        public bool lockSourceRoot = true;
        public List<RetargetBonePose> sourcePose = new List<RetargetBonePose>();
        public List<RetargetBonePose> targetPose = new List<RetargetBonePose>();
        public List<RetargetBoneMapping> mappings = new List<RetargetBoneMapping>();
    }
}
