#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ColorField = UnityEditor.UIElements.ColorField;

internal sealed partial class LgcStudioCanvas
{
    // 所有交互仍使用未旋转的画布坐标。平移和缩放锚点保留为真实屏幕坐标。
    internal const string ProjectedLayerHint = "请在素材库编辑投影，或先应用图层为像素";
    private bool flipped, turning, altHeld, shiftHeld, sampling;
    private KeyCode rotationKey;
    private float viewAngle, turnAngle, smooth;
    private Vector2 screenCursor, turnStart, linePoint;
    private System.WeakReference<Color32[]> linePixels;
    private bool lineErase;
    private Matrix4x4 drawView;

    private Vector2 MirrorView(Vector2 v) => flipped ? new Vector2(-v.x, v.y) : v;
    private Vector2 ViewDelta(Vector2 v) => MirrorView(Rotate(v, viewAngle));
    private Vector2 ViewPoint(Vector2 p) => Bounds.center + ViewDelta(p - Bounds.center);
    private Vector2 Unview(Vector2 p) => Bounds.center + Rotate(MirrorView(p - Bounds.center), -viewAngle);
    private Matrix4x4 ViewMatrix(Vector3 center) => Matrix4x4.Translate(center) *
        Matrix4x4.Scale(new Vector3(flipped ? -1 : 1, 1, 1)) *
        Matrix4x4.Rotate(Quaternion.AngleAxis(viewAngle, Vector3.forward)) * Matrix4x4.Translate(-center);
    private Vector2 ScreenPoint(Vector2 p) => drawView.MultiplyPoint3x4(p);

    // 旋转 GUI.matrix 也会旋转 IMGUI 的裁剪框。只变换四个顶点，让画布父元素始终按原边界裁剪。
    // 棋盘格保留可读性，避免进入 UI Toolkit 动态图集后重复采样到相邻图案。
    private Texture2D checker;

    private Texture2D Checker()
    {
        if (checker) return checker;
        checker = new Texture2D(2, 2, TextureFormat.RGBA32, false)
        {
            name = "LGC Canvas Checker", hideFlags = HideFlags.HideAndDontSave,
            filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat
        };
        Color32 Gray(byte v) => new Color32(v, v, v, 255);
        var dark = Gray(EditorGUIUtility.isProSkin ? (byte)71 : (byte)180);
        var light = Gray(EditorGUIUtility.isProSkin ? (byte)102 : (byte)215);
        checker.SetPixels32(new[] { dark, light, light, dark });
        checker.Apply(false, false);
        return checker;
    }

    public void DisposeView()
    {
        ReleaseFillPreview();
        viewport?.Dispose();
        if (checker) Object.DestroyImmediate(checker);
        checker = null;
        ReleaseBuffers();
    }

    private void DrawPicture(MeshGenerationContext context)
    {
        if (doc == null || !doc.Preview) return;
        var area = Bounds;
        area.position -= host.contentRect.position;
        var matrix = ViewMatrix(area.center);
        if (backdrop.HasValue && backdrop.Value.a>0) Quad(null, backdrop.Value, Vector2.one);
        else Quad(Checker(), Color.white, area.size / 32f);
        Quad(doc.Preview, Color.white, Vector2.one);
        if (hoverIsland>0 && fillPreview) Quad(fillPreview,new Color32(105,226,255,100),Vector2.one);

        void Quad(Texture texture, Color32 tint, Vector2 tiles)
        {
            var mesh = context.Allocate(4, 6, texture);
            var uv = mesh.uvRegion;
            void Corner(float u, float v)
            {
                var pos = matrix.MultiplyPoint3x4(new Vector3(area.x + area.width * u, area.y + area.height * v));
                pos.z = Vertex.nearZ;
                mesh.SetNextVertex(new Vertex
                {
                    position = pos, tint = tint,
                    uv = new Vector2(uv.x + u * tiles.x * uv.width, uv.y + (1 - v) * tiles.y * uv.height)
                });
            }
            Corner(0, 0); Corner(1, 0); Corner(1, 1); Corner(0, 1);
            // 水平翻转后保持正面朝向。
            ushort a = (ushort)(flipped ? 3 : 1), b = (ushort)(flipped ? 1 : 3);
            mesh.SetNextIndex(0); mesh.SetNextIndex(a); mesh.SetNextIndex(2);
            mesh.SetNextIndex(2); mesh.SetNextIndex(b); mesh.SetNextIndex(0);
        }
    }

    private void ViewChanged()
    {
        ClearFillHover();
        if (doc != null) cursor = Unview(screenCursor);
        bar.Q<Button>("flip-view").EnableInClassList("selected", flipped);
        Repaint();
    }

    public void FlipView()
    {
        if (doc == null || capture >= 0) return;
        flipped = !flipped;
        ViewChanged();
    }

