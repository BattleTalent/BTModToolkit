using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace CrossLink.EditorTools.Retargeting
{
    public sealed class RetargetBoneSearchPopup : PopupWindowContent
    {
        readonly string[] paths;
        readonly Action<string> selected;
        string search = "";
        Vector2 scroll;
        bool focusSearch = true;

        public RetargetBoneSearchPopup(string[] paths, Action<string> selected)
        {
            this.paths = paths;
            this.selected = selected;
        }

        public override Vector2 GetWindowSize() { return new Vector2(560, 360); }

        public override void OnGUI(Rect rect)
        {
            GUI.SetNextControlName("BoneSearch");
            search = EditorGUILayout.TextField("Search Target", search);
            if (focusSearch)
            {
                EditorGUI.FocusTextInControl("BoneSearch");
                focusSearch = false;
            }
            if (GUILayout.Button("<Unassigned>", EditorStyles.miniButton))
            {
                selected(CrossLink.Retargeting.RetargetBoneMapping.UnassignedPath);
                editorWindow.Close();
                return;
            }
            scroll = EditorGUILayout.BeginScrollView(scroll);
            foreach (var path in paths.Where(p => p.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                if (!GUILayout.Button(new GUIContent(path.Length == 0 ? "<Model Root>" : path, path),
                    EditorStyles.miniButton)) continue;
                selected(path);
                editorWindow.Close();
                break;
            }
            EditorGUILayout.EndScrollView();
        }
    }
}
