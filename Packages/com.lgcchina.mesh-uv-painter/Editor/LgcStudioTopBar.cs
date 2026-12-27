#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

// 每个窗口独立维护绘制目标与历史。
internal sealed class LgcStudioTopBar : VisualElement
{
    private readonly LgcStudioMenu popup;
    private readonly Label feedback;
    private readonly Label dimensions;
    private IVisualElementScheduledItem clearFeedback;
    private readonly Label project = new Label { name = "project-title", enableRichText = false };
    private readonly Label savedState = new Label { name = "project-state" };
    private string idleMessage, previousFeedback;
    private double previousFeedbackAt;
    private bool offerRepair;
    public event Action RefreshRequested;
    private readonly Button target;
    private readonly Button material;
    private GameObject model;
    private readonly Dictionary<Renderer, int> chosenSlots = new Dictionary<Renderer, int>();
    private LgcStudioTarget binding;
    public event Action<GameObject, Renderer, int> BindRequested;
    public event Action<string> FileRequested;
    public event Action<bool> HistoryRequested;
    public event Action ResetRequested;
    public event Action PreviewChanged;
    public bool Live => this.Q<Button>("scene-preview").ClassListContains("selected");
    public readonly Toggle ShowUV = new Toggle { name = "显示 UV 线条", text = "显示 UV 线条", value = true };
    public event Action ExportRequested;
    public event Action<string> SettingsRequested;
    public Vector2Int ImageSize { get; private set; }
    public string TextureName { get; private set; }
    public bool Loaded => ImageSize.x > 0;

    public LgcStudioTopBar(LgcStudioMenu popup, Label feedback, Label dimensions, Func<string, Texture2D> icon)
    {
        this.popup = popup;
        this.feedback = feedback;
        feedback.RegisterCallback<ClickEvent>(evt =>
        {
            if (evt.button != 0 || !enabledInHierarchy || !feedback.ClassListContains("repair-link")) return;
            popup.Close();
            SettingsRequested?.Invoke("工程信息");
        });
        this.dimensions = dimensions;
        name = "top-bar";
        AddMenu("文件", "文件 / File / ファイル", icon("文件"), FileMenu);
        AddMenu("设置", "设置 / Settings / 設定", icon("设置"), SettingsMenu);
        AddDivider();
        target = AddPicker("target", "拖入模型", typeof(GameObject), ModelMenu);
        material = AddPicker("material", "材质槽", typeof(Material), MaterialMenu);
        DropZone(target);
        AddDivider();
        AddHistory("撤销", false);
        AddHistory("重做", true);

        var spacer = new VisualElement { name = "bar-spacer" };
        spacer.Add(project);
        spacer.Add(savedState);
        savedState.RegisterCallback<ClickEvent>(evt =>
        {
            if (evt.button == 0 && Loaded && savedState.ClassListContains("dirty"))
            { popup.Close(); FileRequested?.Invoke("保存工程"); }
        });
        Add(spacer);
        var flipView = AddButton("flip-view", "水平翻转视图", null);
        flipView.AddToClassList("history");
        AddGlyph(flipView, pen =>
        {
            pen.MoveTo(new Vector2(8, 1)); pen.LineTo(new Vector2(8, 15));
            foreach (int side in new[] { -1, 1 })
            {
                pen.MoveTo(new Vector2(8 + side * 2, 3));
                pen.LineTo(new Vector2(8 + side * 6, 13));
                pen.LineTo(new Vector2(8 + side * 2, 13));
                pen.ClosePath();
            }
        });
        var reset = AddButton("reset-view", "重置视图", () => ResetRequested?.Invoke());
        reset.AddToClassList("switch");
        var resetIcon = icon("重置视图");
        if (resetIcon)
            reset.Add(new Image { image = resetIcon, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore });
        else AddGlyph(reset, DrawReset);
        reset.Add(new Label("重置视图") { pickingMode = PickingMode.Ignore });
        var uvLines = AddSwitch("uv-lines", "UV 线条", "显示 UV 线条", DrawGrid);
        uvLines.clicked += () => ShowUV.value = !ShowUV.value;
        ShowUV.RegisterValueChangedCallback(evt => uvLines.EnableInClassList("selected", evt.newValue));
        var preview = AddSwitch("scene-preview", "实时预览", "在 Unity 场景视图中实时预览", DrawEye);
        preview.clicked += () => { preview.ToggleInClassList("selected"); PreviewChanged?.Invoke(); };
        RegisterCallback<GeometryChangedEvent>(evt =>
            EnableInClassList("compact", evt.newRect.width < 935f));
    }

    private Button AddButton(string id, string hint, Action clicked)
    {
        var button = new Button(clicked) { name = id, tooltip = hint };
        Add(button);
        return button;
    }

