#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEditor;
using UnityEngine.UIElements;
using Pair = LgcStudioDocument.Symmetry;

internal sealed partial class LgcStudioCanvas
{
    private Pair pair, nextPair;
    private bool[] linkedMask, clearPair;
    private byte mainSide;
    private bool partialTranslation;
    private int directionStep;
    private Vector2 lineA, lineB, direction = Vector2.right;
    private bool hasLine;

    private void ConfigureMotion()
    {
        options.Q<Button>("居中").clicked += () =>
        {
            if (!Writable() || !FindPixels(true)) return;
            pose.Center = new Vector2(doc.Width, doc.Height) * .5f;
            RenderPose();
        };
        foreach (var button in options.Q("move-axis").Query<Button>().ToList())
            button.clicked += () =>
            {
                directionStep = button.name == "自定义轴" ? 1 : 0;
                if (directionStep != 0) bar.ShowFeedback("在画布点击两点，设定移动方向");
                Repaint();
            };
    }

    public bool Nudge(KeyCode key, bool large)
    {
        if (doc == null || capture >= 0 || polygon || (tool() != "选择" && selection == null && !HasTransform)) return false;
        Vector2 step;
        switch (key)
        {
            case KeyCode.LeftArrow: step = Vector2.left; break;
            case KeyCode.RightArrow: step = Vector2.right; break;
            case KeyCode.UpArrow: step = Vector2.down; break;
            case KeyCode.DownArrow: step = Vector2.up; break;
            default: return false;
        }
        if (!Writable() || !FindPixels(true)) return true;
        // 方向键跟随屏幕方向，整数步长仍落在贴图网格上。显式移动轴在贴图坐标中生效。
        Vector2 local = Rotate(MirrorView(step), -viewAngle);
        if (Choice("move-axis", "自由移动"))
            local = Mathf.Abs(local.x) >= Mathf.Abs(local.y) ? Vector2.right * Mathf.Sign(local.x) : Vector2.up * Mathf.Sign(local.y);
        var delta = RestrictMove(local * (large ? 10 : 1));
        if (delta.sqrMagnitude > .000001f)
        {
            pose.Center += delta;
            SchedulePose();
        }
        return true;
    }

    private bool PickDirection(Vector2 local)
    {
        if (directionStep == 0 || !Choice("move-axis", "自定义轴")) return false;
        if (directionStep == 1) { lineA = ImagePoint(local); directionStep = 2; }
        else
        {
            lineB = ImagePoint(local);
            if ((lineB - lineA).magnitude * Ratio < 2) return true;
            direction = (lineB - lineA).normalized;
            hasLine = true;
            directionStep = 0;
        }
        Repaint();
        return true;
    }

    private void DrawDirection(Rect area)
    {
        if (!Choice("move-axis", "自定义轴") || directionStep == 1 || (!hasLine && directionStep != 2)) return;
        var from = ScreenPoint(area.min + lineA * Ratio);
        var to = ScreenPoint(area.min + (directionStep == 2 ? ImagePoint(cursor) : lineB) * Ratio);
        Handles.color = new Color(0, 0, 0, .65f);
        Handles.DrawAAPolyLine(4.5f, from, to);
        Handles.color = new Color(1f, .12f, .12f);
        Handles.DrawAAPolyLine(2.5f, from, to);
        Handles.DrawSolidDisc(from, Vector3.forward, 3);
        Handles.DrawSolidDisc(to, Vector3.forward, 3);
    }

    private Vector2 RestrictMove(Vector2 v)
    {
        if (Choice("move-axis", "锁定 X")) return new Vector2(0, v.y);
        if (Choice("move-axis", "锁定 Y")) return new Vector2(v.x, 0);
        if (Choice("move-axis", "自定义轴") && hasLine) return direction * Vector2.Dot(direction, v);
        return v;
    }

