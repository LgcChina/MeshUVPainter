#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEditor;
using UnityEngine.UIElements;
using Stamp = LgcStudioDocument.Stamp;

internal sealed partial class LgcStudioCanvas
{
    private Stamp art;
    private bool draggingTwin, deferredPose;
    private RectInt oldMain, oldTwin;
    private IVisualElementScheduledItem poseTimer;
    private double lastPoseTime;

    private Stamp StampResult()
    {
        if (art == null) return null;
        var result = art.Copy();
        result.Alpha = contentAlpha;
        result.Center = pose.Center;
        result.Size = pose.Size;
        result.Angle = pose.Angle;
        result.FlipX = pose.FlipX;
        result.FlipY = pose.FlipY;
        return result;
    }

    private void RestorePose()
    {
        contentAlpha = art?.Alpha ?? 100;
        pose = art == null ? new Pose { Center = box.center, Size = box.size } : new Pose
        {
            Center = art.Center, Size = art.Size, Angle = art.Angle, FlipX = art.FlipX, FlipY = art.FlipY
        };
        SyncPose();
    }

    private Vector2 TwinToMain(Vector2 p, Vector2 center) =>
        art.ReflectImage ? art.ReflectPoint(p) : p + (center - art.ReflectPoint(center));

    private int StampHit(Vector2 p)
    {
        draggingTwin = false;
        int hit = Hit(p);
        if (pair != null && hit < 0 && Hit(PairToMain(p)) == MoveHandle)
        {
            draggingTwin = true;
            return MoveHandle;
        }
        if (art?.Mirror != true || hit >= 0 && hit != MoveHandle) return hit;
        var twin = TwinToMain(p, pose.Center);
        var diff = Rotate(twin - pose.Center, -pose.Angle);
        if (Mathf.Abs(diff.x) > pose.Size.x * .5f || Mathf.Abs(diff.y) > pose.Size.y * .5f ||
            hit == MoveHandle && (p - pose.Center).sqrMagnitude <= (twin - pose.Center).sqrMagnitude) return hit;
        draggingTwin = true;
        return MoveHandle;
    }

    private void SchedulePose()
    {
        // 连续拖动只保留最新请求。预览过慢时立即更新手柄，松开时保证最终像素准确。
        if ((long)doc.Width * doc.Height * (doc.Multi ? doc.Layers.Count : 1) < 262144) { RenderPose(); return; }
        SyncPose();
        deferredPose = true;
        Repaint();
        if (poseTimer == null)
            poseTimer = host.schedule.Execute(() =>
            {
                poseTimer = null;
                if (!deferredPose || doc == null) return;
                if (lastPoseTime < .09 || !moving && options.panel?.GetCapturingElement(PointerId.mousePointerId) == null)
                    RenderPose();
            }).StartingIn(16);
    }

    private void FlushPose()
    {
        if (deferredPose && doc != null) RenderPose();
    }

    private void DropPoseTimer()
    {
        poseTimer?.Pause();
        poseTimer = null;
        deferredPose = false;
    }

