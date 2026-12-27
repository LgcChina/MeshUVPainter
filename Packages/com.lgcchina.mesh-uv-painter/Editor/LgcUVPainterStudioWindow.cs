#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

public sealed partial class LgcUVPainterStudioWindow : EditorWindow
{
    private const string Title = "LGC网格UV绘画工具";
    private LgcStudioMenu popup;
    private LgcStudioPanels dock;
    private LgcStudioDocument doc;
    private LgcStudioCanvas canvas;
    private LgcStudioTarget target;
    private LgcStudioTopBar bar;
    private LgcStudioSettingsDialog settings;
    private GameObject model;
    [SerializeField] private string lastExport;
    private sealed class ExportRecord
    {
        public string Path;
        public long Time, Bytes;
        public bool Replace;
    }
    private readonly System.Collections.Generic.Dictionary<(int,object),ExportRecord> exports = new();
    private (int,object) ExportId(int scope) => (scope, scope == 1 ? doc?.Current.ExportKey : null);
    [SerializeField] private string recovery;
    [SerializeField] private string projectPath;
    [SerializeField] private long projectBytes, projectTime;
    [SerializeField] private GameObject reloadRoot;
    [SerializeField] private Renderer reloadRenderer;
    [SerializeField] private int reloadSlot;
    [SerializeField] private bool reloadLive = true;
    [SerializeField] private string selectedTool = "画笔";

    [MenuItem("LGC/" + Title)]
    public static void Open()
    {
        bool firstOpen = !HasOpenInstances<LgcUVPainterStudioWindow>();
        var window = GetWindow<LgcUVPainterStudioWindow>(Title);
        if (firstOpen && !window.docked)
        {
            Rect main = EditorGUIUtility.GetMainWindowPosition();
            var size = new Vector2(Mathf.Min(1000, main.width * 0.9f), Mathf.Min(680, main.height * 0.85f));
            window.position = new Rect(main.center - size * 0.5f, size);
        }
        window.Focus();
    }

    private void OnEnable()
    {
        titleContent = new GUIContent(Title);
        minSize = new Vector2(560, 360);
        saveChangesMessage = "是否保存当前分层工程？导出的 PNG 仅包含合成结果。";
        AssemblyReloadEvents.beforeAssemblyReload += BeforeReload;
        EditorApplication.update += BackupTick;
        EditorApplication.playModeStateChanged += PlayModeChanged;
    }

    private EventCallback<KeyDownEvent> keyHandler;
    private KeyCode heldKey;
    private VisualElement hovered;

    private void ReleaseKey(KeyUpEvent evt)
    {
        canvas?.NavigationKey(evt.keyCode,false);
        canvas?.ReleaseModifier(evt.keyCode);
        if (evt.keyCode == heldKey) heldKey = KeyCode.None;
    }

    private void OnLostFocus()
    {
        heldKey = KeyCode.None;
        popup?.Close();
        dock?.CancelDrag();
        canvas?.Stop();
        canvas?.ReleaseModifiers();
    }

