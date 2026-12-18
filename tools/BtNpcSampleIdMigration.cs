#if UNITY_EDITOR
using System;
using System.Linq;
using CrossLink;
using UnityEditor;
using UnityEngine;

internal static class BtNpcSampleIdMigration
{
    private const string OldId = "SkelSmall_Sward";
    private const string OldVariant = "SkelSmall_Sward_B";
    private const string NewId = "SkelSmall_Sword";
    private const string NewVariant = "SkelSmall_Sword_B";

    private static readonly string[] SamplePaths =
    {
        "Assets/Build/SimpleRole/Config/SimpleRole.asset",
        "Assets/Build/SimpleRole_Action/Config/SimpleRole.asset",
    };

    // Run from a clean working copy so SaveAssets cannot save unrelated edits.
    [MenuItem("Tools/BTModToolkit/Migrate NPC Sample IDs")]
    public static void Run()
    {
        var catalog = ReplaceableCharacterConfig.GetConfig();
        if (catalog == null || catalog.characters == null ||
            !catalog.characters.Contains(NewId) || !catalog.characters.Contains(NewVariant))
            throw new InvalidOperationException("The updated replacement catalog is required.");

        var samples = SamplePaths.Select(LoadCleanSample).ToArray();
        var changed = 0;
        foreach (var sample in samples)
        {
            var roles = sample.FindProperty("roleModInfo");
            for (var i = 0; i < roles.arraySize; i++)
            {
                var replacements = roles.GetArrayElementAtIndex(i).FindPropertyRelative("replaceRole");
                for (var j = 0; j < replacements.arraySize; j++)
                {
                    var entry = replacements.GetArrayElementAtIndex(j);
                    if (entry.stringValue == OldId)
                        entry.stringValue = NewId;
                    else if (entry.stringValue == OldVariant)
                        entry.stringValue = NewVariant;
                    else
                        continue;
                    changed++;
                }
            }
            sample.ApplyModifiedProperties();
        }

        if (changed > 0)
            AssetDatabase.SaveAssets();

        Debug.Log($"BTModToolkit NPC samples: updated {changed} replacement IDs.");
    }

    private static SerializedObject LoadCleanSample(string path)
    {
        var asset = AssetDatabase.LoadAssetAtPath<ItemInfoConfig>(path);
        if (asset == null || EditorUtility.IsDirty(asset))
            throw new InvalidOperationException($"Expected a saved, clean ItemInfoConfig at {path}.");

        var sample = new SerializedObject(asset);
        var roles = sample.FindProperty("roleModInfo");
        if (roles == null || !roles.isArray || roles.arraySize == 0)
            throw new InvalidOperationException($"Missing roleModInfo array in {path}.");

        for (var i = 0; i < roles.arraySize; i++)
        {
            var replacements = roles.GetArrayElementAtIndex(i).FindPropertyRelative("replaceRole");
            if (replacements == null || !replacements.isArray)
                throw new InvalidOperationException($"Missing replaceRole array in {path}.");
        }

        return sample;
    }
}
#endif
