#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;
using Stamp = LgcStudioDocument.Stamp;

// 固定投影方向时只构建一次屏幕空间索引。逐像素在候选面上做精确深度比较，
// 不从渲染目标读回、不依赖场景碰撞体，也不把 UV 接缝两端当成连续像素。
internal sealed class LgcStudioProjector
{
    private const int Grid = 144;
    public const float Near = .001f, Far = 100f;
    public readonly Vector3 Eye;
    public readonly bool Orthographic;
    private readonly Vector2 gridCenter;
    private readonly List<int>[] cells = new List<int>[Grid * Grid];
    private readonly Vector3[] view, model;
    public int HitFace { get; private set; } = -1;
    private readonly int[] faces;
    private readonly Vector2[] uv, coordsUV;
    private readonly int width, height;
    // 同一横带内按原始面序写入，重叠 UV 仍由最后一个有色的可见面覆盖。
    private const int BandHeight = 16;
    private struct Patch
    {
        public int Face, Left, Bottom, Right, Top, Offset;
    }
    private readonly List<Patch> front = new List<Patch>();
    private readonly List<int>[] bands;
    private readonly RectInt[] bounds;
    private readonly Vector2[] mapped;
    // 缓存以面和面内像素为键，不能按 UV 像素合并不同的表面。超出预算的面直接计算。
    private const int CacheLimit = 16 * 1024 * 1024;
    private const byte Rejected = 1, Visible = 2;
    private readonly byte[] visibility;
    // 对射线 (x,y,1) 解三角形的透视重心坐标；跨近裁切面的面也用相同深度范围。
    private struct Plane { public Vector3 N, S, T; public float D; }
    private readonly Plane[] planes;
    public readonly Quaternion Rotation;
    private static int Cell(float x) => Mathf.Clamp((int)((x * .5f + .5f) * Grid), 0, Grid - 1);
    private Vector2 Screen(Vector3 p) => Orthographic ? new Vector2(p.x,p.y) : new Vector2(p.x/p.z,p.y/p.z);
    private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;

    public LgcStudioProjector(Vector3[] vertices, int[] triangles, Vector2[] coords, Quaternion rotation, Vector3 eye, int w, int h, bool orthographic)
    {
        Rotation = rotation; Eye = eye; Orthographic = orthographic;
        width = w; height = h;
        faces = triangles; model = vertices; coordsUV=coords;
        planes = new Plane[faces.Length / 3];
        view = new Vector3[vertices.Length];
        uv = new Vector2[vertices.Length];
        mapped = new Vector2[vertices.Length];
        bands = new List<int>[(height + BandHeight - 1) / BandHeight];
        bounds = new RectInt[bands.Length];
        for (int i = 0; i < bands.Length; i++) bands[i] = new List<int>();
        int bytes = 0;
        var inv = Quaternion.Inverse(rotation);
        // 正交时以模型中心建索引；平移相机不会把所有三角面挤到边缘的格子。
        gridCenter = orthographic ? (Vector2)(inv * -eye) : Vector2.zero;
        for (int i = 0; i < vertices.Length; i++)
        {
            view[i] = inv * (vertices[i] - eye);
            uv[i] = new Vector2(coords[i].x * w, coords[i].y * h);
        }
        for (int i = 0; i < faces.Length; i += 3)
        {
            Vector3 a = view[faces[i]], b = view[faces[i+1]], c = view[faces[i+2]];
            if (a.z < Near && b.z < Near && c.z < Near) continue;
            var n = Vector3.Cross(b-a,c-a);
            float det = orthographic ? n.z : Vector3.Dot(a,n);
            if (!(det < -1e-14f)) continue;
            // 正交射线相互平行，存原点及两条边，在视平面内先解重心再插值深度。
            planes[i/3] = orthographic ? new Plane { N = a, D = det, S = b-a, T = c-a } :
                new Plane { N = n, D = det, S = Vector3.Cross(c-a,a), T = Vector3.Cross(a,b-a) };
            // UV 退化或位于画布外的面也可能挡住其它面，仍需加入深度索引。
            AddPatch(front,i,ref bytes);
            bool clipped = !orthographic && (a.z < Near || b.z < Near || c.z < Near);
            var lo = clipped ? -Vector2.one : Vector2.Min(Screen(a), Vector2.Min(Screen(b),Screen(c)));
            var hi = clipped ? Vector2.one : Vector2.Max(Screen(a), Vector2.Max(Screen(b),Screen(c)));
            lo -= gridCenter; hi -= gridCenter;
            int x0 = Cell(lo.x), x1 = Cell(hi.x), y1 = Cell(hi.y);
            for (int y = Cell(lo.y); y <= y1; y++)
                for (int x = x0; x <= x1; x++) (cells[y * Grid + x] ??= new List<int>()).Add(i);
        }
        visibility = new byte[bytes];
    }

