#if UNITY_EDITOR
using UnityEngine;
using System;
using System.Collections.Generic;

// 按像素连通区域标记孤岛。扩展和内收都按到边界的八邻域距离计算。
internal sealed class LgcStudioMask
{
    private readonly int w, h;
    private int boundaryIslands;
    private (int source, int dest)[] padding;
    public bool HasPaddingMap => padding != null;
    private readonly Vector2[] points;
    public readonly int[] Id, FaceIsland;
    public LgcStudioMask(LgcStudioTarget target, int width, int height)
    {
        w = width;
        h = height;
        Id = new int[w * h];
        points = new Vector2[target.UV.Length];
        for (int i = 0; i < points.Length; ++i)
            points[i] = new Vector2(target.UV[i].x * w, target.UV[i].y * h);
        FaceIsland = new int[target.Active.Length / 3];
    }

    // 选岛使用未加工的完整 UV。绘画时先分开选中面和普通面，只移动选中一组的边界。
    // -1 待标记，-2 未选中（保留原范围）。隐藏、锁定及隔离排除的面不能作为扩展来源或落点。
    public void Build(int[] tris, int expand, HashSet<int> selected = null, bool[] allowed = null, bool mapPadding = false)
    {
        padding = null;
        Array.Clear(Id, 0, Id.Length);
        bool partial = expand != 0 && selected?.Count > 0;
        for (int i = 0; i < tris.Length; i += 3)
        {
            int face = i / 3;
            int seed = partial && !selected.Contains(face) ? -2 : -1;
            FaceIsland[face] = Raster(points[tris[i]], points[tris[i + 1]], points[tris[i + 2]], seed: seed);
        }
        if (allowed != null)
            for (int i = 0; i < Id.Length; i++) if (!allowed[i]) Id[i] = 0;

        var queue = new int[Id.Length];
        boundaryIslands = Label(queue, -1, 0);
        if (expand != 0 && boundaryIslands > 0) Expand(queue, expand, allowed, mapPadding);
        else if (mapPadding) padding = Array.Empty<(int, int)>();
        if (partial) Label(queue, -2, boundaryIslands);
        for (int i = 0; i < FaceIsland.Length; ++i)
            FaceIsland[i] = FaceIsland[i] < 0 ? 0 : Id[FaceIsland[i]];
    }

    private int Label(int[] queue, int seed, int island)
    {
        for (int i = 0; i < Id.Length; ++i)
        {
            if (Id[i] != seed) continue;
            int end = 0;
            ++island;
            void Push(int p)
            {
                if (Id[p] != seed) return;
                Id[p] = island;
                queue[end++] = p;
            }
            Push(i);
            for (int j = 0; j < end; ++j)
            {
                int p = queue[j], x = p % w;
                if (x > 0) Push(p - 1);
                if (x < w - 1) Push(p + 1);
                if (p >= w) Push(p - w);
                if (p < Id.Length - w) Push(p + w);
            }
        }
        return island;
    }

    private void Expand(int[] queue, int expand, bool[] allowed, bool mapPadding)
    {
        // 仅将边界加入队列，每个像素最多入队一次。内收时 -1 标记已访问。
        bool grow = expand > 0;
        int tail = 0;
        for (int p = 0; p < Id.Length; ++p)
        {
            if (Id[p] <= 0) continue;
            int x = p % w;
            if (x == 0 || x == w - 1 || p < w || p >= Id.Length - w ||
                Id[p - 1] <= 0 || Id[p + 1] <= 0 || Id[p - w] <= 0 || Id[p + w] <= 0 ||
                Id[p - w - 1] <= 0 || Id[p - w + 1] <= 0 || Id[p + w - 1] <= 0 || Id[p + w + 1] <= 0)
                queue[tail++] = p;
        }
        if (!grow) for (int j = 0; j < tail; j++) Id[queue[j]] = -1;
        int firstPadding = tail;
        int cursor = 0, steps = grow ? expand : -expand - 1;
        for (int step = 0; step < steps && cursor < tail; ++step)
        {
            int end = tail;
            while (cursor < end)
            {
                int p = queue[cursor++], x = p % w, y = p / w;
                for (int yy = Mathf.Max(0, y - 1); yy <= y + 1 && yy < h; ++yy)
                    for (int xx = Mathf.Max(0, x - 1); xx <= x + 1 && xx < w; ++xx)
                    {
                        int q = yy * w + xx;
                        if (grow ? Id[q] != 0 || allowed != null && !allowed[q] : Id[q] <= 0) continue;
                        Id[q] = grow ? Id[p] : -1;
                        queue[tail++] = q;
                    }
            }
        }
        if (!grow) for (int j = 0; j < tail; j++) Id[queue[j]] = 0;
        else if (mapPadding) MapPadding(queue, firstPadding, tail);
    }

    // 复用扩展队列，只有新长出的空白像素才是补色目标。每个目标指回同一岛的原始边缘，
    // 不按图案 Alpha 膨胀，否则会加粗线稿、填掉透明孔洞，或串到相邻岛。
    private void MapPadding(int[] queue, int first, int end)
    {
        padding = new (int, int)[end - first];
        if (padding.Length == 0) return;
        for (int i = 0; i < padding.Length; i++) padding[i].dest = queue[first + i];
        // 原始像素为 0，待处理为 -1，已找到的来源为其下标 + 1。按由内到外的顺序传播。
        Array.Clear(queue, 0, queue.Length);
        foreach (var link in padding) queue[link.dest] = -1;
        for (int i = 0; i < padding.Length; i++)
        {
            int dest = padding[i].dest, x = dest % w, y = dest / w;
            int best = -1, nearest = int.MaxValue;
            for (int yy = Math.Max(0, y - 1); yy <= y + 1 && yy < h; yy++)
                for (int xx = Math.Max(0, x - 1); xx <= x + 1 && xx < w; xx++)
                {
                    int n = yy * w + xx;
                    if (Id[n] != Id[dest] || queue[n] < 0) continue;
                    int source = queue[n] == 0 ? n : queue[n] - 1;
                    int dx = source % w - x, dy = source / w - y;
                    int distance = dx * dx + dy * dy;
                    if (distance < nearest) { best = source; nearest = distance; }
                }
            // 扩展入队时必有一个先到达的同岛邻居。
            padding[i].source = best;
            queue[dest] = best + 1;
        }
    }

