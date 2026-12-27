#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using ColorField = UnityEditor.UIElements.ColorField;

// 各工具保留自己的控件与参数。收起和切换只改变可见性，不触发绘画。
internal sealed class LgcStudioToolOptions : ScrollView
{
    private readonly Dictionary<string, VisualElement> pages = new Dictionary<string, VisualElement>();
    private readonly Action<string> feedback;
    public readonly LgcStudioNumber LayerOpacity = new LgcStudioNumber("transform-opacity", "不透明度", 0, 100, 100, "%", true);

    public LgcStudioToolOptions(Action<string> feedback, Toggle showUV, Texture2D flipIcon) : base(ScrollViewMode.Vertical)
    {
        this.feedback = feedback;
        name = "tool-options";
        BuildTransform(Page("选择"), flipIcon);
        BuildSelection(Page("选区"));

        var brush = Page("画笔");
        BuildBrush(brush, "brush");
        var color = Foreground(brush, "brush-color");
        Check(brush, "锁定透明像素").tooltip = "只改变已有像素的颜色，保留每个像素的透明度";
        SizeHint(brush);
        var eraser = Page("橡皮");
        Choices(eraser, "eraser-mode", 2, "笔刷擦除", "整岛擦除");
        BuildBrush(eraser, "eraser");
        SizeHint(eraser);
        var fill = Page("填充");
        var fillColor = Foreground(fill, "fill-color");
        color.RegisterValueChangedCallback(evt => fillColor.SetValueWithoutNotify(evt.newValue));
        fillColor.RegisterValueChangedCallback(evt => color.SetValueWithoutNotify(evt.newValue));
        fill.Add(new LgcStudioNumber("fill-opacity", "不透明度", 0, 100, 100, "%", true));
        Section(fill, "填充范围");
        Choices(fill, "fill-scope", 1, "按UV边界", "按绘制内容", "按相同颜色", "按框选范围");

        var text = Page("文本");
        Section(text, "文字内容");
        text.Add(new TextField { name = "text-value", multiline = true, maxLength = 256 });
        Section(text, "字体");
        var fonts = new List<string>(Font.GetOSInstalledFontNames());
        if (fonts.Count == 0) fonts.Add("Arial");
        var font = new DropdownField(fonts, Mathf.Max(0, fonts.IndexOf("Microsoft YaHei"))) { name = "text-font" };
        text.Add(font);
        text.Add(new LgcStudioNumber("text-size", "字号", 6, 384, 64, "px", true));
        var ink = Foreground(text, "text-color");
        ink.value = Color.white;
        ink.tooltip = "文字颜色";
        ActionButton(text, "新建文字图层");
        ActionButton(text, "更新当前文字").SetEnabled(false);
        var textHint = new Label("2D 使用选择工具调整位置，3D 创建文字后在模型上定位") ;
        textHint.AddToClassList("size-hint");
        text.Add(textHint);
        var gradient = Page("渐变");
        Choices(gradient, "gradient-mode", 2, "渐变绘制", "渐变擦除");
        Section(gradient, "颜色与透明度");
        var ramp = new Gradient();
        ramp.SetKeys(new[] { new GradientColorKey(Color.black, 0), new GradientColorKey(Color.white, 1) },
            new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(1, 1) });
        gradient.Add(new UnityEditor.UIElements.GradientField { name = "gradient-ramp", value = ramp });
        ActionButton(gradient, "反转渐变");
        gradient.Add(new LgcStudioNumber("gradient-opacity", "不透明度", 0, 100, 100, "%", true));
        Section(gradient, "在画布拖动方向线");
        var hint = new Label("上方色标调透明度，下方色标调颜色");
        hint.AddToClassList("size-hint");
        gradient.Add(hint);
        var actions = Row(gradient);
        ActionButton(actions, "取消渐变");
        ActionButton(actions, "应用渐变");
        Section(gradient, "Enter 确认  ·  Esc 取消");

