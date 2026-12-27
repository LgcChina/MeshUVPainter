#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;
using static LgcStudioLocale;

// 独立的透视 / 正交视口。预览、拾取和投影共用同一份已变形、保留场景朝向的网格。
internal sealed partial class LgcStudioViewport : VisualElement, IDisposable
{
    internal const string Controls = "右键 + WASD 飞行 · 滚轮调速 · Q/E 升降 · Shift 加速 · Alt + 左键绕视 · F 聚焦";
    private readonly IMGUIContainer image;
    private readonly LgcStudioTopBar bar;
    private PreviewRenderUtility preview;
    private Material material;
    private Mesh mesh;
    private LgcStudioTarget target;
    private LgcStudioDocument document;
    private Vector3[] vertices;
    private int[] faces;
    private Vector3 pivot;
    private Quaternion rotation = Quaternion.Euler(0, 180, 0);
    private int pointer = -1, button;
    private Vector2 last;
    private bool dirty;
    private Texture frame;
    public Func<Texture2D> CheckerTexture;
    public bool Active => mesh != null;
    // 相机参数不依赖临时网格。Active 是本次绑定的完整面数组，隐藏部分面不会改变它。
    private int[] viewScope;
    public void ForgetView() => viewScope = null;
    private int[] visibleSource;
    public bool SameFaces(int[] value) => value == visibleSource;
    private float Units => 2 * halfHeight / Mathf.Max(1, contentRect.height);

    public LgcStudioViewport(LgcStudioTopBar bar)
    {
        this.bar = bar;
        name = "model-view";
        focusable = true;
        style.display = DisplayStyle.None;
        image = new IMGUIContainer(Draw) { pickingMode = PickingMode.Ignore, focusable = false };
        image.style.flexGrow = 1;
        Add(image);
        BuildBrushRing();
        BuildProjectionBox();
        BuildCompass();
        Add(speedLabel);
        HideSpeedLabel();
        bar.DropZone(this, () => !Projecting);
        RegisterCallback<GeometryChangedEvent>(e => { if (Active) Invalidate(); });
        RegisterCallback<PointerDownEvent>(Down);
        RegisterCallback<PointerMoveEvent>(Move);
        RegisterCallback<PointerLeaveEvent>(_=>ClearHover?.Invoke());
        RegisterCallback<PointerUpEvent>(e =>
        {
            if (e.pointerId != pointer || (e.pressedButtons & (1 << button)) != 0) return;
            var point = (Vector2)e.localPosition;
            if (painting && point!=last) PaintTo(point);
            if (drag != BoxDrag.None && point != last) DragBox(point,e.shiftKey);
            bool apply = button == 0 && e.button == 0 && !e.altKey && drag == BoxDrag.Background &&
                !dragMoved && contentRect.Contains(point);
            Stop();
            if (apply) EndProjection(true);
        });
        RegisterCallback<PointerCaptureOutEvent>(_ => Stop());
        RegisterCallback<PointerCancelEvent>(_ => Stop());
        RegisterCallback<WheelEvent>(e => { if (Active && !painting && drag == BoxDrag.None) Zoom(e.localMousePosition, e.delta.y * .045f); e.StopPropagation(); });
    }

