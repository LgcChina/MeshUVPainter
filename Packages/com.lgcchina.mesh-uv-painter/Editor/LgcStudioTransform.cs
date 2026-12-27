#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

// 变换框和数值输入共用左上原点的贴图像素坐标，只有访问像素数组时翻转 Y。
internal sealed partial class LgcStudioCanvas
{
    private static readonly Vector2[] Directions =
    {
        new Vector2(-1,-1), Vector2.down, new Vector2(1,-1), Vector2.right,
        Vector2.one, Vector2.up, new Vector2(-1,1), Vector2.left
    };
    private const int MoveHandle = 8, RotateHandle = 9;
    private struct Pose
    {
        public Vector2 Center, Size;
        public float Angle;
        public bool FlipX, FlipY;
        public Vector2 Point(Vector2 relative) => Center + Rotate(Vector2.Scale(Size, relative) * .5f, Angle);
    }

    private Rect box;
    private Color32[] source, draft;
    private LgcStudioDocument.Stamp sourceStamp;
    private LgcStudioDocument.Symmetry sourcePair;
    private bool[] transformMask;
    private Pose pose, startPose;
    private RectInt dirty;
    private int handle = -1;
    private bool forced;
    private int contentAlpha = 100;
    public Texture2D RotateIcon { get; set; }
    public event Action DraftChanged;
    private bool ShowBox => forced || HasDraft || Checked("显示变换框");
    private float Ratio => Bounds.width / doc.Width;
    private Vector2 ImagePoint(Vector2 local) => (local - Bounds.position) / Ratio;
    private static Vector2 Rotate(Vector2 v, float degrees)
    {
        float a = degrees * Mathf.Deg2Rad, c = Mathf.Cos(a), s = Mathf.Sin(a);
        return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
    }

    public void SetLayerOpacity(int value) => doc?.SetOpacity(value, draft, batch);

    private void ConfigureTransform()
    {
        options.Q<Toggle>("显示变换框").RegisterValueChangedCallback(_ => { forced = false; Repaint(); });
        options.Q<Button>("重置").clicked += CancelTransform;
        ConfigureMotion();
        options.LayerOpacity.Changed += n => EditPose("content-alpha", n);
        options.Q<Button>("应用变换").clicked += ApplyTransform;
        options.Q<Button>("水平翻转").clicked += () => Flip(true);
        options.Q<Button>("垂直翻转").clicked += () => Flip(false);
        foreach (string axis in new[] { "X", "Y" })
            options.Q<IntegerField>("offset-" + axis).RegisterValueChangedCallback(e => EditPose(axis, e.newValue));
        foreach (string field in new[] { "layer-scale", "layer-height", "layer-angle" })
        {
            var input = options.Q<LgcStudioNumber>(field);
            input.Changed += n => EditPose(field, n);
            input.RegisterCallback<PointerCaptureOutEvent>(_ => FlushPose(), TrickleDown.TrickleDown);
            input.RegisterCallback<PointerUpEvent>(_ => FlushPose(), TrickleDown.TrickleDown);
        }
    }

    private void ResetPose() => RestorePose();

    private void SyncPose()
    {
        options.LayerOpacity.Value = contentAlpha;
        var d = pose.Center - box.center;
        options.Q<IntegerField>("offset-X").SetValueWithoutNotify(Mathf.RoundToInt(d.x));
        options.Q<IntegerField>("offset-Y").SetValueWithoutNotify(Mathf.RoundToInt(d.y));
        options.Q<LgcStudioNumber>("layer-scale").Value = box.width == 0 ? 100 : Mathf.RoundToInt(100 * pose.Size.x / box.width);
        options.Q<LgcStudioNumber>("layer-height").Value = box.height == 0 ? 100 : Mathf.RoundToInt(100 * pose.Size.y / box.height);
        options.Q<LgcStudioNumber>("layer-angle").Value = Mathf.RoundToInt(pose.Angle);
    }

    private void EditPose(string key, int value)
    {
        if (!Writable() || !FindPixels(true)) { ResetPose(); return; }
        switch (key)
        {
            case "content-alpha": contentAlpha = value; break;
            case "X": SetCoordinate(true, value); break;
            case "Y": SetCoordinate(false, value); break;
            case "layer-angle": pose.Angle = value; break;
            default:
                if (key == "layer-scale" || uniformGroup || Checked("保持比例")) pose.Size.x = box.width * value * .01f;
                if (key == "layer-height" || uniformGroup || Checked("保持比例")) pose.Size.y = box.height * value * .01f;
                break;
        }
        if (options.panel?.GetCapturingElement(PointerId.mousePointerId) != null)
            SchedulePose();
        else RenderPose();
    }