    public void CreateGUI()
    {
        canvas?.FinishOperation();
        canvas?.DisposeView();
        dock?.DisposeAssets();
        if (doc != null && canvas != null) doc.BeforeLayerChange -= canvas.ApplyTransform;
        rootVisualElement.Clear();
        var studio = AddRegion(rootVisualElement, "studio");
        if (!EditorGUIUtility.isProSkin) studio.AddToClassList("light");

        string path = AssetDatabase.GetAssetPath(MonoScript.FromScriptableObject(this));
        string folder = path.Substring(0, path.LastIndexOf('/') + 1);
        var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(folder + "LgcUVPainterStudioWindow.uss");
        if (sheet != null) studio.styleSheets.Add(sheet);

        var feedback = new Label { name = "command-feedback", enableRichText = false };
        var dimensions = new Label { name = "image-size" };
        popup = new LgcStudioMenu(studio);
        var topBar = bar = new LgcStudioTopBar(popup, feedback, dimensions, Icon);
        studio.Add(topBar);
        var workspace = AddRegion(studio, "workspace");
        var sidebar = AddRegion(workspace, "sidebar");
        var panels = AddRegion(sidebar, "panels");
        var toolbar = AddRegion(panels, "tools");
        var properties = AddRegion(panels, "properties");
        var sidebarFooter = AddRegion(sidebar, "sidebar-footer");

        var document = AddRegion(workspace, "document");
        var host = AddRegion(document, "canvas");

        Texture2D Icon(string image) => AssetDatabase.LoadAssetAtPath<Texture2D>(folder + "icon/" + image + ".png");
        dock = new LgcStudioPanels(sidebar, properties, sidebarFooter, toolbar, popup, topBar, Icon);
        sidebarFooter.Add(dimensions);
        void AddTool(string tool, string image, string hint, bool canvasTool = true)
        {
            var button = new Button(() =>
            {
                bool paintOnModel=canvas?.In3D==true && (tool=="画笔" || tool=="橡皮" || tool=="填充");
                // 选择工具不改变视口；仅需要二维坐标的操作由用户切入画布执行。
                if (canvas?.ModelOnly==true && (tool=="选区" || tool=="渐变"))
                    bar.ShowFeedback("请切换到 2D 或按 Shift 点击 3D 同屏使用此工具");
                if (tool == "文本") { canvas?.SwitchPanel(); SelectTool(toolbar, "选择"); }
                else if (canvasTool) SelectTool(toolbar, tool);
                else canvas?.SwitchPanel();
                if (paintOnModel) dock.Show(tool); else dock.Toggle(tool);
            }) { name = tool, tooltip = hint };
            button.AddToClassList("tool");
            if (canvasTool) button.AddToClassList("canvas-tool");
            var icon = Icon(image);
            if (icon != null)
                button.Add(new Image { image = icon, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore });
            else
                button.text = tool;
            toolbar.Add(button);
        }
        AddTool("选择", "选择工具", "选择 · 自由变换 (Ctrl+T)");
        AddTool("选区", "方形套索", "选区 · 框选绘画范围");
        dock.Options.BindShapes(toolbar.Q<Button>("选区"), Icon);
        AddTool("画笔", "笔", "画笔");
        AddTool("橡皮", "橡皮擦", "橡皮");
        AddTool("填充", "填充", "填充");
        AddTool("文本", "文本输入", "文本", false);
        AddTool("渐变", "渐变", "渐变");
        AddTool("UV操作", "UV操作", "UV 操作 · 选择、隐藏或锁定 UV");
        AddTool("镜像", "镜像", "镜像 · 对称绘画与内容镜像", false);
        AddTool("素材库", "盖印", "素材库（盖印）", false);
        AddTool("图层", "图层", "图层", false);
        toolbar.RegisterCallback<GeometryChangedEvent>(evt =>
            toolbar.EnableInClassList("short", evt.newRect.height < 494));
        if (selectedTool == "框选") selectedTool = "选区";
        if (selectedTool == "橡皮擦") selectedTool = "橡皮";
        if (toolbar.Q<Button>(selectedTool, "canvas-tool") == null)
            selectedTool = "画笔";
        SelectTool(toolbar, selectedTool);
        dock.Toggle(selectedTool);
        var hints = AddRegion(document, "hint-bar");
        hints.Add(new Image { image = Icon("关于"), scaleMode = ScaleMode.ScaleToFit });
        hints.Add(feedback);
        studio.Add(popup);
        var export = new LgcStudioExportDialog(topBar, workspace, dock);
        studio.Add(export);
        topBar.ExportRequested += () => { canvas.FinishOperation(); export.Open(); };
        settings = new LgcStudioSettingsDialog(topBar, workspace, dock, path);
        settings.BackupFile=()=>BackupPath;
        settings.RestoreSnapshot=RequestRecovery;
        settings.BackupChanged=(main,backup)=>
        {
            if (main) ScheduleSave();
            if (backup) { keepFailedBackup=false; ScheduleBackup(); }
        };
        studio.Add(settings);
        topBar.SettingsRequested += page =>
        {
            canvas.FinishOperation();
            if (page=="使用协议") ShowTerms(studio,workspace,false);
            else settings.Open(page);
        };
        canvas = new LgcStudioCanvas(host, bar, dock.Options, () => selectedTool, FileCommand);
        canvas.ConfigureViewport(document, hints);
        canvas.ConfigureProjection(dock);
        dock.BackdropChanged += canvas.SetBackdrop;
        ConfigureProject();
        canvas.RightButton = () => settings.RightButton;
        canvas.ScreenSize = settings.ScreenSize;
        canvas.RotateIcon = Icon("旋转");
        canvas.ConfigureText();
        dock.EditAsset += (stamp, create, title, source) =>
        {
            SelectTool(toolbar, "选择");
            canvas.EditPattern(stamp, create, title, source);
        };
        dock.OpacityChanged += canvas.SetLayerOpacity;
        dock.BeforeCommand += canvas.FinishOperation;
        dock.HasDraft = () => canvas.PendingPixels;
        dock.ExportLayer += () => export.Open(true);
        export.Previous=PreviousExport;
        export.PreferReplace=scope=>exports.TryGetValue(ExportId(scope),out var item) && item.Replace;
        export.RememberReplace=(scope,value)=>{ if (exports.TryGetValue(ExportId(scope),out var item)) item.Replace=value; };
        canvas.DraftChanged += () => OnChanged(false);
        var translate = LgcStudioLocale.Bind(studio);
        void Localize()
        {
            translate();
            titleContent = new GUIContent(T(Title));
            saveChangesMessage = T("是否保存当前分层工程？导出的 PNG 仅包含合成结果。");
            bar.SetDocument(doc, model, target);
            canvas.SyncViewButtons();
            dock.RefreshTitle();
            canvas.RefreshUV();
            var axis = dock.Options.Q<Button>("锁定轴");
            dock.Options.Q<Label>("mirror-status").text = T(axis.ClassListContains("selected") ? "对称已生效" : "待锁定后生效");
            axis.text = T(axis.ClassListContains("selected") ? "调整轴" : "锁定轴");
            dock.Bind(doc);
            UpdateInfo();
        }
        settings.LanguageChanged += Localize;
        Localize();
        bar.BindRequested += Bind;
        bar.FileRequested += FileCommand;
        bar.HistoryRequested += History;
        bar.PreviewChanged += UpdatePreview;
        export.Export = Export;
        // 键盘焦点可能还在上次点击的按钮上。删除以当前指针区域为准。
        hovered = null;
        void TrackRegion(VisualElement region)
        {
            region.RegisterCallback<PointerEnterEvent>(_ => hovered = region);
            region.RegisterCallback<PointerLeaveEvent>(_ => { if (hovered == region) hovered = null; });
        }
        TrackRegion(host);
        TrackRegion(dock.Library);
        // 窗口首次打开或当前焦点元素被移除时，键盘事件直接派发给根节点。
        if (keyHandler != null) rootVisualElement.UnregisterCallback(keyHandler, TrickleDown.TrickleDown);
        rootVisualElement.UnregisterCallback<KeyUpEvent>(ReleaseKey, TrickleDown.TrickleDown);
        rootVisualElement.RegisterCallback<KeyUpEvent>(ReleaseKey, TrickleDown.TrickleDown);
        heldKey = KeyCode.None;
        keyHandler = evt =>
        {
            if (!bar.enabledInHierarchy || popup.childCount > 0 || evt.keyCode == KeyCode.None) return;
            for (var el = evt.target as VisualElement; el != null && el != studio; el = el.parent)
                if (el is TextField || el is IntegerField || el is UnityEditor.UIElements.ColorField) return;
            if (evt.keyCode == KeyCode.Delete && (heldKey == KeyCode.Delete || canvas.Projecting))
            {
                if (heldKey != KeyCode.Delete) { heldKey = KeyCode.Delete; canvas.DeleteProjection(); }
                evt.StopPropagation(); evt.PreventDefault(); return;
            }
            if (canvas.In3D && !evt.altKey && !evt.shiftKey && !evt.commandKey && canvas.ViewKey(evt.keyCode,evt.ctrlKey))
            { evt.StopPropagation(); evt.PreventDefault(); return; }
            if (canvas.In3D && canvas.NavigationKey(evt.keyCode,true)) { evt.StopPropagation(); evt.PreventDefault(); return; }
            if (canvas.Projecting || canvas.ModelOnly || canvas.Split && hovered!=host && settings.Command(evt)=="聚焦选择 / 重置视图")
            {
                var command = settings.Command(evt);
                if (canvas.Projecting && (evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter || evt.keyCode == KeyCode.Escape))
                    canvas.EndProjection(evt.keyCode != KeyCode.Escape);
                else if (!canvas.Projecting && (command=="画笔" || command=="橡皮" || command=="选择" || command=="填充"))
                { SelectTool(toolbar,command); dock.Show(command); }
                else if (!canvas.Projecting && (command=="增大画笔" || command=="减小画笔"))
                {
                    var size=dock.Options.Q<LgcStudioNumber>(selectedTool=="橡皮" ? "eraser-size" : "brush-size");
                    size.Value+=command=="减小画笔" ? -1 : 1; canvas.SyncModelBrush();
                }
                else if (command == "聚焦选择 / 重置视图") canvas.Frame3D();
                else if (command == "撤销" || command == "重做") History(command == "重做");
                else if ((evt.ctrlKey || evt.commandKey) && evt.keyCode == KeyCode.S) Save(evt.shiftKey);
                else if (!canvas.Projecting && evt.keyCode == KeyCode.Delete && hovered == dock.Library) dock.DeleteChosenAsset();
                else if (evt.keyCode == KeyCode.Escape) { SelectTool(toolbar,"选择"); dock.Show("选择"); }
                else return;
                evt.StopPropagation(); evt.PreventDefault(); return;
            }
            canvas.HoldModifier(evt.keyCode);
            bool control = (evt.ctrlKey || evt.commandKey) && !evt.altKey;
            if (heldKey == evt.keyCode) { evt.StopPropagation(); evt.PreventDefault(); return; }
            if (evt.keyCode == KeyCode.Delete)
            {
                if (evt.ctrlKey || evt.commandKey || evt.altKey || mouseOverWindow != this) return;
                heldKey = evt.keyCode;
                DeleteAtPointer(host);
            }
            else if (canvas.HandlePolygonKey(evt.keyCode)) { }
            else if (!evt.ctrlKey && !evt.commandKey && !evt.altKey && canvas.Nudge(evt.keyCode, evt.shiftKey)) host.Focus();
            else if (canvas.HandleGradientKey(evt.keyCode)) { }
            else if (evt.keyCode == KeyCode.Escape && canvas.HasTransform) canvas.CancelTransform();
            else if ((evt.keyCode == KeyCode.Return || evt.keyCode == KeyCode.KeypadEnter) && canvas.HasTransform) canvas.ApplyTransform();
            else if (control && evt.keyCode == KeyCode.T && !evt.shiftKey)
            {
                SelectTool(toolbar, "选择");
                dock.Show("选择");
                canvas.FreeTransform();
            }
            else if (control && !evt.shiftKey && (evt.keyCode == KeyCode.C || evt.keyCode == KeyCode.V))
                canvas.SelectionCommand(evt.keyCode == KeyCode.C ? "复制选区" : "粘贴选区");
            else if (control && evt.keyCode == KeyCode.A && !evt.shiftKey) canvas.SelectAll(false);
            else if (control && evt.keyCode == KeyCode.D && !evt.shiftKey) { canvas.FinishOperation(); canvas.ClearSelection(); }
            else if (control && evt.keyCode == KeyCode.S) Save(evt.shiftKey);
            else if (control && evt.shiftKey && evt.keyCode == KeyCode.Z) History(true);
            else
            {
                string cmd = settings.Command(evt);
                if (cmd == null) return;
                if (cmd == "撤销" || cmd == "重做") History(cmd == "重做");
                else if (cmd == "按住拖动旋转视图") { heldKey = evt.keyCode; canvas.HoldRotation(evt.keyCode); host.Focus(); }
                else if (cmd == "水平翻转视图") { heldKey = evt.keyCode; canvas.FlipView(); host.Focus(); }
                else if (cmd == "聚焦选择 / 重置视图") { heldKey = evt.keyCode; canvas.ToggleFocus(); host.Focus(); }
                else if (cmd == "显示或隐藏当前图层")
                {
                    if (doc == null) return;
                    canvas.FinishOperation();
                    doc.Visibility(doc.Index);
                    host.Focus();
                }
                else if (cmd == "减小画笔" || cmd == "增大画笔")
                {
                    var size = dock.Options.Q<LgcStudioNumber>(selectedTool == "橡皮" ? "eraser-size" : "brush-size");
                    size.Value += cmd == "减小画笔" ? -1 : 1;
                    if (canvas.In3D) canvas.SyncModelBrush();
                    canvas.Repaint();
                }
                else { SelectTool(toolbar, cmd); dock.Show(cmd); host.Focus(); }
            }
            evt.StopPropagation();
            evt.PreventDefault();
        };
        rootVisualElement.RegisterCallback(keyHandler, TrickleDown.TrickleDown);
        if (doc == null && (!string.IsNullOrEmpty(recovery) || !string.IsNullOrEmpty(projectPath)))
            Recover();
        Connect();
        restoreStart=host.Q<Button>("恢复暂存");
        SyncRecovery();
        if (!EditorPrefs.GetBool(TermsKey,false)) ShowTerms(studio,workspace,true);
    }