    public void Open(LgcStudioTarget source, LgcStudioDocument doc, int[] visible, float aspect)
    {
        Dispose();
        try
        {
            target = source;
            document = doc;
            if (visible.Length == 0) throw new InvalidOperationException(T("当前没有可见的 UV 面"));
            var shader = Shader.Find("Hidden/LGC/MeshUVPainter/Surface");
            if (!shader || !shader.isSupported) throw new InvalidOperationException(T("无法创建模型预览"));
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, mainTexture = doc.Preview };
            mesh = new Mesh { name = "LGC Studio Surface", hideFlags = HideFlags.HideAndDontSave };
            visibleSource = visible;
            BuildModel(source,visible,mesh,out vertices,out faces);
            preview = new PreviewRenderUtility();
            var cam = preview.camera;
            cam.fieldOfView = Fov;
            cam.nearClipPlane = LgcStudioProjector.Near;
            cam.farClipPlane = LgcStudioProjector.Far;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.allowHDR = false;
            if (viewScope != source.Active)
            {
                orthographic = false;
                rotation = Quaternion.Euler(0,180,0);
                Fit(aspect);
                viewScope = source.Active;
            }
            else Invalidate(); // 沿用 pivot、rotation、distance，用最新贴图和蒙皮姿态重绘。
            style.display = DisplayStyle.Flex;
            Focus();
        }
        catch { Dispose(); throw; }
    }

    // 预览与离线高清输出共用坐标系；输入 mesh 只能是工具创建的临时对象。
    internal static void BuildModel(LgcStudioTarget source, int[] visible, Mesh mesh, out Vector3[] vertices, out int[] faces)
    {
        var renderer = source.Renderer;
        var input = source.Mesh;
        if (renderer is SkinnedMeshRenderer skin && (skin.sharedMesh.bindposeCount != 0 || skin.sharedMesh.blendShapeCount != 0))
        {
            skin.BakeMesh(mesh, false);
            input = mesh;
        }
        vertices = input.vertices;
        var normals = input.normals;
        if (vertices.Length != source.UV.Length) throw new InvalidOperationException(T("请重新拖入模型"));
        // 保留 FBX 导入轴修正、骨骼方向与父级缩放，只去掉场景平移。
        var matrix = renderer.transform.localToWorldMatrix;
        matrix.SetColumn(3, new Vector4(0, 0, 0, 1));
        var normalMatrix = matrix.inverse.transpose;
        for (int i = 0; i < vertices.Length; i++)
        {
            vertices[i] = matrix.MultiplyPoint3x4(vertices[i]);
            if (normals.Length == vertices.Length) normals[i] = normalMatrix.MultiplyVector(normals[i]).normalized;
        }
        faces = (int[])visible.Clone();
        if (matrix.determinant < 0)
            for (int i = 0; i < faces.Length; i += 3) (faces[i], faces[i+1]) = (faces[i+1], faces[i]);
        // 按完整绑定范围归一化，临时隐藏部分面不会改变投影参数的坐标系。
        var full = new Bounds(vertices[source.Active[0]], Vector3.zero);
        foreach (int i in source.Active) full.Encapsulate(vertices[i]);
        float span = full.size.magnitude;
        if (!float.IsFinite(span) || span < 1e-8f) throw new InvalidOperationException(T("无法创建模型预览"));
        for (int i = 0; i < vertices.Length; i++) vertices[i] = (vertices[i] - full.center) / span;
        mesh.Clear(false);
        mesh.indexFormat = vertices.Length > 65535 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
        mesh.vertices = vertices;
        mesh.uv = source.UV;
        mesh.triangles = faces;
        if (normals.Length == vertices.Length) mesh.normals = normals; else mesh.RecalculateNormals();
    }

    private void Fit(float aspect)
    {
        var inv = Quaternion.Inverse(rotation);
        var bounds = new Bounds(inv * vertices[faces[0]], Vector3.zero);
        foreach (int i in faces) bounds.Encapsulate(inv * vertices[i]);
        pivot = rotation * bounds.center;
        distance = Mathf.Clamp((orthographic ? 0 : bounds.extents.z) + 1.12f * Mathf.Max(bounds.extents.y, bounds.extents.x / Mathf.Max(.05f, aspect)) / Slope, .01f, 30);
        Invalidate();
    }

    public void Frame(bool reset = false)
    {
        if (!Active) return;
        if (painting) Stop();
        if (reset) { orthographic = false; rotation = Quaternion.Euler(0,180,0); }
        Fit(contentRect.width / Mathf.Max(1, contentRect.height));
    }

    private void Down(PointerDownEvent e)
    {
        if (!Active || pointer >= 0) return;
        Focus();
        if (e.altKey || e.button!=0) ClearHover?.Invoke();
        if (e.button == 1 && !e.altKey) StartFlight(e.shiftKey);
        if (e.button == 1 && e.altKey) dolly = true;
        if (e.button == 0 && e.altKey)
        {
            if (Pick(e.localPosition,out orbitCenter)) CenterDepth(orbitCenter);
            else orbitCenter = pivot;
        }
        if (e.button == 0 && !e.altKey)
        {
            e.StopPropagation();
            if (!Projecting)
            {
                if (FillActive?.Invoke()==true)
                {
                    if (FillHit(e.localPosition,out var uv)) OnFill(uv);
                    return;
                }
                if (TryEditProjection(e.localPosition)) return;
                if (BrushDiameter()>0)
                {
                    if (!BeginModelStroke(e.localPosition)) return;
                    painting=true; button=0; pointer=e.pointerId; last=e.localPosition;
                    this.CapturePointer(pointer);
                    return;
                }
                if (e.clickCount >= 2 && Pick(e.localPosition, out var hit))
                { CenterDepth(hit); pivot = hit; Invalidate(); }
                else bar.ShowFeedback(Controls);
                return;
            }
            BeginBoxDrag(e.localPosition);
        }
        last = e.localPosition;
        button = e.button;
        pointer = e.pointerId;
        this.CapturePointer(pointer);
        e.StopPropagation();
    }

    private void Move(PointerMoveEvent e)
    {
        HoverSurface(e.localPosition,e.altKey);
        if (Active && !Projecting) UpdateBrushRing(e.localPosition,e.altKey);
        if (pointer < 0 && Projecting) { hoverPoint = e.localPosition; image.MarkDirtyRepaint(); }
        if (pointer != e.pointerId || !Active) return;
        if ((e.pressedButtons & (1 << button)) == 0) { Stop(); return; }
        Vector2 point = e.localPosition, delta = point - last;
        if (painting)
        {
            float smoothing=StrokeSmoothing;
            point-=Vector2.ClampMagnitude(delta*(smoothing*.92f),32*smoothing);
            PaintTo(point); last=point; e.StopPropagation(); return;
        }
        last = point;
        if (drag != BoxDrag.None)
        {
            // 默认只重绘控制框，启用表面预览时随下一帧刷新模型。
            DragBox(point,e.shiftKey);
            e.StopPropagation();
            return;
        }
        if (button == 2) pivot -= rotation * new Vector3(delta.x, -delta.y, 0) * Units;
        else if (dolly) Zoom(contentRect.center, (delta.y - delta.x) * .008f);
        else Look(delta);
        Invalidate();
        e.StopPropagation();
    }

    private void Zoom(Vector2 point, float amount)
    {
        ClearHover?.Invoke();
        if (flying)
        {
            speed = Mathf.Clamp(speed * Mathf.Exp(-amount), .05f, 10f);
            if (amount != 0) ShowSpeedLabel();
            return;
        }
        if (!orthographic && !dolly && Pick(point,out var hit)) CenterDepth(hit);
        var delta = point - contentRect.center;
        float prev = Units;
        distance = Mathf.Clamp(distance * Mathf.Exp(amount), .002f, 40f);
        pivot += rotation * new Vector3(delta.x, -delta.y, 0) * (prev - Units);
        Invalidate();
    }

    public void Stop()
    {
        if (painting) { painting=false; FinishModelStroke?.Invoke(); }
        StopFlight();
        drag = BoxDrag.None;
        if (Projecting) projectionBox.MarkDirtyRepaint();
        int id = pointer;
        pointer = -1;
        if (id >= 0 && this.HasPointerCapture(id)) this.ReleasePointer(id);
    }

    public void Invalidate() { dirty = true; image.MarkDirtyRepaint(); SyncCompass(); SyncProjectionBox(); }

    private void Draw()
    {
        if (!Active || Event.current.type != EventType.Repaint || image.contentRect.width < 2 || image.contentRect.height < 2) return;
        var area = new Rect(Vector2.zero, image.contentRect.size);
        if (dirty || !frame)
        {
            var drawMesh=PrepareGPUPreview();
            var fillMask=FillMask?.Invoke();
            material.SetFloat("_FillActive",fillMask ? 1 : 0);
            material.SetTexture("_FillMask",fillMask);
            var cam = preview.camera;
            preview.BeginPreview(area, GUIStyle.none);
            try
            {
                var bg=Backdrop?.Invoke();
                cam.backgroundColor=bg ?? (EditorGUIUtility.isProSkin ? new Color(.16f,.17f,.19f) : new Color(.72f,.73f,.75f));
                material.SetColor("_ClearPaint",bg ?? new Color(.41f,.44f,.49f));
                material.SetFloat("_Checkers",bg.HasValue && bg.Value.a==0 ? 1 : 0);
                cam.transform.SetPositionAndRotation(Eye, rotation);
                cam.orthographic = orthographic;
                if (orthographic) cam.orthographicSize = halfHeight;
                cam.fieldOfView = Fov;
                cam.aspect = area.width / area.height;
                preview.DrawMesh(drawMesh, Matrix4x4.identity, material, 0);
                preview.Render(true);
            }
            finally { frame = preview.EndPreview(); }
            dirty = false;
        }
        bool checkers=Backdrop?.Invoke()?.a==0 && CheckerTexture!=null;
        if (checkers) GUI.DrawTextureWithTexCoords(area,CheckerTexture(),new Rect(Vector2.zero,area.size/32f));
        if (frame) GUI.DrawTexture(area, frame, ScaleMode.StretchToFill, checkers);
        if (Projecting) ShowBoxCursor();
    }

    public void Dispose()
    {
        EndProjection(false);
        projector = null;
        Stop();
        HideSpeedLabel();
        style.display = DisplayStyle.None;
        ReleaseGPUPreview();
        preview?.Cleanup();
        preview = null;
        if (mesh) Object.DestroyImmediate(mesh);
        if (material) Object.DestroyImmediate(material);
        mesh = null; material = null; frame = null;
        visibleSource = null; vertices = null; faces = null; document = null; target = null;
    }
}

