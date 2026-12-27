#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using Pose = LgcStudioDocument.ProjectionPose;

// 局部离散展开。坐标按面角保存，不能用 UV 或顶点号当连续性判据：
// UV 缝两侧需要同一组展开坐标，而环绕一周后同一顶点可以有两个展开位置。
internal sealed partial class LgcStudioSurfaceChart
{
    private readonly Vector3[] points;
    private readonly int[] faces;
    private readonly int[] twin;
    private readonly Vector3[] normals;
    private readonly Vector3[] centers;
    // 每个预览网格单独持有工作区。拖动图案时拓扑不变，不按帧分配整套面角数组。
    private readonly Vector2[] coordinates;
    private readonly Vector3[] sheet, sums, rest;
    private readonly float[] lengths, areas;
    public readonly float[] Depth;
    private readonly int[] queue;
    private readonly bool[] visited;
    private readonly float[] distance;
    private readonly int[] group, weight;
    private static int Next(int i) => i % 3 == 2 ? i-2 : i+1;
    private Vector3 At(int i) => points[faces[i]];
    private static float Cross(Vector2 a, Vector2 b) => a.x*b.y-a.y*b.x;

    public LgcStudioSurfaceChart(Vector3[] vertices, int[] triangles)
    {
        points = vertices; faces = triangles;
        twin = new int[faces.Length];
        Array.Fill(twin,-1);
        normals = new Vector3[faces.Length/3];
        areas = new float[normals.Length];
        centers = new Vector3[normals.Length];
        coordinates = new Vector2[faces.Length];
        sheet = new Vector3[faces.Length]; sums = new Vector3[faces.Length]; rest = new Vector3[faces.Length];
        Depth = new float[faces.Length]; lengths = new float[faces.Length]; queue = new int[normals.Length];
        group = new int[faces.Length]; weight = new int[faces.Length];
        visited = new bool[normals.Length]; distance = new float[normals.Length];
        // 先配原始索引的半边；只对剩余边界尝试跨缝。多重匹配、点接触、反折面不桥接。
        var edges = new Dictionary<(int,int),int>(faces.Length);
        void Register(int i, int a, int b)
        {
            if (a == b) return;
            var key = a < b ? (a,b) : (b,a);
            if (!edges.TryGetValue(key,out int j)) { edges.Add(key,i); return; }
            if (j < 0) return;
            if (twin[j] >= 0) { twin[twin[j]] = -1; twin[j] = -1; edges[key] = -1; return; }
            if (Vector3.Dot(normals[i/3],normals[j/3]) < -.95f ||
                (At(i)-At(Next(j))).sqrMagnitude > 4e-12f || (At(Next(i))-At(j)).sqrMagnitude > 4e-12f)
            { edges[key] = -1; return; }
            twin[i] = j; twin[j] = i;
        }
        for (int i=0; i<faces.Length; i+=3)
        {
            var a=At(i); var b=At(i+1); var c=At(i+2);
            var n = Vector3.Cross(b-a,c-a);
            float len = n.magnitude;
            if (!(len > 1e-14f)) continue;
            normals[i/3] = n/len;
            areas[i/3] = len;
            centers[i/3] = (a+b+c)/3;
            for (int j=i; j<i+3; ++j)
            {
                lengths[j]=Vector3.Distance(At(j),At(Next(j)));
                Register(j,faces[j],faces[Next(j)]);
            }
        }
        // 只桥接方向相反、双方都唯一匹配的开边。用中点的邻格找候选，
        // 再分别核对端点，避免舍入网格恰好把一条细缝分到两个格子。
        const float epsilon = .00002f;
        var bins = new Dictionary<Vector3Int,List<int>>();
        var match = new int[faces.Length];
        Array.Fill(match,-1);
        for (int i=0; i<faces.Length; ++i)
        {
            if (twin[i]>=0 || lengths[i]<=0) continue;
            int end=Next(i);
            var key=faces[i]<faces[end] ? (faces[i],faces[end]) : (faces[end],faces[i]);
            if (!edges.TryGetValue(key,out int sole) || sole!=i) continue;
            var a=At(i); var b=At(end);
            var cell=Vector3Int.FloorToInt((a+b)*(.5f/epsilon));
            for (int x=-1;x<=1;x++) for (int y=-1;y<=1;y++) for (int z=-1;z<=1;z++)
            {
                if (!bins.TryGetValue(cell+new Vector3Int(x,y,z),out var candidates)) continue;
                foreach (int j in candidates)
                {
                    if (i/3==j/3) continue;
                    float tolerance=Mathf.Min(epsilon,.005f*Mathf.Min(lengths[i],lengths[j]));
                    float t=tolerance*tolerance;
                    if ((a-At(Next(j))).sqrMagnitude>t || (b-At(j)).sqrMagnitude>t) continue;
                    if (Vector3.Dot(normals[i/3],normals[j/3]) < -.95f) continue;
                    match[i]=match[i]==-1 ? j : -2;
                    match[j]=match[j]==-1 ? i : -2;
                }
            }
            if (!bins.TryGetValue(cell,out var list)) bins.Add(cell,list=new List<int>(1));
            list.Add(i);
        }
        for (int i=0;i<match.Length;i++) if (match[i]>=0 && match[match[i]]==i) twin[i]=match[i];
    }

