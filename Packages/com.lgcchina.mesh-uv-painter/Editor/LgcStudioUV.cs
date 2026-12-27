#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

internal sealed partial class LgcStudioCanvas
{
    private readonly HashSet<int> picked = new HashSet<int>(), locked = new HashSet<int>(), hidden = new HashSet<int>();
    private bool onlyVisible, onlyEditable, hasRules;
    private bool HasUVRules => hasRules;
    private bool[] editableUV;
    private LgcMeshUVOverlayDrawer overlay;
    private int[] visibleUV, pickedUV;
    public void ChangeScope()
    {
        mask = null;
        ResetUV();
    }
    private VisualElement uvPage;
    private Button hideUV, lockUV, showOnly, editOnly;
    private bool maskReady;
    private Vector3[] boundary;
    private IVisualElementScheduledItem pendingBoundary;
    private int Expansion => Checked("UV 边界限制") ? Number("uv-expand") : 0;

    private void ConfigureUV()
    {
        uvPage = options.Q("UV操作-options");
        hideUV = uvPage.Q<Button>("隐藏所选");
        lockUV = uvPage.Q<Button>("锁定所选");
        hideUV.clicked += () => SwitchUV(hidden);
        lockUV.clicked += () => SwitchUV(locked);
        uvPage.Q<Button>("取消选择").clicked += () => { picked.Clear(); RefreshUV(); };
        uvPage.Q<Button>("恢复全部显示与编辑").clicked += ResetUV;
        showOnly = uvPage.Q<Button>("只显示所选");
        editOnly = uvPage.Q<Button>("只编辑所选");
        showOnly.clicked += () => { onlyVisible = !onlyVisible; RefreshUV(); };
        editOnly.clicked += () => { onlyEditable = !onlyEditable; RefreshUV(); };
        uvPage.Q<Toggle>("UV 边界限制").RegisterValueChangedCallback(_ => RefreshUV());
        var expand = uvPage.Q<LgcStudioNumber>("uv-expand");
        expand.Changed += _ =>
        {
            pendingBoundary?.Pause();
            if ((onlyEditable || onlyVisible) && HasTransform) FinishOperation();
            boundary = null;
            pendingBoundary = host.schedule.Execute(FlushBoundary).StartingIn(110);
            Repaint();
        };
        expand.RegisterCallback<PointerCaptureOutEvent>(_ => FlushBoundary(), TrickleDown.TrickleDown);
        expand.RegisterCallback<FocusOutEvent>(_ => FlushBoundary(), TrickleDown.TrickleDown);
        RefreshUV();
    }

    // 连续拖动合并计算。松开或输入结束时立即更新权限，不重建三角线框或确认新操作。
    private void FlushBoundary()
    {
        if (pendingBoundary == null) return;
        pendingBoundary.Pause();
        pendingBoundary = null;
        if ((onlyEditable || onlyVisible) && target != null && target.Mesh)
        {
            EnsureMask(Expansion);
            if (!HasTransform) InvalidateBox();
        }
        Repaint();
    }

    private void EnsureMask(int expansion, bool mapPadding = false)
    {
        if (maskReady && margin == expansion && (!mapPadding || mask.HasPaddingMap)) return;
        ClearFillHover();
        if (mask == null) mask = new LgcStudioMask(target, doc.Width, doc.Height);
        bool isolated = onlyEditable || onlyVisible;
        // 先排除不可覆盖的面，再拓展到空白像素。直接与原选区求交会截掉全部外扩部分。
        editableUV = hasRules ? mask.Permissions(target, face =>
            !locked.Contains(face) && !hidden.Contains(face) && (!isolated || picked.Contains(face)), false) : null;
        mask.Build(target.Active, expansion, picked, editableUV, mapPadding);
        if (isolated)
            for (int i = 0; i < editableUV.Length; i++) editableUV[i] = mask.Id[i] > 0;
        boundary = null;
        margin = expansion;
        maskReady = true;
    }

    private Vector3[] PaintingBoundary()
    {
        if (pendingBoundary != null || Expansion == 0) return null;
        EnsureMask(Expansion);
        return boundary ??= mask.Boundary();
    }

    private void ResetUV()
    {
        picked.Clear();
        locked.Clear();
        hidden.Clear();
        RefreshUV();
    }

    private void SwitchUV(HashSet<int> group)
    {
        if (group.IsSupersetOf(picked)) group.ExceptWith(picked);
        else group.UnionWith(picked);
        RefreshUV();
    }

