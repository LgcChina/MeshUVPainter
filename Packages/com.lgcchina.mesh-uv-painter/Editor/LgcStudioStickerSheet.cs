#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

internal sealed partial class LgcStudioSurfaceChart
{
    // 用模型边自适应细分一张虚拟矩形贴纸。每个平面三角片对应唯一的模型面；
    // 沿共享边贴合，而不是对每个位置独立找最近表面。格子只加速相交检测，
    // 不把图案栅格化，预览、确认和高清导出的边界不依赖贴图分辨率。
    private const int GridSize=24;
    private readonly List<int>[] bins2D=new List<int>[GridSize*GridSize];
    private Vector2[] plane;
    private int[] tested, firstCorner, nextCorner, pendingFaces;
    private Vector2 extent;

    // 细长三角片在两侧张力不同时容易被压反。先在纸面内恢复有向面积，
    // 锚点面固定，邻面共用顶点；仍然折叠的部分由后续唯一性检查舍弃。
    private void Untangle(float minimum)
    {
        // 稀疏迭代：某个顶点被推开时，只重新检查共享该顶点的三角面。
        // 复用工作区，不因增加迭代次数反复扫描整个人物网格。
        tested ??=new int[visited.Length];
        Array.Clear(tested,0,tested.Length);
        firstCorner ??=new int[faces.Length];
        nextCorner ??=new int[faces.Length];
        Array.Fill(firstCorner,-1);
        int count=0;
        for (int f=0;f<visited.Length;f++) if (visited[f])
        {
            tested[f]=1;
            queue[count++]=f;
            for (int i=3*f;i<3*f+3;i++)
            {
                int g=group[i];
                nextCorner[i]=firstCorner[g]; firstCorner[g]=i;
            }
        }
        void Wake(int g)
        {
            if (weight[g]==0) return;
            for (int i=firstCorner[g];i>=0;i=nextCorner[i])
            {
                int f=i/3;
                if (tested[f]!=0) continue;
                tested[f]=1; pendingFaces[count++]=f;
            }
        }
        pendingFaces ??=new int[visited.Length];
        int budget=Math.Max(count*2,64000);
        for (int pass=0;pass<64 && count>0 && budget>0;pass++)
        {
            int end=count;
            budget-=end;
            count=0;
            for (int n=0;n<end;n++)
            {
                int f=queue[n], i=3*f;
                tested[f]=0;
                int a=group[i], b=group[i+1], c=group[i+2];
                Vector2 ab=rest[b]-rest[a], ac=rest[c]-rest[a];
                float error=minimum*areas[f]+Cross(ab,ac);
                if (error<=areas[f]*.001f) continue;
                Vector2 da=weight[a]>0 ? ac-ab : default;
                Vector2 db=weight[b]>0 ? -ac : default;
                Vector2 dc=weight[c]>0 ? ab : default;
                float g=da.sqrMagnitude+db.sqrMagnitude+dc.sqrMagnitude;
                if (g<1e-18f) continue;
                float step=error/g;
                rest[a]+=new Vector3(da.y,-da.x,0)*step;
                rest[b]+=new Vector3(db.y,-db.x,0)*step;
                rest[c]+=new Vector3(dc.y,-dc.x,0)*step;
                Wake(a); Wake(b); Wake(c);
            }
            Array.Copy(pendingFaces,queue,count);
        }
    }

    private void FitStickerPlane(int root,float span,Vector2 halfSize,float degrees)
    {
        if (!visited[root] || !(span>0)) { Array.Clear(visited,0,visited.Length); return; }
        plane ??=new Vector2[faces.Length];
        tested ??=new int[visited.Length];
        Array.Clear(tested,0,tested.Length);
        foreach (var bin in bins2D) bin?.Clear();
        extent=halfSize;
        float r=degrees*Mathf.Deg2Rad, c=Mathf.Cos(r)/span, s=Mathf.Sin(r)/span;
        for (int f=0;f<visited.Length;f++) if (visited[f])
        {
            for (int i=f*3;i<f*3+3;i++)
            {
                var p=coordinates[i];
                plane[i]=new Vector2(c*p.x-s*p.y,s*p.x+c*p.y);
            }
        }
        // 只通过贴纸矩形内部的边向外铺。若只检查整张模型的连通性，
        // 图案会绕出纸边再从肩膀、腰侧等部位折回，生成不相连的副本。
        int count=1;
        queue[0]=root;
        visited[root]=false;
        for (int n=0;n<count;n++)
        {
            int f=queue[n];
            if (!PlaceTriangle(f)) { queue[n]=-1; continue; }
            for (int i=3*f;i<3*f+3;i++)
            {
                int j=twin[i];
                if (j<0 || !visited[j/3] || group[i]!=group[Next(j)] || group[Next(i)]!=group[j]) continue;
                if (!InsideEdge(plane[i],plane[Next(i)])) continue;
                visited[j/3]=false;
                queue[count++]=j/3;
            }
        }
        Array.Clear(visited,0,visited.Length);
        for (int n=0;n<count;n++) if (queue[n]>=0) visited[queue[n]]=true;
    }

    // 裁出矩形内的线段，只有点接触时不跨边。
    private bool InsideEdge(Vector2 a,Vector2 b)
    {
        float lo=0,hi=1;
        bool Clip(float x,float dx,float half)
        {
            if (dx==0) return Mathf.Abs(x)<half;
            float u=(-half-x)/dx, v=(half-x)/dx;
            lo=Mathf.Max(lo,Mathf.Min(u,v)); hi=Mathf.Min(hi,Mathf.Max(u,v));
            return hi>lo;
        }
        return Clip(a.x,b.x-a.x,extent.x) && Clip(a.y,b.y-a.y,extent.y);
    }

    private static int Bin(float x,float half) => Mathf.Clamp((int)((.5f+.5f*x/half)*GridSize),0,GridSize-1);

    private bool PlaceTriangle(int f)
    {
        int index=3*f;
        var a=plane[index]; var b=plane[index+1]; var c=plane[index+2];
        var min=Vector2.Min(a,Vector2.Min(b,c)); var max=Vector2.Max(a,Vector2.Max(b,c));
        int x0=Bin(min.x,extent.x), x1=Bin(max.x,extent.x), y0=Bin(min.y,extent.y), y1=Bin(max.y,extent.y);
        for (int y=y0;y<=y1;y++) for (int x=x0;x<=x1;x++)
        {
            var bin=bins2D[y*GridSize+x];
            if (bin==null) continue;
            foreach (int g in bin)
            {
                if (tested[g]==f+1) continue;
                tested[g]=f+1;
                // 顺时针。沿任一边能分离就仅相邻或不相交；否则贴纸该处已被占用。
                if (!Separated(index,g*3) && !Separated(g*3,index)) return false;
            }
        }
        for (int y=y0;y<=y1;y++) for (int x=x0;x<=x1;x++)
            (bins2D[y*GridSize+x]??=new List<int>()).Add(f);
        return true;
    }

    private bool Separated(int first,int other)
    {
        for (int i=first;i<first+3;i++)
        {
            var origin=plane[i]; var axis=plane[Next(i)]-origin;
            if (Cross(axis,plane[other]-origin)>=0 && Cross(axis,plane[other+1]-origin)>=0 &&
                Cross(axis,plane[other+2]-origin)>=0) return true;
        }
        return false;
    }
}
#endif
