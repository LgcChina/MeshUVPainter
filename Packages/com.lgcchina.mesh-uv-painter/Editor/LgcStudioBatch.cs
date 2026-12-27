#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using Layer = LgcStudioDocument.Layer;

internal sealed partial class LgcStudioCanvas
{
    private Layer[] batch;
    private RectInt[] priorMain, priorTwin;
    private bool groupReady, uniformGroup;
    private string groupError;
    private bool HasDraft => draft != null || batch != null;

    public void InvalidateGroup() => groupReady = false;

    private bool FindGroup(bool warn)
    {
        if (!groupReady)
        {
            groupError = null;
            uniformGroup = false;
            transformMask = selection ?? editableUV;
            if (selection != null && editableUV != null)
            {
                transformMask = new bool[selection.Length];
                for (int i = 0; i < selection.Length; ++i) transformMask[i] = selection[i] && editableUV[i];
            }
            int w = doc.Width, h = doc.Height, left = w, right = -1, top = h, bottom = -1;
            for (int k = 0; k < doc.Layers.Count; ++k)
            {
                if (!doc.Selected(k)) continue;
                var layer = doc.Layers[k];
                if (layer.Art?.Projection != null) { groupError = ProjectedLayerHint; break; }
                if (layer.Gradient != null) { groupError = "请先应用或取消所选图层的渐变"; break; }
                if (transformMask != null && (layer.Art != null || layer.Pair != null))
                { groupError = "联动、文字和盖印批量变换前，请取消选区和 UV 保护"; break; }
                // 原图参数没有剪切分量，旋转后的图案和镜像轴只做等比缩放。
                uniformGroup |= layer.Linked || layer.Art != null && Mathf.Abs(layer.Art.Angle) > .001f;
                var pixels = layer.Pixels;
                if (pixels == null) continue;
                for (int y = 0; y < h; ++y)
                {
                    int row = (h - 1 - y) * w;
                    for (int x = 0; x < w; ++x)
                    {
                        int i = row + x;
                        if (pixels[i].a == 0 || transformMask != null && !transformMask[i]) continue;
                        if (x < left) left = x;
                        if (x > right) right = x;
                        if (y < top) top = y;
                        if (y > bottom) bottom = y;
                    }
                }
            }
            if (right < 0 && groupError == null) groupError = "没有可聚焦的内容";
            box = groupError == null ? Rect.MinMaxRect(left, top, right + 1, bottom + 1) : default;
            groupReady = true;
            ResetPose();
        }
        if (warn && groupError != null) bar.ShowFeedback(groupError);
        return groupError == null;
    }