internal sealed partial class LgcStudioCanvas
{
    private LgcStudioViewport viewport;
    private Button flat, spatial;
    private Action<bool> viewChanged;
    public bool Split { get; private set; }
    public bool ModelOnly => In3D && !Split;
    public bool In3D => viewport?.Active == true;
    public void ConfigureViewport(VisualElement documentArea, VisualElement hints)
    {
        viewport = new LgcStudioViewport(bar);
        ConfigureModelBrush();
        ConfigureFill();
        viewport.Backdrop=()=>backdrop;
        viewport.CheckerTexture=Checker;
        var uvSwitch=bar.ShowUV;
        var uvColor=options.Q<UnityEditor.UIElements.ColorField>("uv-color");
        var uvOpacity=options.Q<LgcStudioNumber>("uv-opacity");
        viewport.WireColor=()=>
        {
            var c=uvColor.value; c.a=uvSwitch.value ? uvOpacity.Value*.01f : 0; return c;
        };
        var panes = new VisualElement { name="view-panes" };
        panes.style.flexDirection=FlexDirection.Row;
        panes.style.flexGrow=1; panes.style.flexBasis=0; panes.style.minHeight=0;
        host.style.flexBasis=0; host.style.minWidth=viewport.style.minWidth=0;
        documentArea.Insert(documentArea.IndexOf(host), panes);
        host.RemoveFromHierarchy(); panes.Add(host); panes.Add(viewport);
        flat = new Button(() => Set3D(false)) { name = "view-2d", text = "2D", tooltip = "UV 画布" };
        bool withShift=false;
        spatial = new Button(() => { Layout3D(withShift && !Split); withShift=false; }) { name = "view-3d", text = "3D" };
        // Unity 2022 的 Button 默认只接受无修饰键的左键，单独读取 shiftKey 并不会触发 clicked。
        spatial.clickable.activators.Add(new ManipulatorActivationFilter { button=MouseButton.LeftMouse, modifiers=EventModifiers.Shift });
        spatial.RegisterCallback<PointerDownEvent>(e=>withShift=e.shiftKey,TrickleDown.TrickleDown);
        spatial.RegisterCallback<KeyDownEvent>(e=>withShift=e.shiftKey,TrickleDown.TrickleDown);
        hints.Insert(0, flat); hints.Insert(1, spatial);
        SyncViewButtons();
    }