    private void InvalidateBox()
    {
        DropPoseTimer();
        groupReady = uniformGroup = false;
        priorMain = priorTwin = null;
        art = null;
        source = null;
        sourceStamp = null;
        sourcePair = null;
        transformMask = null;
        pair = nextPair = null;
        clearPair = linkedMask = null;
        box = default;
        forced = false;
        ResetPose();
        Repaint();
    }

    private bool FindPixels(bool warn)
    {
        if (doc == null || !doc.Editable) return false;
        if (doc.Multi) return FindGroup(warn);
        if (doc.Current.Art?.Projection != null) { if (warn) bar.ShowFeedback(ProjectedLayerHint); return false; }
        if (selection != null && doc.Current.Art?.IsText == true)
        {
            if (warn) bar.ShowFeedback("文字层仅支持整体变换，请取消选区或先应用图层为像素");
            return false;
        }
        if (doc.Current.Gradient != null)
        {
            if (warn) bar.ShowFeedback("请先应用或取消此图层的渐变");
            return false;
        }
        var data = doc.Current.Pixels;
        if (source != data || sourceStamp != doc.Current.Art || sourcePair != doc.Current.Pair)
        {
            source = data;
            sourceStamp = doc.Current.Art;
            sourcePair = doc.Current.Pair;
            pair = nextPair = null;
            art = selection == null ? doc.Current.Art : null;
            if (art != null)
            {
                transformMask = null;
                box = new Rect(art.Center - new Vector2(art.Width, art.Height) * .5f, new Vector2(art.Width, art.Height));
                ResetPose();
                return true;
            }
            transformMask = selection ?? editableUV;
            if (selection != null && editableUV != null)
            {
                transformMask = new bool[selection.Length];
                for (int i = 0; i < selection.Length; ++i) transformMask[i] = selection[i] && editableUV[i];
            }
            PreparePair();
            int w = doc.Width, h = doc.Height, l = w, r = -1, t = h, b = -1;
            if (data != null)
            {
                for (int y = 0; y < h; y++)
                {
                    int start = (h - y - 1) * w;
                    for (int x = 0; x < w; x++)
                    {
                        int i = start + x;
                        if (data[i].a == 0 || (transformMask != null && !transformMask[i])) continue;
                        if (x < l) l = x;
                        if (x > r) r = x;
                        if (y < t) t = y;
                        b = y;
                    }
                }
            }
            box = r < 0 ? default : Rect.MinMaxRect(l, t, r + 1, b + 1);
            ResetPose();
        }
        if (box.width > 0) return true;
        if (warn) bar.ShowFeedback(selection == null ? "当前图层没有可变换的像素" : "选区内没有可变换的像素");
        return false;
    }

    public void FreeTransform()
    {
        host.Focus();
        if (!Writable() || !FindPixels(true)) return;
        forced = true;
        Repaint();
    }

    private void Flip(bool horizontal)
    {
        if (!Writable() || !FindPixels(true)) return;
        bool instant = !HasDraft && !forced;
        if (horizontal) pose.FlipX = !pose.FlipX;
        else pose.FlipY = !pose.FlipY;
        RenderPose();
        if (instant) ApplyTransform();
    }

    private Vector2 Knob(float ratio)
    {
        var point = pose.Point(Vector2.down);
        var up = Rotate(Vector2.down, pose.Angle);
        var outer = point + up * (26 / ratio);
        var visible = host.contentRect;
        visible.xMin += 8; visible.yMin += 8; visible.xMax -= 8; visible.yMax -= 8;
        if (visible.Contains(ViewPoint(Bounds.position + outer * ratio))) return outer;
        // 贴图铺满画布时，把旋转柄移到框内。
        if (pose.Size.y * ratio < 55)
            return pose.Point(Vector2.up) - up * (26 / ratio);
        return point - up * (26 / ratio);
    }

    // 小图案的触点略向外移，保留中心用于拖动，不改变实际像素边界。
    private Vector2 Grip(int i, float ratio)
    {
        var padded = Vector2.Max(pose.Size, Vector2.one * (24 / ratio));
        return pose.Center + Rotate(Vector2.Scale(padded, Directions[i]) * .5f, pose.Angle);
    }