        BuildUV(Page("UV操作"), showUV);
        BuildMirror(Page("镜像"));
        void Explain(string id, string hint)
        {
            var element = this.Q(id);
            if (element != null) element.tooltip = hint;
        }
        Explain("自动选择图层", "点击画布时选中最上方有可见像素的图层");
        Explain("显示变换框", "显示移动、缩放与旋转手柄");
        Explain("保持比例", "缩放时保持宽高比，拖动时按 Shift 临时切换");
        Explain("孤岛隔离", "限制笔画只能落在起笔所在的 UV 岛");
        Explain("镜像素材方向", "翻转对称副本的朝向，关闭时只对称位置");
        Explain("应用变换", "确认当前位置、形状与不透明度");
        Explain("重置", "撤销本次变换并恢复原位");
        Explain("方形", "拖动选择矩形区域，可从画布外开始");
        Explain("圆形", "拖动选择圆形或椭圆形区域");
        Explain("套索", "拖动手绘，单击加点，双击或回车闭合");
        Explain("按绘制内容", "填充相连的非透明像素");
        Explain("gradient-ramp", "上方色标调透明度，下方色标调颜色");
        Explain("应用渐变", "写入像素，之后可在同层新建渐变");
        Explain("启用对称绘画", "调整并锁定对称轴后，新笔画与盖印将生成对称副本");


    }

    public void BindShapes(Button tool, Func<string, Texture2D> icon)
    {
        var toolbarImage = tool.Q<Image>();
        var tips = this.Q("lasso-tips");
        foreach (var button in this.Q("selection-shape").Query<Button>().ToList())
        {
            var texture = icon(button.name == "套索" ? "多边形套索" : button.name + "套索");
            if (texture != null)
            {
                button.text = "";
                button.Add(new Image { image = texture, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore });
                button.Add(new Label(button.name) { pickingMode = PickingMode.Ignore });
            }
            void UpdateShape()
            {
                if (texture != null && toolbarImage != null) toolbarImage.image = texture;
                tips.style.display = button.name == "套索" ? DisplayStyle.Flex : DisplayStyle.None;
                this.Q("shape-tips").style.display = button.name == "套索" ? DisplayStyle.None : DisplayStyle.Flex;
            }
            button.clicked += UpdateShape;
            if (button.ClassListContains("selected")) UpdateShape();
        }
    }

    public void ShowTool(string tool)
    {
        bool show = tool != null && pages.ContainsKey(tool);
        style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
        if (!show) return;
        foreach (var page in pages)
            page.Value.style.display = page.Key == tool ? DisplayStyle.Flex : DisplayStyle.None;
        scrollOffset = Vector2.zero;
    }

    private VisualElement Page(string tool)
    {
        var page = new VisualElement { name = tool + "-options" };
        page.AddToClassList("option-page");
        pages.Add(tool, page);
        Add(page);
        return page;
    }

    private static void Section(VisualElement parent, string text)
    {
        var label = new Label(text);
        label.AddToClassList("section-title");
        parent.Add(label);
    }

    private static VisualElement Row(VisualElement parent)
    {
        var row = new VisualElement();
        row.AddToClassList("option-row");
        parent.Add(row);
        return row;
    }

    private static Button ActionButton(VisualElement parent, string label, Action action = null)
    {
        var button = new Button(action) { name = label, text = label };
        button.AddToClassList("option-button");
        parent.Add(button);
        return button;
    }

    private static void Choices(VisualElement parent, string id, int columns, params string[] labels)
    {
        var group = new VisualElement { name = id };
        parent.Add(group);
        var buttons = new List<Button>();
        var row = group;
        foreach (var label in labels)
        {
            if (buttons.Count % columns == 0) row = Row(group);
            var button = ActionButton(row, label);
            button.EnableInClassList("selected", buttons.Count == 0);
            button.clicked += () =>
            {
                foreach (var other in buttons)
                    other.EnableInClassList("selected", other == button);
            };
            buttons.Add(button);
        }
    }

    private static Toggle Check(VisualElement parent, string label, bool initial = false)
    {
        var field = new Toggle { name = label, text = label, value = initial };
        parent.Add(field);
        return field;
    }

    private static ColorField Foreground(VisualElement parent, string id)
    {
        var row = Row(parent);
        row.Add(new Label("颜色"));
        var field = new ColorField
        {
            name = id, value = Color.yellow, showAlpha = false, hdr = false,
            tooltip = "画笔和填充共用前景色"
        };
        row.Add(field);
        return field;
    }

    private static void SizeHint(VisualElement page)
    {
        var hint = new Label("缩放模式请前往 设置 → 绘制精度 调整");
        hint.AddToClassList("size-hint");
        page.Add(hint);
    }

    private static void BuildBrush(VisualElement page, string tool)
    {
        page.Add(new LgcStudioNumber(tool + "-size", "大小", 1, 256, 32, "px", true));
        page.Add(new LgcStudioNumber(tool + "-opacity", "不透明度", 0, 100, 100, "%", true));
        page.Add(new LgcStudioNumber(tool + "-hardness", "边缘硬度", 0, 100, 100, "%", true));
        page.Add(new LgcStudioNumber(tool + "-smooth", "笔画平滑", 0, 100, 15, "%", true)
            { tooltip = "减少手抖，0 为关闭，直线不受影响" });
    }

    private void BuildTransform(VisualElement page, Texture2D flipIcon)
    {
        Check(page, "自动选择图层");
        Check(page, "显示变换框", true);
        page.Add(LayerOpacity);
        LayerOpacity.tooltip = "只调整选中像素，不改变图层面板的不透明度";
        Section(page, "移动选中内容");
        ActionButton(page, "居中").tooltip = "将选中内容的中心移到画布中心";
        Choices(page, "move-axis", 2, "自由移动", "自定义轴", "锁定 X", "锁定 Y");
        page.Q("自由移动").tooltip = "按住 Shift 拖动，临时锁定水平或垂直方向";
        page.Q("自定义轴").tooltip = "在画布点击两点，设定移动方向";
        page.Q("锁定 X").tooltip = "固定 X 坐标，仅上下移动";
        page.Q("锁定 Y").tooltip = "固定 Y 坐标，仅左右移动";
        IntegerField Offset(string axis)
        {
            var row = Row(page);
            row.Add(new Label(axis));
            var field = new IntegerField { name = "offset-" + axis, isDelayed = true };
            row.Add(field);
            row.Add(new Label("px"));
            return field;
        }
        Offset("X");
        Offset("Y");
        Check(page, "保持比例", true);
        page.Add(new LgcStudioNumber("layer-scale", "宽度", 1, 1000, 100, "%", true));
        page.Add(new LgcStudioNumber("layer-height", "高度", 1, 1000, 100, "%", true));
        page.Add(new LgcStudioNumber("layer-angle", "旋转", -180, 180, 0, "°", true));
        Section(page, "翻转");
        var flips = Row(page);
        flips.AddToClassList("flip-row");
        flips.RegisterCallback<GeometryChangedEvent>(evt =>
            flips.EnableInClassList("narrow", evt.newRect.width < 174));
        void Flip(string label, bool vertical)
        {
            var button = ActionButton(flips, label);
            button.tooltip = label;
            button.text = "";
            button.AddToClassList("flip-button");
            var image = new Image { image = flipIcon, pickingMode = PickingMode.Ignore };
            image.AddToClassList("flip-icon");
            if (vertical) image.style.rotate = new Rotate(Angle.Degrees(90));
            button.Add(image);
            button.Add(new Label(label) { pickingMode = PickingMode.Ignore });
        }
        Flip("水平翻转", false);
        Flip("垂直翻转", true);
        var buttons = Row(page);
        ActionButton(buttons, "重置");
        ActionButton(buttons, "应用变换");
        Section(page, "Enter 确认  ·  Esc 取消");
    }

    private void BuildSelection(VisualElement page)
    {
        Section(page, "套索形状");
        Choices(page, "selection-shape", 3, "方形", "圆形", "套索");
        var tips = new Label("拖动手绘，单击加点，双击或回车闭合") { name = "lasso-tips" };
        tips.AddToClassList("size-hint");
        tips.style.display = DisplayStyle.None;
        page.Add(tips);
        var shapeTips = new Label("Shift 正方形或正圆 · Ctrl 减去") { name = "shape-tips" };
        shapeTips.AddToClassList("size-hint");
        page.Add(shapeTips);
        Section(page, "框选模式");
        Choices(page, "selection-mode", 3, "新建", "添加", "减去");
        Section(page, "选区操作");
        var row = Row(page);
        ActionButton(row, "全选");
        ActionButton(row, "反选");
        ActionButton(page, "取消选择");
        Section(page, "选区内容");
        ActionButton(page, "复制选区").tooltip = "复制当前图层的选中像素到工具剪贴板";
        ActionButton(page, "粘贴选区").tooltip = "将复制的像素粘贴为新图层";
        ActionButton(page, "复制选区为图层");
        ActionButton(page, "提取选区为图层").tooltip = "将选中像素移入新图层，原位置变透明";
    }

    private void BuildUV(VisualElement page, Toggle showUV)
    {
        var root = page;
        Foldout Group(string caption, bool open)
        {
            var group = new Foldout { name = caption, text = caption, value = open };
            group.AddToClassList("uv-group");
            root.Add(group);
            return group;
        }
        page = Group("UV 显示", true);
        Check(page, "仅显示当前材质UV", true);
        page.Add(showUV);
        var colorRow = Row(page);
        colorRow.Add(new Label("线条颜色"));
        colorRow.Add(new ColorField
        {
            name = "uv-color", value = new Color(.65f, .65f, .65f), showAlpha = false, hdr = false
        });
        page.Add(new LgcStudioNumber("uv-opacity", "线条不透明度", 0, 100, 85, "%", true));
        page = Group("绘画边界", false);
        var limit = Check(page, "UV 边界限制", true);
        Check(page, "孤岛隔离", true);
        var expand = new LgcStudioNumber("uv-expand", "边界扩展", -128, 128, 5, "px", true)
        {
            tooltip = "正值向外扩展，负值向内收缩"
        };
        page.Add(expand);
        var legend = new Label("选中线为绿色，扩展或内收后的绘画边界为青蓝色");
        legend.AddToClassList("size-hint");
        page.Add(legend);
        limit.RegisterValueChangedCallback(evt => expand.SetEnabled(evt.newValue));
        page = Group("选择与保护", true);
        Choices(page, "uv-mode", 2, "孤岛选择", "框选区域");
        Section(page, "Shift 添加 · Ctrl 减去");
        var row = Row(page);
        var hide = ActionButton(row, "隐藏所选");
        var protect = ActionButton(row, "锁定所选");
        protect.tooltip = "锁定后仍能看到所选 UV，但不能在其中绘画";
        row = Row(page);
        ActionButton(row, "只显示所选");
        var edit = ActionButton(row, "只编辑所选");
        edit.tooltip = "只允许在选中的 UV 区域绘画";
        ActionButton(page, "取消选择");
        ActionButton(page, "恢复全部显示与编辑");
    }

    private static void SetSwitch(Button button, bool on, string offText, string onText)
    {
        button.EnableInClassList("selected", on);
        button.text = LgcStudioLocale.T(on ? onText : offText);
    }

    private Action resetMirror;

    public void ResetProjectTools()
    {
        this.Q<Toggle>("启用对称绘画").value = false;
        resetMirror();
        foreach (var button in this.Q("move-axis").Query<Button>().ToList())
            button.EnableInClassList("selected", button.name == "自由移动");
    }

    private void BuildMirror(VisualElement page)
    {
        var line = Row(page);
        line.name = "mirror-line";
        var enabled = Check(line, "启用对称绘画");
        enabled.text = "启用对称";
        var status = new Label("待锁定后生效") { name = "mirror-status" };
        page.Add(status);
        var controls = new VisualElement { name = "mirror-controls" };
        page.Add(controls);
        Section(controls, "对称轴");
        controls.Add(new LgcStudioNumber("mirror-axis", "中心 X", 0, 100, 50, "%", true));
        controls.Add(new LgcStudioNumber("mirror-y", "中心 Y", 0, 100, 50, "%", true));
        controls.Add(new LgcStudioNumber("mirror-angle", "旋转", -180, 180, 0, "°", true));
        Check(controls, "镜像素材方向", true).text = "镜像方向";
        var axis = ActionButton(line, "锁定轴");
        var reset = ActionButton(line, "重置轴");
        reset.tooltip = "重置轴";
        reset.text = "";
        Section(controls, "手动镜像选择内容");
        Choices(controls, "mirror-source", 1, "轴左侧 → 右侧", "轴右侧 → 左侧");
        var mirror = ActionButton(controls, "镜像当前内容");
        mirror.tooltip = "锁定对称轴后，将来源侧的绘制内容镜像到另一侧";
        void Lock(bool locked)
        {
            SetSwitch(axis, locked, "锁定轴", "调整轴");
            status.text = LgcStudioLocale.T(locked ? "对称已生效" : "待锁定后生效");
            status.EnableInClassList("ready", locked);
            mirror.SetEnabled(locked);
            foreach (string key in new[] { "mirror-axis", "mirror-y", "mirror-angle" }) controls.Q(key).SetEnabled(enabled.value && !locked);
        }
        axis.clicked += () => Lock(!axis.ClassListContains("selected"));
        resetMirror = () => { Lock(false); controls.Q<LgcStudioNumber>("mirror-axis").Value = 50;
            controls.Q<LgcStudioNumber>("mirror-y").Value = 50; controls.Q<LgcStudioNumber>("mirror-angle").Value = 0; };
        reset.clicked += resetMirror;
        void Enable(bool on)
        {
            // 已经联动的文字和盖印可独立调整朝向，无需重新开启对称绘画。
            controls.Q("mirror-source").SetEnabled(on);
            axis.SetEnabled(on);
            reset.SetEnabled(on);
            status.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
            Lock(false);
        }
        enabled.RegisterValueChangedCallback(evt => Enable(evt.newValue));
        Enable(false);
    }
}