    private void AddPatch(List<Patch> list, int i, ref int bytes)
    {
        Vector2 aUV = uv[faces[i]], bUV = uv[faces[i+1]], cUV = uv[faces[i+2]];
        Vector2 min = Vector2.Min(aUV, Vector2.Min(bUV,cUV)), max = Vector2.Max(aUV, Vector2.Max(bUV,cUV));
        int x0uv = Math.Max(0, Mathf.FloorToInt(min.x)), x1uv = Math.Min(width, Mathf.CeilToInt(max.x));
        int y0uv = Math.Max(0, Mathf.FloorToInt(min.y)), y1uv = Math.Min(height, Mathf.CeilToInt(max.y));
        if (x1uv > x0uv && y1uv > y0uv && Mathf.Abs(Cross(bUV-aUV,cUV-aUV)) >= 1e-7f)
        {
            int size = (x1uv-x0uv) * (y1uv-y0uv);
            bool cache = bytes >= 0 && size <= CacheLimit - bytes;
            list.Add(new Patch { Face = i, Left = x0uv, Bottom = y0uv, Right = x1uv, Top = y1uv,
                Offset = cache ? bytes : -1 });
            if (cache) bytes += size;
        }
    }

    private bool Nearest(Vector2 p, out float depth, out Vector2 hitUV, out int hit, float before = float.PositiveInfinity)
    {
        depth = before; hitUV = default;
        var parts = cells[Cell(p.y-gridCenter.y) * Grid + Cell(p.x-gridCenter.x)];
        hit = -1;
        if (parts == null) return false;
        float s = 0, t = 0;
        var ray = new Vector3(p.x,p.y,1);
        foreach (int i in parts)
        {
            var plane = planes[i/3];
            float u, v, z;
            if (Orthographic)
            {
                float dx = p.x-plane.N.x, dy = p.y-plane.N.y;
                u = (dx*plane.T.y - dy*plane.T.x)/plane.D;
                v = (plane.S.x*dy - plane.S.y*dx)/plane.D;
                z = plane.N.z + plane.S.z*u + plane.T.z*v;
                if (z >= depth || z < Near || z > Far) continue;
            }
            else
            {
                float denom = Vector3.Dot(plane.N,ray);
                if (denom >= 0) continue;
                z = plane.D / denom;
                if (z >= depth || z < Near || z > Far) continue;
                u = Vector3.Dot(plane.S,ray)/denom; v = Vector3.Dot(plane.T,ray)/denom;
            }
            if (u < -1e-5f || v < -1e-5f || u+v > 1.00001f) continue;
            if (!float.IsPositiveInfinity(before)) return true;
            depth = z; hit = i; s = u; t = v;
        }
        if (hit < 0) return false;
        Vector2 texel = uv[faces[hit]]*(1-s-t) + uv[faces[hit+1]]*s + uv[faces[hit+2]]*t;
        hitUV = new Vector2(texel.x / width, texel.y / height);
        return true;
    }

    public bool Hit(Vector2 point, out Vector3 anchor, out Vector2 hitUV)
    {
        bool found = Nearest(point, out float z, out hitUV, out int face);
        HitFace = face;
        float scale = Orthographic ? 1 : z;
        anchor = found ? Eye + Rotation * new Vector3(point.x*scale, point.y*scale, z) : default;
        return found;
    }