    public void RefreshUV()
    {
        ClearFillHover();
        if (HasTransform) FinishOperation();
        bool any = picked.Count != 0;
        pendingBoundary?.Pause();
        pendingBoundary = null;
        maskReady = false;
        boundary = null;
        if (!any) onlyEditable = onlyVisible = false;
        void UpdateButton(Button button, bool on, string other)
        {
            button.SetEnabled(any);
            button.EnableInClassList("selected", on);
            button.text = T(on ? other : button.name);
        }
        UpdateButton(hideUV, any && hidden.IsSupersetOf(picked), "显示所选");
        UpdateButton(lockUV, any && locked.IsSupersetOf(picked), "解锁所选");
        UpdateButton(showOnly, onlyVisible, "取消仅显示");
        UpdateButton(editOnly, onlyEditable, "取消仅编辑");
        hasRules = onlyEditable || onlyVisible || locked.Count > 0 || hidden.Count > 0;
        editableUV = null;
        if (hasRules && target != null && target.Mesh) EnsureMask(Expansion);
        InvalidateBox();
        visibleUV = pickedUV = null;
        if ((any || hidden.Count > 0) && target != null && target.Mesh)
        {
            // 仅在可见范围确实缩小时复制可见面，普通选中保留整组线框缓存。
            var tris = target.Active;
            var visible = !onlyVisible && hidden.Count > 0 ? new List<int>() : null;
            var highlight = any ? new List<int>(picked.Count * 3) : null;
            for (int i = 0; i < tris.Length; i += 3)
            {
                int id = i / 3;
                if (hidden.Contains(id)) continue;
                bool selected = any && picked.Contains(id);
                if (visible != null)
                {
                    visible.Add(tris[i]); visible.Add(tris[i + 1]); visible.Add(tris[i + 2]);
                }
                if (selected)
                {
                    highlight.Add(tris[i]); highlight.Add(tris[i + 1]); highlight.Add(tris[i + 2]);
                }
            }
            pickedUV = highlight?.ToArray();
            visibleUV = onlyVisible ? pickedUV : visible?.ToArray();
        }
        if (In3D && !viewport.SameFaces(visibleUV ?? target.Active)) Set3D(true, true);
        Repaint();
    }

    private void BeginUV(PointerDownEvent evt)
    {
        if (target == null || !target.Mesh) { bar.ShowFeedback("请先绑定带 UV 的模型"); return; }
        StartSelection(evt);
        if (Choice("uv-mode", "孤岛选择"))
        {
            selecting = false;
            if (mask == null) mask = new LgcStudioMask(target, doc.Width, doc.Height);
            if (!maskReady || margin != 0 || hasRules)
            {
                mask.Build(target.Active, 0);
                maskReady = false;
            }
            var cell = Vector2Int.FloorToInt(origin);
            SelectUV(new RectInt(cell, Vector2Int.one));
        }
    }

    private void SelectUV(RectInt rect)
    {
        if (selectionMode == "新建") picked.Clear();
        var tris = target.Active;
        var points = target.UV;
        bool pickIsland = Choice("uv-mode", "孤岛选择");
        int cell = (doc.Height - 1 - Mathf.Clamp(rect.y, 0, doc.Height - 1)) * doc.Width + Mathf.Clamp(rect.x, 0, doc.Width - 1);
        int seed = pickIsland ? mask.Id[cell] : 0;
        var center = new Vector2(rect.center.x / doc.Width, 1f - rect.center.y / doc.Height);
        var extent = new Vector2(rect.width * .5f / doc.Width, rect.height * .5f / doc.Height);
        for (int face = 0; face < tris.Length / 3; face++)
        {
            int i = face * 3;
            if (pickIsland ? seed == 0 || mask.FaceIsland[face] != seed :
                !Intersects(points[tris[i]] - center, points[tris[i + 1]] - center, points[tris[i + 2]] - center, extent)) continue;
            if (selectionMode == "减去") picked.Remove(face);
            else picked.Add(face);
        }
        RefreshUV();
    }

    // 矩形两轴和三条边法线构成全部分离轴，细三角形穿过选框也能命中。
    private static bool Intersects(Vector2 a, Vector2 b, Vector2 c, Vector2 half)
    {
        bool Overlap(Vector2 axis)
        {
            float r = Mathf.Abs(axis.x) * half.x + Mathf.Abs(axis.y) * half.y;
            float x = Vector2.Dot(axis, a), y = Vector2.Dot(axis, b), z = Vector2.Dot(axis, c);
            return Mathf.Min(x, Mathf.Min(y, z)) <= r && Mathf.Max(x, Mathf.Max(y, z)) >= -r;
        }
        return Overlap(Vector2.right) && Overlap(Vector2.up) && Overlap(Vector2.Perpendicular(b - a)) &&
            Overlap(Vector2.Perpendicular(c - b)) && Overlap(Vector2.Perpendicular(a - c));
    }

    private bool CanPaintUV(int i) => editableUV == null || editableUV[i];
}
#endif
