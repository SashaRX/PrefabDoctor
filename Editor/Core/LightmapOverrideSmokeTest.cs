
using System;
using System.Linq;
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