    public void HoldRotation(KeyCode key)
    {
        if (doc == null || capture >= 0) return;
        rotationKey = key;
        Repaint();
    }

    private void Turn(Vector2 point, bool snap)
    {
        var center = Bounds.center;
        if ((turnStart - center).sqrMagnitude < 16) { turnStart = point; return; }
        if ((point - center).sqrMagnitude < 16) return;
        float angle = turnAngle + (flipped ? -1 : 1) * Vector2.SignedAngle(turnStart - center, point - center);
        viewAngle = Mathf.DeltaAngle(0, snap ? Mathf.Round(angle / 15) * 15 : angle);
        ViewChanged();
    }

    private void Track(Vector2 position, bool alt, bool shift)
    {
        altHeld = alt;
        shiftHeld = shift;
        screenCursor = position;
        inside = host.contentRect.Contains(position);
        cursor = Unview(position);
    }

    public void HoldModifier(KeyCode key)
    {
        if (key == KeyCode.LeftShift || key == KeyCode.RightShift) shiftHeld = true;
        else if (key == KeyCode.LeftAlt || key == KeyCode.RightAlt) altHeld = true;
        else return;
        Repaint();
    }

    public void ReleaseModifier(KeyCode key)
    {
        if (key == rotationKey) { rotationKey = KeyCode.None; if (turning) Stop(); }
        else if (key == KeyCode.LeftShift || key == KeyCode.RightShift) shiftHeld = false;
        else if (key == KeyCode.LeftAlt || key == KeyCode.RightAlt) { altHeld = false; if (sampling) Stop(); }
        else return;
        Repaint();
    }

    public void ReleaseModifiers()
    {
        altHeld = shiftHeld = false;
        rotationKey = KeyCode.None;
        Repaint();
    }

    private bool CanSample => tool() == "画笔" || tool() == "橡皮" || tool() == "填充";
    private bool CanLine => linePixels != null && linePixels.TryGetTarget(out var pixels) && pixels == doc.Current.Pixels && doc.Editable &&
        (lineErase ? tool() == "橡皮" && Choice("eraser-mode", "笔刷擦除") : tool() == "画笔");

    private bool TryColor(out Color32 ink)
    {
        ink = default;
        if (!inside || !Bounds.Contains(cursor)) return false;
        var p = Pixel(cursor);
        int x = Mathf.Clamp((int)p.x, 0, doc.Width - 1), y = Mathf.Clamp((int)p.y, 0, doc.Height - 1);
        ink = doc.Preview.GetPixelData<Color32>(0)[y * doc.Width + x];
        if (ink.a == 0) return false;
        // 前景色不提供 Alpha 编辑，透明度由工具面板独立控制。
        ink.a = 255;
        return true;
    }

    private void SampleColor()
    {
        if (TryColor(out var ink)) options.Q<ColorField>("brush-color").value = ink;
    }

    private void DrawSample(Vector2 mouse)
    {
        if (!TryColor(out var ink)) return;
        var p = mouse + new Vector2(16, -23);
        EditorGUI.DrawRect(new Rect(p, new Vector2(20, 20)), Color.black);
        EditorGUI.DrawRect(new Rect(p + Vector2.one, new Vector2(18, 18)), Color.white);
        EditorGUI.DrawRect(new Rect(p + Vector2.one * 2, new Vector2(16, 16)), ink);
    }

    private void DrawLineHint(Rect area)
    {
        void Line(Vector2 a, Vector2 b)
        {
            Vector2 Pos(Vector2 p) => ScreenPoint(area.position + new Vector2(p.x, doc.Height - p.y) * Ratio);
            var start = Pos(a);
            var end = Pos(b);
            Handles.color = Color.black;
            Handles.DrawAAPolyLine(3f, start, end);
            Handles.color = Color.white;
            Handles.DrawDottedLine(start, end, 4);
        }
        var dest = Pixel(cursor);
        Line(linePoint, dest);
        if (MirrorEnabled) Line(Reflect(linePoint), Reflect(dest));
    }

    private void SmoothStroke(Vector2 point)
    {
        // 低通滤波，限制笔尖在屏幕上的最大拖尾，快速移动时仍能跟上。
        var delay = (point - last) * (smooth * .92f);
        Stroke(point - Vector2.ClampMagnitude(delay, 32f * smooth / Ratio));
    }

    private void EndStroke()
    {
        var end = Pixel(cursor);
        if (last != end) Stroke(end);
        linePixels = Bounds.Contains(cursor) ? new System.WeakReference<Color32[]>(doc.Current.Pixels) : null;
        linePoint = end;
        lineErase = erase;
        drawing = false;
        initial = null;
        doc.EndPixels();
    }
}
#endif
