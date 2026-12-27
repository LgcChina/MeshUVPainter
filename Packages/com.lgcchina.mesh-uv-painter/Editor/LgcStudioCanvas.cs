#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ColorField = UnityEditor.UIElements.ColorField;

internal sealed partial class LgcStudioCanvas
{
    private readonly VisualElement host;
    private readonly VisualElement hint;
    private Color? backdrop;
    private readonly VisualElement picture;
    private readonly IMGUIContainer surface;
    private readonly LgcStudioTopBar bar;
    private readonly LgcStudioToolOptions options;
    private readonly Func<string> tool;
    private LgcStudioDocument doc;
    private LgcStudioTarget target;
    private LgcStudioMask mask;
    private int margin, island;
    public Func<int> RightButton;
    public Func<string, bool> ScreenSize;
    private int pressedMask;
    private int capture = -1;
    private bool drawing, pan, moving, inside, erase;
    private Vector2 cursor, last, origin, offset;
    private float zoom = 1, radius, opacity, hardness;
    private Color32 color;
    private Color32[] initial;
    private byte[] strength;

    public LgcStudioCanvas(VisualElement host, LgcStudioTopBar bar, LgcStudioToolOptions options, Func<string> tool, Action<string> fileCommand)
    {
        this.host = host;
        this.bar = bar;
        this.options = options;
        this.tool = tool;
        host.focusable = true;
        hint = new VisualElement { name = "canvas-hint", pickingMode = PickingMode.Ignore };
        hint.Add(new Label("将模型拖入此处") { name = "drop-title", pickingMode = PickingMode.Ignore });
        hint.Add(new Label("自动读取模型 UV 和主色贴图") { pickingMode = PickingMode.Ignore });
        var actions = new VisualElement { name = "start-actions", pickingMode = PickingMode.Ignore };
        foreach (string action in new[] { "新建空白画布", "打开已有工程", "恢复暂存" })
            actions.Add(new Button(() => fileCommand(action)) { name = action, text = action });
        hint.Add(actions);
        host.Add(hint);
        picture = new VisualElement { name = "paint-picture", pickingMode = PickingMode.Ignore };
        picture.generateVisualContent += DrawPicture;
        host.Add(picture);
        surface = new IMGUIContainer(Draw) { name = "paint-surface", pickingMode = PickingMode.Ignore, focusable = false };
        host.Add(surface);
        bar.DropZone(host, () => !Projecting);
        host.RegisterCallback<PointerDownEvent>(Down);
        host.RegisterCallback<PointerMoveEvent>(Move);
        host.RegisterCallback<PointerUpEvent>(evt =>
        {
            if (evt.pointerId != capture) return;
            bool moved = (Vector2)evt.localPosition != screenCursor;
            Track(evt.localPosition, evt.altKey, evt.shiftKey);
            if (turning) Turn(evt.localPosition, evt.shiftKey);
            if (moving && moved) DragTransform(ImagePoint(cursor), evt.shiftKey);
            if (sampling) SampleColor();
            if (selecting) shapeShift = evt.shiftKey;
            Stop();
        });
        host.RegisterCallback<KeyDownEvent>(evt => ShiftDrag(evt.keyCode, true));
        host.RegisterCallback<KeyUpEvent>(evt => ShiftDrag(evt.keyCode, false));
        host.RegisterCallback<PointerCancelEvent>(_ => Stop());
        host.RegisterCallback<PointerCaptureOutEvent>(_ => Stop());
        host.RegisterCallback<PointerLeaveEvent>(_ => { inside = false; ClearFillHover(); Repaint(); });
        host.RegisterCallback<WheelEvent>(Wheel);
        host.RegisterCallback<GeometryChangedEvent>(_ => ViewChanged());
        bar.ResetRequested += () => { if (In3D) viewport.Frame(true); else Reset(); };
        bar.Q<Button>("flip-view").clicked += FlipView;
        bar.ShowUV.RegisterValueChangedCallback(_ => Repaint());
        options.Q<ColorField>("uv-color").RegisterValueChangedCallback(_ => Repaint());
        options.Q<LgcStudioNumber>("uv-opacity").Changed += _ => Repaint();
        ConfigureGradient();
        ConfigureTransform();
        ConfigureSelection();
        ConfigureUV();
        ConfigureMirror();
    }