    // 笔迹补边传播覆盖率，不拷贝边缘的旧颜色。擦除、锁 Alpha 和半透明笔触使用同一混合规则。
    public RectInt PadStroke(byte[] strength,RectInt area,bool[] selection,Action<int> apply)
    {
        if (padding==null || area.width==0) return area;
        int l=area.xMin,b=area.yMin,r=area.xMax,t=area.yMax;
        foreach (var (source,dest) in padding)
        {
            if (strength[source]<=strength[dest] || selection!=null && !selection[dest]) continue;
            strength[dest]=strength[source]; apply(dest);
            int x=dest%w,y=dest/w;
            l=Math.Min(l,x); r=Math.Max(r,x+1); b=Math.Min(b,y); t=Math.Max(t,y+1);
        }
        return new RectInt(l,b,r-l,t-b);
    }

    public RectInt PadProjection(Color32[] pixels, RectInt area, bool[] selection)
    {
        if (padding == null || area.width == 0) return area;
        int left = area.xMin, right = area.xMax, bottom = area.yMin, top = area.yMax;
        foreach (var (source, dest) in padding)
        {
            if (pixels[source].a == 0 || selection != null && (!selection[source] || !selection[dest])) continue;
            pixels[dest] = pixels[source];
            int x = dest % w, y = dest / w;
            left = Math.Min(left, x); right = Math.Max(right, x + 1);
            bottom = Math.Min(bottom, y); top = Math.Max(top, y + 1);
        }
        return new RectInt(left, bottom, right - left, top - bottom);
    }

    // 在贴图坐标中合并水平和垂直连续边。视图缩放和平移只改变绘制矩阵。
    public Vector3[] Boundary()
    {
        if (boundaryIslands == 0) return Array.Empty<Vector3>();
        // 未选的面仍可保留原有绘画范围，但不能画上已扩展的提示线。
        bool Expanded(int p) => Id[p] > 0 && Id[p] <= boundaryIslands;
        var lines = new List<Vector3>();
        var starts = new int[w + 1];
        Array.Fill(starts, -1);
        Vector3 Point(int x, int y) => new Vector3((float)x / w, 1f - (float)y / h);
        for (int y = 0; y <= h; y++)
        {
            int start = -1;
            bool left = false;
            for (int x = 0, p = y * w; x <= w; x++, p++)
            {
                bool here = x < w && y < h && Expanded(p);
                bool below = x < w && y > 0 && Expanded(p - w);
                if (here != below)
                {
                    if (start < 0) start = x;
                }
                else if (start >= 0)
                {
                    lines.Add(Point(start, y)); lines.Add(Point(x, y));
                    start = -1;
                }
                if (here != left)
                {
                    if (starts[x] < 0) starts[x] = y;
                }
                else if (starts[x] >= 0)
                {
                    lines.Add(Point(x, starts[x])); lines.Add(Point(x, y));
                    starts[x] = -1;
                }
                left = here;
            }
        }
        return lines.ToArray();
    }

    public bool[] Permissions(LgcStudioTarget target, System.Func<int, bool> canEdit, bool selectedOnly)
    {
        var tris = target.Active;
        var allowed = new bool[w * h];
        if (!selectedOnly) System.Array.Fill(allowed, true);
        // UV 重叠时保护优先。先写可编辑面，再覆盖受保护面。
        for (int pass = selectedOnly ? 0 : 1; pass <= 1; ++pass)
            for (int i = 0; i < tris.Length; i += 3)
            {
                bool edit = canEdit(i / 3);
                if (edit != (pass == 0)) continue;
                Raster(points[tris[i]], points[tris[i + 1]], points[tris[i + 2]], allowed, edit);
            }
        return allowed;
    }

    private int Raster(Vector2 a, Vector2 b, Vector2 c, bool[] allowed = null, bool edit = false, int seed = -1)
    {
        var min = Vector2.Min(a, Vector2.Min(b, c));
        var max = Vector2.Max(a, Vector2.Max(b, c));
        int left = Mathf.Max(0, Mathf.FloorToInt(min.x)), right = Mathf.Min(w, Mathf.CeilToInt(max.x));
        int bottom = Mathf.Max(0, Mathf.FloorToInt(min.y)), top = Mathf.Min(h, Mathf.CeilToInt(max.y));
        var u = b - a;
        var v = c - a;
        float area = u.x * v.y - u.y * v.x;
        if (Mathf.Abs(area) < 1e-7f) return -1;
        int sample = -1;
        for (int y = bottom; y < top; ++y)
            for (int x = left; x < right; ++x)
            {
                float dx = x + .5f - a.x, dy = y + .5f - a.y;
                float s = (dx * v.y - dy * v.x) / area;
                float t = (u.x * dy - u.y * dx) / area;
                if (s < -.00001f || t < -.00001f || s + t > 1.00001f) continue;
                sample = y * w + x;
                if (allowed == null) Id[sample] = Math.Min(Id[sample], seed);
                else allowed[sample] = edit;
            }
        return sample;
    }
}
#endif
