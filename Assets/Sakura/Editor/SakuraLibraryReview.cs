using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Sakura.Unity.Editor
{
    // Opt-in, offline render review. The manifest order identifies each image.
    public static class SakuraLibraryReview
    {
        public static async void Render()
        {
            if (!Application.isBatchMode) throw new InvalidOperationException("Batch mode only.");
            var folder = Environment.GetEnvironmentVariable("SAKURA_REVIEW_FOLDER");
            var paths = File.ReadAllLines(Path.Combine(folder, "paths.txt"));
            var cam = new GameObject("Library review").AddComponent<Camera>();
            cam.enabled = false;
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(.33f,.36f,.41f,1);
            cam.cullingMask = 1 << 27;
            cam.nearClipPlane = .001f;
            var sun = new GameObject("Review light").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.transform.rotation = Quaternion.Euler(32,150,0);
            sun.intensity = 1;
            var target = new RenderTexture(384,512,24) { hideFlags = HideFlags.HideAndDontSave };
            cam.targetTexture = target;
            var pixels = new Texture2D(384,512,TextureFormat.RGB24,false) { hideFlags = HideFlags.HideAndDontSave };
            bool multi = Environment.GetEnvironmentVariable("SAKURA_REVIEW_VIEWS") == "5";
            var directions = multi ? new[] { Vector3.forward, Vector3.left, Vector3.right, Vector3.up, Vector3.down } : new[] { Vector3.forward };
            int failed = 0;
            for (int i=0;i<paths.Length;i++)
            {
                var file = Path.Combine(folder,(i+1).ToString("D4"));
                if (File.Exists(file+(multi ? "-4.jpg" : ".jpg"))) continue;
                GameObject model = null;
                string details = "";
                try
                {
                    if (!paths[i].EndsWith(".pmx",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Expected PMX.");
                    model = await SakuraModelImport.LoadPmx(paths[i],CancellationToken.None,s=>details=s,true);
                    var diagnostics = model.GetComponent<SakuraPmxModel>().Instance.TextureDiagnostics;
                    File.WriteAllLines(Path.Combine(folder, $"{i+1:0000}.textures.jsonl"),
                        diagnostics.TextureReferences.Select(item => JsonUtility.ToJson(item)));
                    foreach (var t in model.GetComponentsInChildren<Transform>(true)) t.gameObject.layer=27;
                    var rs = model.GetComponentsInChildren<Renderer>().Where(x=>x.enabled).ToArray();
                    foreach (var skinned in rs.OfType<SkinnedMeshRenderer>()) skinned.updateWhenOffscreen = true;
                    await Task.Yield();
                    var b = SakuraLocalPreviews.PreviewBounds(rs.First());
                    foreach (var r in rs) b.Encapsulate(SakuraLocalPreviews.PreviewBounds(r));
                    for (int view=0; view<directions.Length; view++)
                    {
                        var axis = directions[view];
                        float w = view==1 || view==2 ? b.extents.z : b.extents.x;
                        float h = view>=3 ? b.extents.z : b.extents.y;
                        cam.orthographicSize = Mathf.Max(.01f,h,w/cam.aspect)*1.05f;
                        cam.transform.position = b.center + axis*(b.size.magnitude+1);
                        cam.transform.rotation = Quaternion.LookRotation(-axis, view>=3 ? Vector3.forward : Vector3.up);
                        cam.farClipPlane = b.size.magnitude*3+5;
                        var previous = RenderTexture.active;
                        try
                        {
                            if (i == 0 && view == 0) cam.Render(); // Warm the render pipeline on the first batch frame.
                            cam.Render();
                            RenderTexture.active = target;
                            pixels.ReadPixels(new Rect(0,0,384,512),0,0);
                            pixels.Apply();
                            File.WriteAllBytes(file+(multi ? "-"+view : "")+".jpg",pixels.EncodeToJPG(92));
                        }
                        finally { RenderTexture.active = previous; }
                    }
                    File.AppendAllText(Path.Combine(folder,"results.tsv"),$"{i+1}\t{details}\n");
                }
                catch (Exception e)
                {
                    failed++;
                    File.AppendAllText(Path.Combine(folder,"errors.tsv"),$"{i+1}\t{e}\n");
                }
                finally
                {
                    if (model)
                    {
                        var assets = model.GetComponent<SakuraImportedAssets>();
                        if (assets)
                        {
                            foreach (var a in assets.Owned) if (a && !EditorUtility.IsPersistent(a)) Object.DestroyImmediate(a);
                            assets.Owned.Clear();
                        }
                        Object.DestroyImmediate(model);
                    }
                }
                if (i%12==11) { GC.Collect(); await Task.Yield(); }
                if (File.Exists(Path.Combine(folder,"pause"))) break;
            }
            cam.targetTexture=null;
            target.Release();
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(pixels);
            Object.DestroyImmediate(cam.gameObject);
            Object.DestroyImmediate(sun.gameObject);
            EditorApplication.Exit(failed==0?0:1);
        }
    }
}