    private void DeleteAtPointer(VisualElement host)
    {
        if (hovered == dock.Library) dock.DeleteChosenAsset();
        else if (hovered == host && doc != null)
        {
            if (!canvas.HandlePolygonKey(KeyCode.Delete)) canvas.DeleteSelected();
            host.Focus();
        }
    }

    private void History(bool forward)
    {
        if (canvas.Projecting) { canvas.EndProjection(false); return; }
        if (canvas.PendingPixels && !forward) { canvas.CancelTransform(); return; }
        canvas.FinishOperation();
        doc?.History(forward);
    }

    private void BeforeReload()
    {
        WaitForBackup();
        canvas?.Set3D(false);
        canvas?.FinishOperation();
        target?.Restore();
        if (doc == null) return;
        if (target != null && target.Renderer && target.Material && model) doc.Remember(model, target, false);
        reloadLive = bar.Live;
        reloadRenderer = target?.Renderer;
        reloadRoot = model;
        reloadSlot = target?.Slot ?? -1;
        projectPath = doc.Path;
        doc.FileStamp(out projectBytes,out projectTime);
        if (!doc.Dirty && !string.IsNullOrEmpty(projectPath)) return;
        string temp = Path.GetFullPath(Path.Combine("Library", "LgcStudio-" + Guid.NewGuid().ToString("N") + ".lgcpaint"));
        try { doc.Save(temp, true); recovery = temp; }
        catch (Exception ex) { Debug.LogError(Title + "未能暂存工程 " + ex.Message); }
    }

