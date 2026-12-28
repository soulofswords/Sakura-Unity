using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using Live2D.Cubism.Core;
using Live2D.Cubism.Rendering;

namespace Sakura.Unity.Editor
{
    public static class MascotFinishCheck
    {
        const string Flag = "SakuraFinishCheck";
        public static void Run()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SessionState.SetBool(Flag,true);
            EditorApplication.EnterPlaymode();
        }
        [InitializeOnLoadMethod]
        static void Init()
        {
            EditorApplication.playModeStateChanged += state =>
            {
                if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool(Flag,false)) return;
                SessionState.SetBool(Flag,false);
                EditorApplication.delayCall += Verify;
            };
        }
        static async void Verify()
        {
            try
            {
                Debug.Log("CHECK start");
                var viewport = new GameObject("Check").AddComponent<SakuraAvatarViewport>();
                viewport.Attach(new VisualElement());
                await viewport.LoadModel("", SakuraAvatarViewport.SampleAvatar);
                Debug.Log("CHECK loaded");
                if (!viewport.HasAvatar) throw new Exception(viewport.LastImportError);
                if (ShaderUtil.ShaderHasError(Resources.Load<Shader>("Sakura/MascotFinish"))) throw new Exception("Shader compile failed");
                var entries = viewport.Expressions;
                var model = viewport.AvatarRoot.GetComponent<CubismModel>();
                var renderers = model.GetComponentsInChildren<CubismRenderer>(true).Where(r => r.Drawable != null).ToArray();
                File.WriteAllLines("Logs/finish-meshes.tsv",renderers.Select(r => r.Drawable.Id + "\t" + r.DrawMaterial?.shader.name + "\t" + r.DrawMaterial?.name));
                void Capture(string name)
                {
                    Debug.Log("CHECK render "+name);
                    viewport.GetComponentInChildren<Camera>().Render();
                    var rt = viewport.OutputTexture;
                    var prev = RenderTexture.active;
                    RenderTexture.active = rt;
                    var pixels = new Texture2D(rt.width,rt.height,TextureFormat.RGBA32,false);
                    pixels.ReadPixels(new Rect(0,0,rt.width,rt.height),0,0);
                    pixels.Apply();
                    RenderTexture.active = prev;
                    File.WriteAllBytes("Logs/finish-"+name+".png",pixels.EncodeToPNG());
                    UnityEngine.Object.Destroy(pixels);
                }
                void Refresh()
                {
                    foreach(var p in model.Parameters) p.Value=p.DefaultValue;
                    entries.ApplyNow();
                    model.ForceUpdateNow();
                    // Synchronize both native buffers before capturing isolated poses.
                    model.ForceUpdateNow();
                    model.GetComponent<CubismRenderController>().OnLateUpdate();
                    foreach (var r in renderers) r.UpdateVisibility();
                }
                Refresh();
                viewport.GetComponentInChildren<Camera>().Render();
                Refresh();
                Capture("on");
                if (!entries.SetReplyMood("happy")) throw new Exception("Accessories blocked mood");
                entries.StopReplyMood();
                foreach (var pair in new[]{("Glassesoff","ParamGlasses"),("Floweroff","ParamFlower"),("Glassesdown","ParamSlip")})
                {
                    var e = entries.Entries.Single(x=>x.Id=="expression:"+pair.Item1+".exp3.json");
                    var param = model.Parameters.Single(x=>x.Id==pair.Item2);
                    Debug.Log("CHECK "+pair.Item2+" "+e.Hotkey+" "+param.Value+" "+e.Active);
                    bool expected = pair.Item2!="ParamSlip";
                    for(int i=0;i<2;i++)
                    {
                        if(e.Active!=expected || !entries.TriggerHotkey(e.Hotkey)) throw new Exception("Toggle "+pair.Item2);
                        expected=!expected;
                        Refresh();
                        if(Math.Abs(param.Value-(expected?1:0))>.01) throw new Exception(pair.Item2+" actual "+param.Value);
                        if(i==0) Capture(pair.Item2);
                    }
                }
                if(renderers.Count(r=>r.DrawMaterial?.shader.name=="Sakura/MascotFinish")<40) throw new Exception("Missing finish");
                void Pose(string id, float amount)
                {
                    var e = entries.Entries.Single(x=>x.Id=="parameter:Param"+id);
                    var p = model.Parameters.Single(x=>x.Id=="Param"+id);
                    e.Strength = Mathf.InverseLerp(p.MinimumValue,p.MaximumValue,amount);
                    entries.SetActive(e.Id,true);
                }
                var camera = viewport.GetComponentInChildren<Camera>();
                var root = viewport.AvatarRoot.transform;
                camera.orthographic = true;
                camera.orthographicSize = .168f * root.lossyScale.y;
                camera.transform.position = root.TransformPoint(0,.727f,0) + Vector3.forward * 3;
                camera.orthographicSize = .49f * root.lossyScale.y;
                camera.transform.position = root.TransformPoint(0,.476f,0) + Vector3.forward * 3;
                Capture("portrait");
                camera.orthographicSize = .252f * root.lossyScale.y;
                camera.transform.position = root.TransformPoint(0,.696f,0) + Vector3.forward * 3;
                Capture("master");
                camera.orthographicSize = .000409f * viewport.OutputTexture.height * .5f * root.lossyScale.y;
                camera.transform.position = root.TransformPoint(0,.731f,0) + Vector3.forward * 3;
                Capture("registered");
                foreach(var part in new[]{"Glassesoff","Floweroff","Glassesdown"})
                {
                    var id="expression:"+part+".exp3.json";
                    bool old=entries.Entries.Single(x=>x.Id==id).Active;
                    entries.SetActive(id,!old);Refresh();Capture("detail-"+part);
                    entries.SetActive(id,old);Refresh();
                }
                camera.orthographicSize = .168f * root.lossyScale.y;
                camera.transform.position = root.TransformPoint(0,.727f,0) + Vector3.forward * 3;
                foreach(var pose in new[] { ("smile",1f,0f,.7f,0f,0f), ("smirk",1f,0f,1f,-16f,-.6f), ("half",.5f,.55f,.5f,22f,.7f), ("blink",0f,1f,0f,0f,0f), ("round",1f,.78f,-.65f,-25f,-.9f) })
                {
                    Pose("EyeLOpen",pose.Item2); Pose("EyeROpen",pose.Item2);
                    Pose("EyeBallX",pose.Item6); Pose("EyeBallY",pose.Item6*.4f);
                    Pose("AngleX",pose.Item5); Pose("MouthForm",pose.Item4);
                    Pose("MouthOpenY",pose.Item3); Pose("MouthX",pose.Item1=="smirk"?.55f:0f);
                    Pose("MouthFunnel",pose.Item1=="round"?1:0);
                    Refresh();
                    Capture(pose.Item1);
                }
                Debug.Log("CHECK PASS");
                EditorApplication.Exit(0);
            }
            catch(Exception error){Debug.LogException(error);EditorApplication.Exit(1);}
        }
    }
}


