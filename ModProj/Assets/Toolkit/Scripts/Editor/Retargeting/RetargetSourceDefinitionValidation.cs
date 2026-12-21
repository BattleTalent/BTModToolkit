using System;
using System.Collections.Generic;
using UnityEngine;
using CrossLink.Retargeting;

namespace CrossLink.EditorTools.Retargeting
{
    public static class RetargetSourceDefinitionValidation
    {
        public static string[] Run()
        {
            const string json = "{\"version\":1,\"sourceRole\":\"TestQuadruped\",\"setupContract\":\"GenericQuadrupedV1\"," +
                "\"parts\":[{\"muscleName\":\"Pelvis\",\"displayName\":\"Pelvis\",\"sourcePath\":\"root/Body/Pelvis\"," +
                "\"required\":true,\"reason\":\"Physical root\"}," +
                "{\"muscleName\":\"Head\",\"displayName\":\"Head\",\"sourcePath\":\"root/Body/Head\"," +
                "\"required\":true,\"reason\":\"AI head\"}," +
                "{\"muscleName\":\"Tail\",\"sourcePath\":\"root/Body/Tail\",\"required\":false}]}";
            var definition = RetargetSourceDefinition.Parse(json);
            var checks = new List<string>();
            Require(definition.parts.Count == 3 && definition.parts[0].required && !definition.parts[2].required,
                "Definition flags were not preserved.");
            Reject(() => RetargetSourceDefinition.Parse(json.Replace("\"version\":1", "\"version\":99")));
            Reject(() => RetargetSourceDefinition.Parse(json.Replace("\"Head\",\"displayName\"", "\"Pelvis\",\"displayName\"")));
            Reject(() => RetargetSourceDefinition.Parse(json.Replace("\"root/Body/Head\"", "\"../Head\"")));
            checks.Add("Source-definition JSON parses requirements and rejects unsupported versions, duplicate IDs and invalid paths");

            var profile = ScriptableObject.CreateInstance<RetargetProfile>();
            var source = new HashSet<string> { "root/Body/Pelvis", "root/Body/Head", "root/Body/Tail" };
            var target = new HashSet<string> { "Animal/Hips", "Animal/Head", "Animal/Tail" };
            try
            {
                var pelvis = definition.parts[0];
                var legacy = new RetargetBoneMapping
                {
                    label = "Existing label", sourcePath = pelvis.sourcePath, targetPath = "Animal/Hips",
                    weight = 0.4f, rotationOffset = new Vector3(1, 2, 3), positionOffset = new Vector3(0, 0.08f, 0)
                };
                profile.mappings.Add(legacy);
                var originalRotation = legacy.rotationOffset;
                var originalPosition = legacy.positionOffset;
                var assigned = RetargetBodyMappings.Assign(profile, pelvis, "Animal/Hips");
                Require(ReferenceEquals(assigned, legacy) && profile.mappings.Count == 1 &&
                    assigned.label == "Existing label" && assigned.weight == 0.4f &&
                    assigned.rotationOffset == originalRotation && assigned.positionOffset == originalPosition,
                    "Legacy mapping calibration was lost.");
                Require(RetargetBodyMappings.Problem(profile, pelvis, source, target) == null, "Valid mapping failed.");
                checks.Add("Body UI updates the original mapping without duplicating or discarding calibration");
                Contains(RetargetBodyMappings.Problem(profile, definition.parts[1], source, target),
                    "Missing mapping", definition.parts[1].sourcePath);
                RetargetBodyMappings.Assign(profile, pelvis, RetargetBoneMapping.UnassignedPath);
                Require(!legacy.enabled && legacy.positionOffset == originalPosition, "Unassign destroyed calibration.");
                Contains(RetargetBodyMappings.Problem(profile, pelvis, source, target), "Target is unassigned", pelvis.sourcePath);
                RetargetBodyMappings.Assign(profile, pelvis, "Animal/Hips");
                legacy.enabled = false;
                Contains(RetargetBodyMappings.Problem(profile, pelvis, source, target), "disabled", "Existing label", "Animal/Hips");
                legacy.enabled = true;
                RetargetBodyMappings.Assign(profile, definition.parts[1], "Animal/Hips");
                Contains(RetargetBodyMappings.Problem(profile, pelvis, source, target),
                    "Target conflict", "Animal/Hips", "Existing label", "'Head'", pelvis.sourcePath,
                    definition.parts[1].sourcePath, "Disable a conflicting mapping");
                checks.Add("Target conflicts identify the required part's mapping, every conflicting label and full source/target paths");
                RetargetBodyMappings.Assign(profile, definition.parts[1], "Animal/Head");
                source.Remove(pelvis.sourcePath);
                Contains(RetargetBodyMappings.Problem(profile, pelvis, source, target), pelvis.sourcePath, "does not exist");
                source.Add(pelvis.sourcePath);
                target.Remove("Animal/Hips");
                Contains(RetargetBodyMappings.Problem(profile, pelvis, source, target), "Animal/Hips", "no longer exists");
                target.Add("Animal/Hips");
                profile.sourceSkeletonPath = "root/Other";
                Contains(RetargetBodyMappings.Problem(profile, pelvis, source, target),
                    pelvis.sourcePath, "outside Source Skeleton", "root/Other");
                profile.sourceSkeletonPath = "";
                profile.targetSkeletonPath = "Animal/Other";
                Contains(RetargetBodyMappings.Problem(profile, pelvis, source, target),
                    "Animal/Hips", "outside Target Skeleton", "Animal/Other");
                profile.targetSkeletonPath = "";
                profile.mappings.Add(new RetargetBoneMapping { sourcePath = pelvis.sourcePath, targetPath = "Animal/Tail" });
                Reject(() => RetargetBodyMappings.Assign(profile, pelvis, "Animal/Hips"));
                Contains(RetargetBodyMappings.Problem(profile, pelvis, source, target),
                    "Duplicate source mappings", pelvis.sourcePath, "Animal/Hips", "Animal/Tail", "#1", "#3");
                checks.Add("Required mapping checks cover missing targets, duplicate writers, incompatible models and safe unassignment");
                checks.Add("Missing, disabled, duplicate and out-of-scope mappings name the exact paths and repair action");
            }
            finally { UnityEngine.Object.DestroyImmediate(profile); }

            var points = new List<KeyValuePair<string, Vector2>>
            {
                new KeyValuePair<string, Vector2>("root/Body", new Vector2(50, 50)),
                new KeyValuePair<string, Vector2>("root/Body/Pelvis", new Vector2(50, 50)),
                new KeyValuePair<string, Vector2>("root/Head", new Vector2(90, 90))
            };
            var candidates = RetargetPreviewRenderer.ClosestPaths(points, new Vector2(50, 50));
            Require(candidates.Count == 2 && candidates.Contains("root/Body/Pelvis"),
                "Coincident child joint was discarded during picking.");
            Require(RetargetPreviewRenderer.ClosestPaths(points, Vector2.zero).Count == 0,
                "Picking accepted a joint outside its radius.");
            checks.Add("Overlapping bone picking retains both parent and child candidates");

            using (var renderer = new RetargetPreviewRenderer())
            {
                renderer.AdjustZoom(true, -5f);
                Require(renderer.ZoomFor(true) < 1f && Mathf.Approximately(renderer.ZoomFor(false), 1f),
                    "Source zoom unexpectedly affected target zoom.");
                renderer.AdjustZoom(false, 5f);
                Require(renderer.ZoomFor(false) > 1f && renderer.ZoomFor(true) < 1f,
                    "Target zoom unexpectedly affected source zoom.");
                renderer.ResetView();
                Require(Mathf.Approximately(renderer.ZoomFor(true), 1f) &&
                    Mathf.Approximately(renderer.ZoomFor(false), 1f),
                    "ResetView did not restore both viewport zoom values.");
            }
            float smallRadius = RetargetPreviewRenderer.ViewRadius(new Bounds(Vector3.zero, Vector3.one));
            float largeRadius = RetargetPreviewRenderer.ViewRadius(new Bounds(Vector3.zero, Vector3.one * 6f));
            Require(largeRadius > smallRadius * 5f &&
                Mathf.Approximately(RetargetPreviewRenderer.ViewRadius(new Bounds(Vector3.zero, Vector3.zero)), 0.1f),
                "Per-viewport framing radius did not scale independently from each model's bounds.");
            checks.Add("Source and target viewports frame and zoom independently while ResetView resets both");
            return checks.ToArray();
        }

        private static void Require(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }

        private static void Contains(string message, params string[] details)
        {
            Require(message != null, "Expected a mapping diagnostic.");
            foreach (string detail in details)
                Require(message.Contains(detail), "Mapping diagnostic is missing '" + detail + "': " + message);
        }

        private static void Reject(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Expected source-definition validation to reject invalid data.");
        }
    }
}