    private void Recover()
    {
        try
        {
            bool fromTemp = !string.IsNullOrEmpty(recovery);
            doc = LgcStudioDocument.Load(fromTemp ? recovery : projectPath);
            if (fromTemp)
            {
                doc.Recovered(projectPath);
                doc.RestoreFileStamp(projectBytes,projectTime);
                if (Path.GetDirectoryName(recovery) == Path.GetFullPath("Library") &&
                    Path.GetFileName(recovery).StartsWith("LgcStudio-", StringComparison.Ordinal)) File.Delete(recovery);
            }
            if (reloadRenderer && reloadSlot >= 0 && reloadSlot < reloadRenderer.sharedMaterials.Length && reloadRenderer.sharedMaterials[reloadSlot])
            {
                target = new LgcStudioTarget(reloadRenderer, reloadSlot);
                model = reloadRoot;
            }
            if (doc.Link == null && model && target != null) doc.Remember(model, target, false);
            bar.Q<Button>("scene-preview").EnableInClassList("selected", reloadLive);
        }
        catch (Exception ex) { Debug.LogWarning(Title + "恢复提示 " + recovery + "  " + ex.Message); }
        recovery = projectPath = null;
        reloadRoot = null;
        reloadRenderer = null;
    }

    private void PlayModeChanged(PlayModeStateChange change)
    {
        if (change == PlayModeStateChange.ExitingEditMode) target?.Restore();
        if (change == PlayModeStateChange.EnteredEditMode) UpdatePreview();
    }

