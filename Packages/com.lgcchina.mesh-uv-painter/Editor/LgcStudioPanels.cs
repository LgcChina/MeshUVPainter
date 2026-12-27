#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

// 侧栏一次只展示一个面板，开合面板不重置工具参数。
internal sealed partial class LgcStudioPanels
{
    private readonly VisualElement sidebar;
    private readonly VisualElement panel;
    private readonly LgcStudioMenu popup;
    private readonly VisualElement toolbar;
    private readonly LgcStudioToolOptions options;
    private readonly Texture2D sortIcon;
    private readonly Action<string> feedback;
    private readonly Label title = new Label { name = "panel-title" };
    private readonly VisualElement layers = new VisualElement { name = "layers" };
    private readonly VisualElement library = new VisualElement { name = "library" };
    private readonly ScrollView list = new ScrollView(ScrollViewMode.Vertical) { name = "layer-list" };
    private readonly Button blend = new Button { name = "layer-blend", tooltip = "图层混合模式" };
    private readonly Label modeName = new Label { pickingMode = PickingMode.Ignore };
    private readonly LgcStudioNumber opacity = new LgcStudioNumber("layer-opacity", "不透明度", 0, 100, 100, "%");
    private readonly Label layerStatus = new Label { name = "layer-status", enableRichText = false };
    private Action<bool> finishRename;
    public event Action<int> OpacityChanged;
    public event Action<Color?> BackdropChanged;
    private readonly VisualElement backdropRow = new VisualElement { name = "canvas-backdrop" };
    private readonly Button delete = new Button { name = "delete-layer", tooltip = "删除当前图层" };
    public string CurrentLayer => document?.Current.Name ?? "未选择图层";
    public bool HasExportArt(int scope) => document?.HasExportArt(scope)==true;
    public bool BaseVisible => document != null && !document.Layers[document.Layers.Count - 1].Hidden;
    public int VisiblePaintCount
    {
        get
        {
            int count = 0;
            if (document != null)
                foreach (var item in document.Layers)
                    if (!item.Locked && !item.Hidden) count++;
            return count;
        }
    }
    private readonly VisualElement marker = new VisualElement { name = "drop-line", pickingMode = PickingMode.Ignore };
    private VisualElement selected;
    private VisualElement pressed;
    private int pointerId;
    private Vector2 origin;
    private Vector2 pointer;
    private IVisualElementScheduledItem autoScroll;
    private string active;
    private LgcStudioDocument document;
    private readonly Button add = new Button { name = "add-layer", tooltip = "新建图层" };
    public LgcStudioToolOptions Options => options;

    public LgcStudioPanels(VisualElement sidebar, VisualElement panel, VisualElement footer,
        VisualElement toolbar, LgcStudioMenu popup, LgcStudioTopBar topBar, Func<string, Texture2D> icon)
    {
        this.sidebar = sidebar;
        this.panel = panel;
        this.toolbar = toolbar;
        loadIcon = icon;
        sortIcon = icon("按住排序");
        this.popup = popup;
        feedback = topBar.ShowFeedback;
        footer.Add(layerStatus);
        layerStatus.RegisterCallback<GeometryChangedEvent>(_ => FitLayerName());
        var header = new VisualElement { name = "panel-header" };
        header.Add(title);
        header.Add(new Label("") { name = "sample-label" });
        header.Add(IconButton("收起面板", "winbtn_win_close", () => Toggle(active)));
        panel.Add(header);
        options = new LgcStudioToolOptions(feedback, topBar.ShowUV, icon("水平翻转"));
        options.Q<Button>("重置轴").AddToClassList("reset-axis");
        options.Q<Button>("重置轴").Add(new Image { image = icon("旋转"), pickingMode = PickingMode.Ignore });
        panel.Add(options);
        panel.Add(layers);
        panel.Add(library);
        BuildLayers(icon);
        BuildLibrary();
        Bind(null);
    }

    public void Show(string tab)
    {
        if (active != tab) Toggle(tab);
    }

    public void Toggle(string tab)
    {
        finishRename?.Invoke(true);
        CancelDrag();
        popup.Close();
        active = active == tab ? null : tab;
        RefreshTitle();
        sidebar.EnableInClassList("collapsed", active == null);
        panel.style.display = active == null ? DisplayStyle.None : DisplayStyle.Flex;
        layers.style.display = active == "图层" ? DisplayStyle.Flex : DisplayStyle.None;
        library.style.display = active == "素材库" ? DisplayStyle.Flex : DisplayStyle.None;
        if (active == "素材库") AssetButtons();
        options.ShowTool(active);
        foreach (var button in toolbar.Children())
            button.EnableInClassList("panel-open", button.name == active);
    }

