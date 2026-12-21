using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using CrossLink.Retargeting;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CrossLink
{
    [InitializeOnLoad]
    public static class CharacterProfilesMigration
    {
        private const string BuildRoot = "Assets/Build";
        private const string SessionKey = "MTK.CharacterProfiles.LastMigration";
        private static readonly string WorkDirectory =
            Path.GetFullPath(Path.Combine(Application.dataPath, "../../work/character-profiles"));
        private static double nextCheck;

        [Serializable]
        private sealed class Request { public string id; }

        [Serializable]
        private sealed class ProfileRecord
        {
            public string guid, type, oldPath, newPath, hash, addressBefore, addressAfter;
        }

        [Serializable]
        private sealed class FolderMove { public string source, destination, guid; }

        [Serializable]
        private sealed class Report
        {
            public string id, status = "FAILED", error, unityVersion;
            public List<ProfileRecord> profiles = new List<ProfileRecord>();
            public List<FolderMove> folders = new List<FolderMove>();
            public bool referencesPreserved, scenePreserved, addressablesPassed;
            public int consoleErrorsBefore, consoleErrorsAfter;
        }

        static CharacterProfilesMigration()
        {
            EditorApplication.update += CheckRequest;
        }

        private static void CheckRequest()
        {
            if (EditorApplication.timeSinceStartup < nextCheck || EditorApplication.isCompiling ||
                EditorApplication.isUpdating || EditorApplication.isPlayingOrWillChangePlaymode) return;
            nextCheck = EditorApplication.timeSinceStartup + 1;
            string path = Path.Combine(WorkDirectory, "migration-request.json");
            if (!File.Exists(path) || File.GetLastWriteTimeUtc(path) < DateTime.UtcNow.AddMinutes(-15)) return;
            Request request;
            try { request = JsonUtility.FromJson<Request>(File.ReadAllText(path)); }
            catch { return; }
            if (request == null || string.IsNullOrEmpty(request.id) ||
                SessionState.GetString(SessionKey, "") == request.id) return;
            SessionState.SetString(SessionKey, request.id);
            Run(request.id);
        }

        [MenuItem("Tools/Mod Toolkit/Migrate Character Profiles")]
        public static void Migrate()
        {
            Run("menu-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss"));
        }

        private static void Run(string id)
        {
            var report = new Report { id = id, unityVersion = Application.unityVersion };
            var scene = SceneManager.GetActiveScene();
            string scenePath = scene.path;
            bool sceneDirty = scene.isDirty;
            try
            {
                Require(!EditorApplication.isPlayingOrWillChangePlaymode, "Exit Play Mode before migrating profiles.");
                report.consoleErrorsBefore = ConsoleErrors();
                Require(report.consoleErrorsBefore == 0, "Resolve Unity Console errors before migrating profiles.");
                var settings = AddressableAssetSettingsDefaultObject.Settings;
                Require(settings != null && settings.DefaultGroup != null, "Addressables default group is missing.");
                var config = AddressableConfig.GetConfig();
                Require(config != null, "AddressableConfig is missing.");
                var roots = AssetDatabase.GetSubFolders(BuildRoot);
                var profileGuids = new HashSet<string>(new[] { "RetargetProfile", "GenericRagdollProfile", "AIPreset" }
                    .SelectMany(type => AssetDatabase.FindAssets("t:" + type, new[] { BuildRoot })));
                foreach (string guid in profileGuids.OrderBy(g => AssetDatabase.GUIDToAssetPath(g), StringComparer.Ordinal))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    string modRoot = roots.First(r => path.StartsWith(r + "/", StringComparison.Ordinal));
                    string relative = path.Substring(modRoot.Length + 1);
                    if (relative.StartsWith("Retarget/", StringComparison.Ordinal))
                        relative = relative.Substring("Retarget/".Length);
                    else if (relative.StartsWith("Config/", StringComparison.Ordinal))
                        relative = relative.Substring("Config/".Length);
                    else if (relative.StartsWith("CharacterProfiles/", StringComparison.Ordinal))
                        relative = relative.Substring("CharacterProfiles/".Length);
                    else
                        relative = Path.GetFileName(path);
                    var asset = AssetDatabase.LoadAssetAtPath<UnityEngine.Object>(path);
                    Require(asset is RetargetProfile || asset is GenericRagdollProfile || asset is AIPreset,
                        "Unexpected profile type: " + path);
                    var entry = settings.FindAssetEntry(guid);
                    report.profiles.Add(new ProfileRecord
                    {
                        guid = guid, type = asset.GetType().Name, oldPath = path,
                        newPath = modRoot + "/CharacterProfiles/" + relative, hash = Hash(path),
                        addressBefore = entry != null ? entry.address : null
                    });
                }
                Require(report.profiles.Select(p => p.newPath).Distinct(StringComparer.Ordinal).Count() == report.profiles.Count,
                    "Profile names collide at their destinations. Rename the conflicting assets in Unity first.");
                foreach (var profile in report.profiles)
                {
                    string destinationGuid = AssetDatabase.AssetPathToGUID(profile.newPath);
                    Require(string.IsNullOrEmpty(destinationGuid) || destinationGuid == profile.guid,
                        "Refusing to overwrite an asset: " + profile.newPath);
                }
                foreach (string root in roots)
                {
                    string oldFolder = root + "/Retarget";
                    string newFolder = root + "/CharacterProfiles";
                    if (AssetDatabase.IsValidFolder(oldFolder) && !AssetDatabase.IsValidFolder(newFolder))
                        report.folders.Add(new FolderMove
                        {
                            source = oldFolder, destination = newFolder,
                            guid = AssetDatabase.AssetPathToGUID(oldFolder)
                        });
                }

                var references = CaptureProfileReferences(profileGuids);
                var originalAddresses = settings.groups.Where(g => g != null).SelectMany(g => g.entries)
                    .ToDictionary(e => e.guid, e => e.address);
                foreach (var folder in report.folders)
                {
                    Move(folder.source, folder.destination);
                    Require(AssetDatabase.AssetPathToGUID(folder.destination) == folder.guid,
                        "Folder GUID changed: " + folder.destination);
                }
                foreach (var profile in report.profiles)
                {
                    string current = AssetDatabase.GUIDToAssetPath(profile.guid);
                    if (current != profile.newPath)
                    {
                        EnsureFolder(Path.GetDirectoryName(profile.newPath).Replace('\\', '/'));
                        Move(current, profile.newPath);
                    }
                    Require(AssetDatabase.AssetPathToGUID(profile.newPath) == profile.guid && Hash(profile.newPath) == profile.hash,
                        "Profile GUID or serialized data changed: " + profile.newPath);
                }

                AddressableHelper.CreateAndRefreshAddressables();
                foreach (var profile in report.profiles)
                {
                    var entry = settings.FindAssetEntry(profile.guid);
                    // Inactive mod roots are not newly registered, but their existing entries must not keep stale paths.
                    if (entry != null && entry.address.StartsWith("Character/Retarget/", StringComparison.Ordinal))
                        entry.SetAddress("Character/Profiles/" + entry.address.Substring("Character/Retarget/".Length));
                    else if (entry != null && entry.address.StartsWith("Config/", StringComparison.Ordinal))
                        entry.SetAddress("Character/Profiles/" + entry.address.Substring("Config/".Length));
                    profile.addressAfter = entry != null ? entry.address : null;
                    if (entry != null)
                        Require(entry.address.StartsWith("Character/Profiles/", StringComparison.Ordinal),
                            "Unexpected character profile address: " + entry.address);
                }
                foreach (string root in config.GetAddressablePaths())
                    foreach (var profile in report.profiles.Where(p =>
                        p.newPath.StartsWith(root.TrimEnd('/') + "/", StringComparison.Ordinal)))
                    {
                        var entry = settings.FindAssetEntry(profile.guid);
                        string name = profile.newPath.Substring((root.TrimEnd('/') + "/CharacterProfiles/").Length);
                        string expected = "Character/Profiles/" + config.GetPrefix() +
                            name.Substring(0, name.LastIndexOf('.'));
                        Require(entry != null && entry.address == expected, "Missing profile address: " + expected);
                    }
                foreach (var previous in originalAddresses.Where(p => !profileGuids.Contains(p.Key)))
                {
                    var entry = settings.FindAssetEntry(previous.Key);
                    Require(entry != null && entry.address == previous.Value,
                        "An unrelated resource address changed: " + previous.Value);
                }
                AssetDatabase.SaveAssets();
                var after = CaptureProfileReferences(profileGuids);
                report.referencesPreserved = references.Count == after.Count &&
                    references.All(pair => after.TryGetValue(pair.Key, out string value) && value == pair.Value);
                Require(report.referencesPreserved, "A role or prefab lost a character profile reference.");
                report.scenePreserved = scene.IsValid() && scene.path == scenePath && scene.isDirty == sceneDirty;
                Require(report.scenePreserved, "The active scene state changed.");
                report.addressablesPassed = AddressableHelper.ValidateAddressables();
                Require(report.addressablesPassed, "Addressables validation failed.");
                report.consoleErrorsAfter = ConsoleErrors();
                Require(report.consoleErrorsAfter == report.consoleErrorsBefore, "Migration produced Console errors.");
                report.status = "PASSED";
                Debug.Log("Character profile migration PASSED. Rebuild affected mod bundles before using the new addresses.");
            }
            catch (Exception exception)
            {
                report.error = exception.ToString();
                Debug.LogException(exception);
            }
            finally
            {
                Directory.CreateDirectory(WorkDirectory);
                File.WriteAllText(Path.Combine(WorkDirectory, "migration-report.json"), JsonUtility.ToJson(report, true));
            }
        }

        private static Dictionary<string, string> CaptureProfileReferences(HashSet<string> profiles)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var users = AssetDatabase.FindAssets("t:ItemInfoConfig", new[] { BuildRoot })
                .Concat(AssetDatabase.FindAssets("t:Prefab", new[] { BuildRoot })).Distinct();
            foreach (string guid in users)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                result[guid] = string.Join("|", AssetDatabase.GetDependencies(path, true)
                    .Select(AssetDatabase.AssetPathToGUID).Where(profiles.Contains)
                    .Distinct().OrderBy(g => g, StringComparer.Ordinal).ToArray());
            }
            return result;
        }

        private static void Move(string source, string destination)
        {
            string error = AssetDatabase.MoveAsset(source, destination);
            Require(string.IsNullOrEmpty(error), "Cannot move " + source + " to " + destination + ": " + error);
        }

        private static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            string parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            Require(!string.IsNullOrEmpty(AssetDatabase.CreateFolder(parent, Path.GetFileName(path))),
                "Cannot create character profile folder: " + path);
        }

        private static string Hash(string path)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(path))).Replace("-", "");
        }

        private static int ConsoleErrors()
        {
            var type = typeof(Editor).Assembly.GetType("UnityEditor.LogEntries");
            var counts = new object[] { 0, 0, 0 };
            type.GetMethod("GetCountsByType", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                .Invoke(null, counts);
            return (int)counts[0];
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
