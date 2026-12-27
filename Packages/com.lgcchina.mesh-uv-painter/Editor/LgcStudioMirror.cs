#if UNITY_EDITOR
using UnityEngine;
using UnityEngine.UIElements;
using UnityEditor;

internal sealed partial class LgcStudioCanvas
{
    private Vector2 axisOrigin, axisNormal = Vector2.right;
    private int axisDrag = -1;
    private bool CanAdjustAxis => Checked("启用对称绘画") &&
        !options.Q<Button>("锁定轴").ClassListContains("selected") && options.Q("镜像-options").resolvedStyle.display != DisplayStyle.None &&
        options.resolvedStyle.display != DisplayStyle.None;
    private void SyncAxis()
    {
        if (doc == null) return;
        axisOrigin = new Vector2(doc.Width * Number("mirror-axis") * .01f, doc.Height * (100 - Number("mirror-y")) * .01f);
        axisNormal = Rotate(Vector2.right, -Number("mirror-angle"));
        Repaint();
    }
    private Vector2 Reflect(Vector2 point) => point - 2 * Vector2.Dot(point - axisOrigin, axisNormal) * axisNormal;
    private int PixelIndex(Vector2 point) => point.x < 0 || point.x >= doc.Width || point.y < 0 || point.y >= doc.Height
        ? -1 : (int)point.y * doc.Width + (int)point.x;
    private int MirrorPixel(int index) => PixelIndex(Reflect(new Vector2(index % doc.Width + .5f, index / doc.Width + .5f)));

    private void ConfigureMirror()
    {
        foreach (string key in new[] { "mirror-axis", "mirror-y", "mirror-angle" })
            options.Q<LgcStudioNumber>(key).Changed += _ => SyncAxis();
        options.Q<Button>("重置轴").clicked += SyncAxis;
        options.Q<Button>("锁定轴").clicked += Repaint;
        options.Q<Toggle>("启用对称绘画").RegisterValueChangedCallback(_ => SyncAxis());
        options.Q<Button>("镜像当前内容").clicked += MirrorContent;
        options.Q<Toggle>("镜像素材方向").RegisterValueChangedCallback(evt =>
        {
            if (doc?.Current.Pair?.Manual == true && doc.Current.Gradient == null && Writable())
            {
                FinishOperation();
                if (doc.Current.Pair?.Manual == true && doc.Current.Pair.Translation.HasValue == evt.newValue)
                    MirrorPixels(doc.Current.Pair.Axis, doc.Current.Pair.Normal, true);
                SyncReflection();
                return;
            }
            if (doc?.Current.Art?.Mirror != true || !Writable()) return;
            FinishOperation();
            var stamp = doc.Current.Art?.Copy();
            if (stamp == null || stamp.ReflectImage == evt.newValue) return;
            stamp.ReflectImage = evt.newValue;
            PaintArt(stamp, false);
        });
    }

    private Vector2 AxisHandle(int sign)
    {
        Vector2 p = Bounds.position + new Vector2(axisOrigin.x, doc.Height - axisOrigin.y) * Ratio;
        Vector2 d = new Vector2(axisNormal.y, axisNormal.x) * sign;
        float radius = Mathf.Min(Bounds.width, Bounds.height) * .38f;
        if (Mathf.Abs(d.x) > .0001f) radius = Mathf.Min(radius, ((d.x < 0 ? Bounds.xMin : Bounds.xMax) - p.x) / d.x - 6);
        if (Mathf.Abs(d.y) > .0001f) radius = Mathf.Min(radius, ((d.y < 0 ? Bounds.yMin : Bounds.yMax) - p.y) / d.y - 6);
        return p + d * Mathf.Max(0, radius);
    }

    private bool BeginAxis(Vector2 point)
    {
        if (!CanAdjustAxis) return false;
        if (Vector2.Distance(point, AxisHandle(0)) < 10) axisDrag = 0;
        else if (Vector2.Distance(point, AxisHandle(1)) < 10) axisDrag = 1;
        else if (Vector2.Distance(point, AxisHandle(-1)) < 10) axisDrag = 2;
        return axisDrag >= 0;
    }

    private void MoveAxis(Vector2 point)
    {
        if (axisDrag == 0)
        {
            var p = ImagePoint(point);
            options.Q<LgcStudioNumber>("mirror-axis").Value = Mathf.RoundToInt(100 * p.x / doc.Width);
            options.Q<LgcStudioNumber>("mirror-y").Value = Mathf.RoundToInt(100 * p.y / doc.Height);
        }
        else
        {
            float angle = Vector2.SignedAngle(axisDrag == 1 ? Vector2.up : Vector2.down, point - AxisHandle(0));
            options.Q<LgcStudioNumber>("mirror-angle").Value = Mathf.RoundToInt(angle);
        }
        SyncAxis();
    }

    private void DrawAxis(Rect area)
    {
        if (!Checked("启用对称绘画")) return;
        Vector2 p = AxisHandle(0) - host.contentRect.position;
        Vector2 d = new Vector2(axisNormal.y, axisNormal.x) * area.size.magnitude;
        Handles.color = new Color(1f, .68f, .19f);
        Handles.DrawDottedLine(ScreenPoint(p - d), ScreenPoint(p + d), 4);
        if (!CanAdjustAxis) return;
        foreach (int sign in new[] { -1, 0, 1 })
            Handles.DrawSolidDisc(ScreenPoint(AxisHandle(sign) - host.contentRect.position), Vector3.forward, sign == 0 ? 6 : 4);
    }