    private void OnDisable()
    {
        AssemblyReloadEvents.beforeAssemblyReload -= BeforeReload;
        EditorApplication.update -= BackupTick;
        WaitForBackup();
        EditorApplication.playModeStateChanged -= PlayModeChanged;
        settings?.StopSponsorRequest();
        canvas?.Stop();
        target?.Restore();
        canvas?.DisposeView();
        dock?.DisposeAssets();
        doc?.Dispose();
        doc = null;
        target = null;
    }

    private void Connect()
    {
        if (doc != null)
        {
            doc.Changed -= MarkBackup;
            doc.Changed += MarkBackup;
            doc.Changed -= OnChanged;
            doc.Changed += OnChanged;
            doc.SelectionChanged -= OnLayerSelected;
            doc.SelectionChanged += OnLayerSelected;
        }
        bar.SetDocument(doc, model, target);
        canvas.Bind(doc, target);
        MarkBackup(true);
        OnChanged(true);
        UpdatePreview();
    }

    private void OnLayerSelected()
    {
        canvas.LayerSwitched();
        canvas.SyncGradient();
        canvas.SyncText();
        canvas.SyncReflection();
        dock.SyncSelection();
        if (doc?.Current.Hidden == true) bar.ShowFeedback("图层已被隐藏，请切换或显示图层后操作");
        canvas.Repaint();
    }