    public void RefreshTitle() => title.text = T(active == "UV操作" ? "UV 操作" : active);

    private static Button IconButton(string hint, string icon, Action click)
    {
        var button = new Button(click) { name = hint, tooltip = hint == "收起面板" ? hint : T(hint) };
        button.AddToClassList("icon-button");
        button.Add(new Image
        {
            image = EditorGUIUtility.FindTexture(icon),
            scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore
        });
        return button;
    }

    private void BuildLayers(Func<string, Texture2D> icon)
    {
        var controls = new VisualElement { name = "layer-options" };
        var mode = new VisualElement { name = "blend-row" };
        var caption = new Label("混合模式");
        mode.Add(caption);
        // 窄栏优先完整显示模式名称；按钮提示仍说明控件用途。
        mode.RegisterCallback<GeometryChangedEvent>(e =>
            caption.style.display = e.newRect.width < 162 ? DisplayStyle.None : DisplayStyle.Flex);
        blend.Add(modeName);
        blend.Add(new Image
        {
            image = EditorGUIUtility.FindTexture("icon dropdown"), pickingMode = PickingMode.Ignore
        });
        blend.clicked += () => popup.Open(blend, menu =>
        {
            foreach (LgcStudioDocument.Blend value in Enum.GetValues(typeof(LgcStudioDocument.Blend)))
                menu.AddItem(value.ToString(), value == document.Current.Mode, () => document.SetBlend(value));
        });
        mode.Add(blend);
        controls.Add(mode);
        void ChangeOpacity(int value)
        {
            OpacityChanged?.Invoke(value);
            SyncOpacity();
        }
        opacity.Changed += ChangeOpacity;
        controls.Add(opacity);
        layers.Add(controls);
        layers.Add(list);
        backdropRow.AddToClassList("layer-row");
        backdropRow.tooltip = "仅影响工具内 2D 和 3D 背景，不写入贴图或场景";
        var defaultBackdrop = new Color(.25f, .25f, .25f);
        var swatch = new UnityEditor.UIElements.ColorField
        {
            name = "backdrop-color", value = defaultBackdrop, hdr = false, showAlpha = false
        };
        bool shown = false;
        var eye = IconButton("显示或隐藏", "scenevis_hidden_hover", null);
        bool transparent = false;
        void ShowBackdrop(bool visible)
        {
            shown = visible;
            eye.Q<Image>().image = EditorGUIUtility.FindTexture(visible ? "scenevis_visible_hover" : "scenevis_hidden_hover");
            BackdropChanged?.Invoke(visible ? (Color?)swatch.value : transparent ? (Color?)Color.clear : null);
        }
        eye.clicked += () => ShowBackdrop(!shown);
        swatch.RegisterValueChangedCallback(_ => ShowBackdrop(true));
        backdropRow.RegisterCallback<PointerDownEvent>(e =>
        {
            if (e.button != 1) return;
            e.StopPropagation(); e.PreventDefault();
            popup.Open(eye, menu =>
            {
                menu.AddItem("恢复默认辅助色", shown && swatch.value == defaultBackdrop, () =>
                {
                    transparent = false;
                    swatch.SetValueWithoutNotify(defaultBackdrop);
                    ShowBackdrop(true);
                });
                menu.AddItem("设置为透明（棋盘格）", !shown && transparent, () => { transparent = true; ShowBackdrop(false); });
            }, e.position);
        }, TrickleDown.TrickleDown);
        backdropRow.RegisterCallback<ContextClickEvent>(e => { e.PreventDefault(); e.StopPropagation(); });
        backdropRow.Add(eye);
        backdropRow.Add(swatch);
        backdropRow.Add(new Label("辅助底色"));
        add.clicked += () => { document.Add(); list.scrollOffset = Vector2.zero; };
        var actions = new VisualElement { name = "layer-actions" };
        void AddAction(Button button, string image, string label)
        {
            button.AddToClassList("panel-action");
            button.Add(new Image { image = icon(image), pickingMode = PickingMode.Ignore });
            button.Add(new Label(label) { pickingMode = PickingMode.Ignore });
            actions.Add(button);
        }
        AddAction(add, "增加", "新建");
        AddAction(delete, "移除", "删除");
        delete.clicked += () => LayerAction("删除图层");
        layers.Add(actions);
    }