    private void AddDivider()
    {
        var divider = new VisualElement { pickingMode = PickingMode.Ignore };
        divider.AddToClassList("divider");
        Add(divider);
    }

    public void OpenViewMenu(Button owner, Action<LgcStudioMenu> populate) => popup.Open(owner, populate);

    private void AddMenu(string title, string hint, Texture2D image, Action<LgcStudioMenu> populate)
    {
        var button = new Button { name = title, tooltip = hint };
        if (image) button.Add(new Image { image = image, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore });
        else button.text = title;
        button.AddToClassList("menu");
        button.clicked += () => popup.Open(button, populate);
        Add(button);
    }

    private Button AddPicker(string id, string text, Type type, Action<LgcStudioMenu> populate)
    {
        var button = new Button { name = id };
        button.AddToClassList("picker");
        button.Add(new Image
        {
            image = EditorGUIUtility.ObjectContent(null, type).image,
            pickingMode = PickingMode.Ignore
        });
        button.Add(new Label(text) { pickingMode = PickingMode.Ignore });
        var arrow = new Image
        {
            image = EditorGUIUtility.FindTexture("icon dropdown"),
            pickingMode = PickingMode.Ignore
        };
        arrow.AddToClassList("arrow");
        button.Add(arrow);
        button.clicked += () =>
        {
            if (id == "target" && !model) { popup.Close(); ShowFeedback("将模型拖到此处或画布"); return; }
            popup.Open(button, populate);
        };
        Add(button);
        return button;
    }

    public void DropZone(VisualElement element, Func<bool> allow = null)
    {
        GameObject Dragged()
        {
            foreach (var item in DragAndDrop.objectReferences)
            {
                if (item is GameObject go) return go;
                if (item is Component component) return component.gameObject;
            }
            return null;
        }
        element.RegisterCallback<DragUpdatedEvent>(evt =>
        {
            if (!enabledInHierarchy || allow?.Invoke() == false || !Dragged()) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Link;
            evt.StopPropagation();
        });
        element.RegisterCallback<DragPerformEvent>(evt =>
        {
            var go = Dragged();
            if (!enabledInHierarchy || allow?.Invoke() == false || !go) return;
            DragAndDrop.AcceptDrag();
            evt.StopPropagation();
            popup.Close();
            Choose(go);
        });
    }

    public void Choose(GameObject go)
    {
        var slots = LgcStudioTarget.Slots(go);
        if (slots.Count == 0) { ShowFeedback("请选择带有 UV0 和材质的三角网格"); return; }
        BindRequested?.Invoke(go, slots[0].renderer, slots[0].slot);
    }

    private static string PathOf(GameObject root, Renderer renderer)
    {
        var path = renderer.name;
        for (var t = renderer.transform.parent; t && t != root.transform && renderer.gameObject != root; t = t.parent)
            path = t.name + " / " + path;
        return path;
    }

    private void ModelMenu(LgcStudioMenu menu)
    {
        if (model)
        {
            var slots = LgcStudioTarget.Slots(model);
            var first = new Dictionary<Renderer, int>();
            var names = new HashSet<string>();
            var duplicates = new HashSet<string>();
            foreach (var item in slots)
            {
                if (!first.ContainsKey(item.renderer))
                {
                    first.Add(item.renderer, item.slot);
                    if (!names.Add(item.renderer.name)) duplicates.Add(item.renderer.name);
                }
                if (chosenSlots.TryGetValue(item.renderer, out int last) && last == item.slot)
                    first[item.renderer] = last;
            }
            int number = 0;
            foreach (var pair in first)
            {
                var mesh = pair.Key;
                string path = PathOf(model, mesh);
                string label = duplicates.Contains(mesh.name) ? path : mesh.name;
                menu.AddItem($"{++number} · {label}", binding?.Renderer == mesh,
                    () => BindRequested?.Invoke(model, mesh, pair.Value), model.name + " / " + path);
            }
            if (number > 0) menu.AddSeparator();
            menu.AddItem("定位模型", false, LocateCurrentMesh);
            menu.AddItem("移除模型", false, () => BindRequested?.Invoke(null, null, -1));
        }
    }