    // 使用裁剪过的原图，独立绘制两份。区域坐标向下，贴图索引向上。
    private void RenderStamp(bool editingArt = false, bool create = false)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var stamp = StampResult();
        bool first = draft == null;
        var area = RasterStamp(stamp, create ? null : doc.Current.Pixels, ref draft, ref oldMain, ref oldTwin);
        if (editingArt) return;
        if (first) DraftChanged?.Invoke();
        doc.ShowDraft(draft, area);
        lastPoseTime = timer.Elapsed.TotalSeconds;
        if (bar.Live) SceneView.RepaintAll();
        Repaint();
    }

    private RectInt RasterStamp(Stamp stamp, Color32[] existing, ref Color32[] buffer, ref RectInt oldMain, ref RectInt oldTwin)
    {
        return DrawSource(stamp,existing,ref buffer,ref oldMain,ref oldTwin,doc.Width,doc.Height,editableUV,art);
    }

    internal static Color32[] RenderSource(Stamp stamp,int w,int h)
    {
        RectInt main=default, twin=default;
        Color32[] data=null;
        DrawSource(stamp,null,ref data,ref main,ref twin,w,h,null,null);
        return data;
    }

    private static RectInt DrawSource(Stamp stamp, Color32[] existing, ref Color32[] buffer, ref RectInt oldMain,
        ref RectInt oldTwin, int w, int h, bool[] editableUV, Stamp art)
    {
        float angle = stamp.Angle * Mathf.Deg2Rad, c = Mathf.Cos(angle), s = Mathf.Sin(angle);
        Vector2 half = stamp.Size * .5f;
        var extent = new Vector2(Mathf.Abs(c) * half.x + Mathf.Abs(s) * half.y,
            Mathf.Abs(s) * half.x + Mathf.Abs(c) * half.y);
        var center = stamp.Center;
        var twin = stamp.ReflectPoint(center);
        var normal = stamp.Normal;
        float xx = 1 - 2 * normal.x * normal.x, xy = -2 * normal.x * normal.y, yy = 1 - 2 * normal.y * normal.y;
        RectInt Area(Vector2 p, Vector2 radius)
        {
            int l = Mathf.Clamp(Mathf.FloorToInt(p.x - radius.x), 0, w);
            int t = Mathf.Clamp(Mathf.FloorToInt(p.y - radius.y), 0, h);
            return new RectInt(l, t, Mathf.Clamp(Mathf.CeilToInt(p.x + radius.x), l, w) - l,
                Mathf.Clamp(Mathf.CeilToInt(p.y + radius.y), t, h) - t);
        }
        RectInt TwinArea(Vector2 location, Vector2 radius) => !stamp.Mirror ? default :
            Area(location, stamp.ReflectImage ? new Vector2(Mathf.Abs(xx) * radius.x + Mathf.Abs(xy) * radius.y,
                Mathf.Abs(xy) * radius.x + Mathf.Abs(yy) * radius.y) : radius);
        var main = Area(center, extent);
        var second = TwinArea(twin, extent);
        RectInt Union(RectInt a, RectInt b)
        {
            if (a.width == 0 || a.height == 0) return b;
            if (b.width == 0 || b.height == 0) return a;
            var min = Vector2Int.Min(a.min, b.min);
            return new RectInt(min, Vector2Int.Max(a.max, b.max) - min);
        }
        if (buffer == null)
        {
            buffer = new Color32[w * h];
            if (existing != null)
            {
                if (art == null || editableUV != null) oldMain = new RectInt(0, 0, w, h);
                else
                {
                    float cos = Mathf.Abs(Mathf.Cos(art.Angle * Mathf.Deg2Rad)), sin = Mathf.Abs(Mathf.Sin(art.Angle * Mathf.Deg2Rad));
                    Vector2 previous = new Vector2(cos * art.Size.x + sin * art.Size.y, cos * art.Size.y + sin * art.Size.x) * .5f;
                    oldMain = Area(art.Center, previous);
                    oldTwin = TwinArea(art.ReflectPoint(art.Center), previous);
                }
            }
        }
        var region = Union(Union(main, oldMain), Union(second, oldTwin));
        var dest = buffer;
        var access = editableUV;
        LgcStudioDocument.Rows(region, y =>
        {
            int i = (h - 1 - y) * w + region.x;
            if (access == null || existing == null) Array.Clear(dest, i, region.width);
            else for (int end = i + region.width; i < end; ++i) dest[i] = access[i] ? default : existing[i];
        });
        oldMain = main;
        oldTwin = second;
        float ax = (stamp.FlipX ? -stamp.Width : stamp.Width) / stamp.Size.x;
        float ay = (stamp.FlipY ? stamp.Height : -stamp.Height) / stamp.Size.y;
        void Blit(RectInt area, Vector2 midpoint, bool mirrored)
        {
            if (area.width <= 0 || area.height <= 0) return;
            float m00 = ax * c, m01 = ax * s, m10 = -ay * s, m11 = ay * c;
            if (mirrored && stamp.ReflectImage)
            {
                m00 = ax * (c * xx + s * xy); m01 = ax * (c * xy + s * yy);
                m10 = ay * (-s * xx + c * xy); m11 = ay * (-s * xy + c * yy);
            }
            int sw = stamp.Width, sh = stamp.Height;
            var data = stamp.Image;
            LgcStudioDocument.Rows(area, y =>
            {
                int index = (h - 1 - y) * w + area.xMin;
                float dy = y + .5f - midpoint.y;
                float xBase = sw * .5f + dy * m01, yBase = sh * .5f + dy * m11;
                for (int x = area.xMin; x < area.xMax; ++x, ++index)
                {
                    if ((mirrored && dest[index].a > 0) || (access != null && !access[index])) continue;
                    float dx = x + .5f - midpoint.x;
                    float u = xBase + dx * m00, v = yBase + dx * m10;
                    if (u < 0 || v < 0 || u >= sw || v >= sh) continue;
                    var pixel = SampleStamp(data, sw, sh, u - .5f, v - .5f);
                    if (stamp.Tint > 0 && pixel.a != 0)
                    {
                        var ink = stamp.Ink;
                        ink.a = pixel.a;
                        pixel = Color32.Lerp(pixel, ink, stamp.Tint * .01f);
                    }
                    pixel.a = (byte)((pixel.a * stamp.Alpha + 50) / 100);
                    dest[index] = pixel.a == 0 ? default : pixel;
                }
            });
        }
        Blit(main, center, false);
        Blit(second, twin, true);
        return new RectInt(region.x, h - region.yMax, region.width, region.height);
    }

    // 8 位小数定点插值。先乘 Alpha，避免把透明背景的颜色带到图案边缘。
    private static Color32 SampleStamp(Color32[] image, int width, int height, float u, float v)
    {
        int x = u < 0 ? -1 : (int)u, y = v < 0 ? -1 : (int)v;
        int fx = (int)((u - x) * 256 + .5f), fy = (int)((v - y) * 256 + .5f);
        int i = y * width + x;
        Color32 a = x >= 0 && y >= 0 ? image[i] : default;
        if ((fx | fy) == 0) return a;
        Color32 b = x + 1 < width && y >= 0 ? image[i + 1] : default;
        Color32 c = x >= 0 && y + 1 < height ? image[i + width] : default;
        Color32 d = x + 1 < width && y + 1 < height ? image[i + width + 1] : default;
        int wa = (256 - fx) * (256 - fy) * a.a, wb = fx * (256 - fy) * b.a;
        int wc = (256 - fx) * fy * c.a, wd = fx * fy * d.a;
        int alpha = wa + wb + wc + wd;
        if (alpha < 32768) return default;
        uint half = (uint)alpha / 2;
        uint fa = (uint)wa, fb = (uint)wb, fc = (uint)wc, fd = (uint)wd;
        return new Color32(
            (byte)((fa*a.r + fb*b.r + fc*c.r + fd*d.r + half) / (uint)alpha),
            (byte)((fa*a.g + fb*b.g + fc*c.g + fd*d.g + half) / (uint)alpha),
            (byte)((fa*a.b + fb*b.b + fc*c.b + fd*d.b + half) / (uint)alpha),
            (byte)((alpha + 32768) >> 16));
    }
}
#endif