    public void Bind(LgcStudioDocument value)
    {
        finishRename?.Invoke(false);
        CancelDrag();
        document = value;
        ReleaseLayerImages();
        list.Clear();
        layers.SetEnabled(value != null);
        if (value == null)
        {
            SyncOpacity();
            modeName.text = T("正常");
            layerStatus.tooltip = layerStatus.text = T("未载入");
            selected = null;
            SyncAsset();
            return;
        }
        for (int i = 0; i < value.Layers.Count; i++) list.Add(Layer(value.Layers[i], i));
        list.Add(backdropRow);
        SyncSelection();
        add.SetEnabled(value.CanAdd);
        add.tooltip = T(value.CanAdd ? "新建图层" : "已达到当前尺寸的图层上限");
    }

    public void SyncSelection()
    {
        var row = list.contentContainer[document.Index];
        selected = row;
        for (int i = 0; i < document.Layers.Count; i++)
        {
            var item = list.contentContainer[i];
            item.EnableInClassList("chosen", document.Selected(i));
            item.EnableInClassList("primary-layer", document.Multi && i == document.Index);
        }
        var settings = document.Current;
        modeName.text = T(settings.Mode.ToString());
        SyncOpacity();
        blend.SetEnabled(!settings.Locked);
        delete.SetEnabled(document.Editable);
        UpdateLayerStatus();
        SyncAsset();
        
    }

    private void SelectLayer(VisualElement row)
    {
        int index = list.contentContainer.IndexOf(row);
        if (index >= 0) document.Select(index);
    }

    private void SyncOpacity()
    {
        var layer = document?.Current;
        opacity.Value = layer?.Opacity ?? 100;
        bool enabled = layer != null && !layer.Locked;
        opacity.SetEnabled(enabled);
        options.LayerOpacity.SetEnabled(enabled);
    }

    public void SyncEffect()
    {
        if (document == null || selected == null || selected.childCount < 2) return;
        var layer = document.Current;
        var item = selected.Q<Button>(className: "layer-item");
        if (item == null) return;
        EffectIcons(item, layer);
        AssetButtons();
        var image = item.Q<Image>("layer-preview");
        if (image != null && image.image is Texture2D thumb)
            UpdateThumb(thumb, layer);
    }

    private void UpdateLayerStatus()
    {
        var layer = document.Current;
        int count = 0;
        if (document.Multi)
            for (int i = 0; i < document.Layers.Count; i++) if (document.Selected(i)) count++;
        layerStatus.tooltip = (count > 1 ? T("多选") + " × " + count + "  ·  " : "") + T("当前图层：") + LayerName(layer.Name) + T(layer.Locked ? "（锁定）" : layer.Hidden ? "（隐藏）" : "");
        FitLayerName();
    }

    private void FitLayerName()
    {
        string text = layerStatus.tooltip;
        float width = layerStatus.contentRect.width - 2;
        if (string.IsNullOrEmpty(text) || !(width > 0) || layerStatus.panel == null) { layerStatus.text = text; return; }
        float Measure(string s) => layerStatus.MeasureTextSize(s, 0, VisualElement.MeasureMode.Undefined,
            0, VisualElement.MeasureMode.Undefined).x;
        if (Measure(text) <= width) { layerStatus.text = text; return; }
        var offsets = System.Globalization.StringInfo.ParseCombiningCharacters(text);
        int lo = 0, hi = offsets.Length;
        while (hi - lo > 1)
        {
            int middle = (lo + hi) / 2;
            if (Measure(text.Substring(0, offsets[middle]) + "...") <= width) lo = middle;
            else hi = middle;
        }
        layerStatus.text = text.Substring(0, offsets[lo]) + "...";
    }