    private void LocateCurrentMesh()
    {
        var renderer = binding?.Renderer;
        if (!renderer) { ShowFeedback("找不到绘制对象"); return; }

        if (!EditorUtility.IsPersistent(renderer)) { ShowInHierarchy(renderer); return; }

        // 用预制件中的组件身份匹配，避免同名或共用 Mesh 的其他子物体被误选。
        var matches = new List<Renderer>();
        string path = AssetDatabase.GetAssetPath(renderer);
        foreach (var candidate in StageUtility.GetCurrentStageHandle().FindComponentsOfType<Renderer>())
        {
            if (candidate.GetType() != renderer.GetType() || !PrefabUtility.IsPartOfPrefabInstance(candidate)) continue;
            if (PrefabUtility.GetCorrespondingObjectFromSourceAtPath(candidate, path) == renderer)
                matches.Add(candidate);
        }
        if (matches.Count == 0) { ShowFeedback("当前层级中没有该网格的实例"); return; }
        if (matches.Count == 1) { ShowInHierarchy(matches[0]); return; }
        popup.Open(target, menu =>
        {
            int index = 0;
            foreach (var match in matches)
            {
                var root = match.transform.root.gameObject;
                string label = match.gameObject.scene.name + " / " + root.name;
                if (match.gameObject != root) label += " / " + PathOf(root, match);
                menu.AddItem($"{++index} · {label}", false, () => ShowInHierarchy(match), label);
            }
        });
    }

    private void ShowInHierarchy(Renderer renderer)
    {
        if (!renderer || EditorUtility.IsPersistent(renderer) ||
            !StageUtility.GetCurrentStageHandle().Contains(renderer.gameObject))
        {
            ShowFeedback("当前层级中没有该网格的实例");
            return;
        }
        // 只展开层级窗口，不切换 Selection、绘制对象或项目目录。
        EditorApplication.ExecuteMenuItem("Window/General/Hierarchy");
        EditorGUIUtility.PingObject(renderer.gameObject);
    }

    private void MaterialMenu(LgcStudioMenu menu)
    {
        if (!model || binding == null || !binding.Renderer)
        {
            menu.AddItem("先选择模型…", false, () => ShowFeedback("将模型拖到此处或画布"));
            return;
        }
        foreach (var item in LgcStudioTarget.Slots(model))
        {
            if (item.renderer != binding.Renderer) continue;
            string label = item.slot + " · " + item.renderer.sharedMaterials[item.slot].name;
            menu.AddItem(label, binding.Slot == item.slot, () => BindRequested?.Invoke(model, item.renderer, item.slot), item.label);
        }
        if (menu.childCount > 0) menu.AddSeparator();
        menu.AddItem("刷新材质槽", false, () => RefreshRequested?.Invoke());
    }

    public void SetDocument(LgcStudioDocument doc, GameObject root, LgcStudioTarget current)
    {
        if (model != root) chosenSlots.Clear();
        if (current != null && current.Renderer) chosenSlots[current.Renderer] = current.Slot;
        model = root;
        binding = current;
        ((Label)target[1]).text = root && current?.Renderer ? current.Renderer.name : T("拖入模型");
        target.tooltip = root && current?.Renderer ? root.name + " / " + PathOf(root, current.Renderer) : T("将模型拖到此处或画布");
        ((Label)material[1]).text = current == null || !current.Material ? T("材质槽") : current.Slot + " · " + current.Material.name;
        material.tooltip = current != null && current.Renderer && current.Material ? current.Label : T("选择模型后读取材质主色贴图");
        this.Q<Button>("flip-view").SetEnabled(doc != null);
        ImageSize = doc == null ? Vector2Int.zero : new Vector2Int(doc.Width, doc.Height);
        TextureName = doc?.Name;
        dimensions.text = doc == null ? "" : $"{ImageSize.x} × {ImageSize.y} px";
        dimensions.tooltip = doc == null ? "" : TextureName + " · " + dimensions.text;
    }

    private void FileMenu(LgcStudioMenu menu)
    {
        foreach (string command in new[] { "新建工程", "新建空白画布", "打开已有工程", "恢复暂存", "保存工程", "工程另存", "定位工程路径" })
            menu.AddItem(command, false, () => FileRequested?.Invoke(command));
        menu.AddSeparator();
        menu.AddItem("导出贴图", false, () => ExportRequested?.Invoke());
        menu.AddItem("定位贴图输出", false, () => FileRequested?.Invoke("定位贴图输出"));
        menu.AddSeparator();
        menu.AddItem("退出工具", false, () => FileRequested?.Invoke("退出工具"));
    }

    private void SettingsMenu(LgcStudioMenu menu)
    {
        void Entry(string title) => menu.AddItem(title + "…", false, () => SettingsRequested?.Invoke(title));
        menu.AddItem("语言 / Language / 言語…", false, () => SettingsRequested?.Invoke("语言"));
        Entry("快捷键");
        Entry("绘制精度");
        Entry("自动保存");
        Entry("杂项");
        menu.AddSeparator();
        Entry("工程信息");
        Entry("使用协议");
        Entry("关于作者");
        Entry("赞助");
    }