    private bool ShowHandle(int i, float ratio)
    {
        if ((i & 1) == 0) return true;
        return pose.Size.x * ratio >= 34 && pose.Size.y * ratio >= 34;
    }

    private int Hit(Vector2 p)
    {
        float ratio = Ratio;
        var delta = Rotate(p - pose.Center, -pose.Angle);
        if (ShowBox)
        {
            if ((p - Knob(ratio)).magnitude * ratio <= 10) return RotateHandle;
            if (delta.magnitude * ratio < 7) return MoveHandle;
            for (int i = 0; i < 8; ++i)
                if (ShowHandle(i, ratio) && (p - Grip(i, ratio)).magnitude * ratio <= 7) return i;
        }
        return Mathf.Abs(delta.x) <= pose.Size.x * .5f && Mathf.Abs(delta.y) <= pose.Size.y * .5f ? MoveHandle : -1;
    }

    private void BeginTransform(Vector2 local)
    {
        var p = ImagePoint(local);
        int hit = FindPixels(false) ? StampHit(p) : -1;
        if (hit < 0 && HasDraft) { ApplyTransform(); return; }
        if (!doc.Multi && Checked("自动选择图层") && Bounds.Contains(local) && (hit < 0 || hit == MoveHandle) && draft == null && !forced)
        {
            int idx = (doc.Height - 1 - Mathf.Clamp((int)p.y, 0, doc.Height - 1)) * doc.Width + Mathf.Clamp((int)p.x, 0, doc.Width - 1);
            for (int k = 0; k < doc.Layers.Count; ++k)
            {
                var item = doc.Layers[k];
                if (item.Hidden || item.Locked || item.Opacity == 0 || item.Visible == null || item.Visible[idx].a == 0) continue;
                doc.Select(k);
                hit = FindPixels(false) ? StampHit(p) : -1;
                break;
            }
        }
        if (!Writable() || !FindPixels(true) || hit < 0) return;
        handle = hit;
        startPose = pose;
        dragAxis = 0;
        origin = p;
        moving = true;
    }

    // 小幅抖动不决定方向。锁定后保持至松开 Shift 或本次拖动结束。
    private int dragAxis;
    private Vector2 ConstrainDrag(Vector2 delta, bool shift)
    {
        if (!shift || !Choice("move-axis", "自由移动")) { dragAxis = 0; return delta; }
        if (dragAxis == 0)
        {
            if (delta.sqrMagnitude * Ratio * Ratio < 4f) return Vector2.zero;
            dragAxis = Mathf.Abs(delta.x) >= Mathf.Abs(delta.y) ? 1 : 2;
        }
        return dragAxis == 1 ? new Vector2(delta.x, 0) : new Vector2(0, delta.y);
    }

    private void DragTransform(Vector2 p, bool shift)
    {
        var delta = p - origin;
        pose = startPose;
        if (handle == MoveHandle)
        {
            delta = ConstrainDrag(delta, shift);
            if (draggingTwin && art != null)
                delta -= 2 * Vector2.Dot(delta, art.Normal) * art.Normal;
            if (draggingTwin && pair != null && !partialTranslation) delta -= 2 * Vector2.Dot(delta, pair.Normal) * pair.Normal;
            pose.Center += RestrictMove(new Vector2(Mathf.Round(delta.x), Mathf.Round(delta.y)));
        }
        else if (handle == RotateHandle)
        {
            float angle = pose.Angle + Vector2.SignedAngle(origin - pose.Center, p - pose.Center);
            if (shift) angle = Mathf.Round(angle / 15) * 15;
            pose.Angle = Mathf.DeltaAngle(0, angle);
        }
        else
        {
            var dir = Directions[handle];
            var size = pose.Size;
            var change = Vector2.Scale(Rotate(delta, -pose.Angle), dir);
            if (uniformGroup || (handle & 1) == 0 && Checked("保持比例") != shift)
            {
                float factor = (handle & 1) == 0 ? 1 + Vector2.Dot(change, size) / size.sqrMagnitude :
                    1 + (dir.x != 0 ? change.x / size.x : change.y / size.y);
                float min = Mathf.Max(box.width / size.x, box.height / size.y) * .01f;
                float max = Mathf.Min(box.width / size.x, box.height / size.y) * 10;
                size *= Mathf.Clamp(factor, min, max);
            }
            else
            {
                size.x = Mathf.Clamp(size.x + change.x, box.width * .01f, box.width * 10);
                size.y = Mathf.Clamp(size.y + change.y, box.height * .01f, box.height * 10);
            }
            pose.Center += Rotate(Vector2.Scale(size - pose.Size, dir) * .5f, pose.Angle);
            pose.Size = size;
        }
        SchedulePose();
    }