    private void OnChanged(bool layout)
    {
        if (layout)
        {
            canvas.LayerSwitched();
            canvas.SyncGradient();
            canvas.SyncText();
            canvas.SyncReflection();
            dock.Bind(doc);
            UpdateInfo();
            if (doc?.Current.Hidden == true) bar.ShowFeedback("图层已被隐藏，请切换或显示图层后操作");
        }
        if (!layout && doc?.Multi == true && !canvas.HasTransform) canvas.InvalidateGroup();
        dock.SyncEffect();
        hasUnsavedChanges = doc != null && (doc.Dirty || canvas.PendingPixels);
        bar.UpdateProject(doc, hasUnsavedChanges);
        bar.Q<Button>("撤销").SetEnabled(doc != null && (doc.CanUndo || canvas.PendingPixels || canvas.Projecting));
        bar.Q<Button>("重做").SetEnabled(doc != null && doc.CanRedo && !canvas.PendingPixels && !canvas.Projecting);
        canvas.Repaint();
        if (bar.Live && target != null) SceneView.RepaintAll();
    }

    private void UpdatePreview()
    {
        if (target == null) return;
        if (bar.Live && doc != null) target.Preview(doc.Preview);
        else target.Restore();
    }

    private void Replace(LgcStudioDocument next, GameObject root = null, LgcStudioTarget selection = null)
        => SwitchDocument(next, root, selection, false);

    private void SwitchDocument(LgcStudioDocument next, GameObject root, LgcStudioTarget selection, bool resized)
    {
        canvas.FinishOperation();
        canvas.Set3D(false);
        target?.Restore();
        if (doc != next)
        {
            if (!resized) { lastExport=null; exports.Clear(); dock.ResetProjectionDefaults(); }
            WaitForBackup();
            backupNeeded=false;
            doc?.Dispose();
            ResetTimers();
        }
        doc = next;
        SyncRecovery();
        model = root;
        target = selection;
        Connect();
    }

    private void Bind(GameObject root, Renderer renderer, int slot)
    {
        try
        {
            if (!renderer)
            {
                if (root) { bar.ShowFeedback("找不到绘制对象"); return; }
                if (MayReplace()) Replace(null);
                return;
            }
            if (target?.Renderer == renderer && target.Slot == slot && model == root) return;
            var next = new LgcStudioTarget(renderer, slot);
            if (doc != null && target != null && target.Renderer == renderer && target.Material == next.Material)
            {
                BindProject(root, next);
                return;
            }
            if (doc != null && target == null)
            {
                settings.ChooseBinding(root, renderer, slot, BindCanvas);
                return;
            }
            StartFromModel(root, next);
        }
        catch (Exception ex) { Error(ex); }
    }