    private void SetCoordinate(bool x, int value)
    {
        var d = pose.Center - box.center;
        float n = Mathf.Clamp(value, -10 * (x ? doc.Width : doc.Height), 10 * (x ? doc.Width : doc.Height));
        if (Choice("move-axis", "自定义轴") && hasLine)
        {
            float component = x ? direction.x : direction.y;
            if (Mathf.Abs(component) > .0001f) d = direction * (n / component);
        }
        else if (x && !Choice("move-axis", "锁定 X")) d.x = n;
        else if (!x && !Choice("move-axis", "锁定 Y")) d.y = n;
        pose.Center = box.center + d;
    }

    // 选中副本时，以选中的一侧为控制侧。未参与镜像的普通笔画只变换一次。
    private void PreparePair()
    {
        pair = doc.Current.Pair;
        if (pair == null && selection != null && doc.Current.Art?.Mirror == true)
        {
            var stamp = doc.Current.Art;
            pair = new Pair { Axis = stamp.Axis, Normal = stamp.Normal, Manual = true, Tags = new byte[source.Length] };
            if (!stamp.ReflectImage) pair.Translation = Vector2Int.RoundToInt(stamp.ReflectPoint(stamp.Center) - stamp.Center);
            float sign = Mathf.Sign(Vector2.Dot(stamp.Center - pair.Axis, pair.Normal));
            for (int i = 0; i < source.Length; i++)
                if (source[i].a > 0)
                {
                    var p = new Vector2(i % doc.Width + .5f, doc.Height - i / doc.Width - .5f);
                    pair.Tags[i] = (byte)(Vector2.Dot(p - pair.Axis, pair.Normal) * sign >= 0 ? 1 : 2);
                }
        }
        if (pair == null) return;
        int w = doc.Width, h = doc.Height;
        var mask = transformMask;
        int first = 0, second = 0;
        for (int i = 0; i < source.Length; i++)
        {
            if (mask != null && !mask[i] || source[i].a == 0) continue;
            if (pair.Tags[i] == 1) first++;
            if (pair.Tags[i] == 2) second++;
        }
        byte side = mainSide = (byte)(second > first ? 2 : 1);
        transformMask = new bool[source.Length];
        linkedMask = new bool[source.Length];
        clearPair = new bool[source.Length];
        for (int i = 0; i < source.Length; i++)
        {
            if (source[i].a == 0 || mask != null && !mask[i]) continue;
            if (pair.Tags[i] == 0) { transformMask[i] = clearPair[i] = true; continue; }
            int other = pair.Other(i, w, h);
            bool paired = other >= 0 && pair.Tags[other] == 3 - pair.Tags[i] && (editableUV == null || editableUV[other]);
            int main = paired && pair.Tags[i] != side ? other : i;
            linkedMask[main] = transformMask[main] = clearPair[i] = true;
            if (paired) clearPair[other] = true;
        }
        // 只调整图案的一部分时，两个同向副本内部做相同的编辑，保留未选像素之间的偏移。
        partialTranslation = false;
        if (pair.Translation.HasValue && mask != null)
            for (int i = 0; i < source.Length; i++)
                if (pair.Tags[i] != 0 && !clearPair[i]) { partialTranslation = true; break; }
    }

    // 同向副本只反射位移，形状和朝向保持不变。初始偏移使用像素对齐后的实际值。
    private Vector2 TwinOffset(Pose value)
    {
        var delta = value.Center - box.center;
        var initial = mainSide == 2 ? -pair.Translation.Value : pair.Translation.Value;
        return partialTranslation ? initial : Vector2Int.RoundToInt(initial - 2 * Vector2.Dot(delta, pair.Normal) * pair.Normal);
    }

    private Vector2 PairToMain(Vector2 p) => pair.Translation.HasValue ? p - TwinOffset(pose) : pair.Reflect(p);