    public void SyncReflection()
    {
        var stamp = doc?.Current.Art;
        if (stamp?.Mirror == true)
            options.Q<Toggle>("镜像素材方向").SetValueWithoutNotify(stamp.ReflectImage);
        else if (doc?.Current.Pair?.Manual == true)
            options.Q<Toggle>("镜像素材方向").SetValueWithoutNotify(!doc.Current.Pair.Translation.HasValue);
    }

    private void MirrorContent()
    {
        FinishOperation();
        if (!Writable() || !MirrorEnabled) return;
        if (doc.Current.Art?.Projection != null) { bar.ShowFeedback(ProjectedLayerHint); return; }
        if (doc.Current.Gradient != null) { bar.ShowFeedback("请先应用或取消此图层的渐变"); return; }
        var axis = new Vector2(axisOrigin.x, doc.Height - axisOrigin.y);
        var normal = new Vector2(axisNormal.x, -axisNormal.y);
        if (doc.Current.Art != null)
        {
            // 直接更新可编辑源，保留文字、字体、染色和变换参数。
            var stamp = doc.Current.Art.Copy();
            stamp.Mirror = true;
            stamp.Axis = axis;
            stamp.Normal = normal;
            stamp.ReflectImage = Checked("镜像素材方向");
            ClearSelection();
            PaintArt(stamp, false);
            bar.ShowFeedback(Mathf.Abs(Vector2.Dot(stamp.Center - axis, normal)) < .5f ?
                "对称轴穿过中心，移开原图即可看到副本" : "已建立镜像联动，移动任一侧可同步调整");
            return;
        }
        MirrorPixels(axis, normal, false);
    }

    private void MirrorPixels(Vector2 axis, Vector2 normal, bool changeDirection)
    {
        var src = doc.Current.Pixels;
        if (src == null) { bar.ShowFeedback("所选来源侧没有可镜像的像素"); return; }
        var old = doc.Current.Pair;
        if (old != null && (old.Axis != axis || old.Normal != normal))
        { bar.ShowFeedback("请先应用当前对称，或新建图层使用另一条轴"); return; }
        bool left = Choice("mirror-source", "轴左侧 → 右侧");
        bool flip = Checked("镜像素材方向");
        limit = target != null && Checked("UV 边界限制");
        if (limit || HasUVRules) EnsureMask(Expansion);
        int w = doc.Width, h = doc.Height;
        var link = old?.Copy() ?? new LgcStudioDocument.Symmetry
            { Axis = axis, Normal = normal, Tags = new byte[src.Length] };
        Vector2 Point(int i) => new Vector2(i % w + .5f, h - i / w - .5f);
        int Index(Vector2 p) => p.x < 0 || p.x >= w || p.y < 0 || p.y >= h ? -1 : (h - 1 - (int)p.y) * w + (int)p.x;
        bool Destination(int i) => CanPaintUV(i) && (!limit || mask.Id[i] > 0);
        bool Source(int i)
        {
            if (src[i].a == 0 || !CanPaintUV(i)) return false;
            if (changeDirection) return old.Tags[i] == 1;
            if ((Vector2.Dot(Point(i) - axis, normal) > 0) == left) return false;
            if (selection == null || selection[i]) return true;
            int other = old != null && old.Tags[i] != 0 ? old.Other(i, w, h) : Index(link.Reflect(Point(i)));
            return other >= 0 && selection[other];
        }
        link.Manual = true;
        link.Translation = null;
        if (!flip)
        {
            int l = w, r = -1, bottom = h, top = -1;
            for (int i = 0; i < src.Length; ++i)
            {
                if (!Source(i)) continue;
                int x = i % w, y = i / w;
                l = Mathf.Min(l, x); r = Mathf.Max(r, x);
                bottom = Mathf.Min(bottom, y); top = Mathf.Max(top, y);
            }
            if (r < l) { bar.ShowFeedback("所选来源侧没有可镜像的像素"); return; }
            var center = new Vector2((l + r + 1) * .5f, h - (bottom + top + 1) * .5f);
            link.Translation = Vector2Int.RoundToInt(link.Reflect(center) - center);
        }
        // 同一层只有一组同向偏移。再次镜像改变偏移时，旧范围外的像素保留原图，不沿用错误关联。
        if (!changeDirection && old != null && old.Translation != link.Translation)
            System.Array.Clear(link.Tags, 0, link.Tags.Length);
        Color32[] dst = null;
        // 切换方向只替换已标记的投影，避免重复叠色或清除未联动的笔画。
        if (changeDirection)
        {
            dst = (Color32[])src.Clone();
            for (int i = 0; i < src.Length; i++)
                if (old.Tags[i] == 2 && Destination(i)) { dst[i] = default; link.Tags[i] = 0; }
        }
        bool written = false;
        for (int i = 0; i < src.Length; ++i)
        {
            if (!Destination(i)) continue;
            var point = Point(i);
            int other = Index(flip ? link.Reflect(point) : point - link.Translation.Value);
            if (other < 0 || other == i || !Source(other)) continue;
            if ((!flip || changeDirection) && Source(i)) continue;
            if (dst == null) dst = (Color32[])src.Clone();
            dst[i] = link.Tags[i] == 0 ? LgcStudioDocument.Over(dst[i], src[other], 1) : src[other];
            link.Tags[other] = 1;
            link.Tags[i] = 2;
            written = true;
        }
        if (!written) { bar.ShowFeedback("所选来源侧没有可镜像的像素"); return; }
        InvalidateBox();
        doc.CommitDraft(dst, null, link);
        doc.Refresh();
        bar.ShowFeedback("已建立镜像联动，移动任一侧可同步调整");
    }
}
#endif