    private bool StartFromModel(GameObject root, LgcStudioTarget next)
    {
        if (!MayReplace()) return false;
        var fresh = next.Create(settings.Edge);
        fresh.Remember(root, next, false);
        Replace(fresh, root, next);
        if (!next.Source) bar.ShowFeedback("无主色贴图，已使用白色底图");
        else if (next.Source.width > fresh.Width || next.Source.height > fresh.Height) bar.ShowFeedback("画布已按绘制精度等比缩小");
        return true;
    }

    private bool MayReplace(bool exiting = false)
    {
        WaitForMain();
        canvas.FinishOperation();
        if (doc == null || !doc.Dirty) return true;
        int result = EditorUtility.DisplayDialogComplex(T("保留绘制内容"), T(exiting ? "是否保存当前分层工程？导出的 PNG 仅包含合成结果。" : "切换画布前是否保存当前分层工程？"), T("保存"), T("取消"), T("放弃更改"));
        return result == 2 || (result == 0 && Save(false));
    }

    private static void Error(Exception ex) => EditorUtility.DisplayDialog(T(Title), T(ex.Message), T("确定"));
    public override void SaveChanges() { if (Save(false)) base.SaveChanges(); }

    private bool Save(bool copy)
    {
        if (canvas.Projecting) { bar.ShowFeedback("请先确认或取消投影"); return false; }
        if (doc == null) { bar.ShowFeedback("请先拖入模型或打开工程"); return false; }
        try
        {
            canvas.FinishOperation();
            WaitForMain();
            string path = doc.Path;
            if (copy || string.IsNullOrEmpty(path))
                path = settings.OutputPath(false, "保存分层工程", string.IsNullOrEmpty(path) ? doc.Name : Path.GetFileNameWithoutExtension(path), "lgcpaint");
            if (string.IsNullOrEmpty(path)) return false;
            if (!path.EndsWith(".lgcpaint", StringComparison.OrdinalIgnoreCase)) throw new IOException("请使用 .lgcpaint 扩展名");
            if (target != null && target.Renderer && target.Material && model) doc.Remember(model, target, false);
            savingMain=true;
            try { doc.Save(path); ScheduleSave(); }
            finally { savingMain=false; }
            bar.ShowFeedback(T("已保存") + " " + Path.GetFileName(path));
            return true;
        }
        catch (Exception ex) { Error(ex); return false; }
    }