// 滑动和精确输入共用同一数值，切换图层时可静默更新。
internal sealed class LgcStudioNumber : VisualElement
{
    private readonly SliderInt slider;
    private readonly IntegerField number;
    public event System.Action<int> Changed;

    public int Value
    {
        get => slider.value;
        set
        {
            slider.SetValueWithoutNotify(Mathf.Clamp(value, slider.lowValue, slider.highValue));
            number.SetValueWithoutNotify(slider.value);
        }
    }

    public LgcStudioNumber(string id, string label, int min, int max, int initial, string unit, bool stacked = false)
    {
        name = id;
        AddToClassList("studio-number");
        slider = new SliderInt(min, max) { name = id + "-slider" };
        number = new IntegerField { name = id + "-input", isDelayed = true };
        var suffix = new Label(unit) { pickingMode = PickingMode.Ignore };
        suffix.AddToClassList("unit");
        VisualElement head = this;
        if (stacked)
        {
            AddToClassList("stacked");
            head = new VisualElement();
            head.AddToClassList("number-head");
            Add(head);
        }
        head.Add(new Label(label));
        if (!stacked) Add(slider);
        head.Add(number);
        head.Add(suffix);
        if (stacked) Add(slider);
        Value = initial;
        slider.RegisterValueChangedCallback(evt =>
        {
            number.SetValueWithoutNotify(evt.newValue);
            Changed?.Invoke(evt.newValue);
        });
        number.RegisterValueChangedCallback(evt =>
        {
            Value = evt.newValue;
            Changed?.Invoke(Value);
        });
    }
}
#endif