    public void Bind(LgcStudioDocument value, LgcStudioTarget model)
    {
        ReleaseFillPreview();
        Set3D(false);
        if (doc != value || target != model) viewport?.ForgetView();
        Stop();
        CancelTransform();
        ClearSelection();
        if (doc != null) doc.BeforeLayerChange -= ApplyTransform;
        linePixels = null;
        ReleaseModifiers();
        doc = value;
        if (doc != null) doc.BeforeLayerChange += ApplyTransform;
        overlay = null;
        target = model;
        SyncAxis();
        target?.SetCurrentOnly(Checked("仅显示当前材质UV"));
        mask = null;
        ResetUV();
        SyncGradient();
        strength = null;
        ReleaseBuffers();
        hint.style.display = doc == null ? DisplayStyle.Flex : DisplayStyle.None;
        picture.style.display = doc == null ? DisplayStyle.None : DisplayStyle.Flex;
        surface.style.display = doc == null ? DisplayStyle.None : DisplayStyle.Flex;
        SyncViewButtons();
        Reset();
        // Unity 在面板没有焦点元素时把键盘事件交给窗口外层，首次绑定后让画布直接接收快捷键。
        if (doc != null && host.focusController?.focusedElement == null) host.Focus();
    }

    public void ResetProjectTools()
    {
        directionStep = 0;
        hasLine = false;
        options.ResetProjectTools();
        SyncAxis();
    }

    public void SetBackdrop(Color? value)
    {
        backdrop = value;
        Repaint();
    }

    public bool Busy => Projecting || modelStroke || capture >= 0 || drawing || moving || selecting || gradientDragging || axisDrag >= 0 || PendingPixels;
    private bool framed;
    public void Reset()
    {
        if (capture >= 0) return;
        framed = flipped = false;
        viewAngle = 0;
        offset = Vector2.zero;
        zoom = 1;
        ViewChanged();
    }