    // 逆向贴膜：在模型自身的三角细分上把铰链角逐步展开，而不是往前投射一排平行射线。
    // 0% 保持相机空间原形，100% 完全铺平。面角可跨 UV 缝，也允许背面闭环有切口。
    // 返回数组与 Depth 仅借用到下一次展开前；镜像预览先复制主侧数据。
    public Vector2[] Unfold(Pose pose, int root, out bool[] reached, int width, int height, float degrees)
    {
        reached=visited;
        Array.Clear(visited,0,visited.Length);
        if ((uint)root>=normals.Length || normals[root].sqrMagnitude==0) return coordinates;
        float strength=pose.Conform*.01f;
        // 逐步开放背面，同时让铰链先趋向原长。否则半展开时侧面严重缩短，
        // 中等强度反而会比完全贴合绕得更远，甚至在另一端重复出现。
        float fit=1-Mathf.Pow(1-strength,4);
        float backLimit=-Mathf.Sin(strength*strength*Mathf.PI*.5f);
        Vector3 toEye=pose.OrthoSize>0 ? pose.Rotation*Vector3.back : (pose.Eye-pose.Anchor).normalized;
        var inv=Quaternion.Inverse(pose.Rotation);
        var anchor=inv*(pose.Anchor-pose.Eye);
        var turn=Quaternion.Slerp(Quaternion.identity,Quaternion.FromToRotation(inv*normals[root],Vector3.back),fit)*inv;
        for (int i=3*root;i<3*root+3;++i) sheet[i]=turn*(At(i)-pose.Anchor);
        var pending=new SortedSet<(float cost,int face)>();
        Array.Fill(distance,float.PositiveInfinity);
        distance[root]=0;
        pending.Add((0,root));
        // 这张平面以贴图为坐标，尺寸和旋转与真正采样的图案完全相同。
        var halfSize=new Vector2(width*(pose.WidthPercent*.01f),height)*(.5f/Mathf.Max(width,height));
        float radius=pose.Span*halfSize.magnitude;
        // 倾斜的面在屏幕上会缩短，部分贴合时留出足够的候选边，最终按图案矩形精裁。
        float reach=radius*(1.12f+1.5f*(1-fit));
        float cosLimit=Mathf.Cos(pose.WrapAngle*Mathf.Deg2Rad);
        while (pending.Count>0)
        {
            var step=pending.Min; pending.Remove(step);
            int face=step.face, first=face*3;
            visited[face]=true;
            var normal=Vector3.Cross(sheet[first+1]-sheet[first],sheet[first+2]-sheet[first]);
            float area=normal.magnitude;
            if (area<=1e-14f) continue;
            normal/=area;
            for (int i=first;i<first+3;++i)
            {
                int j=twin[i];
                if (j<0 || visited[j/3]) continue;
                int other=j/3, k=Next(i);
                if (Vector3.Dot(normals[root],normals[other])<cosLimit-1e-6f ||
                    Vector3.Dot(toEye,normals[other])<backLimit-1e-6f) continue;
                var a=sheet[i]; var axis=sheet[k]-a;
                float length=axis.magnitude;
                if (length<=1e-9f) continue;
                axis/=length;
                float near=(a-axis*Mathf.Clamp(Vector3.Dot(a,axis),-length,0)).magnitude;
                if (near>reach) continue;
                var start=At(i)-pose.Anchor;
                var tangent=(At(k)-At(i))/lengths[i];
                if ((start-tangent*Mathf.Clamp(Vector3.Dot(start,tangent),-lengths[i],0)).sqrMagnitude>reach*reach) continue;
                // 路径必须用原始模型空间计算。在已展开的平面上量距离，会让绕过
                // 肩、腋窝等区域后折回中心的长路径错误地抢占贴片。
                float cost=step.cost+Vector3.Distance(centers[face],centers[other]);
                if (cost>=distance[other]) continue;
                if (!float.IsInfinity(distance[other])) pending.Remove((distance[other],other));
                distance[other]=cost;
                pending.Add((cost,other));
                int end=Next(j), third=Next(end);
                var edge=(At(j)-At(end))/lengths[j];
                var side=At(third)-At(end);
                var outward=Vector3.Cross(axis,normal);
                if (fit<1)
                {
                    float sine=Vector3.Dot(Vector3.Cross(normals[face],normals[other]),edge);
                    float bend=(1-fit)*Mathf.Atan2(sine,Vector3.Dot(normals[face],normals[other]));
                    outward=outward*Mathf.Cos(bend)-normal*Mathf.Sin(bend);
                }
                sheet[j]=sheet[k]; sheet[end]=a;
                sheet[third]=a+axis*Vector3.Dot(side,edge)+outward*Vector3.Cross(edge,side).magnitude;
            }
        }
        Relax(root,fit);
        // 相机透视除法推迟到像素。剔除翻折面后从锚点重新连通，防止穿过背面又印到远处。
        bool perspective=pose.OrthoSize<=0 && fit<1;
        for (int f=0;f<visited.Length;f++) if (visited[f])
        {
            int start=f*3;
            for (int i=start;i<start+3;i++)
            {
                var d=sheet[i];
                float z=perspective ? d.z/Mathf.Max(.0001f,anchor.z) : 0;
                Depth[i]=1+z;
                if (Depth[i]<=.0001f) { visited[f]=false; break; }
                coordinates[i]=((Vector2)d-(Vector2)anchor*z)/Depth[i];
            }
            if (visited[f] && Cross(coordinates[start+1]-coordinates[start],coordinates[start+2]-coordinates[start])>=0)
                visited[f]=false;
        }
        FitStickerPlane(root,pose.Span,halfSize,degrees);
        return coordinates;
    }

