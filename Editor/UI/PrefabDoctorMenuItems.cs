using UnityEditor;
using UnityEngine;

namespace SashaRX.PrefabDoctor
{
    /// <summary>
    /// Adds context menu items to Hierarchy and Project windows
    /// for quick access to Prefab Doctor.
    /// </summary>
    public static class PrefabDoctorMenuItems
    {
        [MenuItem("GameObject/Prefab Doctor/Analyze This Prefab", false, 49)]
        private static void AnalyzeFromHierarchy()
        {
            var go = Selection.activeGameObject;
            if (go == null) return;

            var root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            if (root == null)
            {
                Debug.LogWarning("[Prefab Doctor] Selected object is not a prefab instance.");
                return;
            }

            var window = EditorWindow.GetWindow<PrefabDoctorWindow>("Prefab Doctor");
            window.SetTargetAndAnalyze(root);
        }

        [MenuItem("GameObject/Prefab Doctor/Analyze This Prefab", true)]
        private static bool AnalyzeFromHierarchyValidate()
        {
            return Selection.activeGameObject != null &&
                   PrefabUtility.IsPartOfPrefabInstance(Selection.activeGameObject);
        }

        [MenuItem("GameObject/Prefab Doctor/Analyze Subtree From Here", false, 50)]
        private static void AnalyzeSubtreeFromHierarchy()
        {
            var go = Selection.activeGameObject;
            if (go == null) return;

            var root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            if (root == null) return;

            var window = EditorWindow.GetWindow<PrefabDoctorWindow>("Prefab Doctor");
            window.SetTargetAndAnalyze(root, go.transform);
        }

        [MenuItem("GameObject/Prefab Doctor/Analyze Subtree From Here", true)]
        private static bool AnalyzeSubtreeValidate()
        {
            return Selection.activeGameObject != null &&
                   PrefabUtility.IsPartOfPrefabInstance(Selection.activeGameObject);
        }

        [MenuItem("GameObject/Prefab Doctor/Analyze Full Hierarchy", false, 51)]
        private static void AnalyzeHierarchyFromMenu()
        {
            var go = Selection.activeGameObject;
            if (go == null) return;

            var window = EditorWindow.GetWindow<PrefabDoctorWindow>("Prefab Doctor");
            window.SetTargetAndAnalyzeHierarchy(go);
        }

        [MenuItem("GameObject/Prefab Doctor/Analyze Full Hierarchy", true)]
        private static bool AnalyzeHierarchyValidate()
        {
            return Selection.activeGameObject != null;
        }

        [MenuItem("GameObject/Prefab Doctor/Preview Exact Lightmap Scale Cleanup", false, 52)]
        private static void PreviewLightmapCleanup()
        {
            var go = Selection.activeGameObject;
            if (go == null) return;
            var root = PrefabUtility.GetOutermostPrefabInstanceRoot(go);
            if (root == null) return;
            var report = LightmapScaleOverrides.Scan(root);
            string summary = $"{root.name}\nExact matches: {report.Redundant:N0}\n" +
                $"Different (preserved): {report.Different:N0}\nUnresolved (preserved): {report.Unresolved:N0}\n" +
                $"Shared UV: LOD0 {report.SharedLod0:N0}, lower LODs {report.SharedFollowers:N0} " +
                $"({report.RedundantSharedFollowers:N0} exact matches)\n\n" +
                "Only equal overrides on this scene instance will be removed. Prefabs and bake data will not be edited.\n";
            Debug.Log("[Prefab Doctor] " + summary + string.Join("\n", report.Examples), root);
            if (report.Redundant == 0)
            {
                EditorUtility.DisplayDialog("Prefab Doctor", summary, "Close");
                return;
            }
            if (!EditorUtility.DisplayDialog("Prefab Doctor", summary, "Remove Exact Matches", "Cancel")) return;
            try
            {
                int removed = LightmapScaleOverrides.Clean(root, report);
                Debug.Log($"[Prefab Doctor] Removed {removed:N0} exact lightmap scale duplicates.", root);
            }
            catch (System.InvalidOperationException e)
            {
                Debug.LogWarning("[Prefab Doctor] " + e.Message, root);
                EditorUtility.DisplayDialog("Prefab Doctor", e.Message, "Close");
            }
        }

        [MenuItem("GameObject/Prefab Doctor/Preview Exact Lightmap Scale Cleanup", true)]
        private static bool PreviewLightmapCleanupValidate()
        {
            var go = Selection.activeGameObject;
            return go != null && !EditorUtility.IsPersistent(go) && !EditorApplication.isPlayingOrWillChangePlaymode &&
                UnityEditor.SceneManagement.PrefabStageUtility.GetPrefabStage(go) == null &&
                PrefabUtility.GetOutermostPrefabInstanceRoot(go) != null;
        }

    }
}
