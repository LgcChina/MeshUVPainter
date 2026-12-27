#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

// 编辑时使用草稿，关闭或取消均不提交。语言偏好只影响本工具。
internal sealed partial class LgcStudioSettingsDialog : LgcStudioDialog
{
    private static readonly string[] LanguageNames = { "简体中文", "日本語", "English" };
    private static readonly string[] Samples =
    {
        "文件     设置          画笔     橡皮     填充          导出贴图",
        "ファイル     設定          ブラシ     消しゴム     塗りつぶし          書き出し",
        "File     Settings          Brush     Eraser     Fill          Export Texture"
    };
    private static readonly string[] Commands =
        { "选择", "选区", "画笔", "橡皮", "填充", "渐变", "撤销", "重做", "减小画笔", "增大画笔", "显示或隐藏当前图层", "聚焦选择 / 重置视图", "按住拖动旋转视图", "水平翻转视图" };
    private static readonly string Modifier = Application.platform == RuntimePlatform.OSXEditor ? "Cmd" : "Ctrl";
    private static readonly string[] Defaults =
        { "V", "M", "B", "E", "G", "Shift + G", Modifier + " + Z", Modifier + " + Y", "[", "]", "H", "F", "R", "X" };
    private readonly string scriptPath;
    private int precision;
    private const string BrushModeKey = "LGC.UVStudio.BrushTextureSize", EraserModeKey = "LGC.UVStudio.EraserTextureSize";
    private bool brushTexture = UnityEditor.EditorPrefs.GetBool(BrushModeKey);
    private bool eraserTexture = UnityEditor.EditorPrefs.GetBool(EraserModeKey);
    public bool ScreenSize(string tool) => !(tool == "eraser" ? eraserTexture : brushTexture);
    public event Action LanguageChanged;
    public int Edge => precision == 0 ? 0 : int.Parse(Sizes[precision]);
    private string[] shortcuts = (string[])Defaults.Clone();
    private Action apply;
    private Button recording;
    private int recordingIndex;
    private string[] draft;
    private const string ShortcutHint = "点击键位后按下新组合键";

    public LgcStudioSettingsDialog(LgcStudioTopBar bar, VisualElement workspace, LgcStudioPanels layers, string path)
        : base("settings", "设置", bar, workspace, layers)
    {
        scriptPath = path;
        RegisterCallback<DetachFromPanelEvent>(_ => StopSponsorRequest());
    }

    protected override void OnClosing()
    {
        StopSponsorRequest();
        if (body.Q("bind-slot") != null || body.Q("project-size") != null) body.Clear();
    }

    private void PrepareDialog()
    {
        StopSponsorRequest();
        body.Clear();
        recording = null;
        apply = null;
        submit = null;
        confirm.SetEnabled(true);
        notice.text = "";
        confirm.text = T("应用");
        cancel.style.display = DisplayStyle.Flex;
        confirm.style.display = DisplayStyle.Flex;
    }

    public void Open(string page)
    {
        PrepareDialog();
        switch (page)
        {
            case "语言": Language(); break;
            case "快捷键": Shortcuts(); break;
            case "绘制精度": Precision(); break;
            case "工程信息": ProjectInfo(); break;
            case "杂项": Misc(); break;
            case "自动保存": BackupSettings(); break;
            case "新建空白画布": NewCanvas(); break;
            case "关于作者": About(); break;
            case "赞助": Sponsor(); break;
            default: return;
        }
        Show(page);
    }

    protected override void Confirm()
    {
        if (submit != null && !submit()) return;
        apply?.Invoke();
        Close();
        if (apply != null) bar.ShowFeedback("设置已更新");
    }

    private Label Note(string id, string text)
    {
        var label = new Label(T(text)) { name = id };
        label.AddToClassList("settings-note");
        body.Add(label);
        return label;
    }

    private void Language()
    {
        int choice = LgcStudioLocale.Language;
        var row = Row("界面语言");
        var sample = Note("language-sample", Samples[choice]);
        sample.AddToClassList("settings-preview");
        Choices(row, "language-options", choice, i => sample.text = Samples[choice = i], LanguageNames);
        notice.text = T("应用后切换界面语言");
        apply = () => { LgcStudioLocale.Set(choice); LanguageChanged?.Invoke(); };
    }

