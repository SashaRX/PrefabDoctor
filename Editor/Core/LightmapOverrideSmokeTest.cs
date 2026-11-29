
using System;
using System.IO;
using System.Linq;
using LodStatus = SashaRX.PrefabDoctor.ProjectScanActions.LodPhaseStatus;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SashaRX.PrefabDoctor
{
    public static class LightmapOverrideSmokeTest
    {
        const string Folder = "Assets/__PrefabDoctorLightmapSmoke";
        const string Scale = "m_ScaleInLightmap";

        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }

        static float Read(Renderer r)
        {
            using var so = new SerializedObject(r);
            return so.FindProperty(Scale).floatValue;
        }

        static void Write(Renderer r, float v)
        {
            using var so = new SerializedObject(r);
            so.FindProperty(Scale).floatValue = v;
            so.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.RecordPrefabInstancePropertyModifications(r);
        }

        static void Pin(GameObject root, Renderer source, float scale)
        {
            var mods = PrefabUtility.GetPropertyModifications(root) ?? Array.Empty<PropertyModification>();
            mods = mods.Where(m => !(m != null && m.target == source && m.propertyPath == Scale)).ToArray();
            PrefabUtility.SetPropertyModifications(root, mods.Append(new PropertyModification {
                target = source, propertyPath = Scale, value = scale.ToString(System.Globalization.CultureInfo.InvariantCulture)
            }).ToArray());
        }

        // -executeMethod SashaRX.PrefabDoctor.LightmapOverrideSmokeTest.RunLodBatch
        public static void RunLodBatch()
        {
            Check(Application.isBatchMode, "Use a disposable batch-mode project.");
            Check(!AssetDatabase.IsValidFolder(Folder), "Fixture folder already exists.");
            AssetDatabase.CreateFolder("Assets", "__PrefabDoctorLightmapSmoke");
            try
            {
                var cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
                GameObject source;
                try { source = PrefabUtility.SaveAsPrefabAsset(cube, Folder + "/Source.prefab"); }
                finally { Object.DestroyImmediate(cube); }

                string a = CreateLodFixture("A", source);
                string b = CreateLodFixture("B", source);
                var paths = new[] { a, b };
                var bytesA = File.ReadAllBytes(a);
                var bytesB = File.ReadAllBytes(b);
                int stripVisits = 0;
                bool VisitStrip(int index, int count, string path) { stripVisits++; return false; }

                var run = ProjectScanActions.FixLodLightmapScale(paths, (i, n, p) => true, VisitStrip);
                Check(run.cascade.Status == LodStatus.Cancelled && run.cascade.SavedPrefabs == 0
                    && run.cascade.Changes == 0 && run.strip == null && stripVisits == 0, "Early cancellation.");
                Check(bytesA.SequenceEqual(File.ReadAllBytes(a)) && bytesB.SequenceEqual(File.ReadAllBytes(b)),
                    "Cancellation before the first prefab wrote to disk.");
                CheckLodFixture(a, 0.25f, true);
                CheckLodFixture(b, 0.25f, true);

                run = ProjectScanActions.FixLodLightmapScale(paths, (i, n, p) => i == 1, VisitStrip);
                Check(run.cascade.Status == LodStatus.Cancelled && run.cascade.SavedPrefabs == 1
                    && run.cascade.Changes == 1 && run.strip == null && stripVisits == 0, "Mid-batch cancellation.");
                Check(bytesB.SequenceEqual(File.ReadAllBytes(b)), "Unvisited prefab changed.");
                CheckLodFixture(a, 1f, true);
                CheckLodFixture(b, 0.25f, true);

                // The scene cleanup must still classify and retain a deliberate difference.
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(source);
                try
                {
                    Pin(instance, source.GetComponent<Renderer>(), 0.375f);
                    var report = LightmapScaleOverrides.Scan(instance);
                    Check(report.Different == 1 && LightmapScaleOverrides.Clean(instance, report) == 0
                        && Read(instance.GetComponent<Renderer>()) == 0.375f, "Independent scene cleanup.");
                }
                finally { Object.DestroyImmediate(instance); }

                string missing = Folder + "/Missing.prefab";
                int visits = 0;
                run = ProjectScanActions.FixLodLightmapScale(new[] { b, missing, a },
                    (i, n, p) => { visits++; return false; }, VisitStrip);
                Check(run.cascade.Status == LodStatus.Failed && run.cascade.SavedPrefabs == 1
                    && run.cascade.Changes == 1 && run.cascade.Error.Contains(missing)
                    && visits == 2 && run.strip == null && stripVisits == 0, "File error did not stop the batch.");
                CheckLodFixture(a, 1f, true);
                CheckLodFixture(b, 1f, true);

                run = ProjectScanActions.FixLodLightmapScale(new[] { a }, null, VisitStrip);
                Check(run.cascade.Status == LodStatus.Completed && run.cascade.Changes == 0
                    && run.cascade.SavedPrefabs == 0 && run.strip?.Status == LodStatus.Completed
                    && run.strip.Changes == 1 && stripVisits == 1, "Zero writes must still allow stripping.");
                CheckLodFixture(a, 1f, false);

                string c = CreateLodFixture("C", source);
                run = ProjectScanActions.FixLodLightmapScale(new[] { c }, null, VisitStrip);
                Check(run.cascade.Status == LodStatus.Completed && run.cascade.Changes == 1
                    && run.cascade.SavedPrefabs == 1 && run.strip?.Status == LodStatus.Completed
                    && run.strip.Changes == 1 && run.strip.SavedPrefabs == 1 && stripVisits == 2,
                    "Expected both phases to save one change.");
                CheckLodFixture(c, 1f, false);
                CheckLodFixture(b, 1f, true);
                string d = CreateLodFixture("D", source);
                run = ProjectScanActions.FixLodLightmapScale(new[] { b, d }, null, (i, n, p) => i == 1);
                Check(run.cascade.Status == LodStatus.Completed && run.strip?.Status == LodStatus.Cancelled
                    && run.strip.SavedPrefabs == 1 && run.strip.Changes == 1, "Partial strip count.");
                CheckLodFixture(b, 1f, false);
                CheckLodFixture(d, 1f, true);
                Debug.Log("PREFAB_DOCTOR_LOD_BATCH_SMOKE_PASS");
            }
            finally { AssetDatabase.DeleteAsset(Folder); }
        }

        static string CreateLodFixture(string name, GameObject source)
        {
            string path = Folder + "/" + name + ".prefab";
            var root = new GameObject(name, typeof(LODGroup));
            try
            {
                var lod = GameObject.CreatePrimitive(PrimitiveType.Cube);
                lod.name = "LOD0";
                lod.transform.SetParent(root.transform);
                var renderer = lod.GetComponent<Renderer>();
                Write(renderer, 0.25f);
                root.GetComponent<LODGroup>().SetLODs(new[] { new LOD(0.5f, new[] { renderer }) });

                // Outside the LODGroup so only the legacy strip can remove this override.
                var nested = (GameObject)PrefabUtility.InstantiatePrefab(source, root.transform);
                nested.name = "Nested";
                Write(nested.GetComponent<Renderer>(), 0.375f);
                PrefabUtility.SaveAsPrefabAsset(root, path, out bool saved);
                Check(saved, "Could not save fixture " + path);
            }
            finally { Object.DestroyImmediate(root); }
            return path;
        }

        static void CheckLodFixture(string path, float lodScale, bool hasOverride)
        {
            var root = PrefabUtility.LoadPrefabContents(path);
            try
            {
                var nested = root.transform.Find("Nested").gameObject;
                var renderer = nested.GetComponent<Renderer>();
                var source = PrefabUtility.GetCorrespondingObjectFromSource(renderer);
                var mods = PrefabUtility.GetPropertyModifications(nested) ?? Array.Empty<PropertyModification>();
                Check(mods.Count(m => m?.propertyPath == Scale && m.target == source) == (hasOverride ? 1 : 0)
                    && Read(renderer) == (hasOverride ? 0.375f : 1f)
                    && Read(root.transform.Find("LOD0").GetComponent<Renderer>()) == lodScale,
                    "Unexpected saved scale or override record in " + path);
            }
            finally { PrefabUtility.UnloadPrefabContents(root); }
        }

        public static void Run()
        {
            Check(Application.isBatchMode, "Run this smoke test only in a disposable Unity project in batch mode.");
            Check(!AssetDatabase.IsValidFolder(Folder), "Fixture folder already exists.");
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.CreateFolder("Assets", "__PrefabDoctorLightmapSmoke");
            try
            {
                var make = new GameObject("Building", typeof(LODGroup));
                var levels = new Renderer[4];
                var values = new[]{1f, 0.5f, 0.25f, 0.125f};
                for (int i=0; i<levels.Length; i++)
                {
                    var child = GameObject.CreatePrimitive(PrimitiveType.Cube);
                    child.name = "SameName";
                    child.transform.SetParent(make.transform);
                    levels[i]=child.GetComponent<Renderer>();
                    Write(levels[i],values[i]);
                }
                make.GetComponent<LODGroup>().SetLODs(levels.Select((r,i) => new LOD(0.8f/(i+1), new[]{r})).ToArray());
                var baseAsset=PrefabUtility.SaveAsPrefabAsset(make, Folder+"/Base.prefab");
                Object.DestroyImmediate(make);
                var variant=(GameObject)PrefabUtility.InstantiatePrefab(baseAsset);
                Write(variant.GetComponentsInChildren<Renderer>()[1], 0.75f);
                var variantAsset=PrefabUtility.SaveAsPrefabAsset(variant, Folder+"/Variant.prefab");
                Object.DestroyImmediate(variant);
                var one=(GameObject)PrefabUtility.InstantiatePrefab(variantAsset);
                var sources=variantAsset.GetComponentsInChildren<Renderer>();
                // Use exact targets at the variant boundary. Unity can elide exact matches itself
                // through the Inspector, so pin equal legacy records explicitly via PrefabUtility.
                Pin(one,sources[0],1f);
                Pin(one,sources[1],0.75f);
                Pin(one,sources[2],1f);
                Pin(one,sources[3],0f);
                var live=one.GetComponentsInChildren<Renderer>();
                Check(live.Select(Read).SequenceEqual(new[]{1f,0.75f,1f,0f}), "Fixture must keep chosen overrides.");
                var oldReport=new OverrideAnalyzer { IncludeSceneOverrides=true, FastClassify=false }.Analyze(one);
                bool mislabeled=oldReport.GameObjects.SelectMany(g=>g.Conflicts).Any(x =>
                    x.Key.PropertyPath==Scale && x.Severity==ConflictSeverity.Insignificant &&
                    x.Overrides.Any(o=>o.Depth==0 && o.Value=="0"));
                Check(!mislabeled, "A genuine Lightmap Scale override (0 versus inherited 0.125) was marked insignificant.");
                var service=typeof(OverrideAnalyzer).Assembly.GetType("SashaRX.PrefabDoctor.LightmapScaleOverrides");
                Check(service!=null,"Missing exact lightmap scale cleanup service.");
                var scan=service.GetMethod("Scan",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Public);
                var clean=service.GetMethod("Clean",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.Public);
                object report=scan.Invoke(null,new object[]{one});
                int Get(object o,string key)=>(int)o.GetType().GetField(key).GetValue(o);
                Check(Get(report,"Redundant")==2 && Get(report,"Different")==2, "Variant fixture should have two duplicates and two meaningful overrides.");
                var before=live.Select(Read).ToArray();
                int removed=(int)clean.Invoke(null,new[]{one,report});
                Check(removed==2 && live.Select(Read).SequenceEqual(before), "Exactly two redundant records must be removed without changing effective values.");
                object after=scan.Invoke(null,new object[]{one});
                Check(Get(after,"Redundant")==0 && Get(after,"Different")==2, "A second run should be a no-op.");
                Undo.PerformUndo();
                Check(Get(scan.Invoke(null,new object[]{one}),"Redundant")==2,"Undo did not restore the exact overrides.");
                Check(live.Select(Read).SequenceEqual(before),"Undo changed effective renderer values.");
                report=scan.Invoke(null,new object[]{one});
                Check((int)clean.Invoke(null,new[]{one,report})==2,"Cleanup after Undo failed.");
                var saved=Folder+"/Check.unity";
                Check(EditorSceneManager.SaveScene(scene,saved),"Could not save fixture.");
                var reloaded=EditorSceneManager.OpenScene(saved,OpenSceneMode.Single);
                var reloadedRoot=reloaded.GetRootGameObjects().Single();
                Check(reloadedRoot.GetComponentsInChildren<Renderer>().Select(Read).SequenceEqual(before), "Effective values changed after reload.");
                Check(Get(scan.Invoke(null,new object[]{reloadedRoot}),"Different")==2,"Meaningful overrides were lost on reload.");
                Debug.Log("PREFAB_DOCTOR_LIGHTMAP_SMOKE_PASS");
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
                AssetDatabase.DeleteAsset(Folder);
            }
        }
    }
}