    // 先将同一扇区的面角缝合，再将它们当成一张有原长约束的弹性薄片。
    // 固定锚点面，邻边共同分摊双曲率误差；差距很大的两支保留切口，避免把背面反向拉回中心。
    private void Relax(int root,float fit)
    {
        for (int i=0;i<group.Length;i++) group[i]=i;
        int Find(int i)
        {
            while (group[i]!=i) { group[i]=group[group[i]]; i=group[i]; }
            return i;
        }
        for (int i=0;i<twin.Length;i++)
        {
            int j=twin[i];
            if (j<=i || !visited[i/3] || !visited[j/3]) continue;
            int k=Next(i), l=Next(j);
            float limit=lengths[i]*.85f+.25f*Mathf.Min(distance[i/3],distance[j/3]);
            if ((sheet[i]-sheet[l]).sqrMagnitude>limit*limit || (sheet[k]-sheet[j]).sqrMagnitude>limit*limit) continue;
            group[Find(i)]=Find(l); group[Find(j)]=Find(k);
        }
        Array.Clear(sums,0,sums.Length); Array.Clear(weight,0,weight.Length);
        for (int i=0;i<faces.Length;i++) if (visited[i/3])
        {
            int g=group[i]=Find(i); sums[g]+=sheet[i]; weight[g]++;
        }
        for (int i=0;i<weight.Length;i++) if (weight[i]>0) rest[i]=sums[i]/weight[i];
        for (int i=3*root;i<3*root+3;i++) { rest[group[i]]=sheet[i]; weight[group[i]]=0; }
        for (int pass=0;pass<6;pass++)
        {
            Array.Clear(sums,0,sums.Length);
            float worst=0;
            for (int i=0;i<faces.Length;i++) if (visited[i/3])
            {
                int a=group[i], b=group[Next(i)];
                var d=rest[b]-rest[a];
                float len=d.magnitude;
                if (len<1e-9f) continue;
                var correction=d*((len-lengths[i])/len);
                sums[a]+=correction; sums[b]-=correction;
                worst=Mathf.Max(worst,correction.sqrMagnitude);
            }
            if (worst<1e-14f) break;
            for (int i=0;i<weight.Length;i++) if (weight[i]>0) rest[i]+=sums[i]*(.32f*fit/weight[i]);
        }
        if (fit>.5f) Untangle(Mathf.Lerp(0,.36f,2*fit-1));
        for (int i=0;i<faces.Length;i++) if (visited[i/3]) sheet[i]=rest[group[i]];
    }
}
#endif