    internal static string FileName(string name)
    {
        foreach (char c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "绘画工程" : name;
    }

    private void FileCommand(string command)
    {
        if (command == "恢复暂存") { RequestRecovery(); return; }
        if (command == "新建工程")
        {
            if (!MayReplace()) return;
            Replace(null);
            canvas.ResetProjectTools();
            lastExport = null;
            return;
        }
        if (command == "新建空白画布") { settings.Open(command); return; }
        if (command == "退出工具")
        {
            if (!MayReplace(true)) return;
            DiscardChanges();
            Close();
            return;
        }
        if (command == "保存工程" || command == "工程另存") { Save(command == "工程另存"); return; }
        if (command == "打开已有工程")
        {
            string path = EditorUtility.OpenFilePanel(T("打开已有工程"), "", "lgcpaint");
            if (string.IsNullOrEmpty(path) || !MayReplace()) return;
            try { OpenProject(path); }
            catch (Exception ex) { Error(ex); }
            return;
        }
        string location = command == "定位工程路径" ? doc?.Path : lastExport;
        if (File.Exists(location)) LgcStudioSettingsDialog.Locate(location);
        else bar.ShowFeedback(command == "定位工程路径" ? "尚未保存工程" : "尚未导出贴图");
    }

    private bool SourceFile(string path)
    {
        bool Same(string source) => !string.IsNullOrEmpty(source) &&
            string.Equals(Path.GetFullPath(path),Path.GetFullPath(source),StringComparison.OrdinalIgnoreCase);
        if (Same(doc?.Link?.mainTexture) || target?.Source && Same(AssetDatabase.GetAssetPath(target.Source))) return true;
        foreach (var file in doc.AssetPaths()) if (Same(file)) return true;
        return dock.LibrarySource(path);
    }

    // 只允许显式替换本次文档自己导出的、未被外部改写的上一张 PNG。
    private string PreviousExport(int scope)
    {
        try
        {
            if (doc==null || !exports.TryGetValue(ExportId(scope),out var item)) return null;
            var file=new FileInfo(item.Path);
            return file.Exists && file.Length==item.Bytes && file.LastWriteTimeUtc.Ticks==item.Time &&
                item.Path.EndsWith(".png",StringComparison.OrdinalIgnoreCase) && !SourceFile(item.Path) ? item.Path : null;
        }
        catch (Exception) { return null; }
    }
    private bool Export(int scope, int background, Vector2Int size, string name, bool sharp, string overwrite)
    {
        try
        {
            string path = overwrite ?? settings.OutputPath(true, "导出贴图", name, "png");
            if (string.IsNullOrEmpty(path)) return false;
            path=Path.GetFullPath(path);
            if (!path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) throw new IOException(T("请使用 .png 扩展名"));
            if (SourceFile(path)) throw new IOException(T("请选择新的文件名，保留原始贴图"));
            if (overwrite==null && File.Exists(path)) throw new IOException(T("文件已存在，请改名或勾选覆盖上次导出"));
            if (overwrite!=null && path!=PreviousExport(scope)) throw new IOException(T("上次导出已变化，请另存为新文件"));
            bool rebuild=sharp && (size.x>doc.Width || size.y>doc.Height) && doc.HasExportArt(scope);
            byte[] png = rebuild ? doc.SourcePng(scope,background,size,target,canvas.ExportMargin) : doc.Png(scope, background, size);
            LgcStudioDocument.CommitFile(path, output =>
            {
                output.Write(png,0,png.Length);
                if (overwrite!=null && path!=PreviousExport(scope)) throw new IOException(T("上次导出已变化，请另存为新文件"));
            },overwrite!=null);
            lastExport=path;
            exports[ExportId(scope)]=new ExportRecord { Path=path, Replace=overwrite!=null,
                Bytes=png.LongLength, Time=File.GetLastWriteTimeUtc(path).Ticks };
            string relative = FileUtil.GetProjectRelativePath(path.Replace('\\', '/'));
            if (relative?.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)==true)
            {
                AssetDatabase.ImportAsset(relative);
                var importer = AssetImporter.GetAtPath(relative) as TextureImporter;
                if (importer != null)
                {
                    int limit = Mathf.NextPowerOfTwo(Mathf.Max(size.x, size.y));
                    if (importer.maxTextureSize < limit || importer.npotScale != TextureImporterNPOTScale.None)
                    {
                        importer.maxTextureSize = Mathf.Max(limit, importer.maxTextureSize);
                        importer.npotScale = TextureImporterNPOTScale.None;
                        importer.SaveAndReimport();
                    }
                }
            }
            bar.ShowFeedback(T("已导出") + "  " + path);
            EditorApplication.delayCall+=()=>
            {
                if (!this || !File.Exists(path)) return;
                try { LgcStudioSettingsDialog.Locate(path); }
                catch (Exception) { bar?.ShowFeedback(T("已导出")+"  "+path); }
            };
            return true;
        }
        catch (Exception ex) { Error(ex); return false; }
    }

    private static VisualElement AddRegion(VisualElement parent, string name)
    {
        var region = new VisualElement { name = name };
        parent.Add(region);
        return region;
    }

    private void SelectTool(VisualElement toolbar, string tool)
    {
        if (selectedTool != tool) canvas?.SwitchPanel();
        selectedTool = tool;
        canvas?.SyncModelBrush();
        if (tool == "渐变") canvas?.SyncGradient();
        canvas?.Repaint();
        foreach (var button in toolbar.Children())
            button.EnableInClassList("selected", button.name == tool);
    }
}
#endif