    private void Precision()
    {
        int choice = precision;
        var row = Row("绘制长边");
        var preview = Note("precision-preview", "");
        preview.AddToClassList("settings-preview");
        var resize = new Toggle { name = "resize-current", text = T("同时调整当前工程（清空撤销记录）") };
        resize.SetEnabled(bar.Loaded);
        body.Add(resize);
        notice.text = T("长边上限") + " " + LgcStudioDocument.MaxEdge + " px";
        void SelectSize(int index)
        {
            choice = index;
            var pixels = index == 0 && OriginalSize != null ? OriginalSize() : Pixels(index);
            float mib = pixels.x * pixels.y * 4f / (1024 * 1024);
            preview.text = $"{pixels.x} × {pixels.y} px       ·       {T("单层约")} {mib:0.##} MiB（RGBA32）";
        }
        Choices(row, "precision-options", choice, SelectSize, Sizes);
        SelectSize(choice);
        submit = () => !resize.value || Resize(choice == 0 ? OriginalSize() : Pixels(choice));
        bool brush = brushTexture, eraser = eraserTexture;
        Choices(Row("画笔尺寸"), "brush-size-mode", brush ? 1 : 0, i => brush = i == 1, "屏幕固定", "贴图固定");
        Choices(Row("橡皮尺寸"), "eraser-size-mode", eraser ? 1 : 0, i => eraser = i == 1, "屏幕固定", "贴图固定");
        apply = () =>
        {
            precision = choice;
            UnityEditor.EditorPrefs.SetBool(BrushModeKey, brushTexture = brush);
            UnityEditor.EditorPrefs.SetBool(EraserModeKey, eraserTexture = eraser);
        };
    }

    private void Shortcuts()
    {
        draft = (string[])shortcuts.Clone();
        notice.text = T(ShortcutHint);
        var categories = new VisualElement { name = "shortcut-groups" };
        body.Add(categories);
        var list = new ScrollView(ScrollViewMode.Vertical) { name = "shortcut-list" };
        body.Add(list);
        int group = 0;
        int right = RightButton;
        void Binding(int index)
        {
            var row = new VisualElement();
            row.AddToClassList("shortcut-row");
            row.Add(new Label(T(Commands[index])));
            var button = new Button { name = "key-" + index, text = draft[index] };
            button.clicked += () =>
            {
                bool repeat = recording == button;
                StopRecording();
                if (repeat) return;
                recording = button;
                recordingIndex = index;
                button.AddToClassList("selected");
                button.text = T("请按键…");
                button.Focus();
                notice.text = T("按 Esc 取消录入");
            };
            button.RegisterCallback<BlurEvent>(_ => { if (recording == button) StopRecording(); });
            row.Add(button);
            list.Add(row);
        }
        void Gesture(string command, string key)
        {
            var row = new VisualElement();
            row.AddToClassList("shortcut-row");
            row.Add(new Label(T(command)));
            row.Add(new Label(T(key)));
            list.Add(row);
        }
        void SelectGroup(int index)
        {
            StopRecording();
            group = index;
            list.Clear();
            list.scrollOffset = Vector2.zero;
            if (index == 2)
            {
                notice.text = T("右键操作");
                var mouse = new VisualElement();
                mouse.AddToClassList("shortcut-row");
                mouse.Add(new Label(T("右键操作")));
                Choices(mouse, "right-action", right, i => right = i, "无操作", "橡皮", "平移");
                list.Add(mouse);
                Gesture("画布删除 / 移出素材", "Delete");
                Gesture("3D 前 / 右 / 俯视", "Num 1 / 3 / 7");
                Gesture("3D 后 / 左 / 仰视", "Ctrl + Num 1 / 3 / 7");
                Gesture("3D 旋转视角", "Num 2 / 4 / 6 / 8");
                Gesture("3D 正交 / 对面 / 聚焦", "Num 5 / 9 / .");
                Gesture("浮图锁轴拖动", "Shift + " + T("左键"));
                Gesture("删除编辑中的投影层", "Delete");
                Binding(12);
                Binding(13);
                Gesture("吸取合成颜色", "Alt + " + T("左键"));
                Gesture("绘制直线", "Shift + " + T("左键"));
                Gesture("图层多选 / 范围选择", Modifier + " / Shift");
                Gesture("平移画布", "中键拖动");
                Gesture("缩放画布", "滚轮");
                Gesture("增加选区", "Shift + " + T("左键"));
                Gesture("减去选区", Modifier + " + " + T("左键"));

                return;
            }
            notice.text = T(ShortcutHint);
            int end = index == 0 ? 6 : 12;
            for (int i = index == 0 ? 0 : 6; i < end; ++i) Binding(i);
            if (index == 1) Gesture("微移选中内容", "方向键 / Shift 加速");
        }
        Choices(categories, "shortcut-tabs", group, SelectGroup, "工具", "编辑", "画布与选区");
        categories.Add(new Button(() =>
        {
            right = 0;
            draft = (string[])Defaults.Clone();
            SelectGroup(group);
            notice.text = T("已还原全部键位，应用后保留");
        }) { name = "reset-shortcuts", text = T("恢复默认") });
        SelectGroup(group);
        apply = () =>
        {
            shortcuts = draft;
            RightButton = right;
            UnityEditor.EditorPrefs.SetInt("LGC.UVStudio.RightButton", right);
        };
    }

