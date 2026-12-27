#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

internal sealed partial class LgcStudioViewport
{
    private enum BoxDrag { None, Move, Scale, Rotate, Background }
    private BoxDrag drag;
    private Vector2 dragStart, dragCenter, floatingOffset, hoverPoint;
    private Vector2 initialOffset;
    private int scalePercent, dragPercent, dragAngle, moveAxis;
    private float imageHeightRatio, initialOrthoSize;
    private Quaternion initialRotation;
    private Vector3 initialEye;
    private bool repositioned, dragMoved;
    private Color32[] guideSource;
    private readonly VisualElement projectionBox = new VisualElement { name = "projection-box", pickingMode = PickingMode.Ignore };
    private Texture2D ghost;
    public event Action EditRequested;
    public event Action<int,int> BoxAdjusted;
    public event Action<bool,bool> ProjectionViewChanged;
    public Func<Texture2D> RotationGlyph;
    private float ViewOrthoSize => orthographic ? halfHeight : 0;
    private float ViewHeightAt(float depth) => 2*(orthographic ? halfHeight : depth*Slope);

    // 用户可能从侧面点开旧投影只为调色。比较本次进入时的镜头，而不是原投影镜头。
    private bool KeepOriginalPose => !creating && !repositioned && floatingOffset == initialOffset &&
        scalePercent == 100 && projected.Angle == editingLayer.Art.Angle && rotation.Equals(initialRotation) &&
        (Eye-initialEye).sqrMagnitude < 1e-12f && ViewOrthoSize == initialOrthoSize;

    private void BuildProjectionBox()
    {
        // 只变换覆盖层顶点，保持模型视口的裁剪区域不动。
        projectionBox.style.position = Position.Absolute;
        projectionBox.style.left = projectionBox.style.top = projectionBox.style.right = projectionBox.style.bottom = 0;
        projectionBox.generateVisualContent += DrawProjectionBox;
        Add(projectionBox);
    }

    private void BeginFloatingImage()
    {
        initialRotation = rotation;
        initialEye = Eye;
        initialOrthoSize = ViewOrthoSize;
        scalePercent = 100;
        repositioned = false;
        // 长边和偏移均相对视口高度。相机移动、变焦或切换正交时不再从模型反算控制框。
        floatingOffset = Vector2.zero;
        imageHeightRatio = .24f;
        if (!creating) AlignToOriginal();
        initialOffset = floatingOffset;

        // 只缩小显示用的副本。原图始终留给最终确认，拖动和改变透明度不重新生成纹理。
        float fit = Mathf.Min(1, 512f / Mathf.Max(projected.Width,projected.Height));
        int w = Mathf.Max(1,Mathf.RoundToInt(projected.Width*fit)), h = Mathf.Max(1,Mathf.RoundToInt(projected.Height*fit));
        guideSource = fit == 1 ? projected.Image : LgcStudioDocument.ScalePixels(projected.Image,projected.Width,projected.Height,w,h);
        ghost = LgcStudioDocument.CreateTexture(w,h);
        ghost.name = "LGC Projection Guide";
        UpdateGuideColor();
    }

    private void AlignToOriginal()
    {
        var p = projected.Projection;
        var a = Quaternion.Inverse(rotation) * (p.Anchor-Eye);
        if (a.z < LgcStudioProjector.Near || a.z > LgcStudioProjector.Far) return;
        float height = ViewHeightAt(a.z);
        var offset = new Vector2(a.x,-a.y) / height;
        var rect = contentRect;
        // 从素材库打开时锚点可能在画外；保留可抓取的中心，不因近裁剪放大成巨框。
        if (rect.height > 1 && !rect.Contains(rect.center + offset*rect.height)) offset = Vector2.zero;
        floatingOffset = offset;
        imageHeightRatio = Mathf.Clamp(p.Span / height, .01f, 2f);
    }