    private VisualElement Layer(LgcStudioDocument.Layer settings, int index)
    {
        var row = new VisualElement { userData = settings };
        row.AddToClassList("layer-row");
        row.EnableInClassList("muted", settings.Hidden);
        var eye = IconButton("显示或隐藏", settings.Hidden ? "scenevis_hidden_hover" : "scenevis_visible_hover",
            () => document.Visibility(index));
        row.Add(eye);
        var item = new Button(() => SelectLayer(row));
        item.RegisterCallback<PointerDownEvent>(evt =>
        {
            if (evt.button != 0 || (!evt.shiftKey && !evt.ctrlKey && !evt.commandKey)) return;
            evt.StopImmediatePropagation();
            evt.PreventDefault();
            finishRename?.Invoke(true);
            item.Focus();
            document.SelectRange(index, evt.ctrlKey || evt.commandKey, evt.shiftKey);
        }, TrickleDown.TrickleDown);
        item.AddToClassList("layer-item");
        item.Add(LayerThumb(settings));
        var label = new Label { pickingMode = PickingMode.Ignore, enableRichText = false };
        item.Add(label);
        void RefreshName()
        {
            label.text = LayerName(document.Layers[index].Name);
            item.tooltip = settings.Locked ? T("主色底图已锁定") : label.text + "\n" + T("双击重命名图层") + "\n" + T("Ctrl 多选，Shift 连选，V 批量变换");
        }
        RefreshName();
        EffectIcons(item, settings);
        row.RegisterCallback<PointerDownEvent>(evt =>
        {
            if (evt.button != 1 || pressed != null) return;
            evt.StopImmediatePropagation();
            evt.PreventDefault();
            finishRename?.Invoke(true);
            SelectLayer(row);
            LayerMenu(item, evt.position);
        }, TrickleDown.TrickleDown);
        row.Add(item);
        if (settings.Locked)
        {
            var locked = new Image { image = EditorGUIUtility.FindTexture("LockIcon-On"), tooltip = T("保护主色底图") };
            locked.AddToClassList("layer-lock");
            row.Add(locked);
            return row;
        }

        row.RegisterCallback<PointerDownEvent>(evt =>
        {
            if (evt.shiftKey || evt.ctrlKey || evt.commandKey || evt.target != item || evt.button != 0 || evt.clickCount != 2 || pressed != null) return;
            evt.StopImmediatePropagation();
            evt.PreventDefault();
            finishRename?.Invoke(true);
            SelectLayer(row);
            BeginRename(row, item, label.text, index, RefreshName);
        }, TrickleDown.TrickleDown);

        var handle = new VisualElement { name = "sort-handle", focusable = true, tooltip = T("按住鼠标左键上下拖动排序") };
        handle.Add(new Image { image = sortIcon, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore });
        handle.RegisterCallback<PointerDownEvent>(evt =>
        {
            if (evt.button != 0 || evt.pointerType != UnityEngine.UIElements.PointerType.mouse || pressed != null) return;
            handle.Focus();
            SelectLayer(row);
            pressed = handle;
            pointerId = evt.pointerId;
            origin = evt.position;
            handle.CapturePointer(pointerId);
            evt.StopPropagation();
        });
        handle.RegisterCallback<PointerMoveEvent>(OnDrag);
        handle.RegisterCallback<PointerUpEvent>(OnDrop);
        handle.RegisterCallback<PointerCancelEvent>(_ => CancelDrag());
        handle.RegisterCallback<PointerCaptureOutEvent>(_ => { if (pressed == handle) CancelDrag(); });
        handle.RegisterCallback<KeyDownEvent>(evt => { if (evt.keyCode == KeyCode.Escape) CancelDrag(); });
        row.Add(handle);
        return row;
    }

    private void BeginRename(VisualElement row, Button item, string initial, int index, Action refreshName)
    {
        var field = new TextField { name = "layer-rename", maxLength = Math.Max(128, initial.Length), value = initial };
        item.style.display = DisplayStyle.None;
        row.Insert(row.IndexOf(item) + 1, field);
        void Finish(bool confirm)
        {
            if (field.parent == null || finishRename == null) return;
            finishRename = null;
            item.style.display = StyleKeyword.Null;
            field.RemoveFromHierarchy();
            if (!confirm || field.value.Trim() == initial) return;
            document.Rename(index, field.value);
            refreshName();
            UpdateLayerStatus();
        }
        finishRename = Finish;
        field.RegisterCallback<FocusOutEvent>(_ => Finish(true));
        field.RegisterCallback<KeyDownEvent>(evt =>
        {
            if (evt.keyCode != KeyCode.Return && evt.keyCode != KeyCode.KeypadEnter && evt.keyCode != KeyCode.Escape) return;
#if ENABLE_LEGACY_INPUT_MANAGER
            if (!string.IsNullOrEmpty(Input.compositionString)) return;
#endif
            evt.StopImmediatePropagation();
            evt.PreventDefault();
            Finish(evt.keyCode != KeyCode.Escape);
            item.Focus();
        }, TrickleDown.TrickleDown);
        field.schedule.Execute(() =>
        {
            field.Focus();
            field.SelectAll();
            // Unity 2022 首次排版前可能还没有可选字符，等文字生成后补选一次。
            if (field.cursorIndex != field.selectIndex) return;
            field.schedule.Execute(() =>
            {
                if (field.value == initial && field.cursorIndex == 0 && field.selectIndex == 0)
                    field.SelectAll();
            });
        });
    }