    public void ToggleFocus()
    {
        if (doc == null || capture >= 0) return;
        if (framed) { Reset(); return; }
        int w = doc.Width, h = doc.Height;
        var min = new Vector2(float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector2(float.NegativeInfinity, float.NegativeInfinity);
        void Include(Vector2 p) { min = Vector2.Min(min, p); max = Vector2.Max(max, p); }

        if ((HasTransform || doc.Multi && FindPixels(false)) && pose.Size.x > 0)
        {
            for (int i = 0; i < Directions.Length; i += 2) Include(pose.Point(Directions[i]));
        }
        else if (pickedUV != null && pickedUV.Length > 0 && (tool() == "UV操作" || selection == null))
        {
            foreach (int index in pickedUV)
            {
                var uv = target.UV[index];
                Include(new Vector2(uv.x * w, (1 - uv.y) * h));
            }
        }
        else if (selection != null)
        {
            foreach (var point in edges) Include(point);
        }
        else
        {
            var image = doc.Current.Hidden ? null : doc.LayerImage(doc.Current);
            if (image != null)
                for (int y = 0; y < h; y++)
                {
                    int row = (h - 1 - y) * w, l = 0, r = w - 1;
                    while (l < w && image[row + l].a == 0) l++;
                    if (l == w) continue;
                    while (r > l && image[row + r].a == 0) r--;
                    Include(new Vector2(l, y));
                    Include(new Vector2(r + 1, y + 1));
                }
        }
        var panel = host.contentRect;
        if (max.x < min.x || panel.width <= 24 || panel.height <= 24)
        { bar.ShowFeedback("没有可聚焦的内容"); return; }
        float fit = Mathf.Min((panel.width - 24) / w, (panel.height - 24) / h);
        var u = ViewDelta(new Vector2(max.x - min.x, 0));
        var v = ViewDelta(new Vector2(0, max.y - min.y));
        float scale = Mathf.Min((panel.width - 24) / Mathf.Max(1, Mathf.Abs(u.x) + Mathf.Abs(v.x)),
            (panel.height - 24) / Mathf.Max(1, Mathf.Abs(u.y) + Mathf.Abs(v.y)));
        zoom = Mathf.Clamp(scale / Mathf.Max(.001f, fit), .2f, 32f);
        offset = ViewDelta(new Vector2(w, h) - min - max) * (.5f * Ratio);
        framed = true;
        ViewChanged();
    }
    public void Repaint()
    {
        if (In3D) viewport.Invalidate();
        picture.MarkDirtyRepaint();
        surface.MarkDirtyRepaint();
    }

    private int Number(string key) => options.Q<LgcStudioNumber>(key).Value;
    private bool Checked(string key) => options.Q<Toggle>(key).value;
    private bool Choice(string key, string value) => options.Q(key).Q<Button>(value).ClassListContains("selected");
    private Rect Bounds
    {
        get
        {
            var panel = host.contentRect;
            float fit = Mathf.Min((panel.width - 24) / doc.Width, (panel.height - 24) / doc.Height);
            var size = new Vector2(doc.Width, doc.Height) * (Mathf.Max(.001f, fit) * zoom);
            return new Rect(panel.center + offset - size * .5f, size);
        }
    }
    private Vector2 Pixel(Vector2 point)
    {
        var rect = Bounds;
        return new Vector2((point.x - rect.x) * doc.Width / rect.width, (rect.yMax - point.y) * doc.Height / rect.height);
    }

    private void Draw()
    {
        if (doc == null || Event.current.type != EventType.Repaint || !doc.Preview) return;
        var area = Bounds;
        area.position -= host.contentRect.position;
        drawView = ViewMatrix(area.center);
        var prev = Handles.color;
        if (bar.ShowUV.value && target != null && target.Mesh)
        {
            if (overlay == null) overlay = new LgcMeshUVOverlayDrawer(target.UV);
            overlay.SetTriangles(visibleUV ?? target.Active, onlyVisible ? null : target.Other, pickedUV);
            overlay.Draw(area, options.Q<ColorField>("uv-color").value, Number("uv-opacity") / 100f, PaintingBoundary(), drawView);
        }
        if (Projecting)
        {
            DrawSelection(area);
            Handles.color=prev;
            return;
        }
        DrawAxis(area);
        DrawGradient(area);
        DrawSelection(area);
        if (tool() == "选择") { DrawTransform(area); DrawDirection(area); }
        if (inside && !pan && !drawing && (rotationKey != KeyCode.None || turning || CanSample && (altHeld || sampling)))
        {
            var mouse = screenCursor - host.contentRect.position;
            EditorGUIUtility.AddCursorRect(new Rect(mouse - Vector2.one * 7, Vector2.one * 14),
                turning || rotationKey != KeyCode.None ? MouseCursor.RotateArrow : MouseCursor.ArrowPlus);
            if (!turning && rotationKey == KeyCode.None) DrawSample(mouse);
        }
        else if (inside && !pan && (tool() == "画笔" || tool() == "橡皮"))
        {
            Vector2 point = screenCursor - host.contentRect.position;
            if (!drawing && shiftHeld && CanLine && Bounds.Contains(cursor)) DrawLineHint(area);
            float r = Radius(tool() == "橡皮" ? "eraser" : "brush") * area.width / doc.Width;
            Handles.color = new Color(0, 0, 0, .75f);
            Handles.DrawWireDisc(point, Vector3.forward, r + 1);
            Handles.color = Color.white;
            Handles.DrawWireDisc(point, Vector3.forward, r);
        }
        Handles.color = prev;
    }

    private void Wheel(WheelEvent evt)
    {
        if (doc == null || capture != -1) return;
        float next = Mathf.Clamp(zoom * Mathf.Pow(1.1f, -evt.delta.y), .2f, 32f);
        offset += (evt.localMousePosition - Bounds.center) * (1 - next / zoom);
        zoom = next;
        screenCursor = evt.localMousePosition;
        evt.StopPropagation();
        ViewChanged();
    }

    private float Radius(string prefix)
    {
        float units = (ScreenSize?.Invoke(prefix) ?? true) ? doc.Width / Bounds.width : 1;
        return Mathf.Clamp(Number(prefix + "-size") * units * .5f, .5f, Mathf.Max(doc.Width, doc.Height));
    }

    private bool Writable()
    {
        if (doc != null && doc.Editable) return true;
        bar.ShowFeedback(doc == null ? "请先拖入模型或打开工程" : doc.Current.Locked ? "底图已锁定，请新建或选择绘制层" : "图层已被隐藏，请切换或显示图层后操作");
        return false;
    }

    private bool PixelWritable()
    {
        if (!Writable()) return false;
        if (doc.Current.Art?.Projection != null) { bar.ShowFeedback(ProjectedLayerHint); return false; }
        if (doc.Current.Art?.IsText != true) return true;
        bar.ShowFeedback("文字层受保护，请右键图层选择“应用图层为像素”后再绘画");
        return false;
    }

    private void Down(PointerDownEvent evt)
    {
        if (capture != -1 || doc == null || !host.enabledInHierarchy) return;
        Track(evt.localPosition, evt.altKey, evt.shiftKey);
        int right = evt.button == 1 ? RightButton?.Invoke() ?? 0 : 0;
        bool panning = evt.button == 2 || right == 2;
        if (!panning && Projecting)
        {
            evt.StopPropagation(); evt.PreventDefault(); return;
        }
        bool rotateView = evt.button == 0 && rotationKey != KeyCode.None;
        if (!rotateView && !panning && ((evt.button != 0 && right != 1) || ((right == 1 || tool() != "选择" && tool() != "选区") && !Bounds.Contains(cursor)))) return;
        pressedMask = 1 << evt.button;
        host.Focus();
        evt.StopPropagation();
        evt.PreventDefault();
        if (panning) { pan = true; last = screenCursor; }
        else if (rotateView) { turning = true; turnStart = screenCursor; turnAngle = viewAngle; }
        else if (evt.button == 0 && evt.altKey && CanSample) { sampling = true; SampleColor(); }
        else if (right == 1)
        {
            CancelPolygon();
            if (!PixelWritable()) return;
            ApplyTransform();
            StartPaint(Pixel(cursor), true);
        }
        else if (BeginAxis(cursor)) { }
        else if (tool() == "选择" && PickDirection(cursor)) { }
        else
        {
            if (tool() != "选择" && tool() != "选区" && tool() != "UV操作" && !PixelWritable()) return;
            if (tool() != "选择" && HasTransform) ApplyTransform();
            if (tool() == "UV操作") BeginUV(evt);
            else if (tool() == "选择") BeginTransform(cursor);
            else if (tool() == "选区") StartSelection(evt);
            else if (tool() == "渐变") BeginGradient(Pixel(cursor));
            else if (CanSample)
            {
                var point = Pixel(cursor);
                if (evt.shiftKey && CanLine)
                {
                    StartPaint(linePoint);
                    if (drawing) { Stroke(point); EndStroke(); }
                }
                else StartPaint(point);
            }

        }
        Repaint();
        if (turning || sampling || pan || drawing || moving || selecting || gradientDragging || axisDrag >= 0)
        {
            capture = evt.pointerId;
            host.CapturePointer(capture);
        }
    }

    private void ShiftDrag(KeyCode key, bool held)
    {
        if (key != KeyCode.LeftShift && key != KeyCode.RightShift) return;
        if (selecting && !lasso && !pickingUV) { shapeShift = held; Repaint(); }
        if (moving && handle == MoveHandle) DragTransform(ImagePoint(cursor), held);
    }

    private void Move(PointerMoveEvent evt)
    {
        if (doc == null) return;
        Track(evt.localPosition, evt.altKey, evt.shiftKey);
        if (inside && !evt.altKey && rotationKey==KeyCode.None && CanHighlight) HoverFill(Pixel(cursor));
        else ClearFillHover();
        if (capture == evt.pointerId)
        {
            if ((evt.pressedButtons & pressedMask) == 0) { Stop(); return; }
            if (pan) { offset += screenCursor - last; last = screenCursor; cursor = Unview(screenCursor); }
            if (turning) Turn(screenCursor, evt.shiftKey);
            if (sampling) SampleColor();
            if (selecting) shapeShift = evt.shiftKey;
            if (selecting && lasso) TraceLasso();
            if (drawing) SmoothStroke(Pixel(cursor));
            if (axisDrag >= 0) MoveAxis(cursor);
            if (gradientDragging) MoveGradient(Pixel(cursor));
            if (moving) DragTransform(ImagePoint(cursor), evt.shiftKey);
            evt.StopPropagation();
        }
        Repaint();
    }

    public void Stop()
    {
        viewport?.Stop();
        int id = capture;
        capture = -1;
        turning = sampling = false;
        if (drawing) EndStroke();
        if (selecting) EndSelection();
        if (gradientDragging) EndGradient();
        FlushPose();
        axisDrag = -1;
        pan = drawing = moving = false;
        initial = null;
        if (id >= 0 && host.HasPointerCapture(id)) host.ReleasePointer(id);

        Repaint();
    }

    private bool limit, symmetric, alphaLock, reflecting;
    private bool MirrorEnabled => Checked("启用对称绘画") && options.Q<Button>("锁定轴").ClassListContains("selected");
    private void TagPaint(int i)
    {
        var link = doc.Current.Pair;
        if (link == null) return;
        if (doc.Current.Pixels[i].a == 0) link.Tags[i] = 0;
        else if (symmetric && !erase && !link.Translation.HasValue) link.Tags[i] = (byte)(reflecting ? 2 : 1);
        else if (!erase && !alphaLock) link.Tags[i] = 0;
    }
    private int oppositeIsland;
    private void StartPaint(Vector2 p, bool rightErase = false)
    {
        erase = rightErase || tool() == "橡皮";
        bool fill = !rightErase && (tool() == "填充" || (erase && Choice("eraser-mode", "整岛擦除")));
        string prefix = erase ? "eraser" : fill ? "fill" : "brush";
        color = options.Q<ColorField>("brush-color").value;
        opacity = Number(prefix + "-opacity") / 100f;
        if (opacity <= 0) return;
        limit = target != null && Checked("UV 边界限制");
        bool byIsland = fill && (erase || Choice("fill-scope", "按UV边界"));
        if (byIsland && target == null) { bar.ShowFeedback("请先绑定带 UV 的模型"); return; }
        int idx = Mathf.Clamp((int)p.y, 0, doc.Height - 1) * doc.Width + Mathf.Clamp((int)p.x, 0, doc.Width - 1);
        bool region = fill && !erase && Choice("fill-scope", "按框选范围");
        if (region && selection == null) { bar.ShowFeedback("请先框选绘画范围"); return; }
        if (selection != null && !selection[idx]) { bar.ShowFeedback("请在选区内落笔"); return; }
        island = 0;
        if (limit || byIsland || HasUVRules)
        {
            int expansion = limit ? Number("uv-expand") : 0;
            EnsureMask(expansion);
            if (byIsland || (limit && !region && Checked("孤岛隔离"))) island = mask.Id[idx];
            if ((limit || byIsland) && mask.Id[idx] == 0) { bar.ShowFeedback("请在 UV 内落笔，或关闭 UV 边界限制"); return; }
        }
        if (HasUVRules && !CanPaintUV(idx)) { bar.ShowFeedback("当前 UV 不允许绘画"); return; }
        symmetric = MirrorEnabled;
        reflecting = false;
        alphaLock = !erase && !fill && Checked("锁定透明像素");
        if (alphaLock && doc.Current.Pixels == null) { bar.ShowFeedback("当前图层没有可绘制的像素"); return; }
        int opposite = MirrorPixel(idx);
        oppositeIsland = symmetric && island > 0 && opposite >= 0 ? mask.Id[opposite] : 0;
        initial = doc.Current.Pixels;
        if (erase && initial == null) return;
        bool byPaint = fill && !erase && Choice("fill-scope", "按绘制内容");
        if (byPaint && (initial == null || initial[idx].a == 0)) { bar.ShowFeedback("请点击已有绘制内容"); return; }
        if (doc.Current.Art != null) bar.ShowFeedback("已转为像素图层，可撤销恢复盖印联动");
        var link = doc.Current.Pair;
        if (symmetric && !erase)
        {
            var pos = new Vector2(axisOrigin.x, doc.Height - axisOrigin.y);
            var normal = new Vector2(axisNormal.x, -axisNormal.y);
            if (link != null && (link.Axis != pos || link.Normal != normal))
            { bar.ShowFeedback("请先应用当前对称，或新建图层使用另一条轴"); return; }
            if (link == null) link = new LgcStudioDocument.Symmetry { Axis = pos, Normal = normal, Tags = new byte[doc.Width * doc.Height] };
            else link = link.Copy();
        }
        else link = null;
        doc.BeginPixels(link);
        if (fill)
        {
            var visited = new bool[doc.Width * doc.Height];
            Fill(idx, byIsland || region, byPaint, visited);
            if (symmetric && !region && opposite >= 0 && (!byIsland || oppositeIsland > 0))
            {
                island = oppositeIsland;
                reflecting = true;
                Fill(opposite, byIsland, byPaint, visited);
            }
            doc.Refresh();
            doc.EndPixels();
            initial = null;
            return;
        }
        drawing = true;
        smooth = Number(prefix + "-smooth") * .01f;
        last = p;
        radius = Radius(prefix);
        hardness = Number(prefix + "-hardness") / 100f;
        if (strength == null) strength = new byte[doc.Width * doc.Height];
        else Array.Clear(strength, 0, strength.Length);
        Stroke(p);
    }

    private bool Allowed(int i) => (selection == null || selection[i]) && (island == 0 || mask.Id[i] == island) && (!limit || mask.Id[i] > 0) && (!HasUVRules || CanPaintUV(i));

    private void Stroke(Vector2 to)
    {
        var from = last;
        last = to;
        reflecting = false;
        StrokeSegment(from, to);
        if (!symmetric) return;
        int primary = island;
        island = oppositeIsland;
        reflecting = true;
        StrokeSegment(Reflect(from), Reflect(to));
        island = primary;
    }

    private void StrokeSegment(Vector2 from, Vector2 to)
    {
        int w = doc.Width, h = doc.Height;
        int left = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(from.x, to.x) - radius - 1));
        int bottom = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(from.y, to.y) - radius - 1));
        int right = Mathf.Min(w, Mathf.CeilToInt(Mathf.Max(from.x, to.x) + radius + 1));
        int top = Mathf.Min(h, Mathf.CeilToInt(Mathf.Max(from.y, to.y) + radius + 1));
        if (right <= left || top <= bottom) return;
        var v = to - from;
        float inverse = 1f / Mathf.Max(v.sqrMagnitude, 1e-8f);
        var pixels = doc.Current.Pixels;
        float feather = Mathf.Max(1f, radius * (1 - hardness));
        var rect = new RectInt(left, bottom, right - left, top - bottom);
        if (alphaLock || !ComputeStroke(rect, from, to, feather)) StrokeCPU(rect, from, v, inverse, feather, pixels);
        doc.Refresh(rect);
        if (bar.Live) SceneView.RepaintAll();
        Repaint();
    }

    private void StrokeCPU(RectInt rect, Vector2 from, Vector2 v, float inverse, float feather, Color32[] pixels)
    {
        int w = doc.Width, left = rect.x, right = rect.xMax, bottom = rect.y, top = rect.yMax;
        for (int y = bottom; y < top; ++y)
            for (int x = left; x < right; ++x)
            {
                int i = y * w + x;
                if (!Allowed(i)) continue;
                float dx = x + .5f - from.x, dy = y + .5f - from.y;
                float t = Mathf.Clamp01((dx * v.x + dy * v.y) * inverse);
                dx -= v.x * t;
                dy -= v.y * t;
                float alpha = Mathf.Clamp01((radius + .5f - Mathf.Sqrt(dx * dx + dy * dy)) / feather);
                byte coverage = (byte)Mathf.RoundToInt(255 * alpha * opacity);
                if (coverage <= strength[i]) continue;
                strength[i] = coverage;
                PaintPixel(i,coverage,pixels);
            }
    }

    private void PaintPixel(int i,byte coverage,Color32[] pixels)
    {
        var before = initial == null ? default : initial[i];
        if (erase)
        {
            before.a = (byte)((before.a * (255 - coverage) + 127) / 255);
            pixels[i] = before.a == 0 ? default : before;
        }
        else if (alphaLock)
        {
            if (before.a == 0) return;
            Color32 ink = Color32.Lerp(before, color, coverage * color.a / 65025f);
            ink.a = before.a;
            pixels[i] = ink;
        }
        else pixels[i] = LgcStudioDocument.Over(before, color, coverage / 255f);
        TagPaint(i);
    }

    private void Fill(int seed, bool whole, bool byPaint, bool[] visited)
    {
        var dst = doc.Current.Pixels;
        if (visited[seed] || !Allowed(seed)) return;
        Color32 start = initial == null ? default : initial[seed];
        void Write(int i)
        {
            visited[i] = true;
            dst[i] = erase ? Erased(dst[i], opacity) : LgcStudioDocument.Over(dst[i], color, opacity);
            TagPaint(i);
        }
        if (whole)
        {
            for (int i = 0; i < dst.Length; ++i)
                if (!visited[i] && Allowed(i)) Write(i);
            return;
        }
        // 连通内容只看非透明度；相同颜色模式保留精确的 RGBA 四邻域填充。
        var queue = new int[dst.Length];
        int tail = 0;
        void Visit(int i)
        {
            if (visited[i] || !Allowed(i) || (byPaint ? dst[i].a == 0 : !dst[i].Equals(start))) return;
            Write(i);
            queue[tail++] = i;
        }
        Visit(seed);
        int w = doc.Width;
        for (int head = 0; head < tail; head++)
        {
            int i = queue[head], x = i % w;
            if (x > 0) Visit(i - 1);
            if (x < w - 1) Visit(i + 1);
            if (i >= w) Visit(i - w);
            if (i < dst.Length - w) Visit(i + w);
        }
    }

    private static Color32 Erased(Color32 before, float amount)
    {
        before.a = (byte)Mathf.RoundToInt(before.a * (1 - Mathf.Clamp01(amount)));
        return before.a == 0 ? default : before;
    }
}
#endif
