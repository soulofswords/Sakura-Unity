using System.Collections.Generic;
using Live2D.Cubism.Core;
using Live2D.Cubism.Rendering;
using UnityEngine;

namespace Sakura.Unity
{
    // The SDK swaps buffers. Read the current buffer and pass local-space corrections
    // to the draw material, leaving the native model and picking meshes intact.
    public sealed class SakuraFaceAnchors : MonoBehaviour
    {
        readonly Dictionary<string, CubismRenderer> parts = new Dictionary<string, CubismRenderer>();
        readonly List<Vector3> vertices = new List<Vector3>(192);
        CubismModel model;
        static readonly int Delta = Shader.PropertyToID("_AnchorDelta");
        static readonly int Origin = Shader.PropertyToID("_LensOrigin");
        static readonly int Basis = Shader.PropertyToID("_LensBasis");
        public void Bind(CubismModel owner)
        {
            model = owner;
            foreach (var r in owner.GetComponentsInChildren<CubismRenderer>(true))
                if (r.Drawable != null && r.DrawMaterial && (r.DrawMaterial.shader.name=="Sakura/MascotFinish" || r.Drawable.Id=="WhiteL" || r.Drawable.Id=="WhiteR"))
                    parts[r.Drawable.Id] = r;
            model.OnDynamicDrawableData += Align;
            Align(owner,null);
        }
        void OnDestroy()
        {
            if (model) model.OnDynamicDrawableData -= Align;
        }
        bool Read(string id, int count)
        {
            if (!parts.TryGetValue(id, out var r) || !r.Mesh || r.Mesh.vertexCount != count) return false;
            r.Mesh.GetVertices(vertices);
            return true;
        }
        void Move(string id, Vector3 delta)
        {
            if (parts.TryGetValue(id,out var part))
                part.DrawMaterial.SetVector(Delta,Vector3.ClampMagnitude(delta,.006f));
        }
        void Align(CubismModel sender, CubismDynamicDrawableData[] data)
        {
            Eye("WhiteL","IrisL_Ring","IrisL_Pupil","IrisL_Catchlight","IrisL_Light",-.022f);
            Eye("WhiteR","IrisR_Ring","IrisR_Pupil","IrisR_Catchlight","IrisR_Light",.022f);
            Lens("Glasses_LensL","Glasses_TempleL",1);
            Lens("Glasses_LensR","Glasses_TempleR",-1);
            if (!Read("Bangs_TempleL",56)) return;
            var pin = vertices[2]+(vertices[3]-vertices[2])*.038f+(vertices[2]-vertices[9])*.087f;
            if (!Read("Kanzashi_Blossom",40)) return;
            var delta = (pin-(vertices[19]+vertices[20])*.5f)*.85f;
            Move("Kanzashi_Blossom",delta);
            Move("Kanzashi_Chain",delta);
            Move("Kanzashi_Drop",delta);
        }
        void Eye(string white,string iris,string pupil,string shine,string lower,float side)
        {
            if (!Read(white,30)) return;
            // Inverse affine frame of the visible sclera. The same alpha is used
            // for all four iris layers even when a gaze crosses mask tiles.
            Vector2 origin=vertices[0], u=(Vector2)vertices[5]-origin, v=(Vector2)vertices[24]-origin;
            float det=u.x*v.y-u.y*v.x;
            if (Mathf.Abs(det)<1e-9f || !Read(iris,25)) return;
            var rowX=new Vector4(v.y,-v.x,origin.y*v.x-origin.x*v.y,0)/det;
            var rowY=new Vector4(-u.y,u.x,origin.x*u.y-origin.y*u.x,0)/det;
            Mask(iris); Mask(pupil); Mask(shine); Mask(lower);
            void Mask(string id)
            {
                if (!parts.TryGetValue(id,out var r)) return;
                var m=r.DrawMaterial;
                if (!m.GetTexture("_Sclera"))
                {
                    var w=parts[white];
                    var uv=w.Mesh.uv;
                    m.SetTexture("_Sclera", w.MainTexture);
                    m.SetVector("_WhiteRect",new Vector4(uv[0].x,uv[0].y,uv[29].x-uv[0].x,uv[29].y-uv[0].y));
                }
                m.SetVector("_EyeU",rowX);
                m.SetVector("_EyeV",rowY);
            }
            var center=vertices[12];
            var x=vertices[14]-vertices[10];
            var y=vertices[2]-vertices[22];
            if (Read(pupil,25)) Move(pupil,center+x*side-y*.0323f-vertices[12]);
            if (Read(shine,25)) Move(shine,center-x*.2706f+y*.0741f-vertices[12]);
            if (Read(lower,25)) Move(lower,center-y*.3195f-vertices[12]);
        }
        void Lens(string lens,string temple,float side)
        {
            if (!Read(lens,36)) return;
            var c=(vertices[0]+vertices[5]+vertices[30]+vertices[35])*.25f;
            var x=(vertices[5]-vertices[0]+vertices[35]-vertices[30])*.5f;
            var y=(vertices[30]-vertices[0]+vertices[35]-vertices[5])*.5f;
            if(x.sqrMagnitude<1e-8f || y.sqrMagnitude<1e-8f) return;
            // Remove shear while retaining foreshortening and roll.
            y=Vector3.ProjectOnPlane(y,x).normalized*y.magnitude;
            var mat=parts[lens].DrawMaterial;
            mat.SetVector(Origin,new Vector4(c.x,c.y,1,0));
            mat.SetVector(Basis,new Vector4(x.x,x.y,y.x,y.y));
            var hinge=c+side*.489f*x-.022f*y;
            if(Read(temple,25)) Move(temple,hinge-vertices[side>0?10:14]);
        }
    }
}

