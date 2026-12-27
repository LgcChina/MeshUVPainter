#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

// 所有弹窗共用同一套遮罩、焦点回退和按键处理。窗口内仅允许一个弹窗处于活动状态。
internal abstract class LgcStudioDialog : VisualElement
{
    protected readonly LgcStudioTopBar bar;
    protected readonly LgcStudioPanels layers;
    protected readonly Label title, notice;
    protected readonly VisualElement body, actions;
    protected readonly Button cancel, confirm;
    private readonly VisualElement workspace;
    private readonly Button owner, close;

    protected LgcStudioDialog(string id, string menu, LgcStudioTopBar bar, VisualElement workspace, LgcStudioPanels layers)
    {
        this.bar = bar;
        this.workspace = workspace;
        this.layers = layers;
        owner = bar.Q<Button>(menu);
        name = id + "-overlay";
        AddToClassList("studio-overlay");
        style.display = DisplayStyle.None;
        var dialog = new VisualElement { name = id + "-dialog" };
        dialog.AddToClassList("studio-dialog");
        Add(dialog);

        var header = new VisualElement { name = id + "-header" };
        header.AddToClassList("dialog-header");
        title = new Label { name = id + "-title" };
        close = new Button(Close) { name = "close-" + id, text = "×", tooltip = "关闭（Esc）" };
        header.Add(title);
        header.Add(close);
        dialog.Add(header);
        body = new VisualElement { name = id + "-body" };
        body.AddToClassList("dialog-body");
        if (id=="export")
        {
            var scroll=new ScrollView(ScrollViewMode.Vertical) { name="export-scroll", horizontalScrollerVisibility=ScrollerVisibility.Hidden };
            scroll.Add(body); dialog.Add(scroll);
        }
        else dialog.Add(body);

        actions = new VisualElement { name = id + "-actions" };
        actions.AddToClassList("dialog-actions");
        notice = new Label { name = id + "-notice" };
        cancel = new Button(Close) { name = "cancel-" + id, text = "取消" };
        confirm = new Button(Confirm) { name = "confirm-" + id };
        confirm.AddToClassList("primary");
        actions.Add(notice);
        actions.Add(cancel);
        actions.Add(confirm);
        dialog.Add(actions);
        RegisterCallback<KeyDownEvent>(evt =>
        {
            if (!HandleKey(evt))
            {
                if (evt.keyCode != KeyCode.Escape) return;
                Close();
            }
            evt.StopPropagation();
            evt.PreventDefault();
        }, TrickleDown.TrickleDown);
    }

    protected virtual bool HandleKey(KeyDownEvent evt) => false;
    protected abstract void Confirm();

    protected void Show(string heading)
    {
        layers.CancelDrag();
        title.text = T(heading);
        bar.SetEnabled(false);
        workspace.SetEnabled(false);
        style.display = DisplayStyle.Flex;
        close.Focus();
    }

    protected virtual void OnClosing() { }

    protected void Close()
    {
        OnClosing();
        style.display = DisplayStyle.None;
        workspace.SetEnabled(true);
        bar.SetEnabled(true);
        owner.Focus();
    }

    protected VisualElement Row(string label)
    {
        var row = new VisualElement();
        row.AddToClassList("dialog-row");
        row.Add(new Label(name == "settings-overlay" ? T(label) : label));
        body.Add(row);
        return row;
    }

    protected static void Choices(VisualElement parent, string id, int initial, Action<int> change, params string[] labels)
    {
        var group = new VisualElement { name = id };
        group.AddToClassList("dialog-options");
        foreach (string text in labels)
        {
            var button = new Button { name = text, text = id.StartsWith("export-") ? text : T(text) };
            button.EnableInClassList("selected", group.childCount == initial);
            button.clicked += () =>
            {
                foreach (var other in group.Children()) other.EnableInClassList("selected", other == button);
                change(group.IndexOf(button));
            };
            group.Add(button);
        }
        parent.Add(group);
    }

    // 绘制和导出使用相同的长边换算规则，各自保留选择的档位。
    protected static readonly string[] Sizes = { "原图", "1024", "2048", "4096" };

    protected Vector2Int Pixels(int index)
    {
        var source = bar.Loaded ? bar.ImageSize : new Vector2Int(1024, 1024);
        if (index == 0) return source;
        float scale = int.Parse(Sizes[index]) / (float)Mathf.Max(source.x, source.y);
        return new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(source.x * scale)),
            Mathf.Max(1, Mathf.RoundToInt(source.y * scale)));
    }
}
#endif
