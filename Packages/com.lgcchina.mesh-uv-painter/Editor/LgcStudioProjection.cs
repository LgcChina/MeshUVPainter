#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEditor;
using UnityEngine.UIElements;
using Pose = LgcStudioDocument.ProjectionPose;
using Stamp = LgcStudioDocument.Stamp;

internal sealed partial class LgcStudioViewport
{
    private LgcStudioProjector projector;
    private Stamp projected;
    private string layerName, sourcePath;
    private bool creating;
    private LgcStudioDocument.Layer editingLayer;
    private bool[] selectedPixels, permitted;
    private int[] islands;
    private LgcStudioMask paddingMask;
    public bool Projecting => projected != null;
    public event Action ProjectionEnded;
    internal const string PlaceTip = "拖动浮图 · Shift 锁轴 · 四角缩放 · 圆柄旋转 · 右键调整视角 · 左键点框外确认 · Esc 取消";

    public bool BeginProjection(Stamp stamp, bool create, string title, string path, bool[] selection, bool[] allowed, int[] limit, LgcStudioMask padding)
    {
        if (!Active || !target.Valid || Projecting) return false;
        if (create && !document.CanAdd) { bar.ShowFeedback("已达到当前尺寸的图层上限"); return false; }
        if (!document.CanStoreArt(stamp,create)) { bar.ShowFeedback("原始素材过大"); return false; }
        var prior = document.Current.Art?.Projection;
        int layoutKey = target.LayoutKey();
        if (!create && (!document.Editable || prior == null || prior.Slot != target.Slot ||
            prior.VertexCount != vertices.Length || prior.Layout != layoutKey || prior.CurrentOnly != target.CurrentOnly && target.Shared))
        { bar.ShowFeedback("请绑定原投影的模型和材质范围"); return false; }
        // 只修改参数副本，确认前不碰当前图层、选中状态、撤销历史或工程脏标记。
        stamp.Projection = create ? new Pose
        {
            Slot = target.Slot, VertexCount = vertices.Length, Layout = layoutKey, CurrentOnly = target.CurrentOnly,
            Rotation = rotation, Eye = Eye, OrthoSize = ViewOrthoSize, Anchor = pivot
        } : prior.Copy();
        stamp.Normal = Vector2.right;
        stamp.Size = new Vector2(stamp.Width,stamp.Height);
        stamp.Mirror = stamp.FlipX = stamp.FlipY = false;
        stamp.Angle = create ? 0 : document.Current.Art.Angle;
        creating = create;
        editingLayer = create ? null : document.Current;
        selectedPixels = selection; permitted = allowed; islands = limit; paddingMask = padding;
        layerName = title; sourcePath = path;
        projected = stamp;
        BeginFloatingImage();
        // 不修改原图层、隐藏标记或历史。只有回编时才需要重新合成一次底图。
        if (!create)
        {
            document.PreviewWithoutCurrent();
            if (bar.Live) SceneView.RepaintAll();
        }
        Focus(); Invalidate();
        bar.ShowFeedback(PlaceTip);
        return true;
    }

    public void OptionsChanged() => SyncProjectionBox();

    private LgcStudioProjector Projector(Quaternion direction, Vector3 eye, bool ortho)
    {
        if (projector == null || projector.Orthographic != ortho || !projector.Rotation.Equals(direction) || !projector.Eye.Equals(eye))
            projector = new LgcStudioProjector(vertices,faces,target.UV,direction,eye,document.Width,document.Height,ortho);
        return projector;
    }

    public void AdjustProjection(int percent, int angle, int alpha, int tint, Color ink)
    {
        if (!Projecting) return;
        Color32 color = ink;
        bool recolor = projected.Tint != tint || tint != 0 && !projected.Ink.Equals(color);
        scalePercent = Mathf.Clamp(percent,1,500);
        projected.Angle = angle;
        projected.Alpha = alpha;
        projected.Tint = tint;
        projected.Ink = color;
        if (recolor) UpdateGuideColor();
        SyncProjectionBox();
    }