    public int SurfaceSeed(LgcStudioDocument.ProjectionPose pose, bool moved)
    {
        if (!moved && pose.SeedA >= 0)
        {
            for (int i=0; i<faces.Length; i+=3)
                if (faces[i]==pose.SeedA && faces[i+1]==pose.SeedB && faces[i+2]==pose.SeedC) return i/3;
            return -1; // 原面被隐藏时不要把原位操作落到后面的物体上。
        }
        int seed=HitFace;
        if (!moved)
        {
            var anchor=Quaternion.Inverse(Rotation)*(pose.Anchor-Eye);
            if (!Nearest(Screen(anchor),out float z,out _,out seed) || Mathf.Abs(z-anchor.z)>.00002f) return -1;
        }
        if (seed<0) return -1;
        pose.SeedA=faces[seed]; pose.SeedB=faces[seed+1]; pose.SeedC=faces[seed+2];
        return seed/3;
    }

    // 反射相机的眼点、前向和上向。右轴反号，在图案旋转之前翻转局部横坐标。
    // 这样从斜视角投影到两侧时，不需要假定左右 UV 布局对称。
    public static Vector3 ReflectX(Vector3 v) => new Vector3(-v.x,v.y,v.z);
    public static Quaternion MirrorView(Quaternion r) => Quaternion.LookRotation(ReflectX(r*Vector3.forward),ReflectX(r*Vector3.up));
    public bool LocateTwin(Stamp twin)
    {
        var p=twin.Projection;
        Vector3 expected=ReflectX(p.Anchor);
        var a=Quaternion.Inverse(Rotation)*(expected-Eye);
        // 平面直接反射整块投影体，即使中心落空也保留边缘命中的部分。曲面才需要展开起点。
        var anchor=expected;
        if (p.Curved && !Hit(Screen(a),out anchor,out _)) return false;
        p.Eye=Eye; p.Rotation=Rotation; p.Anchor=anchor; p.Bilateral=false;
        return !p.Curved || SurfaceSeed(p,true)>=0;
    }

    public RectInt Raster(Stamp art, Color32[] output, bool[] selection, bool[] permission, int[] islands)
    {
        var p=art.Projection;
        if (!p.Bilateral) return RasterSide(art,output,selection,permission,islands,false);
        var other = new LgcStudioProjector(model,faces,coordsUV,MirrorView(Rotation),ReflectX(Eye),width,height,Orthographic);
        var twin=art.Copy();
        if (!other.LocateTwin(twin)) return RasterSide(art,output,selection,permission,islands,false);
        // 共用目标数组，主侧优先；重叠处不叠两次透明度。
        var right=other.RasterSide(twin,output,selection,permission,islands,true);
        var left=RasterSide(art,output,selection,permission,islands,false);
        if (left.width==0) return right;
        if (right.width>0) left.SetMinMax(Vector2Int.Min(left.min,right.min),Vector2Int.Max(left.max,right.max));
        return left;
    }

    // 笔迹是屏幕空间的连续胶囊段。先按投影包围盒筛面，再对可见 UV 像素算距离，绝不跨岛连接 UV 坐标。
    internal sealed class BrushTrace
    {
        public Vector2 Start, Delta, Min;
        public float Inverse, Radius, Feather, Opacity, PixelsPerUnit;
        public int W,H;
        public byte[] Strength;
        public readonly List<int>[] Changes;
        public BrushTrace(int height,byte[] strength)
        {
            Strength=strength;
            Changes=new List<int>[(height+BandHeight-1)/BandHeight];
            for (int i=0;i<Changes.Length;++i) Changes[i]=new List<int>();
        }
        public byte Coverage(Vector2 ray)
        {
            var d=(ray-Start)*PixelsPerUnit;
            d-=Delta*Mathf.Clamp01(Vector2.Dot(d,Delta)*Inverse);
            return (byte)Mathf.RoundToInt(255*Opacity*Mathf.Clamp01((Radius+.5f-d.magnitude)/Feather));
        }
    }
    public RectInt Paint(BrushTrace brush,Vector2 from,Vector2 to,bool[] selection,bool[] permission,int[] islands)
    {
        brush.Start=from; brush.Delta=(to-from)*brush.PixelsPerUnit;
        brush.Inverse=1f/Mathf.Max(1e-8f,brush.Delta.sqrMagnitude);
        float extra=brush.Radius+1;
        brush.Min=Vector2.Min(from,to)-Vector2.one*(extra/brush.PixelsPerUnit);
        brush.W=Mathf.CeilToInt(Mathf.Abs(brush.Delta.x)+2*extra);
        brush.H=Mathf.CeilToInt(Mathf.Abs(brush.Delta.y)+2*extra);
        foreach (var row in brush.Changes) row.Clear();
        return RasterSide(null,null,selection,permission,islands,false,brush);
    }

