#if UNITY_EDITOR
using UnityEngine.UIElements;
using static LgcStudioLocale;

internal sealed class LgcStudioExportDialog : LgcStudioDialog
{
    public System.Func<int, int, UnityEngine.Vector2Int, string, bool, string, bool> Export;
    public System.Func<int,string> Previous;
    public System.Func<int,bool> PreferReplace;
    public System.Action<int,bool> RememberReplace;
    private readonly Toggle replace = new Toggle { name="export-overwrite", text="覆盖上次导出的 PNG" };
    private readonly Label destination = new Label { name="export-path", enableRichText=false };
    private string previousPath;
    private readonly Toggle sharp = new Toggle { name="export-art-source", text="高清重绘盖印与投影", value=true,
        tooltip="放大时按保存的素材重绘；投影需绑定原模型。普通像素仍按原分辨率缩放。" };
    private enum Scope { All, Selected, WithoutBase }
    private static readonly string[] Backgrounds = { "透明底", "白底", "黑底" };
    private readonly Label details = new Label { name = "export-detail" };
    private readonly Label dimensions = new Label { name = "export-dimensions" };
    private readonly TextField file = new TextField { name = "export-name", maxLength = 80 };
    private Scope scope;
    private int background;
    private int resolution;
    private string suggested;

    public LgcStudioExportDialog(LgcStudioTopBar bar, VisualElement workspace, LgcStudioPanels layers)
        : base("export", "文件", bar, workspace, layers)
    {
        Choices(Row("导出内容"), "export-scope", 0, i => { scope = (Scope)i; ResetDestination(); Refresh(); },
            "完整图层", "仅选择层", "不含底图");
        body.Add(details);
        var bg = Row("背景");
        bg.tooltip = "透明底保留透明度，白底和黑底填充透明区域";
        Choices(bg, "export-background", 0, i => { background = i; Refresh(); }, Backgrounds);
        var size = Row("分辨率");
        size.tooltip = "按长边像素等比缩放";
        Choices(size, "export-size", 0, i => { resolution = i; Refresh(); }, Sizes);
        body.Add(sharp);
        sharp.RegisterValueChangedCallback(_ => Refresh());
        var output = Row("文件名");
        output.Add(file);
        output.Add(new Label(".png") { name = "file-suffix" });
        body.Add(dimensions);
        body.Add(replace); body.Add(destination);
        replace.RegisterValueChangedCallback(e=>{ RememberReplace?.Invoke((int)scope,e.newValue); Validate(); });
        confirm.text = "导出 PNG";
        file.RegisterValueChangedCallback(_ => Validate());
    }

    public void Open(bool selected=false)
    {
        if (!bar.Loaded) { bar.ShowFeedback("请先拖入模型或打开工程"); return; }
        scope=selected ? Scope.Selected : Scope.All;
        ResetDestination();
        if (selected) background=0;
        void Select(string key,int index)
        {
            var group=body.Q(key);
            for (int i=0;i<group.childCount;i++) group[i].EnableInClassList("selected",index==i);
        }
        Select("export-scope",(int)scope); Select("export-background",background);
        suggested=null;
        Refresh();
        Show("导出贴图");
    }

    private void ResetDestination()
    {
        previousPath=Previous?.Invoke((int)scope);
        replace.SetValueWithoutNotify(previousPath!=null && PreferReplace?.Invoke((int)scope)==true);
        replace.SetEnabled(previousPath!=null);
        replace.tooltip=previousPath ?? T("没有可安全覆盖的上次导出");
    }

    protected override void Confirm()
    {
        if (Export((int)scope, background, Pixels(resolution), file.value.Trim(), sharp.value,replace.value ? previousPath : null)) Close();
    }

    private void Refresh()
    {
        int count = layers.VisiblePaintCount;
        string suffix;
        switch (scope)
        {
            case Scope.Selected:
                details.text = T("单独导出") + " · " + LayerName(layers.CurrentLayer);
                suffix = layers.CurrentLayer;
                break;
            case Scope.WithoutBase:
                details.text = $"{T("不含主色底图")} · {count} {T("可见绘制层")}";
                suffix = "绘制层";
                break;
            default:
                details.text = (layers.BaseVisible ? T("主色底图") + " + " : T("底图已隐藏") + " · ") + count + " " + T("可见绘制层");
                suffix = "合并";
                break;
        }
        var pixels = Pixels(resolution);
        bool larger=(pixels.x>bar.ImageSize.x || pixels.y>bar.ImageSize.y) && layers.HasExportArt((int)scope);
        sharp.style.display=larger ? DisplayStyle.Flex : DisplayStyle.None;
        string scale = larger && sharp.value ? "从素材重绘" : pixels == bar.ImageSize ? "原图尺寸" :
            pixels.x > bar.ImageSize.x ? "等比放大，不增加细节" : "等比缩小";
        dimensions.text = $"PNG   ·   {pixels.x} × {pixels.y} px   ·   {T(Backgrounds[background])}   ·   {T(scale)}";
        bool autoName = suggested == null || file.value == suggested;
        suggested = LgcUVPainterStudioWindow.FileName(bar.TextureName + "_" + suffix);
        if (background != 0) suggested += "_" + Backgrounds[background];
        if (autoName) file.SetValueWithoutNotify(suggested);
        Validate();
    }

    private void Validate()
    {
        bool overwrite=replace.value && previousPath!=null;
        file.SetEnabled(!overwrite);
        string warning = scope == Scope.WithoutBase && layers.VisiblePaintCount == 0 ? "没有可见绘制层"
            : overwrite ? null : string.IsNullOrWhiteSpace(file.value) ? "请输入文件名"
            : file.value.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 ? "文件名含无效字符" : null;
        bool automatic=LgcStudioSettingsDialog.Automatic(true);
        string path=null;
        if (warning==null)
        {
            try { path=overwrite ? previousPath : automatic ? LgcStudioSettingsDialog.NextOutput(true,file.value,"png") : null; }
            catch (System.Exception) { warning="请检查图片输出路径"; }
        }
        destination.tooltip=path ?? "";
        destination.text=path==null ? T(warning ?? "下一步选择保存位置") :
            System.IO.Path.GetFileName(path)+"   ·   "+System.IO.Path.GetDirectoryName(path);
        destination.EnableInClassList("replacing",overwrite);
        notice.text=T(warning ?? (overwrite ? "仅替换上次导出文件" : automatic ? "新建文件，不覆盖已有图片" : "下一步选择保存位置"));
        confirm.text=T(overwrite ? "覆盖 PNG" : "导出 PNG");
        confirm.SetEnabled(warning == null);
    }
}
#endif