    // 组框是共同坐标系。逐层从各自的不可变原图反算，不把图层合并成一张贴图。
    private void RenderGroup()
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        int w = doc.Width, h = doc.Height, count = doc.Layers.Count;
        bool first = batch == null;
        if (first)
        {
            batch = new Layer[count];
            priorMain = new RectInt[count];
            priorTwin = new RectInt[count];
            dirty = new RectInt((int)box.x, (int)box.y, (int)box.width, (int)box.height);
        }
        Vector2 size = new Vector2(pose.Size.x / box.width, pose.Size.y / box.height);
        Vector2 sign = new Vector2(pose.FlipX ? -1 : 1, pose.FlipY ? -1 : 1);
        Vector2 scale = Vector2.Scale(size, sign);
        Vector2 Map(Vector2 p) => pose.Center + Rotate(Vector2.Scale(p - box.center, scale), pose.Angle);
        Vector2 Normal(Vector2 n) => Rotate(Vector2.Scale(n, sign), pose.Angle);
        Vector2 min = pose.Center, max = pose.Center;
        for (int i = 0; i < Directions.Length; i += 2)
        {
            var pt = pose.Point(Directions[i]);
            min = Vector2.Min(min, pt);
            max = Vector2.Max(max, pt);
        }
        var start = Vector2Int.Min(new Vector2Int(w, h), Vector2Int.Max(Vector2Int.zero, Vector2Int.FloorToInt(min)));
        var end = Vector2Int.Min(new Vector2Int(w, h), Vector2Int.CeilToInt(max));
        var previous = dirty;
        dirty = new RectInt(start, Vector2Int.Max(Vector2Int.zero, end - start));
        var lo = Vector2Int.Min(previous.min, dirty.min);
        var bounds = new RectInt(lo, Vector2Int.Max(previous.max, dirty.max) - lo);
        var region = new RectInt(bounds.x, h - bounds.yMax, bounds.width, bounds.height);
        float radians = pose.Angle * Mathf.Deg2Rad, c = Mathf.Cos(radians), s = Mathf.Sin(radians);
        Vector2 delta = pose.Center - box.center;
        Vector2Int shift = Vector2Int.RoundToInt(delta);
        bool moveOnly = scale.Equals(Vector2.one) && pose.Angle == 0 &&
            delta.Equals((Vector2)shift) && transformMask == null && contentAlpha == 100;
        int alpha = contentAlpha;
        for (int k = 0; k < count; ++k)
        {
            if (!doc.Selected(k)) continue;
            var layer = doc.Layers[k];
            var pixels = layer.Pixels;
            if (pixels == null) continue;
            var result = batch[k] ??= new Layer();
            if (layer.Art != null)
            {
                var stamp = result.Art = layer.Art.Copy();
                stamp.Center = Map(stamp.Center);
                stamp.Size = Vector2.Scale(stamp.Size, size);
                stamp.Angle = Mathf.DeltaAngle(0, pose.Angle + sign.x * sign.y * stamp.Angle);
                stamp.FlipX ^= pose.FlipX;
                stamp.FlipY ^= pose.FlipY;
                stamp.Alpha = (stamp.Alpha * alpha + 50) / 100;
                stamp.Axis = Map(stamp.Axis);
                stamp.Normal = Normal(stamp.Normal);
                var rect = RasterStamp(stamp, pixels, ref result.Pixels, ref priorMain[k], ref priorTwin[k]);
                if (rect.width > 0 && rect.height > 0)
                {
                    var low = Vector2Int.Min(region.min, rect.min);
                    region = new RectInt(low, Vector2Int.Max(region.max, rect.max) - low);
                }
                continue;
            }
            var dest = result.Pixels ??= (Color32[])pixels.Clone();
            var link = layer.Pair;
            if (link != null)
            {
                var mapped = result.Pair ??= link.Copy();
                mapped.Axis = Map(link.Axis);
                mapped.Normal = Normal(link.Normal);
                if (link.Translation.HasValue)
                    mapped.Translation = Vector2Int.RoundToInt(Rotate(Vector2.Scale(link.Translation.Value, scale), pose.Angle));
            }
            var tags = result.Pair?.Tags;
            // 常用整像素平移直接复制行，保留全部字节并跳过逐像素插值。
            if (moveOnly)
            {
                LgcStudioDocument.Rows(bounds, y =>
                {
                    int row = (h - 1 - y) * w;
                    Array.Clear(dest, row + bounds.x, bounds.width);
                    if (tags != null) Array.Clear(tags, row + bounds.x, bounds.width);
                    if (y < start.y || y >= end.y || end.x <= start.x) return;
                    int from = row + shift.y * w + start.x - shift.x;
                    Array.Copy(pixels, from, dest, row + start.x, end.x - start.x);
                    if (tags != null) Array.Copy(link.Tags, from, tags, row + start.x, end.x - start.x);
                });
                continue;
            }
            var center = pose.Center;
            var midpoint = box.center;
            LgcStudioDocument.Rows(bounds, y =>
            {
                int row = (h - 1 - y) * w;
                float dy = y + .5f - center.y;
                for (int x = bounds.x; x < bounds.xMax; ++x)
                {
                    int i = row + x;
                    if (editableUV != null && !editableUV[i]) continue;
                    dest[i] = transformMask != null && !transformMask[i] ? pixels[i] : default;
                    if (tags != null) tags[i] = 0;
                    if (x < start.x || x >= end.x || y < start.y || y >= end.y) continue;
                    float dx = x + .5f - center.x;
                    float u = midpoint.x + (c * dx + s * dy) / scale.x;
                    float v = midpoint.y + (c * dy - s * dx) / scale.y;
                    if (u < 0 || u >= w || v < 0 || v >= h) continue;
                    var sample = LgcStudioDocument.Sample(pixels, w, h, u - .5f, h - v - .5f, transformMask);
                    sample.a = (byte)((sample.a * alpha + 50) / 100);
                    if (sample.a == 0) continue;
                    dest[i] = transformMask == null ? sample : LgcStudioDocument.Over(dest[i], sample, 1);
                    if (tags != null) tags[i] = link.Tags[(h - 1 - (int)v) * w + (int)u];
                }
            });
        }
        doc.ShowDraft(null, region, batch);
        if (first) DraftChanged?.Invoke();
        lastPoseTime = timer.Elapsed.TotalSeconds;
        if (bar.Live) SceneView.RepaintAll();
        Repaint();
    }
}
#endif
