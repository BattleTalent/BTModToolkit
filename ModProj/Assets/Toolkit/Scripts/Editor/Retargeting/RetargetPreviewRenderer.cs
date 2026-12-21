using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace CrossLink.EditorTools.Retargeting
{
    public sealed class RetargetPreviewRenderer : IDisposable
    {
        readonly PreviewRenderUtility preview = new PreviewRenderUtility();
        Vector2 orbit = new Vector2(22, 145);
        Vector2 mouseDown;
        float sourceZoom = 1;
        float targetZoom = 1;
        bool dragging;
        int mouseControl;

        public Scene Scene { get { return preview.camera.gameObject.scene; } }
        public event Action<bool, string> BoneSelected;

        public RetargetPreviewRenderer()
        {
            preview.camera.fieldOfView = 35;
            preview.camera.clearFlags = CameraClearFlags.SolidColor;
            preview.camera.backgroundColor = new Color(0.12f, 0.14f, 0.16f);
            preview.lights[0].intensity = 1.25f;
            preview.lights[0].transform.rotation = Quaternion.Euler(40, 35, 0);
            preview.lights[1].intensity = 0.8f;
            preview.lights[1].transform.rotation = Quaternion.Euler(340, 210, 0);
            preview.ambientColor = new Color(0.45f, 0.45f, 0.45f);
        }

        public void ResetView()
        {
            orbit = new Vector2(22, 145);
            sourceZoom = 1;
            targetZoom = 1;
        }

        internal float ZoomFor(bool source)
        {
            return source ? sourceZoom : targetZoom;
        }

        internal void AdjustZoom(bool source, float deltaY)
        {
            float next = Mathf.Clamp(ZoomFor(source) * Mathf.Exp(deltaY * 0.06f), 0.15f, 8);
            if (source) sourceZoom = next;
            else targetZoom = next;
        }

        internal static float ViewRadius(Bounds bounds)
        {
            return Mathf.Max(0.1f, bounds.extents.magnitude);
        }

        public string Draw(Rect rect, RetargetPreviewSession session, bool source,
            string skeletonPath, string selectedPath, bool showMeshes, bool showBones, bool showAxes)
        {
            int control = GUIUtility.GetControlID(FocusType.Passive);
            Event current = Event.current;
            string picked = null;
            if (rect.Contains(current.mousePosition) && current.type == EventType.ScrollWheel)
            {
                AdjustZoom(source, current.delta.y);
                GUI.changed = true;
                current.Use();
            }
            if (rect.Contains(current.mousePosition) && current.type == EventType.MouseDown &&
                (current.button == 0 || current.button == 1))
            {
                mouseDown = current.mousePosition;
                dragging = false;
                mouseControl = control;
                GUIUtility.hotControl = control;
                current.Use();
            }
            if (GUIUtility.hotControl == control && current.type == EventType.MouseDrag)
            {
                if ((current.mousePosition - mouseDown).sqrMagnitude > 9) dragging = true;
                if (dragging)
                {
                    orbit.y += current.delta.x * 0.6f;
                    orbit.x = Mathf.Clamp(orbit.x + current.delta.y * 0.6f, -85, 85);
                    GUI.changed = true;
                }
                current.Use();
            }

            ConfigureCamera(rect, session, source);
            float radius = ViewRadius(source ? session.SourceBounds : session.TargetBounds);

            if (current.type == EventType.Repaint)
            {
                var root = source ? session.Source : session.Target;
                var other = source ? session.Target : session.Source;
                var renderers = new List<Renderer>();
                var states = new List<bool>();
                foreach (var item in other.GetComponentsInChildren<Renderer>(true))
                {
                    renderers.Add(item); states.Add(item.enabled); item.enabled = false;
                }
                if (!showMeshes)
                    foreach (var item in root.GetComponentsInChildren<Renderer>(true))
                    {
                        renderers.Add(item); states.Add(item.enabled); item.enabled = false;
                    }
                try
                {
                    preview.BeginPreview(rect, GUIStyle.none);
                    preview.Render(true);
                    GUI.DrawTexture(rect, preview.EndPreview(), ScaleMode.StretchToFill, false);
                }
                finally
                {
                    for (int i = 0; i < renderers.Count; i++) renderers[i].enabled = states[i];
                }
            }

            var index = source ? session.SourceIndex : session.TargetIndex;
            Color color = source ? new Color(0.35f, 0.85f, 1) : new Color(1, 0.73f, 0.3f);
            if (showBones && current.type == EventType.Repaint)
                DrawBones(rect, index, skeletonPath, selectedPath, color, radius, showAxes);
            if (GUIUtility.hotControl == control && current.type == EventType.MouseUp)
            {
                if (!dragging && current.button == 0 && rect.Contains(current.mousePosition))
                {
                    var candidates = PickBones(rect, index, skeletonPath, current.mousePosition);
                    if (candidates.Count == 1) picked = candidates[0];
                    else if (candidates.Count > 1)
                    {
                        var menu = new GenericMenu();
                        foreach (string candidate in candidates)
                        {
                            string path = candidate;
                            menu.AddItem(new GUIContent(path.Length == 0 ? "<Model Root>" : path.Replace("/", " > ")),
                                path == selectedPath, () => BoneSelected?.Invoke(source, path));
                        }
                        GUIUtility.hotControl = 0;
                        menu.ShowAsContext();
                    }
                }
                GUI.changed = true;
                GUIUtility.hotControl = 0;
                mouseControl = 0;
                current.Use();
            }
            return picked;
        }

        void ConfigureCamera(Rect rect, RetargetPreviewSession session, bool source)
        {
            var bounds = source ? session.SourceBounds : session.TargetBounds;
            float radius = ViewRadius(bounds);
            preview.camera.aspect = Mathf.Max(0.1f, rect.width / Mathf.Max(1, rect.height));
            float verticalHalfFov = preview.camera.fieldOfView * 0.5f * Mathf.Deg2Rad;
            float halfFov = Mathf.Min(verticalHalfFov, Mathf.Atan(Mathf.Tan(verticalHalfFov) * preview.camera.aspect));
            float distance = radius / Mathf.Sin(halfFov) * 1.15f * ZoomFor(source);
            Quaternion rotation = Quaternion.Euler(orbit.x, orbit.y, 0);
            preview.camera.transform.position = bounds.center + rotation * new Vector3(0, 0, -distance);
            preview.camera.transform.rotation = rotation;
            preview.camera.nearClipPlane = Mathf.Max(0.001f, distance / 1000);
            preview.camera.farClipPlane = Mathf.Max(100, distance + radius * 20);

        }

        public Texture2D Snapshot(RetargetPreviewSession session, bool source, int width = 512, int height = 512)
        {
            var rect = new Rect(0, 0, width, height);
            ConfigureCamera(rect, session, source);
            var other = source ? session.Target : session.Source;
            var renderers = other.GetComponentsInChildren<Renderer>(true);
            var states = new bool[renderers.Length];
            for (int i = 0; i < renderers.Length; i++)
            {
                states[i] = renderers[i].enabled;
                renderers[i].enabled = false;
            }
            try
            {
                preview.BeginStaticPreview(rect);
                preview.Render(true);
                return preview.EndStaticPreview();
            }
            finally
            {
                for (int i = 0; i < renderers.Length; i++) renderers[i].enabled = states[i];
            }
        }

        void DrawBones(Rect rect, Dictionary<string, Transform> index, string skeletonPath,
            string selectedPath, Color color, float radius, bool showAxes)
        {
            Handles.BeginGUI();
            GUI.BeginGroup(rect);
            var localRect = new Rect(0, 0, rect.width, rect.height);
            Color previous = Handles.color;
            try
            {
                foreach (var pair in index)
                {
                    if (!RetargetPreviewSession.Under(pair.Key, skeletonPath)) continue;
                    var bone = pair.Value;
                    Vector3 point;
                    if (!Project(localRect, bone.position, out point)) continue;
                    bool selected = pair.Key == selectedPath;
                    Handles.color = selected ? Color.white : color;
                    if (bone.parent != null && pair.Key != (skeletonPath ?? ""))
                    {
                        Vector3 parent;
                        if (Project(localRect, bone.parent.position, out parent))
                            Handles.DrawAAPolyLine(selected ? 3 : 1.5f, parent, point);
                    }
                    EditorGUI.DrawRect(new Rect(point.x - 2, point.y - 2, selected ? 6 : 4, selected ? 6 : 4),
                        selected ? Color.white : color);
                    if (!selected) continue;
                    GUI.Label(new Rect(point.x + 6, point.y - 20, 230, 22), bone.name, EditorStyles.whiteLabel);
                    if (showAxes)
                    {
                        DrawAxis(localRect, bone.position, bone.right, Color.red, radius);
                        DrawAxis(localRect, bone.position, bone.up, Color.green, radius);
                        DrawAxis(localRect, bone.position, bone.forward, Color.cyan, radius);
                    }
                }
            }
            finally
            {
                Handles.color = previous;
                GUI.EndGroup();
                Handles.EndGUI();
            }
        }

        void DrawAxis(Rect rect, Vector3 position, Vector3 direction, Color color, float radius)
        {
            Vector3 start, end;
            if (!Project(rect, position, out start) || !Project(rect, position + direction * radius * 0.12f, out end))
                return;
            Handles.color = color;
            Handles.DrawAAPolyLine(2, start, end);
        }

        List<string> PickBones(Rect rect, Dictionary<string, Transform> index, string skeletonPath, Vector2 mouse)
        {
            var candidates = new List<KeyValuePair<string, Vector2>>();
            foreach (var pair in index)
            {
                if (!RetargetPreviewSession.Under(pair.Key, skeletonPath)) continue;
                Vector3 screen;
                if (!Project(rect, pair.Value.position, out screen)) continue;
                candidates.Add(new KeyValuePair<string, Vector2>(pair.Key, screen));
            }
            return ClosestPaths(candidates, mouse);
        }

        internal static List<string> ClosestPaths(IEnumerable<KeyValuePair<string, Vector2>> points, Vector2 mouse)
        {
            var distances = points.Select(p => new { path = p.Key, distance = (p.Value - mouse).sqrMagnitude })
                .Where(p => p.distance < 100).ToArray();
            if (distances.Length == 0) return new List<string>();
            float nearest = distances.Min(p => p.distance);
            return distances.Where(p => p.distance <= nearest + 4).Select(p => p.path)
                .OrderBy(p => p, StringComparer.Ordinal).ToList();
        }

        bool Project(Rect rect, Vector3 position, out Vector3 screen)
        {
            var viewport = preview.camera.WorldToViewportPoint(position);
            screen = new Vector3(rect.x + viewport.x * rect.width, rect.y + (1 - viewport.y) * rect.height, 0);
            return viewport.z > 0;
        }

        public void Dispose()
        {
            BoneSelected = null;
            if (mouseControl != 0 && GUIUtility.hotControl == mouseControl) GUIUtility.hotControl = 0;
            preview.Cleanup();
        }
    }
}