    private RectInt RasterSide(Stamp art, Color32[] output, bool[] selection, bool[] permission, int[] islands, bool mirror, BrushTrace brush=null)
    {
        var p = art?.Projection;
        int w=brush?.W ?? art.Width,h=brush?.H ?? art.Height;
        var anchor = p==null ? default : Quaternion.Inverse(Rotation) * (p.Anchor - Eye);
        Vector2 center = brush?.Min ?? Screen(anchor);
        float radians = (art?.Angle ?? 0) * Mathf.Deg2Rad, cos = Mathf.Cos(radians), sin = Mathf.Sin(radians);
        float scale = brush?.PixelsPerUnit ?? Mathf.Max(w,h) * (Orthographic ? 1f : anchor.z) / p.Span;
        Vector2 Map(Vector2 q)
        {
            q -= center;
            if (brush!=null) return q*scale;
            if (mirror) q.x=-q.x;
            float x=(cos*q.x - sin*q.y)*scale;
            if (p.Curved && p.WidthPercent!=100) x*=100f/p.WidthPercent;
            return new Vector2(x + art.Width*.5f, (sin*q.x + cos*q.y)*scale + art.Height*.5f);
        }
        var patches=front;
        Vector2[] surface=null;
        float[] depthWeights=null;
        if (p?.Curved==true)
        {
            int seed=SurfaceSeed(p,false);
            if (seed<0) return default;
            var chart = new LgcStudioSurfaceChart(model,faces);
            surface=chart.Unfold(p,seed,out var reached,w,h,mirror ? -art.Angle : art.Angle);
            if (!Orthographic && p.Conform<100) depthWeights=chart.Depth;
            scale=Mathf.Max(art.Width,art.Height)/p.Span;
            center=Vector2.zero;
            patches=new List<Patch>();
            int noCache=-1;
            for (int i=0; i<faces.Length; i+=3)
            {
                if (!reached[i/3]) continue;
                surface[i]=Map(surface[i]); surface[i+1]=Map(surface[i+1]); surface[i+2]=Map(surface[i+2]);
                AddPatch(patches,i,ref noCache);
            }
        }
        else
        {
            for (int i = 0; i < mapped.Length; ++i)
                if (view[i].z >= Near) mapped[i] = Map(Screen(view[i]));
        }
        foreach (var band in bands) band.Clear();
        long work = 0;
        for (int j = 0; j < patches.Count; ++j)
        {
            var patch = patches[j];
            int i = patch.Face, ia = faces[i], ib = faces[i+1], ic = faces[i+2];
            if (surface != null || view[ia].z >= Near && view[ib].z >= Near && view[ic].z >= Near)
            {
                var a = surface == null ? mapped[ia] : surface[i];
                var b = surface == null ? mapped[ib] : surface[i+1];
                var c = surface == null ? mapped[ic] : surface[i+2];
                if (a.x < 0 && b.x < 0 && c.x < 0 || a.y < 0 && b.y < 0 && c.y < 0 ||
                    a.x >= w && b.x >= w && c.x >= w ||
                    a.y >= h && b.y >= h && c.y >= h) continue;
            }
            work += (patch.Right - patch.Left) * (patch.Top - patch.Bottom);
            for (int band = patch.Bottom / BandHeight; band <= (patch.Top - 1) / BandHeight; ++band)
                bands[band].Add(j);
        }

        // 各线程只碰自己的输出行和对应的缓存区间，不访问 Texture2D 或编辑器对象。
        void RasterBand(int band)
        {
            int start = band * BandHeight;
            int left = width, right = -1, top = -1, bottom = height;
            foreach (int j in bands[band])
            {
                var patch = patches[j];
                int i = patch.Face, ia = faces[i], ib = faces[i+1], ic = faces[i+2];
                var origin = uv[ia]; var u = uv[ib]-origin; var v = uv[ic]-origin;
                float area = Cross(u,v);
                var a = view[ia]; var ab = view[ib]-a; var ac = view[ic]-a;
                int y0 = Math.Max(start,patch.Bottom), y1 = Math.Min(start+BandHeight,patch.Top);
                for (int y = y0; y < y1; y++)
                {
                    int row = y * width;
                    int offset = patch.Offset + (y-patch.Bottom)*(patch.Right-patch.Left) - patch.Left;
                    float dy = y+.5f-origin.y;
                    for (int x = patch.Left; x < patch.Right; x++)
                    {
                        int k = row+x;
                        byte state = patch.Offset < 0 ? (byte)0 : visibility[offset+x];
                        if (state == Rejected || selection != null && !selection[k] || permission != null && !permission[k] ||
                            islands != null && islands[k] == 0) continue;
                        float dx = x+.5f-origin.x;
                        var d = new Vector2(dx,dy);
                        float s = Cross(d,v)/area, t = Cross(u,d)/area;
                        if (s < -.00001f || t < -.00001f || s+t > 1.00001f)
                        {
                            if (patch.Offset >= 0) visibility[offset+x] = Rejected;
                            continue;
                        }
                        Vector2 sample, ray=default;
                        float depth=0;
                        if (surface!=null)
                        {
                            if (depthWeights!=null)
                            {
                                float q=(1-s-t)*depthWeights[i];
                                s*=depthWeights[i+1]; t*=depthWeights[i+2];
                                float inv=1f/(q+s+t); s*=inv; t*=inv;
                            }
                            sample=surface[i]+(surface[i+1]-surface[i])*s+(surface[i+2]-surface[i])*t;
                        }
                        else
                        {
                            // 平面投影沿用原版运算顺序，避免深度与半像素采样漂移。
                            var q = a + ab*s + ac*t;
                            if (q.z < Near || q.z > Far) continue;
                            ray = Screen(q); depth=q.z;
                            sample = Map(ray);
                        }
                        if (sample.x < 0 || sample.y < 0 || sample.x >= w || sample.y >= h) continue;
                        Color32 pixel=default;
                        if (brush==null)
                        {
                            pixel=LgcStudioDocument.Sample(art.Image,w,h,sample.x-.5f,sample.y-.5f);
                            pixel.a=(byte)((pixel.a*art.Alpha+50)/100);
                            if (pixel.a==0) continue;
                        }
                        else
                        {
                            pixel.a=brush.Coverage(ray);
                            if (pixel.a<=brush.Strength[k]) continue;
                        }
                        if (surface==null && state != Visible)
                        {
                            bool hidden = Nearest(ray, out _, out _, out _, depth - 3e-6f*Mathf.Max(depth,1f));
                            if (patch.Offset >= 0) visibility[offset+x] = hidden ? Rejected : Visible;
                            if (hidden) continue;
                        }
                        if (brush!=null)
                        {
                            brush.Strength[k]=pixel.a;
                            brush.Changes[band].Add(k);
                        }
                        else
                        {
                            var ink = art.Ink; ink.a = pixel.a;
                            output[k] = art.Tint == 0 ? pixel : Color32.Lerp(pixel, ink, art.Tint*.01f);
                        }
                        left = Math.Min(left,x); right = Math.Max(right,x);
                        top = Math.Max(top,y); bottom = Math.Min(bottom,y);
                    }
                }
            }
            bounds[band] = right < left ? default : new RectInt(left,bottom,right-left+1,top-bottom+1);
        }
        if (work >= 32768) Parallel.For(0, bands.Length, RasterBand);
        else for (int i = 0; i < bands.Length; ++i) RasterBand(i);
        RectInt result = default;
        foreach (var rect in bounds)
        {
            if (rect.width == 0) continue;
            if (result.width == 0) result = rect;
            else result.SetMinMax(Vector2Int.Min(result.min,rect.min),Vector2Int.Max(result.max,rect.max));
        }
        return result;
    }
}
#endif
