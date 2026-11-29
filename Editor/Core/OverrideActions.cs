using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace SashaRX.PrefabDoctor
{
    /// <summary>
    /// Operations for resolving override conflicts.
    /// All operations support Undo via standard Unity Undo system.
    /// </summary>
    internal static class OverrideActions
    {
        /// <summary>
        /// Revert all overrides for a property at all depths except the specified one.
        /// Keeps only the override at keepDepth.
        /// </summary>
        public static void KeepOnlyAtDepth(GameObject root, PropertyConflict conflict, int keepDepth)
        {
            Undo.SetCurrentGroupName($"Prefab Doctor: Keep at depth {keepDepth}");
            int group = Undo.GetCurrentGroup();
            try
            {
                var chain = new OverrideAnalyzer().BuildChain(root);

                foreach (var entry in conflict.Overrides)
                {
                    if (entry.Depth == keepDepth) continue;

                    var level = chain.FirstOrDefault(l => l.Depth == entry.Depth);
                    if (level.Root == null) continue;

                    RemoveModification(level.Root, conflict.Key);
                }
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
            }
        }

        /// <summary>
        /// Revert all overrides for a property at all depths (return to base value).
        /// </summary>
        public static void RevertAll(GameObject root, PropertyConflict conflict)
        {
            Undo.SetCurrentGroupName("Prefab Doctor: Revert all");
            int group = Undo.GetCurrentGroup();
            try
            {
                var chain = new OverrideAnalyzer().BuildChain(root);

                foreach (var entry in conflict.Overrides)
                {
                    var level = chain.FirstOrDefault(l => l.Depth == entry.Depth);
                    if (level.Root == null) continue;

                    RemoveModification(level.Root, conflict.Key);
                }
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
            }
        }

        /// <summary>
        /// Remove all orphaned modifications (target == null) from a prefab instance.
        /// </summary>
        public static int CleanOrphans(GameObject root)
        {
            Undo.SetCurrentGroupName("Prefab Doctor: Clean orphans");
            int group = Undo.GetCurrentGroup();
            try
            {
                var mods = PrefabUtility.GetPropertyModifications(root);
                if (mods == null) return 0;

                Undo.RecordObject(root, "Clean orphans");

                var clean = mods.Where(m => m.target != null).ToArray();
                int removed = mods.Length - clean.Length;

                if (removed > 0)
                {
                    PrefabUtility.SetPropertyModifications(root, clean);
                }

                return removed;
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
            }
        }

        /// <summary>
        /// Bulk variant of <see cref="CleanOrphans"/>: for every prefab
        /// instance root in <paramref name="instanceRoots"/>, read its
        /// PropertyModifications, drop every entry whose target is null,
        /// and write the cleaned array back. One Undo group for the entire
        /// batch so the whole operation can be reverted with a single
        /// Ctrl+Z. Returns the total number of removed modifications.
        /// </summary>
        public static int CleanOrphansHierarchy(IReadOnlyList<GameObject> instanceRoots)
        {
            if (instanceRoots == null || instanceRoots.Count == 0) return 0;

            Undo.SetCurrentGroupName("Prefab Doctor: Clean orphans (hierarchy)");
            int group = Undo.GetCurrentGroup();
            int totalRemoved = 0;

            try
            {
                for (int i = 0; i < instanceRoots.Count; i++)
                {
                    var root = instanceRoots[i];
                    if (root == null) continue;

                    var mods = PrefabUtility.GetPropertyModifications(root);
                    if (mods == null || mods.Length == 0) continue;

                    var clean = mods.Where(m => m.target != null).ToArray();
                    int removed = mods.Length - clean.Length;
                    if (removed == 0) continue;

                    Undo.RecordObject(root, "Clean orphans (hierarchy)");
                    PrefabUtility.SetPropertyModifications(root, clean);
                    totalRemoved += removed;
                }

                return totalRemoved;
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
            }
        }

        /// <summary>
        /// Remove insignificant overrides — those where value matches source within epsilon.
        /// Returns count of removed overrides.
        /// </summary>
        public static int CleanInsignificant(GameObject root, List<NestingLevel> chain)
        {
            Undo.SetCurrentGroupName("Prefab Doctor: Clean insignificant");
            int group = Undo.GetCurrentGroup();
            int totalRemoved = 0;

            try
            {
                foreach (var level in chain)
                {
                    if (level.IsSceneInstance) continue;
                    if (level.Root == null) continue;

                    var mods = PrefabUtility.GetPropertyModifications(level.Root);
                    if (mods == null) continue;

                    var source = PrefabUtility.GetCorrespondingObjectFromSource(level.Root);
                    if (source == null) continue;

                    var keep = new List<PropertyModification>();
                    int removed = 0;

                    foreach (var mod in mods)
                    {
                        if (mod.target == null || mod.propertyPath == LightmapScaleOverrides.PropertyPath ||
                            PrefabUtility.IsDefaultOverride(mod))
                        {
                            keep.Add(mod);
                            continue;
                        }

                        // Find corresponding property on source to compare values
                        var sourceObj = FindSourceObject(mod.target, source);
                        if (sourceObj == null)
                        {
                            keep.Add(mod);
                            continue;
                        }

                        string sourceValue = GetSourcePropertyValue(sourceObj, mod.propertyPath);
                        if (sourceValue == null)
                        {
                            keep.Add(mod);
                            continue;
                        }

                        var comparer = ComparerRouter.GetComparer(mod.propertyPath);
                        if (comparer.AreEffectivelyEqual(mod.value, sourceValue))
                        {
                            removed++;
                        }
                        else
                        {
                            keep.Add(mod);
                        }
                    }

                    if (removed > 0)
                    {
                        Undo.RecordObject(level.Root, "Clean insignificant");
                        PrefabUtility.SetPropertyModifications(level.Root, keep.ToArray());
                        totalRemoved += removed;
                    }
                }

                return totalRemoved;
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
            }
        }

        /// <summary>
        /// Batch revert: remove every override in <paramref name="tasks"/>.
        /// Each task pairs a PrefabInstance root with one conflict that was
        /// originally discovered through that root. This overload is the
        /// correct entry point for hierarchy-mode callers, where different
        /// conflicts in the same batch can live under different nested
        /// PrefabInstance owners and therefore need different chains.
        /// Chains are cached per unique instance root so a big batch still
        /// only walks each owner once. All removals collapse into one Undo
        /// group.
        /// </summary>
        public static void BatchRevert(
            IEnumerable<(GameObject instanceRoot, PropertyConflict conflict)> tasks)
        {
            if (tasks == null) return;

            Undo.SetCurrentGroupName("Prefab Doctor: Batch revert");
            int group = Undo.GetCurrentGroup();
            try
            {
                var analyzer = new OverrideAnalyzer();
                var chainCache = new Dictionary<int, List<NestingLevel>>();

                // Phase 1: collect all (prefabRoot, propertyPath, targetId)
                // triples to remove, grouped by the prefab root's instance
                // ID. This avoids the O(N²) trap of calling
                // RemoveModification per conflict — each call read + filtered
                // + wrote the full PropertyModification array, so 5800
                // conflicts on one instance = 5800 read/filter/write cycles
                // on the same multi-thousand-entry array. Now we read ONCE,
                // build a HashSet of keys to remove, filter in one pass, and
                // write ONCE per prefab root.
                var toRemove = new Dictionary<int, (GameObject root,
                    HashSet<(string propertyPath, int targetId)> keys)>();

                foreach (var (instanceRoot, conflict) in tasks)
                {
                    if (instanceRoot == null || conflict == null) continue;

                    int rootId = instanceRoot.GetInstanceID();
                    if (!chainCache.TryGetValue(rootId, out var chain))
                    {
                        chain = analyzer.BuildChain(instanceRoot);
                        chainCache[rootId] = chain;
                    }

                    foreach (var entry in conflict.Overrides)
                    {
                        var level = chain.FirstOrDefault(l => l.Depth == entry.Depth);
                        if (level.Root == null) continue;

                        int levelRootId = level.Root.GetInstanceID();
                        if (!toRemove.TryGetValue(levelRootId, out var bucket))
                        {
                            bucket = (level.Root, new HashSet<(string, int)>());
                            toRemove[levelRootId] = bucket;
                        }

                        bucket.keys.Add((conflict.Key.PropertyPath,
                            conflict.Key.TargetInstanceId));
                    }
                }

                // Phase 2: for each unique prefab root, read mods ONCE,
                // filter out all matching keys in a single pass, write ONCE.
                foreach (var (_, (prefabRoot, keys)) in toRemove)
                {
                    var mods = PrefabUtility.GetPropertyModifications(prefabRoot);
                    if (mods == null || mods.Length == 0) continue;

                    var filtered = mods.Where(m =>
                        !(m.target != null &&
                          keys.Contains((m.propertyPath,
                              m.target.GetInstanceID())))).ToArray();

                    if (filtered.Length < mods.Length)
                    {
                        Undo.RecordObject(prefabRoot, "Batch revert");
                        PrefabUtility.SetPropertyModifications(prefabRoot, filtered);
                    }
                }
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
            }
        }

        /// <summary>
        /// Backward-compat wrapper for instance-analysis callers where the
        /// analyzed root is shared across every conflict in the batch.
        /// Thin shim over the tasks-based overload.
        /// </summary>
        public static void BatchRevert(GameObject root, IEnumerable<PropertyConflict> conflicts)
        {
            if (root == null || conflicts == null) return;
            BatchRevert(conflicts.Select(c => (root, c)));
        }

        /// <summary>
        /// Cell-level action for the pivot view: revert the override for a
        /// single property at a single depth, leaving the other depths of
        /// that same property untouched. Useful when you want to drop a
        /// redundant depth-N override but keep the instance-level one.
        /// </summary>
        public static void RevertDepth(
            GameObject instanceRoot, PropertyConflict conflict, int depth)
        {
            if (instanceRoot == null || conflict == null) return;

            Undo.SetCurrentGroupName($"Prefab Doctor: Revert at depth {depth}");
            int group = Undo.GetCurrentGroup();
            try
            {
                var chain = new OverrideAnalyzer().BuildChain(instanceRoot);
                var level = chain.FirstOrDefault(l => l.Depth == depth);
                if (level.Root == null) return;
                RemoveModification(level.Root, conflict.Key);
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
            }
        }

        // ── Internal helpers ───────────────────────────────────────

        /// <summary>
        /// Strip a single PropertyModification from <paramref name="prefabRoot"/>.
        /// Matches on (propertyPath, target InstanceID) so sibling components
        /// of the same type (e.g. two FishNet NetworkBehaviours reporting the
        /// same <c>GetType().Name</c>) cannot be clobbered by a revert of just
        /// one of them. Conflicts whose <see cref="PropertyKey.TargetInstanceId"/>
        /// is 0 (orphans, quaternion synthetic groups) intentionally hit no
        /// mods here — orphans are handled by <see cref="CleanOrphans"/>,
        /// quaternion groups are a display-only aggregation.
        /// </summary>
        private static void RemoveModification(GameObject prefabRoot, in PropertyKey key)
        {
            var mods = PrefabUtility.GetPropertyModifications(prefabRoot);
            if (mods == null) return;

            int targetId = key.TargetInstanceId;
            string propertyPath = key.PropertyPath;

            var filtered = mods.Where(m =>
                !(m.propertyPath == propertyPath &&
                  m.target != null &&
                  m.target.GetInstanceID() == targetId)).ToArray();

            if (filtered.Length < mods.Length)
            {
                Undo.RecordObject(prefabRoot, "Remove override");
                PrefabUtility.SetPropertyModifications(prefabRoot, filtered);
            }
        }

        private static Object FindSourceObject(Object instanceObj, GameObject sourceRoot)
        {
            // Try direct correspondence
            return PrefabUtility.GetCorrespondingObjectFromSource(instanceObj);
        }

        private static string GetSourcePropertyValue(Object sourceObj, string propertyPath)
        {
            if (sourceObj == null) return null;
            // SerializedObject owns a native handle; Dispose (via using) ensures
            // it is released immediately instead of waiting for finalization.
            using var so = new SerializedObject(sourceObj);
            var prop = so.FindProperty(propertyPath);
            if (prop == null) return null;

            return prop.propertyType switch
            {
                SerializedPropertyType.Float => prop.floatValue.ToString(
                    System.Globalization.CultureInfo.InvariantCulture),
                SerializedPropertyType.Integer => prop.intValue.ToString(),
                SerializedPropertyType.Boolean => prop.boolValue ? "1" : "0",
                SerializedPropertyType.String => prop.stringValue,
                SerializedPropertyType.Enum => prop.enumValueIndex.ToString(),
                SerializedPropertyType.Color => prop.colorValue.ToString(),
                SerializedPropertyType.Vector2 => prop.vector2Value.ToString(),
                SerializedPropertyType.Vector3 => prop.vector3Value.ToString(),
                SerializedPropertyType.Vector4 => prop.vector4Value.ToString(),
                _ => null
            };
        }
    }

    /// <summary>
    /// A deliberately narrow cleanup: preserve the effective float value at the
    /// scene-to-prefab boundary. LOD defaults and Bakery sharing are diagnostics,
    /// never reasons to remove a meaningful setting.
    /// </summary>
    internal static class LightmapScaleOverrides
    {
        internal const string PropertyPath = "m_ScaleInLightmap";

        internal sealed class Report
        {
            public int Redundant;
            public int Different;
            public int Unresolved;
            public int SharedLod0;
            public int SharedFollowers;
            public int RedundantSharedFollowers;
            public readonly List<string> Examples = new();
            internal GameObject Root;
            internal readonly Dictionary<int, Candidate> Candidates = new();
        }

        internal sealed class Candidate
        {
            public PropertyModification Modification;
            public Renderer Renderer;
            public float Value;
        }

        private sealed class Binding
        {
            public Renderer Instance;
            public Renderer Source;
        }

        public static Report Scan(GameObject root) => BuildReport(root, out _);

        private static Report BuildReport(GameObject root, out PropertyModification[] mods)
        {
            var report = new Report { Root = root };
            mods = System.Array.Empty<PropertyModification>();
            // The owner is the outermost instance. Do not infer a storage layer
            // from the clicked child or write back to a prefab asset.
            if (root == null || EditorUtility.IsPersistent(root) ||
                UnityEditor.SceneManagement.PrefabStageUtility.GetPrefabStage(root) != null ||
                PrefabUtility.GetOutermostPrefabInstanceRoot(root) != root)
                return report;

            mods = PrefabUtility.GetPropertyModifications(root) ?? mods;
            var entries = mods.Where(m => m != null && m.propertyPath == PropertyPath).ToArray();
            if (entries.Length == 0) return report;
            var targets = entries.Where(m => m.target != null).Select(m => m.target).ToHashSet();
            string sourcePath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(root);
            if (string.IsNullOrEmpty(sourcePath))
            {
                report.Unresolved = entries.Length;
                return report;
            }

            var bindings = new Dictionary<Object, Binding>();
            var shared = GetSharedLods(root);
            var visited = new HashSet<Renderer>();
            foreach (var instance in root.GetComponentsInChildren<Renderer>(true))
            {
                if (PrefabUtility.GetOutermostPrefabInstanceRoot(instance.gameObject) != root)
                    continue;

                var source = PrefabUtility.GetCorrespondingObjectFromSourceAtPath(instance, sourcePath);
                // Resolve the inherited value at THIS boundary; the original
                // mesh/prefab would skip intentional overrides in variants.
                if (source == null || AssetDatabase.GetAssetPath(source) != sourcePath ||
                    source.GetType() != instance.GetType())
                    continue;

                var binding = new Binding { Instance = instance, Source = source };
                Bind(source, binding);
                // Unity may serialize the target as a deeper corresponding
                // component. Its identity is for matching only, never for
                // reading the inherited value.
                for (Renderer cursor = source, next; (next = PrefabUtility.GetCorrespondingObjectFromSource(cursor)) != null;)
                {
                    if (next == cursor) break;
                    Bind(next, binding);
                    // Track any repeated object in case a broken chain cycles.
                    if (!visited.Add(next)) break;
                    cursor = next;
                }
                visited.Clear();
            }

            void Bind(Object target, Binding candidate)
            {
                if (!targets.Contains(target)) return;
                if (!bindings.TryGetValue(target, out var existing))
                    bindings.Add(target, candidate);
                else if (existing != null && existing.Instance != candidate.Instance)
                    bindings[target] = null;
            }

            var duplicates = entries.Where(m => m.target != null && bindings.TryGetValue(m.target, out var b) && b != null)
                .GroupBy(m => bindings[m.target].Instance)
                .Where(g => g.Take(2).Count() > 1).Select(g => g.Key).ToHashSet();

            for (int i = 0; i < mods.Length; i++)
            {
                var mod = mods[i];
                if (mod == null || mod.propertyPath != PropertyPath) continue;
                if (mod.target == null || mod.objectReference != null || PrefabUtility.IsDefaultOverride(mod) ||
                    !bindings.TryGetValue(mod.target, out var b) || b == null || duplicates.Contains(b.Instance) ||
                    !FloatComparer.TryParseFloat(mod.value, out float value) ||
                    !TryRead(b.Instance, out var actual) || !TryRead(b.Source, out var inherited) ||
                    !SameScale(value, actual))
                {
                    report.Unresolved++;
                    continue;
                }

                bool follower = shared.TryGetValue(b.Instance, out int lod) && lod > 0;
                if (follower) report.SharedFollowers++;
                else if (shared.ContainsKey(b.Instance)) report.SharedLod0++;

                if (!SameScale(actual, inherited))
                {
                    report.Different++;
                    continue;
                }

                report.Redundant++;
                if (follower) report.RedundantSharedFollowers++;
                report.Candidates.Add(i, new Candidate { Modification = mod, Renderer = b.Instance, Value = actual });
                if (report.Examples.Count < 8)
                    report.Examples.Add($"{GetPath(b.Instance.transform)}: {actual.ToString(System.Globalization.CultureInfo.InvariantCulture)} (inherits same value)");
            }
            return report;
        }

        public static int Clean(GameObject root, Report preview)
        {
            if (preview == null || root != preview.Root || preview.Candidates.Count == 0) return 0;
            var fresh = BuildReport(root, out var original);
            // Revalidate the plan in full on Apply. A stale preview must not
            // unexpectedly include a new target or a different inherited value.
            if (fresh.Candidates.Count != preview.Candidates.Count ||
                fresh.Candidates.Any(pair => !preview.Candidates.TryGetValue(pair.Key, out var prior) ||
                    !SameModification(prior.Modification, pair.Value.Modification) ||
                    prior.Renderer != pair.Value.Renderer || !SameScale(prior.Value, pair.Value.Value)))
                throw new System.InvalidOperationException("The lightmap override preview is stale. Run Preview again.");

            var keep = original.Where((_, index) => !fresh.Candidates.ContainsKey(index)).ToArray();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Prefab Doctor: Remove exact lightmap scale duplicates");
            var handle = PrefabUtility.GetPrefabInstanceHandle(root);
            if (handle == null) throw new System.InvalidOperationException("Missing prefab instance handle.");
            Undo.RegisterCompleteObjectUndo(handle, "Remove exact lightmap scale duplicates");
            Undo.RecordObject(root, "Remove exact lightmap scale duplicates");
            try
            {
                PrefabUtility.SetPropertyModifications(root, keep);
                var after = PrefabUtility.GetPropertyModifications(root) ?? System.Array.Empty<PropertyModification>();
                if (!SameModifications(keep, after) ||
                    fresh.Candidates.Values.Any(x => !TryRead(x.Renderer, out var value) || !SameScale(value, x.Value)))
                    throw new System.InvalidOperationException("Unity changed more than the approved overrides. Cleanup was reverted.");
                Undo.CollapseUndoOperations(group);
                return fresh.Candidates.Count;
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                if (!SameModifications(original, PrefabUtility.GetPropertyModifications(root) ?? System.Array.Empty<PropertyModification>()))
                    PrefabUtility.SetPropertyModifications(root, original);
                throw;
            }
        }

        private static (int target, string path, string value, int reference) Key(PropertyModification mod)
            => mod == null ? (0, null, null, 0) : (mod.target ? mod.target.GetInstanceID() : 0, mod.propertyPath, mod.value,
                mod.objectReference ? mod.objectReference.GetInstanceID() : 0);

        private static bool SameModification(PropertyModification a, PropertyModification b) => Key(a) == Key(b);

        private static bool SameModifications(PropertyModification[] a, PropertyModification[] b)
        {
            if (a.Length != b.Length) return false;
            var counts = new Dictionary<(int, string, string, int), int>();
            foreach (var m in a)
            {
                var key = Key(m);
                counts[key] = counts.TryGetValue(key, out int count) ? count + 1 : 1;
            }
            foreach (var m in b)
            {
                var key = Key(m);
                if (!counts.TryGetValue(key, out int count) || count == 0) return false;
                counts[key] = count - 1;
            }
            return true;
        }

        private static bool TryRead(Renderer renderer, out float value)
        {
            value = 0;
            if (renderer == null) return false;
            using var serialized = new SerializedObject(renderer);
            var prop = serialized.FindProperty(PropertyPath);
            if (prop == null || prop.propertyType != SerializedPropertyType.Float) return false;
            value = prop.floatValue;
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        // No epsilon here: e.g. 0 and a positive value can differ in whether
        // the renderer participates in a bake at all.
        private static bool SameScale(float a, float b) => a == b && !float.IsInfinity(a);

        private static string GetPath(Transform t)
        {
            string path = t.name;
            while (t.parent != null) { t = t.parent; path = t.name + "/" + path; }
            return path;
        }

        private static Dictionary<Renderer, int> GetSharedLods(GameObject root)
        {
            var result = new Dictionary<Renderer, int>();
            foreach (var group in root.GetComponentsInChildren<LODGroup>(true))
            {
                if (!group.enabled || !group.gameObject.activeInHierarchy || !group.GetComponents<Component>().Any(c =>
                    c != null && c.GetType().Name == "BakerySharedLodUv"))
                    continue;
                var lods = group.GetLODs();
                for (int i = 0; i < lods.Length; i++)
                    foreach (var r in lods[i].renderers)
                        if (r != null && (!result.TryGetValue(r, out int old) || i < old))
                            result[r] = i;
            }
            return result;
        }
    }

}
