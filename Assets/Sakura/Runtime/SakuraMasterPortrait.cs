using System.Collections.Generic;
using Live2D.Cubism.Core;
using Live2D.Cubism.Rendering;
using UnityEngine;

namespace Sakura.Unity
{
    // Texture-space rig for the built-in mascot. The sheet is immutable.
    public sealed class SakuraMasterPortrait : MonoBehaviour
    {
        readonly Dictionary<string,CubismParameter> inputs = new Dictionary<string,CubismParameter>();
        readonly List<Material> waves=new List<Material>();
        readonly List<Material> covered = new List<Material>();
        Material face;
        float Read(string key) => inputs.TryGetValue(key,out var p) ? p.Value : 0;
        public void Bind(CubismModel model, Texture2D sheet, List<Object> owned)
        {
            foreach (var p in model.Parameters) inputs[p.Id] = p;
            var shader=Resources.Load<Shader>("Sakura/MascotFinish");
            foreach(var r in model.GetComponentsInChildren<CubismRenderer>(true))
            {
                if(!r.Drawable || !r.DrawMaterial) continue;
                string id=r.Drawable.Id;
                if(id=="Face_Skin")
                {
                    face=r.DrawMaterial;
                    face.SetTexture("_Sheet",sheet);
                    continue;
                }
                if(id=="WhiteL"||id=="WhiteR")
                {
                    var m=new Material(r.DrawMaterial){shader=shader};
                    m.SetFloat("_Finish",17);
                    owned.Add(m);
                    r.DrawMaterial=m;
                }
                var mat=r.DrawMaterial;
                if(mat.shader!=shader) continue;
                int style=(int)mat.GetFloat("_Finish");
                if(id.StartsWith("Hair1_Wave")) waves.Add(mat);
                if(style==8 || style==10 || id.Contains("_Wave") || id.Contains("_Tip") && id.StartsWith("Hair")) continue;
                if(!covered.Contains(mat)) covered.Add(mat);
            }
            Sync();
        }
        // Flood only the paper connected to the panel perimeter. White glints,
        // rose-gold inlays and the light shoulder highlights are enclosed by ink.
        public static void CutPaper(Texture2D sheet)
        {
            int w=sheet.width,h=sheet.height;
            var pixels=sheet.GetPixels32();
            int[] queue=new int[1240*1160];
            int start=0,end=0;
            void Visit(int x,int y)
            {
                if(x<72 || x>1300 || y<314 || y>1464)return;
                int i=(h-1-y)*w+x;
                var c=pixels[i];
                if(c.a==0 || c.g<181 || c.r-c.g>24 || c.r-c.b>28)return;
                pixels[i]=new Color32(130,58,78,0);
                queue[end++]=i;
            }
            for(int x=72;x<=1300;x++) Visit(x,335);
            for(int y=335;y<1465;y++){Visit(72,y);Visit(1300,y);}
            // Narrow openings between the long ribbons of back hair.
            Visit(214,1182);Visit(1157,1182);
            while(start<end)
            {
                int i=queue[start++],x=i%w,y=h-1-i/w;
                Visit(x-1,y);Visit(x+1,y);Visit(x,y-1);Visit(x,y+1);
            }
            sheet.SetPixels32(pixels);
            sheet.Apply(true,true);
        }
        int last=-1;
        public void Sync()
        {
            if(!face)return;
            // Keep the alternate haircuts, mouth shapes and special eyes of the
            // interchangeable rig when a replacement expression is selected.
            int enabledMode = Read("ParamHair")<.5f && Read("ParamEyeStyle")<.5f && Read("ParamLipStyle")<.5f ? 1:0;
            if(enabledMode!=last)
            {
                foreach(var m in covered)m.SetFloat("_Covered",enabledMode);
                face.SetFloat("_Master",enabledMode);
                foreach(var wave in waves) wave.SetFloat("_Wave",enabledMode);
                last=enabledMode;
            }
            if(enabledMode==0)return;
            face.SetVector("_Pose",new Vector4(Read("ParamAngleX")/30,Read("ParamAngleY")/30,Read("ParamAngleZ")/30,Read("ParamBodyAngleX")/10));
            face.SetVector("_Look",new Vector4(Read("ParamEyeROpen"),Read("ParamEyeLOpen"),Read("ParamEyeBallX"),Read("ParamEyeBallY")));
            face.SetVector("_Lip",new Vector4(Read("ParamMouthOpenY"),Read("ParamMouthForm"),Read("ParamMouthX"),Read("ParamMouthFunnel")));
            face.SetVector("_Dress",new Vector4(Read("ParamOutfit"),Read("ParamChibi"),Read("ParamCompact"),Read("ParamFullBust")));
            face.SetVector("_Style",new Vector4(Read("ParamGlasses"),Read("ParamFlower"),Read("ParamSlip"),Read("ParamPinLag")));
            face.SetVector("_Locks",new Vector4(Read("ParamHairSwing"),Read("ParamFringe"),Read("ParamBrowRY"),Read("ParamBrowLY")));
            face.SetVector("_Torso",new Vector4(Read("ParamBodyAngleZ"),Read("ParamBreath"),Read("ParamBustX"),Read("ParamBustY")));
        }
    }
}
