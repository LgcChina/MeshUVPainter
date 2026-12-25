#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

// 每个窗口只挂一个下拉面板。切换入口时复用该面板，避免多个弹层截获输入。
internal sealed class LgcStudioMenu : VisualElement
{
    private readonly VisualElement studio;
    private Button owner;
    private int start, selected;
    private Label scrollHint;
    private int RowCount => childCount - (scrollHint == null ? 0 : 1);
    private const int Page = 11;
    private int PageSize => Mathf.Clamp((int)((studio.contentRect.height - 95) / 25), 4, Page);

    public LgcStudioMenu(VisualElement studio)
    {
        this.studio = studio;
        name = "studio-menu";
        style.display = DisplayStyle.None;
        studio.RegisterCallback<PointerDownEvent>(OnPointerDown, TrickleDown.TrickleDown);
        studio.RegisterCallback<KeyDownEvent>(OnKeyDown, TrickleDown.TrickleDown);
        studio.RegisterCallback<GeometryChangedEvent>(_ => Close());
    }

    public void Open(Button button, Action<LgcStudioMenu> populate, Vector2? at = null)
    {
        bool repeat = owner == button && !at.HasValue;
        Close();
        if (repeat) return;

        owner = button;
        owner.AddToClassList("menu-open");
        start = selected = 0;
        populate(this);
        if (childCount > PageSize && (button.name != "文件" || studio.contentRect.height < 304))
        {
            start = Mathf.Clamp(selected - PageSize / 2, 0, childCount - PageSize);
            scrollHint = new Label { name = "scroll-hint", pickingMode = PickingMode.Ignore };
            Add(scrollHint);
            RegisterCallback<WheelEvent>(Scroll);
            Slice();
        }
        Rect anchor = studio.WorldToLocal(button.worldBound);
        float width = button.ClassListContains("picker") ? Mathf.Min(350, studio.contentRect.width - 8) :
            Mathf.Max(button.name == "设置" ? 224 : 206, anchor.width);
        style.width = width;
        Vector2 pos = at.HasValue ? studio.WorldToLocal(at.Value) : new Vector2(anchor.xMin, anchor.yMax + 2);
        style.left = Mathf.Clamp(pos.x, 2, Mathf.Max(2, studio.contentRect.width - width - 2));
        style.top = Mathf.Clamp(pos.y, 2, Mathf.Max(2, studio.contentRect.height - 14 - Mathf.Min(childCount, PageSize + 1) * 26));
        style.display = DisplayStyle.Flex;
        this[selected].Focus();
    }

    public void Close()
    {
        if (owner == null) return;
        UnregisterCallback<WheelEvent>(Scroll);
        owner.RemoveFromClassList("menu-open");
        owner = null;
        scrollHint = null;
        style.display = DisplayStyle.None;
        Clear();
    }

    public void AddItem(string title, bool check, Action command, string tooltip = null)
    {
        var row = new Button(() =>
        {
            owner?.Focus();
            Close();
            command();
        }) { name = title };
        if (check) selected = childCount;
        string display = tooltip == null ? (title.EndsWith("…") ? T(title.TrimEnd('…')) + "…" : T(title)) : title;
        row.tooltip = tooltip ?? display;
        var mark = new VisualElement { pickingMode = PickingMode.Ignore };
        mark.AddToClassList("checkmark");
        if (check) mark.generateVisualContent += ctx =>
        {
            var pen = ctx.painter2D;
            pen.strokeColor = mark.resolvedStyle.color;
            pen.lineWidth = 1.6f;
            pen.BeginPath();
            pen.MoveTo(new Vector2(1, 6));
            pen.LineTo(new Vector2(5, 10));
            pen.LineTo(new Vector2(12, 2));
            pen.Stroke();
        };
        row.Add(mark);
        row.Add(new Label(display) { pickingMode = PickingMode.Ignore });
        Add(row);
    }

    private void Scroll(WheelEvent evt)
    {
        start = Mathf.Clamp(start + (evt.delta.y > 0 ? 1 : -1), 0, Mathf.Max(0, RowCount - PageSize));
        Slice();
        evt.StopPropagation();
    }

    private void Slice()
    {
        scrollHint.text = (start > 0 ? "▲  " : "") + T("滚轮查看更多") + (start + PageSize < RowCount ? "  ▼" : "");
        for (int i = 0; i < RowCount; i++)
            this[i].style.display = i >= start && i < start + PageSize ? DisplayStyle.Flex : DisplayStyle.None;
    }

    public void Command(string label, bool enabled, Action run)
    {
        AddItem(label, false, run);
        this[childCount-1].SetEnabled(enabled);
    }

    public void AddSeparator()
    {
        var line = new VisualElement();
        line.AddToClassList("menu-separator");
        Add(line);
    }

    private void OnPointerDown(PointerDownEvent evt)
    {
        if (owner == null || !(evt.target is VisualElement hit)) return;
        if (hit != this && !Contains(hit) && hit != owner && !owner.Contains(hit)) Close();
    }

    private void OnKeyDown(KeyDownEvent evt)
    {
        if (owner == null) return;
        if (evt.keyCode == KeyCode.Escape || evt.keyCode == KeyCode.Tab)
        {
            owner.Focus();
            Close();
            if (evt.keyCode == KeyCode.Tab) return;
        }
        else if (evt.keyCode == KeyCode.UpArrow || evt.keyCode == KeyCode.DownArrow)
        {
            int index = IndexOf(evt.target as VisualElement);
            int direction = evt.keyCode == KeyCode.UpArrow ? -1 : 1;
            do index = (index + direction + childCount) % childCount;
            while (!(this[index] is Button));
            if (scrollHint != null)
            {
                start = Mathf.Clamp(start, index - PageSize + 1, index);
                Slice();
            }
            this[index].Focus();
        }
        else return;
        evt.StopPropagation();
        evt.PreventDefault();
    }
}
#endif