    // 确认时对副本计算。失败时保留原图层和可编辑草稿。
    private Color32[] BakeProjection(Stamp stamp)
    {
        var pose = stamp.Projection;
        if (!KeepOriginalPose)
        {
            var box = ProjectionBounds();
            var current = Projector(rotation,Eye,orthographic);
            if (!current.Hit(RayPoint(box.Center),out var anchor,out var uv))
            { bar.ShowFeedback("请将浮图中心对准模型的可见表面"); return null; }
            // 与 Raster 的 Map 互逆：按确认时落点的深度将屏幕长边换算为模型空间跨度。
            float depth = (Quaternion.Inverse(rotation) * (anchor-Eye)).z;
            float span = Mathf.Max(box.Size.x,box.Size.y) * ViewHeightAt(depth) / Mathf.Max(1,contentRect.height);
            if (span < .00001f || span > 8f)
            { bar.ShowFeedback("投影尺寸超出范围，请调整大小或镜头距离"); return null; }
            pose.Anchor = anchor;
            pose.Eye = Eye;
            pose.Rotation = rotation;
            pose.OrthoSize = ViewOrthoSize;
            pose.Span = span;
            stamp.Center = new Vector2(uv.x * document.Width, (1-uv.y) * document.Height);
        }
        var source=Projector(pose.Rotation,pose.Eye,pose.OrthoSize > 0);
        if (pose.Curved && source.SurfaceSeed(pose,!KeepOriginalPose)<0)
        { bar.ShowFeedback("找不到原曲面，请显示原始面或重新定位浮图"); return null; }
        if (!pose.Curved) pose.SeedA=pose.SeedB=pose.SeedC=-1;
        var pixels = new Color32[document.Width*document.Height];
        var area = source.Raster(stamp,pixels,selectedPixels,permitted,islands);
        if (area.width == 0) { bar.ShowFeedback("投影没有命中可编辑像素"); return null; }
        paddingMask?.PadProjection(pixels,area,selectedPixels);
        if (!creating && (selectedPixels != null || permitted != null || islands != null))
        {
            // 回编只替换允许编辑的区域，不清除受锁定或选区保护的旧像素。
            var old = editingLayer.Pixels;
            for (int i = 0; i < pixels.Length; i++)
                if (selectedPixels != null && !selectedPixels[i] || permitted != null && !permitted[i] || islands != null && islands[i] == 0)
                    pixels[i] = old[i];
        }
        return pixels;
    }

    public void DeleteProjection()
    {
        if (!Projecting) return;
        // 未落下的新草稿没有对应图层，绝不删除其下方的当前层。
        var layer = editingLayer;
        bool remove = !creating && layer != null && document.Current == layer && document.Editable;
        EndProjection(false);
        if (remove && document.Current == layer) document.Delete();
    }

    public void EndProjection(bool commit)
    {
        if (!Projecting) return;
        Stamp stamp = null;
        Color32[] pixels = null;
        if (commit)
        {
            if (!target.Valid || (creating ? !document.CanAdd : !document.Editable || document.Current != editingLayer))
            { bar.ShowFeedback("请绑定原投影的模型和材质范围"); return; }
            stamp = projected.Copy();
            pixels = BakeProjection(stamp);
            if (pixels == null) return;
        }
        Stop();
        projected = null; projector = null; editingLayer = null;
        ReleaseProjectionBox();
        permitted = selectedPixels = null; islands = null; paddingMask = null;
        if (!commit) { if (!creating) document.Refresh(); }
        else if (creating) document.AddArt(pixels,stamp,layerName,sourcePath);
        else document.ChangeArt(stamp,pixels,true,sourcePath);
        Invalidate();
        if (bar.Live) SceneView.RepaintAll();
        ProjectionEnded?.Invoke();
        if (commit) bar.ShowFeedback("投影已应用，左键点击图案可继续编辑");
    }
}

internal sealed partial class LgcStudioCanvas
{
    public int ExportMargin => Checked("UV 边界限制") ? Expansion : 2;
    public bool Projecting => viewport?.Projecting == true;
    public void DeleteProjection() => viewport?.DeleteProjection();
    public void EndProjection(bool commit) => viewport?.EndProjection(commit);
    public void ConfigureProjection(LgcStudioPanels dock)
    {
        viewChanged=dock.SetModelView;
        projectText=dock.ProjectText;
        dock.ProjectionOptionsChanged=viewport.OptionsChanged;
        dock.GPUPreview.RegisterValueChangedCallback(e=>viewport.SetGPUPreview(e.newValue));
        dock.ProjectAsset = (stamp, create, title, path) =>
        {
            if (target?.Valid != true) { bar.ShowFeedback("请先绑定带 UV 的模型"); return false; }
            ClearFillHover();
            FinishOperation();
            Set3D(true);
            if (!In3D) return false;
            FlushBoundary();
            // 限制开启时尊重用户的扩展、零边距或内收；无限制时自动留两像素供双线性采样。
            int margin=ExportMargin;
            if (HasUVRules || margin != 0) EnsureMask(margin, margin > 0);
            bool started = viewport.BeginProjection(stamp, create, title, path, selection, editableUV,
                margin < 0 ? mask.Id : null, margin > 0 ? mask : null);
            if (started) { ProjectionMode(true); Repaint(); }
            return started;
        };
        viewport.EditRequested += dock.EditSelectedProjection;
        viewport.BoxAdjusted += dock.SyncProjectionFields;
        viewport.ProjectionViewChanged += dock.SyncProjectionMode;
        viewport.RotationGlyph = () => RotateIcon;
        dock.ReturnToProjection = viewport.RestoreProjectionView;
        dock.ProjectFromView = viewport.ProjectFromView;
        dock.SetProjection = viewport.AdjustProjection;
        dock.FinishProjection = EndProjection;
        viewport.ProjectionEnded += () =>
        {
            ProjectionMode(false); SyncText(); Repaint();
        };
        void ProjectionMode(bool enabled)
        {
            dock.ProjectionMode(enabled);
            foreach (var el in bar.Children())
                if (el.name != "uv-lines" && el.name != "reset-view" && el.name != "撤销" && el.name != "重做") el.SetEnabled(!enabled);
            SyncViewButtons();
            DraftChanged?.Invoke();
        }
    }
}
#endif