    private void UpdateGuideColor()
    {
        if (projected.Tint == 0) ghost.SetPixels32(guideSource);
        else
        {
            var data = ghost.GetPixelData<Color32>(0);
            var ink = projected.Ink;
            float amount = projected.Tint * .01f;
            for (int i = 0; i < guideSource.Length; i++)
            {
                var pixel = guideSource[i];
                ink.a = pixel.a;
                data[i] = Color32.Lerp(pixel,ink,amount);
            }
        }
        ghost.Apply(false,false);
    }

    private void ReleaseProjectionBox()
    {
        ReleaseGPUPreview();
        if (ghost) Object.DestroyImmediate(ghost);
        ghost = null;
        guideSource = null;
        projectionBox.MarkDirtyRepaint();
    }

    // 唯一主动切换投影视角的入口；重新对齐浮图，但不丢掉用户已调好的大小、角度和颜色。
    public void RestoreProjectionView()
    {
        if (!Projecting || creating) return;
        Stop();
        var p = projected.Projection;
        rotation = p.Rotation;
        orthographic = p.OrthoSize > 0;
        float depth = (Quaternion.Inverse(rotation) * (p.Anchor-p.Eye)).z;
        distance = orthographic ? p.OrthoSize / Slope : depth;
        pivot = p.Eye + rotation * Vector3.forward * depth;
        AlignToOriginal();
        initialOffset = floatingOffset;
        initialRotation = rotation; initialEye = Eye; initialOrthoSize = ViewOrthoSize;
        repositioned = false;
        Focus(); Invalidate();
    }

    public void ProjectFromView()
    {
        if (!Projecting) return;
        Stop(); Focus();
        floatingOffset = Vector2.zero;
        repositioned = true;
        SyncProjectionBox();
    }

    private void SyncProjectionBox()
    {
        if (!Projecting) return;
        if (gpuEnabled || gpuVisible || projected.Projection.Bilateral) { dirty=true; image.MarkDirtyRepaint(); }
        ProjectionViewChanged?.Invoke(!creating, KeepOriginalPose);
        projectionBox.MarkDirtyRepaint();
    }

    private bool PaintedAt(Vector2 uv, Color32[] pixels)
    {
        if (pixels == null || uv.x < 0 || uv.y < 0 || uv.x > 1 || uv.y > 1) return false;
        int w = document.Width,h = document.Height;
        return LgcStudioDocument.Sample(pixels,w,h,uv.x*w-.5f,uv.y*h-.5f).a != 0;
    }

    private bool TryEditProjection(Vector2 point)
    {
        var layer = document.Current;
        if (layer.Art?.Projection == null || !document.Editable || document.Multi || layer.Opacity == 0 ||
            !PickSurface(point,out _,out var uv) || !PaintedAt(uv,layer.Pixels)) return false;
        EditRequested?.Invoke();
        return true;
    }

    private struct Box
    {
        public Vector2 Center, Right, Down, Size, Knob, Stem;
        public Vector2 Corner(int i, bool grip = false)
        {
            var size = grip ? Vector2.Max(Size,Vector2.one * 24) : Size;
            return Center + Right * (i == 0 || i == 3 ? -.5f : .5f) * size.x + Down * (i < 2 ? -.5f : .5f) * size.y;
        }
        public BoxDrag Hit(Vector2 point)
        {
            if ((point-Knob).sqrMagnitude <= 121) return BoxDrag.Rotate;
            for (int i=0;i<4;i++) if ((point-Corner(i,true)).sqrMagnitude <= 64) return BoxDrag.Scale;
            var d = point - Center;
            return d.sqrMagnitude <= 49 || Mathf.Abs(Vector2.Dot(d,Right)) <= Size.x*.5f &&
                Mathf.Abs(Vector2.Dot(d,Down)) <= Size.y*.5f ? BoxDrag.Move : BoxDrag.None;
        }
    }

