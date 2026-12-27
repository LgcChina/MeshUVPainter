#if UNITY_EDITOR
using UnityEngine;
using Pose=LgcStudioDocument.ProjectionPose;
using Object=UnityEngine.Object;

internal sealed partial class LgcStudioViewport
{
    // 仅在模型预览上叠加，既不读回 GPU，也不把缩小后的浮图交给最终烘焙。
    public System.Func<Color> WireColor;
    public System.Func<Color?> Backdrop;
    private bool gpuEnabled, gpuVisible;
    private Mesh surfaceGuide;
    private Vector4[] guideUV;
    private Vector2[] guideDepth;
    private Texture2D guideMask;
    private LgcStudioSurfaceChart chart;
    private Pose lastSurface;
    private int lastRoot;
    private float lastGuideAngle;

    public void SetGPUPreview(bool enabled)
    {
        gpuEnabled=enabled;
        if (!enabled) ReleaseGPUPreview();
        if (Projecting) Invalidate();
    }
    private void ReleaseGPUPreview()
    {
        if (material)
        {
            material.SetFloat("_Opacity",0);
            material.SetTexture("_Guide",null); material.SetTexture("_Allowed",null);
        }
        if (surfaceGuide) Object.DestroyImmediate(surfaceGuide);
        if (guideMask) Object.DestroyImmediate(guideMask);
        surfaceGuide=null; guideUV=null; guideDepth=null; chart=null; guideMask=null; lastSurface=null; gpuVisible=false;
    }
    private Texture2D GuideMask()
    {
        if (selectedPixels==null && permitted==null && islands==null) return Texture2D.whiteTexture;
        if (guideMask) return guideMask;
        guideMask=new Texture2D(document.Width,document.Height,TextureFormat.Alpha8,false,true)
        {
            name="LGC Projection Mask", hideFlags=HideFlags.HideAndDontSave,
            filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp
        };
        var data=guideMask.GetPixelData<byte>(0);
        for (int i=0;i<data.Length;++i)
            data[i]=(byte)((selectedPixels==null || selectedPixels[i]) && (permitted==null || permitted[i]) &&
                (islands==null || islands[i]!=0) ? 255 : 0);
        guideMask.Apply(false,true);
        return guideMask;
    }
    // xy/z 在片元着色器中做透视除法，避免在巨大斜面上直接插值屏幕坐标。
    private static Matrix4x4 GuideMatrix(Pose p)
    {
        var view=Matrix4x4.TRS(p.Eye,p.Rotation,Vector3.one).inverse;
        var a=view.MultiplyPoint3x4(p.Anchor);
        if (p.OrthoSize>0)
        {
            view.m03-=a.x; view.m13-=a.y;
            view.SetRow(2,new Vector4(0,0,0,1));
        }
        else
        {
            view.SetRow(0,view.GetRow(0)*a.z-view.GetRow(2)*a.x);
            view.SetRow(1,view.GetRow(1)*a.z-view.GetRow(2)*a.y);
        }
        return view;
    }
    private int GuideRoot(Pose p)
    {
        if (!p.Curved) return 0;
        if (p.SeedA>=0)
        {
            for (int i=0;i<faces.Length;i+=3)
                if (faces[i]==p.SeedA && faces[i+1]==p.SeedB && faces[i+2]==p.SeedC) return i/3;
            return -1;
        }
        var a=Quaternion.Inverse(p.Rotation)*(p.Anchor-p.Eye);
        var face=CastSurface((Vector2)a/(p.OrthoSize>0 ? 1 : a.z),p.Rotation,p.Eye,p.OrthoSize>0,out var hit,out _);
        return (hit-p.Anchor).sqrMagnitude<=4e-10f ? face : -1;
    }
    private int GuideTwin(Pose p)
    {
        var expected=LgcStudioProjector.ReflectX(p.Anchor);
        p.Rotation=LgcStudioProjector.MirrorView(p.Rotation);
        p.Eye=LgcStudioProjector.ReflectX(p.Eye);
        if (!p.Curved) { p.Anchor=expected; return 0; }
        var a=Quaternion.Inverse(p.Rotation)*(expected-p.Eye);
        var face=CastSurface((Vector2)a/(p.OrthoSize>0 ? 1 : a.z),p.Rotation,p.Eye,p.OrthoSize>0,out var hit,out _);
        if (face<0) return -1;
        p.Anchor=hit;
        return face;
    }
    // 面角网格同时承担 UV 线和曲面预览，原始模型及 UV 不变。每面独立重心坐标由片元求屏幕线宽。
    private Mesh CornerMesh()
    {
        if (!surfaceGuide)
        {
            surfaceGuide=new Mesh { name="LGC Surface Guide",hideFlags=HideFlags.HideAndDontSave,
                indexFormat=faces.Length>65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            surfaceGuide.MarkDynamic();
            // 环绕切线两侧必须分开记录，不能覆盖原网格的共享顶点。
            var n=mesh.normals; var positions=new Vector3[faces.Length]; var normals=new Vector3[faces.Length];
            var uv=new Vector2[faces.Length]; var indices=new int[faces.Length]; var corners=new Vector2[faces.Length];
            for (int i=0;i<indices.Length;++i)
            {
                int j=faces[i]; positions[i]=vertices[j]; normals[i]=n[j]; uv[i]=target.UV[j]; indices[i]=i;
                corners[i]=i%3==0 ? Vector2.right : i%3==1 ? Vector2.up : Vector2.zero;
            }
            surfaceGuide.vertices=positions; surfaceGuide.normals=normals; surfaceGuide.uv=uv; surfaceGuide.uv3=corners; surfaceGuide.triangles=indices;
        }
        return surfaceGuide;
    }
    private void GuideSurface(Pose p,int root,Pose twin,int second)
    {
        CornerMesh();
        chart ??=new LgcStudioSurfaceChart(vertices,faces);
        guideUV ??=new Vector4[faces.Length];
        guideDepth ??=new Vector2[faces.Length];
        var last=lastSurface;
        if (last!=null && lastGuideAngle==projected.Angle && root==lastRoot && p.Anchor.Equals(last.Anchor) && p.Rotation.Equals(last.Rotation) &&
            p.Eye.Equals(last.Eye) && p.OrthoSize==last.OrthoSize && p.Span==last.Span && p.Bilateral==last.Bilateral &&
            p.WrapAngle==last.WrapAngle && p.Conform==last.Conform && p.WidthPercent==last.WidthPercent) return;
        // 两侧共用展开工作区，先保存主侧 xy，再写入对侧 zw。
        var primary=chart.Unfold(p,root,out var first,projected.Width,projected.Height,projected.Angle);
        Vector2 outside=new Vector2(32,32);
        for (int i=0;i<faces.Length;++i)
        {
            var a=first[i/3] ? primary[i] : outside;
            guideUV[i]=new Vector4(a.x,a.y,outside.x,outside.y);
            guideDepth[i]=new Vector2(first[i/3] ? chart.Depth[i] : 1,1);
        }
        if (twin!=null)
        {
            var secondary=chart.Unfold(twin,second,out var other,projected.Width,projected.Height,-projected.Angle);
            for (int i=0;i<faces.Length;++i) if (other[i/3])
            {
                guideDepth[i].y=chart.Depth[i];
                guideUV[i].z=secondary[i].x; guideUV[i].w=secondary[i].y;
            }
        }
        surfaceGuide.SetUVs(1,guideUV);
        surfaceGuide.SetUVs(3,guideDepth);
        lastRoot=root; lastSurface=p; lastGuideAngle=projected.Angle;
    }
    private Mesh PrepareGPUPreview()
    {
        var wire=WireColor?.Invoke() ?? Color.clear;
        material.SetColor("_WireColor",wire);
        bool show=Projecting && (gpuEnabled || projected.Projection.Bilateral) && ghost && target.Valid && SetupGuide();
        if (show!=gpuVisible) { gpuVisible=show; projectionBox.MarkDirtyRepaint(); }
        if (!show) material.SetFloat("_Opacity",0);
        return wire.a>0 || show && projected.Projection.Curved ? CornerMesh() : mesh;
    }
    private bool SetupGuide()
    {
        var p=projected.Projection.Copy();
        int root;
        if (KeepOriginalPose) root=GuideRoot(p);
        else
        {
            var box=ProjectionBounds();
            root=CastSurface(RayPoint(box.Center),rotation,Eye,orthographic,out p.Anchor,out _);
            if (root<0) return false;
            p.Rotation=rotation; p.Eye=Eye; p.OrthoSize=ViewOrthoSize;
            float depth=(Quaternion.Inverse(rotation)*(p.Anchor-Eye)).z;
            p.Span=Mathf.Max(box.Size.x,box.Size.y)*ViewHeightAt(depth)/Mathf.Max(1,contentRect.height);
        }
        if (root<0 || p.Span<.00001f || p.Span>8) return false;
        var twin=p.Bilateral ? p.Copy() : null;
        int second=twin==null ? -1 : GuideTwin(twin);
        if (second<0) twin=null;
        if (p.Curved) GuideSurface(p,root,twin,second);
        else
        {
            material.SetMatrix("_Primary",GuideMatrix(p));
            if (twin!=null) material.SetMatrix("_Secondary",GuideMatrix(twin));
        }
        float rad=projected.Angle*Mathf.Deg2Rad, scale=Mathf.Max(projected.Width,projected.Height)/p.Span;
        material.SetVector("_Mapping",new Vector4(Mathf.Cos(rad),Mathf.Sin(rad),
            scale/projected.Width*(p.Curved ? 100f/p.WidthPercent : 1),scale/projected.Height));
        material.SetTexture("_Guide",ghost); material.SetTexture("_Allowed",GuideMask());
        material.SetFloat("_Wrap",p.Curved ? 1 : 0); material.SetFloat("_Twin",twin!=null ? 1 : 0);
        material.SetFloat("_Opacity",projected.Alpha*(creating ? 100 : editingLayer.Opacity)*.0001f);
        return true;
    }
}
#endif