    public void UpdateProject(LgcStudioDocument doc, bool dirty)
    {
        bool saved = !string.IsNullOrEmpty(doc?.Path);
        project.text = doc == null ? "" : saved ? System.IO.Path.GetFileNameWithoutExtension(doc.Path) : doc.Name;
        savedState.text = doc == null ? "" : T(!saved || dirty ? "未保存" : "已保存");
        savedState.EnableInClassList("dirty", !saved || dirty);
        project.tooltip = doc?.Path ?? project.text;
        savedState.tooltip = doc != null && (!saved || dirty) ? T("点击保存工程") : savedState.text;
    }

    public void SetHint(string hint, bool repair, bool preserveFeedback)
    {
        string message = T(hint);
        if (preserveFeedback && idleMessage == message && offerRepair == repair) return;
        idleMessage = message;
        offerRepair = repair;
        clearFeedback?.Pause();
        RestoreHint();
    }

    private void RestoreHint()
    {
        feedback.RemoveFromClassList("repeat-feedback");
        feedback.EnableInClassList("repair-link", offerRepair);
        feedback.tooltip = feedback.text = idleMessage;
    }

    public void ShowFeedback(string command)
    {
        feedback.RemoveFromClassList("repair-link");
        string message = T(command);
        double now = EditorApplication.timeSinceStartup;
        feedback.EnableInClassList("repeat-feedback", previousFeedback == message && now - previousFeedbackAt <= 5.2);
        previousFeedback = message;
        previousFeedbackAt = now;
        feedback.tooltip = feedback.text = message;
        clearFeedback?.Pause();
        clearFeedback = feedback.schedule.Execute(RestoreHint).StartingIn(5200);
    }

    private void AddHistory(string title, bool redo)
    {
        var button = AddButton(title, title, () => HistoryRequested?.Invoke(redo));
        button.AddToClassList("history");
        AddGlyph(button, pen => DrawArrow(pen, redo));
    }

    private Button AddSwitch(string id, string title, string hint, Action<Painter2D> icon)
    {
        var button = new Button { name = id, tooltip = hint };
        button.AddToClassList("switch");
        button.AddToClassList("selected");
        AddGlyph(button, icon);
        button.Add(new Label(title) { pickingMode = PickingMode.Ignore });
        Add(button);
        return button;
    }

    private static void AddGlyph(Button button, Action<Painter2D> draw)
    {
        var glyph = new VisualElement { pickingMode = PickingMode.Ignore };
        glyph.AddToClassList("glyph");
        glyph.generateVisualContent += ctx =>
        {
            var pen = ctx.painter2D;
            pen.strokeColor = glyph.resolvedStyle.color;
            pen.lineWidth = 1.5f;
            pen.lineCap = LineCap.Round;
            pen.lineJoin = LineJoin.Round;
            pen.BeginPath();
            draw(pen);
            pen.Stroke();
        };
        button.Add(glyph);
    }

    private static void DrawArrow(Painter2D pen, bool redo)
    {
        Vector2 Point(float x, float y) => new Vector2(redo ? 16 - x : x, y);
        pen.MoveTo(Point(5.5f, 2.5f));
        pen.LineTo(Point(2, 6));
        pen.LineTo(Point(5.5f, 9.5f));
        pen.MoveTo(Point(2, 6));
        pen.LineTo(Point(9, 6));
        pen.BezierCurveTo(Point(15, 6), Point(15, 13), Point(9, 13));
        pen.LineTo(Point(6, 13));
    }

    private static void DrawReset(Painter2D pen)
    {
        for (int i = 0; i < 4; i++)
        {
            float x = (i & 1) == 0 ? 2 : 14;
            float y = (i & 2) == 0 ? 2 : 14;
            pen.MoveTo(new Vector2(x == 2 ? 6 : 10, y));
            pen.LineTo(new Vector2(x, y));
            pen.LineTo(new Vector2(x, y == 2 ? 6 : 10));
        }
    }

    private static void DrawGrid(Painter2D pen)
    {
        pen.lineWidth = 1.2f;
        for (int i = 2; i <= 14; i += 4)
        {
            pen.MoveTo(new Vector2(i, 2));
            pen.LineTo(new Vector2(i, 14));
            pen.MoveTo(new Vector2(2, i));
            pen.LineTo(new Vector2(14, i));
        }
    }

    private static void DrawEye(Painter2D pen)
    {
        pen.MoveTo(new Vector2(1, 8));
        pen.BezierCurveTo(new Vector2(4, 1.5f), new Vector2(12, 1.5f), new Vector2(15, 8));
        pen.BezierCurveTo(new Vector2(12, 14.5f), new Vector2(4, 14.5f), new Vector2(1, 8));
        pen.ClosePath();
        pen.MoveTo(new Vector2(10, 8));
        pen.Arc(new Vector2(8, 8), 2, Angle.Degrees(0), Angle.Degrees(360));
    }
}
#endif