    // 浮图和手柄共用一个矩形，不受下方模型的深度、斜率或遮挡影响。
    private Box ProjectionBounds()
    {
        var view = contentRect;
        float height = Mathf.Max(1,view.height);
        float radians = projected.Angle * Mathf.Deg2Rad;
        var right = new Vector2(Mathf.Cos(radians),Mathf.Sin(radians));
        float span = imageHeightRatio * height * (scalePercent * .01f);
        var box = new Box
        {
            Center = view.center + floatingOffset * height,
            Right = right, Down = new Vector2(-right.y,right.x),
            Size = new Vector2(projected.Width,projected.Height) * (span / Mathf.Max(projected.Width,projected.Height))
        };
        box.Stem = box.Center - box.Down * (box.Size.y*.5f);
        box.Knob = box.Stem - box.Down * 26;
        view.xMin += 11; view.yMin += 11; view.xMax -= 11; view.yMax -= 11;
        if (!view.Contains(box.Knob))
        {
            if (box.Size.y < 55) box.Stem = box.Center + box.Down * (box.Size.y*.5f);
            box.Knob = box.Stem + box.Down * 26;
            if (!view.Contains(box.Knob))
            {
                box.Stem = box.Center;
                box.Knob = box.Center + (view.Contains(box.Center-box.Down*32) ? -box.Down : box.Down)*32;
            }
        }
        return box;
    }

    private void BeginBoxDrag(Vector2 point)
    {
        moveAxis = 0;
        dragStart = point;
        dragMoved = false;
        var box = ProjectionBounds();
        drag = box.Hit(point);
        if (drag == BoxDrag.None) drag = BoxDrag.Background;
        dragCenter = box.Center;
        dragPercent = scalePercent;
        dragAngle = Mathf.RoundToInt(projected.Angle);
        projectionBox.MarkDirtyRepaint();
    }

    private void DragBox(Vector2 point, bool shift)
    {
        if (!Projecting) return;
        // 区分轻点和拖动；点下后有轻微抖动不能把旧图案按当前镜头重新投射。
        if ((point-dragStart).sqrMagnitude >= 16) dragMoved = true;
        if (drag == BoxDrag.Background || drag == BoxDrag.Move && !dragMoved) return;
        if (drag == BoxDrag.Move)
        {
            var delta = point - dragStart;
            if (!shift) moveAxis = 0;
            else
            {
                if (moveAxis == 0) moveAxis = Mathf.Abs(delta.x) >= Mathf.Abs(delta.y) ? 1 : 2;
                if (moveAxis == 1) delta.y = 0; else delta.x = 0;
            }
            var p = dragCenter + delta;
            var rect = contentRect;
            p = new Vector2(Mathf.Clamp(p.x,rect.xMin,rect.xMax),Mathf.Clamp(p.y,rect.yMin,rect.yMax));
            floatingOffset = (p-rect.center) / Mathf.Max(1,rect.height);
            SyncProjectionBox();
            return;
        }
        var from = dragStart - dragCenter;
        var to = point - dragCenter;
        int percent = dragPercent, angle = dragAngle;
        if (drag == BoxDrag.Scale)
            percent = Mathf.Clamp(Mathf.RoundToInt(dragPercent * Vector2.Dot(from,to) / Mathf.Max(1,from.sqrMagnitude)),1,500);
        else if (drag == BoxDrag.Rotate && to.sqrMagnitude > 4)
        {
            float a = dragAngle + Vector2.SignedAngle(from,to);
            angle = Mathf.RoundToInt(Mathf.DeltaAngle(0,shift ? Mathf.Round(a/15)*15 : a));
        }
        if (percent == scalePercent && angle == projected.Angle) return;
        AdjustProjection(percent,angle,projected.Alpha,projected.Tint,projected.Ink);
        BoxAdjusted?.Invoke(percent,angle);
    }

