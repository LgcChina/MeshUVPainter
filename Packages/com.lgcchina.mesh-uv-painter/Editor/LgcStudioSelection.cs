#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

internal sealed partial class LgcStudioCanvas
{
    private bool[] selection;
    private readonly List<Vector2> edges = new List<Vector2>();
    private bool selecting, pickingUV, shapeShift;
    private string selectionMode;
    private bool lasso, ellipse, polygon;
    private readonly List<Vector2> outlinePath = new List<Vector2>();
    private Color32[] clipboard;
    private int clipboardW, clipboardH;

    public bool[] ResampleSelection(int width, int height)
    {
        if (selection == null) return null;
        var next = new bool[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                next[y * width + x] = selection[(int)((y + .5f) * doc.Height / height) * doc.Width +
                    (int)((x + .5f) * doc.Width / width)];
        return next;
    }

    public void RestoreSelection(bool[] saved)
    {
        selection = saved;
        if (selection != null) Outline();
    }

    private void ConfigureSelection()
    {
        var page = options.Q("选区-options");
        foreach (var group in new[] { "selection-shape", "selection-mode" })
            foreach (var button in page.Q(group).Query<Button>().ToList()) button.clicked += CancelPolygon;
        page.Q<Button>("取消选择").clicked += () => { FinishOperation(); ClearSelection(); };
        foreach (var id in new[] { "复制选区", "粘贴选区", "复制选区为图层", "提取选区为图层" })
            page.Q<Button>(id).clicked += () => SelectionCommand(id);
        page.Q<Button>("全选").clicked += () => SelectAll(false);
        page.Q<Button>("反选").clicked += () => SelectAll(true);
    }

    public void SelectionCommand(string id)
    {
        if (doc == null) { Writable(); return; }
        FinishOperation();
        bool paste = id == "粘贴选区", extract = id == "提取选区为图层";
        if (!paste && selection == null) { bar.ShowFeedback("请先框选绘画范围"); return; }
        if (paste && clipboard == null) { bar.ShowFeedback("请先复制选区"); return; }
        if (!paste && doc.Current.Hidden) { Writable(); return; }
        if (extract && !PixelWritable()) return;
        int w = doc.Width, h = doc.Height;
        var data = new Color32[w*h];
        bool[] cut = extract ? new bool[data.Length] : null;
        if (paste)
        {
            int cw = Mathf.Min(w, clipboardW), ch = Mathf.Min(h, clipboardH);
            for (int y = 0; y < ch; y++)
                System.Array.Copy(clipboard, (y + (clipboardH - ch) / 2) * clipboardW + (clipboardW-cw)/2,
                    data, (y + (h-ch)/2) * w + (w-cw)/2, cw);
        }
        else
        {
            var input = doc.LayerImage(doc.Current);
            if (input != null) for (int i = 0; i < input.Length; ++i)
            {
                if (!selection[i] || extract && !CanPaintUV(i)) continue;
                data[i] = input[i];
                if (extract) cut[i] = true;
            }
        }
        if (!System.Array.Exists(data, px => px.a > 0)) { bar.ShowFeedback("选区内没有可复制的像素"); return; }
        if (id == "复制选区")
        {
            clipboard = data; clipboardW = w; clipboardH = h;
            bar.ShowFeedback("已复制选区"); return;
        }
        if (!doc.CanAdd) { bar.ShowFeedback("已达到当前尺寸的图层上限"); return; }
        ClearSelection();
        doc.InsertPixels(data, LgcStudioLocale.T(id), cut);
        bar.ShowFeedback("已创建图层");
    }

    private bool[] ExpandLinkedSelection(bool[] mask)
    {
        var link = doc.Current.Pair;
        if (link == null) return mask;
        var result = (bool[])mask.Clone();
        for (int i = 0; i < mask.Length; ++i)
        {
            if (!mask[i] || link.Tags[i] == 0 || !CanPaintUV(i)) continue;
            int other = link.Other(i, doc.Width, doc.Height);
            if (other >= 0 && link.Tags[other] == 3 - link.Tags[i] && CanPaintUV(other)) result[other] = true;
        }
        return result;
    }

    public void DeleteSelected()
    {
        if (capture != -1 || doc == null) return;
        if (!Writable()) return;
        if (selection != null)
        {
            if (!PixelWritable()) return;
            if (HasTransform) CancelTransform();
            var region = ExpandLinkedSelection(selection);
            if (doc.DeletePixels(region, editableUV))
            {
                InvalidateBox();
                SyncGradient();
            }
            else bar.ShowFeedback("选区内没有可删除的像素");
            return;
        }
        if (tool() == "UV操作" && picked.Count > 0)
        {
            if (!PixelWritable() || target == null || !target.Mesh) return;
            EnsureMask(Expansion);
            var region = mask.Permissions(target, face => picked.Contains(face), true);
            if (doc.DeletePixels(region, editableUV)) { InvalidateBox(); SyncGradient(); }
            else bar.ShowFeedback("选区内没有可删除的像素");
            return;
        }
        if (HasDraft) CancelTransform();
        doc.Delete();
    }

    public void ClearSelection()
    {
        ClearFillHover();
        CancelPolygon();
        selecting = false;
        selection = null;
        edges.Clear();
        InvalidateBox();
    }

    public void SelectAll(bool invert)
    {
        if (doc == null) return;
        FinishOperation();
        if (selection == null) selection = new bool[doc.Width * doc.Height];
        for (int i = 0; i < selection.Length; ++i) selection[i] = !invert || !selection[i];
        Outline();
    }

    private void CancelPolygon()
    {
        if (!polygon) return;
        polygon = false;
        outlinePath.Clear();
        Repaint();
    }

    public bool HandlePolygonKey(KeyCode key)
    {
        if (!polygon) return false;
        if (key == KeyCode.Escape) CancelPolygon();
        else if (key == KeyCode.Delete || key == KeyCode.Backspace)
        {
            if (outlinePath.Count <= 1) CancelPolygon();
            else outlinePath.RemoveAt(outlinePath.Count - 1);
        }
        else if (key == KeyCode.Return || key == KeyCode.KeypadEnter) ClosePolygon();
        else return false;
        Repaint();
        return true;
    }

    private void ClosePolygon()
    {
        if (outlinePath.Count < 3) return;
        polygon = false;
        CommitSelection();
    }

    private void StartSelection(PointerDownEvent evt)
    {
        if (polygon)
        {
            var point = ImagePoint(cursor);
            bool close = outlinePath.Count >= 3 && Vector2.Distance(point, origin) * Ratio <= 5;
            if (!close && Vector2.Distance(point, outlinePath[outlinePath.Count - 1]) * Ratio > 1)
                outlinePath.Add(point);
            if (close || evt.clickCount == 2) ClosePolygon();
            return;
        }
        selecting = true;
        pickingUV = tool() == "UV操作";
        origin = ImagePoint(cursor);
        lasso = !pickingUV && Choice("selection-shape", "套索");
        ellipse = !pickingUV && Choice("selection-shape", "圆形");
        outlinePath.Clear();
        if (lasso) outlinePath.Add(origin);
        shapeShift = evt.shiftKey;
        selectionMode = (pickingUV || lasso) && evt.shiftKey ? "添加" : evt.ctrlKey || evt.commandKey ? "减去" : pickingUV ? "新建" :
            Choice("selection-mode", "减去") ? "减去" :
            Choice("selection-mode", "添加") ? "添加" : "新建";
    }

    // 在像素网格上确定等边框，再与画布求交。预览和实际掩码共享同一条轮廓。
    private Rect SelectionBounds()
    {
        Vector2 to = ImagePoint(cursor);
        if (!shapeShift || lasso || pickingUV) return Rect.MinMaxRect(
            Mathf.Min(origin.x, to.x), Mathf.Min(origin.y, to.y), Mathf.Max(origin.x, to.x), Mathf.Max(origin.y, to.y));
        var delta = to - origin;
        int side = Mathf.CeilToInt(Mathf.Max(Mathf.Abs(delta.x), Mathf.Abs(delta.y)));
        Vector2 start = Vector2Int.RoundToInt(origin);
        if (delta.x < 0) start.x -= side;
        if (delta.y < 0) start.y -= side;
        return new Rect(start, new Vector2(side, side));
    }

    private RectInt Marquee()
    {
        var bounds = SelectionBounds();
        var min = Vector2Int.FloorToInt(Vector2.Max(Vector2.zero, bounds.min));
        var max = Vector2Int.CeilToInt(Vector2.Min(new Vector2(doc.Width, doc.Height), bounds.max));
        return new RectInt(min, Vector2Int.Max(Vector2Int.zero, max - min));
    }

    private void TraceLasso()
    {
        var next = ImagePoint(cursor);
        if ((next - outlinePath[outlinePath.Count - 1]).sqrMagnitude * Ratio * Ratio > 1) outlinePath.Add(next);
    }

    private void EndSelection()
    {
        selecting = false;
        if (pickingUV) { SelectUV(Marquee()); return; }
        if (lasso)
        {
            TraceLasso();
            if (outlinePath.Count < 3 && Vector2.Distance(origin, ImagePoint(cursor)) * Ratio < 4)
            {
                // 单击进入逐点模式，释放指针后仍可缩放、平移画布。
                outlinePath.RemoveRange(1, outlinePath.Count - 1);
                polygon = true;
                return;
            }
        }
        CommitSelection();
    }

    private void CommitSelection()
    {
        var rect = Marquee();
        if (lasso ? outlinePath.Count < 3 : (ImagePoint(cursor) - origin).sqrMagnitude * Ratio * Ratio < 4)
        {
            if (selectionMode == "新建") ClearSelection();
            return;
        }
        int w = doc.Width, h = doc.Height;
        if (selection == null || selectionMode == "新建") selection = new bool[w * h];
        bool value = selectionMode != "减去";
        var bounds = SelectionBounds();
        var delta = bounds.size * .5f;
        var center = bounds.center;
        var intersections = new List<float>();
        int n = outlinePath.Count;
        for (int y = lasso ? 0 : rect.y; y < (lasso ? h : rect.yMax); y++)
        {
            int row = (h - y - 1) * w;
            void Span(float l, float r)
            {
                int start = Mathf.Max(0, Mathf.CeilToInt(l - .5f)), end = Mathf.Min(w, Mathf.CeilToInt(r - .5f));
                for (int x = start; x < end; x++) selection[row + x] = value;
            }
            if (lasso)
            {
                intersections.Clear();
                for (int j = 0; j < n; j++)
                {
                    var a = outlinePath[j]; var b = outlinePath[(j+1)%n];
                    if ((a.y > y + .5f) == (b.y > y + .5f)) continue;
                    intersections.Add(a.x + (b.x-a.x) * (y + .5f-a.y) / (b.y-a.y));
                }
                intersections.Sort();
                for (int j = 1; j < intersections.Count; j += 2) Span(intersections[j-1], intersections[j]);
            }
            else if (ellipse)
            {
                if (Mathf.Abs(delta.y) < .001f) continue;
                float dy = (y + .5f - center.y) / delta.y;
                float dx = Mathf.Abs(delta.x) * Mathf.Sqrt(Mathf.Max(0,1-dy*dy));
                Span(center.x - dx, center.x + dx);
            }
            else Span(rect.x, rect.xMax);
        }
        Outline();
    }

    // 相邻边合并为线段，仅在选区改变后重建。
    private void Outline()
    {
        ClearFillHover();
        edges.Clear();
        int w = doc.Width, h = doc.Height;
        bool Marked(int x, int y) => x >= 0 && x < w && y >= 0 && y < h && selection[(h - y - 1) * w + x];
        void Scan(bool horizontal, int len, int count)
        {
            for (int j = 0; j <= count; ++j)
            {
                int start = -1;
                for (int i = 0; i <= len; ++i)
                {
                    bool edge = horizontal ? Marked(i, j) != Marked(i, j - 1) : Marked(j, i) != Marked(j - 1, i);
                    if (edge && start < 0) start = i;
                    else if (!edge && start >= 0)
                    {
                        edges.Add(horizontal ? new Vector2(start,j) : new Vector2(j,start));
                        edges.Add(horizontal ? new Vector2(i,j) : new Vector2(j,i));
                        start = -1;
                    }
                }
            }
        }
        Scan(true, w, h);
        Scan(false, h, w);
        if (edges.Count == 0) selection = null;
        InvalidateBox();
    }

    private void DrawSelection(Rect area)
    {
        if (HasDraft) return;
        float ratio = area.width / doc.Width;
        void Line(Vector2 a, Vector2 b)
        {
            var start = ScreenPoint(area.position + a * ratio);
            var end = ScreenPoint(area.position + b * ratio);
            Handles.color = Color.black;
            Handles.DrawAAPolyLine(3f, start, end);
            Handles.color = Color.white;
            Handles.DrawDottedLine(start, end, 4);
        }
        for (int i = 0; i < edges.Count; i += 2) Line(edges[i], edges[i + 1]);
        if (!selecting && !polygon) return;
        if (lasso)
        {
            for (int i = 1; i < outlinePath.Count; i++) Line(outlinePath[i-1], outlinePath[i]);
            var lastPoint = outlinePath[outlinePath.Count - 1];
            if (polygon)
            {
                if (inside) Line(lastPoint, ImagePoint(cursor));
                Handles.color = Color.black;
                Handles.DrawSolidDisc(ScreenPoint(area.position + origin * ratio), Vector3.forward, 4);
                Handles.color = Color.white;
                Handles.DrawSolidDisc(ScreenPoint(area.position + origin * ratio), Vector3.forward, 3);
            }
            else Line(lastPoint, origin);
            return;
        }
        if (ellipse)
        {
            var bounds = SelectionBounds();
            var delta = bounds.size * .5f;
            Vector2 Pt(int i) => bounds.center + new Vector2(delta.x * Mathf.Cos(i * Mathf.PI / 32), delta.y * Mathf.Sin(i * Mathf.PI / 32));
            for (int i = 0; i < 64; i++) Line(Pt(i), Pt(i+1));
            return;
        }
        var rect = Marquee();
        Vector2 tl = rect.min, br = rect.max;
        var tr = new Vector2(br.x, tl.y);
        var bl = new Vector2(tl.x, br.y);
        Line(tl, tr); Line(tr, br); Line(br, bl); Line(bl, tl);
    }
}
#endif
