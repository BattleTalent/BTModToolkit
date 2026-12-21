using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using CrossLink.Retargeting;

namespace CrossLink.EditorTools.Retargeting
{
    [Serializable]
    public sealed class RetargetSourcePart
    {
        public string muscleName;
        public string displayName;
        public string sourcePath;
        public string parentMuscleName;
        public bool required;
        public string reason;
    }

    [Serializable]
    public sealed class RetargetSourceDefinition
    {
        public int version = 1;
        public string sourceRole;
        public string setupContract = "GenericQuadrupedV1";
        public List<RetargetSourcePart> parts = new List<RetargetSourcePart>();

        public static RetargetSourceDefinition Parse(string json)
        {
            var definition = JsonUtility.FromJson<RetargetSourceDefinition>(json);
            if (definition == null || definition.version != 1 || definition.setupContract != "GenericQuadrupedV1")
                throw new InvalidOperationException("Unsupported source definition version or setup contract.");
            if (string.IsNullOrWhiteSpace(definition.sourceRole) || definition.parts == null || definition.parts.Count == 0)
                throw new InvalidOperationException("Source definition must contain a source role and body parts.");
            var names = new HashSet<string>(StringComparer.Ordinal);
            var paths = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in definition.parts)
            {
                if (part == null || string.IsNullOrWhiteSpace(part.muscleName) ||
                    part.sourcePath == null || part.sourcePath == RetargetBoneMapping.UnassignedPath ||
                    part.sourcePath.StartsWith("/", StringComparison.Ordinal) || part.sourcePath.Contains("\\") ||
                    part.sourcePath.Split('/').Any(segment => segment == "." || segment == ".."))
                    throw new InvalidOperationException("Source definition contains an invalid part or model-relative path.");
                if (!names.Add(part.muscleName) || !paths.Add(part.sourcePath))
                    throw new InvalidOperationException("Source definition contains duplicate muscle names or source paths.");
                if (part.required && string.IsNullOrWhiteSpace(part.reason))
                    throw new InvalidOperationException("Required body part is missing its requirement reason: " + part.muscleName);
            }
            if (!definition.parts.Any(p => p.required))
                throw new InvalidOperationException("Source definition does not declare any required body parts.");
            return definition;
        }
    }

    public static class RetargetBodyMappings
    {
        public static List<RetargetBoneMapping> Find(RetargetProfile profile, RetargetSourcePart part)
        {
            return profile.mappings.Where(m => m != null && m.sourcePath == part.sourcePath).ToList();
        }

        public static RetargetBoneMapping Assign(RetargetProfile profile, RetargetSourcePart part, string targetPath)
        {
            var matches = Find(profile, part);
            if (matches.Count > 1)
                throw new InvalidOperationException("Duplicate source mappings must be resolved first: " + part.sourcePath);
            var mapping = matches.FirstOrDefault();
            if (mapping == null)
            {
                mapping = new RetargetBoneMapping
                {
                    label = string.IsNullOrWhiteSpace(part.displayName) ? part.muscleName : part.displayName,
                    sourcePath = part.sourcePath
                };
                profile.mappings.Add(mapping);
            }
            mapping.targetPath = targetPath ?? RetargetBoneMapping.UnassignedPath;
            mapping.enabled = mapping.targetPath != RetargetBoneMapping.UnassignedPath;
            return mapping;
        }

        public static string Problem(RetargetProfile profile, RetargetSourcePart part,
            ISet<string> sourcePaths, ISet<string> targetPaths)
        {
            if (!sourcePaths.Contains(part.sourcePath))
                return "Source bone '" + DisplayPath(part.sourcePath) + "' does not exist in the selected model.";
            if (!RetargetPreviewSession.Under(part.sourcePath, profile.sourceSkeletonPath))
                return "Source bone '" + DisplayPath(part.sourcePath) + "' is outside Source Skeleton '" +
                    DisplayPath(profile.sourceSkeletonPath) + "'.";
            var matches = Find(profile, part);
            if (matches.Count > 1)
                return "Duplicate source mappings for '" + DisplayPath(part.sourcePath) + "':\n" +
                    string.Join("\n", matches.Select(m => DescribeMapping(profile, m)).ToArray()) +
                    "\nUse Show All Mappings to keep only one entry for this source.";
            var mapping = matches.FirstOrDefault();
            if (mapping == null)
                return "Missing mapping for source '" + DisplayPath(part.sourcePath) + "'. Choose a Target.";
            if (mapping.targetPath == null || mapping.targetPath == RetargetBoneMapping.UnassignedPath)
                return "Target is unassigned for source '" + DisplayPath(part.sourcePath) + "'. Choose a Target.";
            if (!mapping.enabled)
                return "Mapping is disabled: " + DescribeMapping(profile, mapping) + ". Enable it to use this body part.";
            if (!targetPaths.Contains(mapping.targetPath))
                return "Target bone '" + DisplayPath(mapping.targetPath) + "' no longer exists. Choose another Target.";
            if (!RetargetPreviewSession.Under(mapping.targetPath, profile.targetSkeletonPath))
                return "Target bone '" + DisplayPath(mapping.targetPath) + "' is outside Target Skeleton '" +
                    DisplayPath(profile.targetSkeletonPath) + "'.";
            var conflicts = profile.mappings.Where(m => m != null && m != mapping && m.enabled &&
                m.targetPath == mapping.targetPath).ToArray();
            if (conflicts.Length > 0)
                return "Target conflict at '" + DisplayPath(mapping.targetPath) + "'.\nThis mapping: " +
                    DescribeMapping(profile, mapping) + "\nConflicts with:\n" +
                    string.Join("\n", conflicts.Select(m => DescribeMapping(profile, m)).ToArray()) +
                    "\nDisable a conflicting mapping or assign a different Target.";
            return null;
        }

        private static string DescribeMapping(RetargetProfile profile, RetargetBoneMapping mapping)
        {
            string label = string.IsNullOrWhiteSpace(mapping.label) ? "<Unnamed>" : mapping.label;
            return "#" + (profile.mappings.IndexOf(mapping) + 1) + " '" + label + "' (Source: '" +
                DisplayPath(mapping.sourcePath) + "' -> Target: '" + DisplayPath(mapping.targetPath) + "')";
        }

        private static string DisplayPath(string path)
        {
            return path == null ? RetargetBoneMapping.UnassignedPath :
                path.Length == 0 ? "<Model Root>" : path;
        }
    }
}