    private void DrawTransform(Rect area)
    {
        if (!ShowBox || !FindPixels(false)) return;
        float ratio = area.width / doc.Width;
        Vector2 Point(int i) => ScreenPoint(area.position + pose.Point(Directions[i]) * ratio);
        Vector2 knob = ScreenPoint(area.position + Knob(ratio) * ratio);
        Color outline = new Color(.04f, .12f, .21f, .96f), blue = new Color(.28f, .71f, 1);
        for (int pass = 0; pass < 2; pass++)
        {
            Handles.color = pass == 0 ? outline : blue;
            float width = pass == 0 ? 3 : 1.5f;
            Handles.DrawAAPolyLine(width, Point(0), Point(2), Point(4), Point(6), Point(0));
            Handles.DrawAAPolyLine(width, Point(1), knob);
        }
        Vector2 center = ScreenPoint(area.position + pose.Center * ratio);
        void Dot(Vector2 p, float size, Color fill) =>
            EditorGUI.DrawRect(new Rect(p.x - size * .5f, p.y - size * .5f, size, size), fill);
        for (int i = 0; i < 8; i++)
        {
            if (!ShowHandle(i, ratio)) continue;
            var grip = ScreenPoint(area.position + Grip(i, ratio) * ratio);
            Dot(grip, 9, outline);
            Dot(grip, 7, moving && handle == i ? blue : Color.white);
        }
        Dot(center, 7, outline);
        Dot(center, 5, blue);
        Handles.color = outline;
        Handles.DrawSolidDisc(knob, Vector3.forward, 10);
        Handles.color = blue;
        Handles.DrawWireDisc(knob, Vector3.forward, 9.5f);
        if (RotateIcon) GUI.DrawTexture(new Rect(knob.x - 7, knob.y - 7, 14, 14), RotateIcon, ScaleMode.ScaleToFit);
        else Handles.DrawWireDisc(knob, Vector3.forward, 5);
        if (!inside || moving || pan) return;
        int hover = Hit(ImagePoint(cursor));
        if (hover < 0 && pair != null && Hit(PairToMain(ImagePoint(cursor))) == MoveHandle)
            hover = MoveHandle;
        if (hover < 0 && art?.Mirror == true && Hit(TwinToMain(ImagePoint(cursor), pose.Center)) == MoveHandle)
            hover = MoveHandle;
        if (hover < 0) return;
        MouseCursor pointer = MouseCursor.MoveArrow;
        if (hover == RotateHandle) pointer = MouseCursor.RotateArrow;
        else if (hover < 8)
        {
            int dir = (hover + Mathf.RoundToInt((viewAngle + pose.Angle) / 45) + 16) % 4;
            if (flipped) dir = (6 - dir) % 4;
            pointer = dir == 0 ? MouseCursor.ResizeUpLeft : dir == 1 ? MouseCursor.ResizeVertical :
                dir == 2 ? MouseCursor.ResizeUpRight : MouseCursor.ResizeHorizontal;
        }
        var mouse = screenCursor - host.contentRect.position;
        EditorGUIUtility.AddCursorRect(new Rect(mouse - Vector2.one * 6, Vector2.one * 12), pointer);
    }