    private void StopRecording()
    {
        if (recording == null) return;
        recording.text = draft[recordingIndex];
        recording.RemoveFromClassList("selected");
        recording = null;
        notice.text = T(ShortcutHint);
    }

    private static string BindingOf(KeyDownEvent evt)
    {
        var key = evt.keyCode;
        string name = key == KeyCode.LeftBracket ? "[" : key == KeyCode.RightBracket ? "]" :
            key >= KeyCode.Alpha0 && key <= KeyCode.Alpha9 ? ((int)key - (int)KeyCode.Alpha0).ToString() : key.ToString();
        return (evt.ctrlKey ? "Ctrl + " : "") + (evt.commandKey ? "Cmd + " : "") +
               (evt.altKey ? "Alt + " : "") + (evt.shiftKey ? "Shift + " : "") + name;
    }

    public string Command(KeyDownEvent evt)
    {
        int index = Array.IndexOf(shortcuts, BindingOf(evt));
        return index < 0 ? null : Commands[index];
    }

    protected override bool HandleKey(KeyDownEvent evt)
    {
        if (recording == null) return false;
        var key = evt.keyCode;
        if (key == KeyCode.Escape) { StopRecording(); return true; }
        if (key == KeyCode.Tab) { StopRecording(); return false; }
        if (key == KeyCode.None || key == KeyCode.LeftShift || key == KeyCode.RightShift ||
            key == KeyCode.LeftAlt || key == KeyCode.RightAlt || key == KeyCode.LeftControl ||
            key == KeyCode.RightControl || key == KeyCode.LeftCommand || key == KeyCode.RightCommand)
            return true;
        string binding = BindingOf(evt);
        if (!evt.shiftKey && !evt.altKey && !evt.commandKey &&
                (evt.ctrlKey ? key==KeyCode.Keypad1 || key==KeyCode.Keypad3 || key==KeyCode.Keypad7 :
                    key>=KeyCode.Keypad1 && key<=KeyCode.KeypadPeriod) ||
            key == KeyCode.Return || key == KeyCode.KeypadEnter || key == KeyCode.Delete ||
            (!evt.ctrlKey && !evt.commandKey && !evt.altKey && (key == KeyCode.LeftArrow || key == KeyCode.RightArrow ||
                key == KeyCode.UpArrow || key == KeyCode.DownArrow)) ||
            ((evt.commandKey || evt.ctrlKey) && (key == KeyCode.T || key == KeyCode.S || key == KeyCode.A ||
            key == KeyCode.D || key == KeyCode.C || key == KeyCode.V || (evt.shiftKey && key == KeyCode.Z))))
        {
            notice.text = T("此键位已用于固定操作");
            return true;
        }
        int other = Array.IndexOf(draft, binding);
        if (other >= 0 && other != recordingIndex)
        {
            notice.text = T("键位冲突") + " · " + T(Commands[other]);
            return true;
        }
        draft[recordingIndex] = binding;
        StopRecording();
        return true;
    }

    private void About()
    {
        string version = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(scriptPath)?.version;
        Note("about-product", T("LGC网格UV绘画工具") + (string.IsNullOrEmpty(version) ? "" : "   ·   " + version))
            .AddToClassList("product-name");
        Note("about-author", T("作者") + "    Codex + LGC");
        var row = Row("项目链接");
        var links = new VisualElement { name = "about-links" };
        links.AddToClassList("dialog-options");
        void Link(string label, string url)
        {
            links.Add(new Button(() => Application.OpenURL(url)) { name = label, text = T(label), tooltip = T("在浏览器中打开") + " · " + url });
        }
        Link("工具仓库", "https://github.com/LgcChina/MeshUVPainter");
        Link("VRC 工具合集", "https://github.com/LgcChina/LGC-VRC-Packages");
        row.Add(links);
        cancel.style.display = DisplayStyle.None;
        confirm.text = T("关闭");
    }
}
#endif