    private void ShowBoxCursor()
    {
        var box = ProjectionBounds();
        var hit = box.Hit(hoverPoint);
        if (hit == BoxDrag.None) return;
        var cursor = MouseCursor.MoveArrow;
        if (hit == BoxDrag.Rotate) cursor = MouseCursor.RotateArrow;
        else if (hit == BoxDrag.Scale)
        {
            var d = hoverPoint-box.Center;
            int direction = (Mathf.RoundToInt(Mathf.Atan2(d.y,d.x)*Mathf.Rad2Deg/45)+4)%4;
            cursor = direction == 0 ? MouseCursor.ResizeHorizontal : direction == 1 ? MouseCursor.ResizeUpLeft :
                direction == 2 ? MouseCursor.ResizeVertical : MouseCursor.ResizeUpRight;
        }
        EditorGUIUtility.AddCursorRect(new Rect(hoverPoint-contentRect.position-Vector2.one*6,Vector2.one*12),cursor);
    }
    private void DrawProjectionBox(MeshGenerationContext ctx)
    {
        if (!Projecting || !Active) return;
        var box = ProjectionBounds();
        box.Center -= projectionBox.layout.position;
        box.Stem -= projectionBox.layout.position;
        box.Knob -= projectionBox.layout.position;
        var pen = ctx.painter2D;
        Color outline = new Color(.04f,.12f,.21f,.96f), blue = new Color(.28f,.71f,1);
        if (ghost && !gpuVisible) Quad(ghost,true);
        for (int pass=0;pass<2;pass++)
        {
            pen.strokeColor = pass == 0 ? outline : blue;
            pen.lineWidth = pass == 0 ? 3 : 1.5f;
            pen.BeginPath(); pen.MoveTo(box.Corner(0));
            for (int i=1;i<4;i++) pen.LineTo(box.Corner(i));
            pen.ClosePath(); pen.MoveTo(box.Stem); pen.LineTo(box.Knob); pen.Stroke();
        }
        void Square(Vector2 center,float radius,Color color)
        {
            pen.fillColor = color; pen.BeginPath();
            pen.MoveTo(center + new Vector2(-radius,-radius)); pen.LineTo(center + new Vector2(radius,-radius));
            pen.LineTo(center + new Vector2(radius,radius)); pen.LineTo(center + new Vector2(-radius,radius));
            pen.ClosePath(); pen.Fill();
        }
        for (int i=0;i<4;i++)
        {
            var grip = box.Corner(i,true);
            Square(grip,4.5f,outline); Square(grip,3.5f,drag == BoxDrag.Scale ? blue : Color.white);
        }
        Square(box.Center,3.5f,outline); Square(box.Center,2.5f,blue);
        pen.BeginPath(); pen.Arc(box.Knob,10,Angle.Degrees(0),Angle.Degrees(360));
        pen.fillColor = outline; pen.Fill(); pen.strokeColor = blue; pen.lineWidth = 1.5f; pen.Stroke();
        var glyph = RotationGlyph?.Invoke();
        if (glyph) Quad(glyph,false);

        void Quad(Texture texture,bool floating)
        {
            int layerOpacity = creating ? 100 : editingLayer.Opacity;
            byte alpha = floating ? (byte)Mathf.RoundToInt(255f * projected.Alpha * layerOpacity / 10000f) : (byte)255;
            var data = ctx.Allocate(4,6,texture);
            var region = data.uvRegion;
            for (int i=0;i<4;i++)
            {
                float x = i == 1 || i == 2 ? 1 : 0, y = i < 2 ? 0 : 1;
                Vector3 pos = floating ? box.Corner(i) : box.Knob+new Vector2(x-.5f,y-.5f)*14;
                pos.z = Vertex.nearZ;
                data.SetNextVertex(new Vertex { position = pos, tint = new Color32(255,255,255,alpha),
                    uv = new Vector2(region.x+x*region.width,region.y+(1-y)*region.height) });
            }
            data.SetNextIndex(0); data.SetNextIndex(1); data.SetNextIndex(2);
            data.SetNextIndex(2); data.SetNextIndex(3); data.SetNextIndex(0);
        }
    }
}
#endif
