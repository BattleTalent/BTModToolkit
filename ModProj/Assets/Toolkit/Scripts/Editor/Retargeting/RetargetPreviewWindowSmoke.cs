using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using CrossLink.Retargeting;

namespace CrossLink.EditorTools.Retargeting
{
    public static class RetargetPreviewWindowSmoke
    {
        [Serializable]
        sealed class Report
        {
            public string status = "FAILED";
            public int referenceRepaints, animatedRepaints;
            public List<string> errors = new List<string>();
        }

        static RetargetPreviewWindow window;
        static AnimationClip clip;
        static TextAsset definitionAsset;
        static Report report;
        static double start, stageStart;
        static int stage, stageRepaints;
        static string draftKey, previousDraft;
        static bool previousDirty;

        // Run without -quit so the editor can process real window repaint events.
        public static void RunBatch()
        {
            report = new Report();
            draftKey = "MTK.RetargetPreview.Draft." + Application.dataPath;
            previousDraft = SessionState.GetString(draftKey, "");
            previousDirty = SessionState.GetBool(draftKey + ".Dirty", false);
            Application.logMessageReceived += OnLog;
            try
            {
                RetargetPreviewValidation.RunGraphicsBatch();
                if (report.errors.Count > 0)
                    throw new InvalidOperationException("Core or rendering validation reported an error.");
                window = ScriptableObject.CreateInstance<RetargetPreviewWindow>();
                window.position = new Rect(80, 80, 1150, 950);
                var working = (RetargetProfile)Get("working");
                var model = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Toolkit/Prefabs/Skin/Warrior_Rig.fbx");
                working.sourceModel = working.targetModel = model;
                working.sourcePose.Clear(); working.targetPose.Clear(); working.mappings.Clear();
                working.sourceSamplingPath = working.sourceSkeletonPath = working.targetSkeletonPath = "";
                var index = RetargetHierarchy.Index(model.transform);
                string path = index.Keys.First(p => p.Length > 0 && index[p].childCount > 0);
                clip = new AnimationClip { name = "WindowSmoke", legacy = true };
                clip.SetCurve(path, typeof(Transform), "localEulerAnglesRaw.z", AnimationCurve.Linear(0, 0, 1, 30));
                working.previewClip = clip;
                working.mappings.Add(new RetargetBoneMapping { label = "Smoke Bone", sourcePath = path, targetPath = path });
                definitionAsset = new TextAsset(JsonUtility.ToJson(new RetargetSourceDefinition
                {
                    sourceRole = "PreviewSmoke",
                    parts = new List<RetargetSourcePart>
                    {
                        new RetargetSourcePart
                        {
                            muscleName = "Pelvis", displayName = "Pelvis", sourcePath = path,
                            required = true, reason = "Synthetic physical root"
                        },
                        new RetargetSourcePart
                        {
                            muscleName = "Head", displayName = "Head", sourcePath = "",
                            required = true, reason = "Synthetic missing mapping"
                        }
                    }
                }));
                working.sourceDefinition = definitionAsset;
                Set("selectedSource", path); Set("selectedTarget", path);
                Set("selectedMapping", 0); Set("referenceMode", true);
                window.ShowUtility();
                Invoke("Rebuild");
                start = stageStart = EditorApplication.timeSinceStartup;
                EditorApplication.update += Tick;
            }
            catch (Exception exception)
            {
                report.errors.Add(exception.ToString());
                Finish();
            }
        }

        static void Tick()
        {
            try
            {
                if (window == null) throw new InvalidOperationException("Smoke window closed unexpectedly.");
                double now = EditorApplication.timeSinceStartup;
                if (now - start > 25)
                    throw new InvalidOperationException("Timed out waiting for real editor window repaints.");
                window.Repaint();
                if (report.errors.Count > 0) { Finish(); return; }
                if (window.RepaintCount - stageRepaints < 3 || now - stageStart < 0.5) return;
                if (Get("session") == null)
                    throw new InvalidOperationException("Preview session did not initialize: " + Get("error"));
                if (stage == 0)
                {
                    report.referenceRepaints = window.RepaintCount;
                    stage = 1; stageRepaints = window.RepaintCount; stageStart = now;
                    Set("referenceMode", false); Set("time", 0.6f);
                    Invoke("Evaluate");
                }
                else
                {
                    report.animatedRepaints = window.RepaintCount - stageRepaints;
                    report.status = "PASSED";
                    Finish();
                }
            }
            catch (Exception exception)
            {
                report.errors.Add(exception.ToString());
                Finish();
            }
        }

        static void OnLog(string message, string stack, LogType type)
        {
            if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
                report.errors.Add(message + "\n" + stack);
        }

        static object Get(string name)
        {
            return typeof(RetargetPreviewWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(window);
        }

        static void Set(string name, object value)
        {
            typeof(RetargetPreviewWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(window, value);
        }

        static void Invoke(string name)
        {
            typeof(RetargetPreviewWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(window, null);
        }

        static void Finish()
        {
            EditorApplication.update -= Tick;
            if (window != null) window.Close();
            if (clip != null) UnityEngine.Object.DestroyImmediate(clip);
            if (definitionAsset != null) UnityEngine.Object.DestroyImmediate(definitionAsset);
            SessionState.SetString(draftKey, previousDraft);
            SessionState.SetBool(draftKey + ".Dirty", previousDirty);
            Application.logMessageReceived -= OnLog;
            if (report.errors.Count > 0) report.status = "FAILED";
            string directory = Path.GetFullPath(Path.Combine(Application.dataPath, "../../work/retarget-preview"));
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "window-smoke.json"), JsonUtility.ToJson(report, true));
            Debug.Log("Retarget window smoke " + report.status);
            EditorApplication.Exit(report.status == "PASSED" ? 0 : 1);
        }
    }
}