    public void SyncViewButtons()
    {
        if (spatial == null) return;
        bool valid = doc != null && target?.Valid == true;
        spatial.SetEnabled(valid && !Projecting);
        flat.SetEnabled(!Projecting);
        SyncModelBrush();
        viewport.SyncCompass();
        spatial.tooltip = valid ? T("Shift + 点击 3D 切换同屏")+"\n"+T(LgcStudioViewport.Controls) : T("请先绑定带 UV 的模型");
        flat.EnableInClassList("selected", !In3D || Split);
        spatial.EnableInClassList("selected", In3D);
        viewChanged?.Invoke(In3D);
        bar.Q<Button>("flip-view").SetEnabled(!ModelOnly && !Projecting && doc != null);
        bar.Q<Button>("uv-lines").SetEnabled(doc != null);
    }

    private void Layout3D(bool split)
    {
        if (Projecting) return;
        if (!In3D)
        {
            Split=split;
            Set3D(true);
        }
        if (!In3D) { Split=false; return; }
        FinishOperation(); ReleaseModifiers();
        Split=split;
        host.style.display=split ? DisplayStyle.Flex : DisplayStyle.None;
        viewport.Focus(); SyncViewButtons(); Repaint();
    }

    public bool ViewKey(KeyCode key,bool reverse) => viewport?.ViewKey(key,reverse) == true;
    public void Frame3D() => viewport?.Frame();
    public void Set3D(bool show, bool rebuild = false)
    {
        if (viewport == null || (!rebuild && show == In3D)) return;
        ClearFillHover();
        EndProjection(false);
        FinishOperation();
        ReleaseModifiers();
        if (show && target?.Valid == true && doc != null)
        {
            var rect = In3D ? viewport.contentRect : host.contentRect;
            try
            {
                float width=!In3D && Split ? rect.width*.5f : rect.width;
                viewport.Open(target, doc, visibleUV ?? target.Active, width / Mathf.Max(1,rect.height));
                bar.ShowFeedback(LgcStudioViewport.Controls);
            }
            catch (Exception e) { bar.ShowFeedback(e.Message); }
        }
        else viewport.Dispose();
        if (!In3D) Split=false;
        host.style.display = ModelOnly ? DisplayStyle.None : DisplayStyle.Flex;
        if (!In3D) host.Focus();
        SyncViewButtons();
        Repaint();
    }
}
#endif