    // 始终从 source 逆向采样，只清理前一次和本次覆盖的区域。
    private void RenderPose()
    {
        DropPoseTimer();
        SyncPose();
        if (art != null)
        {
            if (contentAlpha == art.Alpha && pose.Center == art.Center && pose.Size == art.Size && pose.Angle == art.Angle &&
                pose.FlipX == art.FlipX && pose.FlipY == art.FlipY) ClearDraft();
            else RenderStamp();
            return;
        }
        if (contentAlpha == 100 && !pose.FlipX && !pose.FlipY && pose.Size == box.size && pose.Center == box.center && Mathf.Abs(pose.Angle) < .001f)
        {
            ClearDraft();
            return;
        }
        if (doc.Multi) { RenderGroup(); return; }
        if (pair != null) { RenderPair(); return; }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        int w = doc.Width, h = doc.Height;
        float angle = pose.Angle * Mathf.Deg2Rad, c = Mathf.Cos(angle), s = Mathf.Sin(angle);
        float rx = (Mathf.Abs(c) * pose.Size.x + Mathf.Abs(s) * pose.Size.y) * .5f;
        float ry = (Mathf.Abs(s) * pose.Size.x + Mathf.Abs(c) * pose.Size.y) * .5f;
        int left = Mathf.Clamp(Mathf.FloorToInt(pose.Center.x - rx), 0, w);
        int right = Mathf.Clamp(Mathf.CeilToInt(pose.Center.x + rx), 0, w);
        int top = Mathf.Clamp(Mathf.FloorToInt(pose.Center.y - ry), 0, h);
        int bottom = Mathf.Clamp(Mathf.CeilToInt(pose.Center.y + ry), 0, h);
        if (draft == null)
        {
            draft = (Color32[])source.Clone();
            DraftChanged?.Invoke();
            dirty = new RectInt((int)box.x, (int)box.y, (int)box.width, (int)box.height);
        }
        int l = Math.Min(left, dirty.xMin), r = Math.Max(right, dirty.xMax);
        int t = Math.Min(top, dirty.yMin), b = Math.Max(bottom, dirty.yMax);
        for (int y = dirty.yMin; y < dirty.yMax; ++y)
        {
            int i = (h - 1 - y) * w + dirty.xMin;
            if (transformMask == null) Array.Clear(draft, i, dirty.width);
            else for (int end = i + dirty.width; i < end; ++i) draft[i] = transformMask[i] ? default : source[i];
        }
        dirty = new RectInt(left, top, right - left, bottom - top);
        float ax = (pose.FlipX ? -box.width : box.width) / pose.Size.x;
        float ay = (pose.FlipY ? -box.height : box.height) / pose.Size.y;
        float ox = box.center.x, oy = box.center.y;
        Vector2 center = pose.Center;
        var protectedUV = editableUV;
        LgcStudioDocument.Rows(dirty, y =>
        {
            int row = (h - 1 - y) * w;
            float dy = y + .5f - center.y;
            for (int x = left; x < right; x++)
            {
                float dx = x + .5f - center.x;
                if (protectedUV != null && !protectedUV[row + x]) continue;
                float sx = ox + ax * (c * dx + s * dy);
                float sy = oy + ay * (c * dy - s * dx);
                if (sx < 0 || sy < 0 || sx >= w || sy >= h) continue;
                var sample = LgcStudioDocument.Sample(source, w, h, sx - .5f, h - sy - .5f, transformMask);
                sample.a = (byte)((sample.a * contentAlpha + 50) / 100);
                if (transformMask == null) draft[row + x] = sample;
                else if (sample.a > 0) draft[row + x] = LgcStudioDocument.Over(draft[row + x], sample, 1);
            }
        });
        doc.ShowDraft(draft, new RectInt(l, h - b, r - l, b - t));
        lastPoseTime = timer.Elapsed.TotalSeconds;
        if (bar.Live) SceneView.RepaintAll();
        Repaint();
    }

    private void ClearDraft()
    {
        if (HasDraft)
        {
            batch = null;
            draft = null;
            DraftChanged?.Invoke();
            doc.Refresh();
            if (bar.Live) SceneView.RepaintAll();
        }
        Repaint();
    }

    public bool PendingPixels => HasDraft || deferredPose;
    public bool HasTransform => PendingPixels || forced || moving;
    public void CancelTransform()
    {
        DropPoseTimer();
        if (moving) Stop();
        forced = false;
        ClearDraft();
        ResetPose();
    }

    public void ApplyTransform()
    {
        FlushPose();
        if (moving) Stop();
        forced = false;
        if (batch != null)
        {
            var layers = batch;
            batch = null;
            if (selection != null) ClearSelection();
            InvalidateBox();
            doc.CommitBatch(layers);
            return;
        }
        if (draft == null) { Repaint(); return; }
        var result = draft;
        draft = null;
        var asset = StampResult();
        var projected = nextPair;
        if (selection != null) ClearSelection();
        if (asset == null && doc.Current.Art != null && projected == null) bar.ShowFeedback("已转为像素图层，可撤销恢复盖印联动");
        InvalidateBox();
        doc.CommitDraft(result, asset, projected);
    }

    public void LayerSwitched()
    {
        ClearFillHover();
        linePixels = null;
        if (!HasTransform) InvalidateBox();
    }

    public void SwitchPanel()
    {
        ClearFillHover();
        Stop();
        CancelPolygon();
        directionStep = 0;
    }

    public void FinishOperation()
    {
        Stop();
        CancelPolygon();
        ApplyTransform();
    }
}
#endif