    private void OnDrag(PointerMoveEvent evt)
    {
        if (pressed == null || pointerId != evt.pointerId) return;
        if ((evt.pressedButtons & 1) == 0)
        {
            CancelDrag();
            return;
        }
        pointer = evt.position;
        if (!pressed.ClassListContains("dragging"))
        {
            if ((pointer - origin).sqrMagnitude < 16f) return;
            pressed.AddToClassList("dragging");
            autoScroll = list.schedule.Execute(ScrollAtEdge).Every(35);
        }
        ShowInsertion();
        evt.StopPropagation();
    }

    private void ScrollAtEdge()
    {
        Rect viewport = list.contentViewport.worldBound;
        if (!viewport.Contains(pointer)) return;
        float dy = pointer.y < viewport.yMin + 18 ? -8 : pointer.y > viewport.yMax - 18 ? 8 : 0;
        if (dy == 0) return;
        list.scrollOffset += new Vector2(0, dy);
        ShowInsertion();
    }

    // 插入线最多到主色底图上方，辅助底色不参与图层排序。
    private void ShowInsertion()
    {
        if (!list.contentViewport.worldBound.Contains(pointer))
        {
            marker.RemoveFromHierarchy();
            return;
        }
        foreach (var row in list.contentContainer.Children())
        {
            if (!(row.userData is LgcStudioDocument.Layer layer)) continue;
            if (pointer.y >= row.worldBound.center.y && !layer.Locked) continue;
            if (marker.parent != row) row.Add(marker);
            break;
        }
    }

    private void OnDrop(PointerUpEvent evt)
    {
        if (pressed == null || pointerId != evt.pointerId || evt.button != 0) return;
        if (pressed.ClassListContains("dragging"))
        {
            pointer = evt.position;
            ShowInsertion();
        }
        var before = marker.parent;
        var moving = pressed.parent;
        CancelDrag();
        if (before == null || moving == before) return;
        document.Move(list.contentContainer.IndexOf(before));
        evt.StopPropagation();
    }

    public void CancelDrag()
    {
        if (pressed == null) return;
        var item = pressed;
        pressed = null;
        autoScroll?.Pause();
        autoScroll = null;
        marker.RemoveFromHierarchy();
        item.RemoveFromClassList("dragging");
        if (item.HasPointerCapture(pointerId)) item.ReleasePointer(pointerId);
    }

    private static void Select(VisualElement item)
    {
        foreach (var sibling in item.parent.Children())
            sibling.EnableInClassList("chosen", sibling == item);
    }

    // 内置素材缩略图用矢量绘制。
    private static VisualElement Thumbnail(int shape)
    {
        var tile = new VisualElement { pickingMode = PickingMode.Ignore };
        tile.AddToClassList("thumbnail");
        if (shape < 0) tile.AddToClassList("base-color");
        if (shape == 0) tile.AddToClassList("empty-layer");
        if (shape <= 0) return tile;
        tile.generateVisualContent += ctx =>
        {
            var pen = ctx.painter2D;
            var center = tile.contentRect.center;
            float radius = Mathf.Min(center.x, center.y) * .82f;
            pen.fillColor = pen.strokeColor = tile.resolvedStyle.color;
            pen.BeginPath();
            if (shape == 4)
            {
                pen.lineWidth = radius * .32f;
                pen.Arc(center, radius * .8f, Angle.Degrees(0), Angle.Degrees(360));
                pen.Stroke();
                return;
            }
            int count = shape == 1 ? 10 : shape == 2 ? 60 : 4;
            for (int i = 0; i < count; i++)
            {
                float angle = i * Mathf.PI * 2 / count;
                float r = shape == 2 ? .8f + .2f * Mathf.Cos(6 * angle)
                    : shape == 1 && i % 2 != 0 ? .48f : 1;
                var point = center + new Vector2(Mathf.Sin(angle), -Mathf.Cos(angle)) * (radius * r);
                if (i == 0) pen.MoveTo(point);
                else pen.LineTo(point);
            }
            pen.ClosePath();
            pen.Fill();
        };
        return tile;
    }
}
#endif
