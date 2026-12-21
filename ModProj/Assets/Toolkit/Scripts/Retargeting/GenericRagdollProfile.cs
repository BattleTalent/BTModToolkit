using System;
using UnityEngine;

namespace CrossLink.Retargeting
{
    [Serializable]
    public sealed class GenericPhysicsBone
    {
        public string muscleName;
        public string targetPath;
        [Min(0.001f)] public float mass = 1;
        [Min(0.001f)] public float radiusRatio = 0.15f;
        public Vector3 angularLimits = new Vector3(25, 45, 30);
    }

    // Optional target-specific physics overrides. Animation mapping remains in RetargetProfile.
    [CreateAssetMenu(menuName = "Generic Ragdoll Profile", fileName = "GenericRagdollProfile")]
    public sealed class GenericRagdollProfile : ScriptableObject
    {
        public GenericPhysicsBone[] bones = new GenericPhysicsBone[0];
        [Min(0.01f)] public float totalMass = 22;
        public bool enableTargetIK;
    }
}