    // 包围主图和投影，向外留一个像素处理斜轴反射时的取整。
    private RectInt PairBounds(Pose value)
    {
        var min = value.Center;
        var max = min;
        for (int i = 0; i < Directions.Length; i += 2)
        {
            var p = value.Point(Directions[i]);
            var q = pair.Translation.HasValue ? p + TwinOffset(value) : pair.Reflect(p);
            min = Vector2.Min(min, Vector2.Min(p, q));
            max = Vector2.Max(max, Vector2.Max(p, q));
        }
        int left = Mathf.Clamp(Mathf.FloorToInt(min.x) - 1, 0, doc.Width);
        int right = Mathf.Clamp(Mathf.CeilToInt(max.x) + 1, 0, doc.Width);
        int bottom = Mathf.Clamp(doc.Height - Mathf.CeilToInt(max.y) - 1, 0, doc.Height);
        int top = Mathf.Clamp(doc.Height - Mathf.FloorToInt(min.y) + 1, 0, doc.Height);
        return new RectInt(left, bottom, right-left, top-bottom);
    }

    private void RenderPair()
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int w = doc.Width, h = doc.Height;
        if (draft == null)
        {
            draft = (Color32[])source.Clone();
            nextPair = pair.Copy();
            dirty = PairBounds(new Pose { Center = box.center, Size = box.size });
            DraftChanged?.Invoke();
        }
        var last = dirty;
        dirty = PairBounds(pose);
        bool translate = pair.Translation.HasValue;
        var offsetToTwin = translate ? TwinOffset(pose) : Vector2.zero;
        if (translate) nextPair.Translation = mainSide == 2 ? -offsetToTwin : offsetToTwin;
        var min = Vector2Int.Min(last.min, dirty.min);
        var area = new RectInt(min, Vector2Int.Max(last.max, dirty.max) - min);
        float angle = pose.Angle * Mathf.Deg2Rad, c = Mathf.Cos(angle), s = Mathf.Sin(angle);
        float ax = (pose.FlipX ? -box.width : box.width) / pose.Size.x;
        float ay = (pose.FlipY ? -box.height : box.height) / pose.Size.y;
        int alpha = contentAlpha;
        Color32 Read(Vector2 p, bool twin, out bool linked)
        {
            linked = false;
            var d = p - pose.Center;
            float sx = box.center.x + ax * (c * d.x + s * d.y);
            float sy = box.center.y + ay * (c * d.y - s * d.x);
            if (sx < box.xMin || sx >= box.xMax || sy < box.yMin || sy >= box.yMax) return default;
            var pixel = LgcStudioDocument.Sample(source, w, h, sx - .5f, h - sy - .5f, twin ? linkedMask : transformMask);
            pixel.a = (byte)((pixel.a * alpha + 50) / 100);
            linked = twin || linkedMask[(h - 1 - (int)sy) * w + (int)sx];
            return pixel;
        }
        LgcStudioDocument.Rows(area, y =>
        {
            int offset = y * w + area.xMin;
            Array.Copy(source, offset, draft, offset, area.width);
            Array.Copy(pair.Tags, offset, nextPair.Tags, offset, area.width);
            bool activeRow = y >= dirty.yMin && y < dirty.yMax;
            for (int x = area.xMin, i = offset; x < area.xMax; x++, i++)
            {
                if (editableUV != null && !editableUV[i]) continue;
                if (clearPair[i]) { draft[i] = default; nextPair.Tags[i] = 0; }
                if (!activeRow || x < dirty.xMin || x >= dirty.xMax) continue;
                var pt = new Vector2(x + .5f, h - y - .5f);
                var value = Read(pt, false, out var linked);
                bool twin = value.a == 0;
                if (twin) value = Read(translate ? pt - offsetToTwin : pair.Reflect(pt), true, out linked);
                if (value.a == 0) continue;
                draft[i] = LgcStudioDocument.Over(draft[i], value, 1);
                nextPair.Tags[i] = (byte)(linked ? twin ? 3-mainSide : mainSide : 0);
            }
        });
        doc.ShowDraft(draft, area);
        lastPoseTime = clock.Elapsed.TotalSeconds;
        if (bar.Live) SceneView.RepaintAll();
        Repaint();
    }
}
#endif
