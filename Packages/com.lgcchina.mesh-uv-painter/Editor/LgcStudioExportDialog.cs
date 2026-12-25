#if UNITY_EDITOR
using UnityEngine.UIElements;
using static LgcStudioLocale;

internal sealed class LgcStudioExportDialog : LgcStudioDialog
{
    public System.Func<int, int, UnityEngine.Vector2Int, string, bool> Export;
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
        Choices(Row("导出内容"), "export-scope", 0, i => { scope = (Scope)i; Refresh(); },
            "完整图层", "仅选择层", "不含底图");
        body.Add(details);
        var bg = Row("背景");
        bg.tooltip = "透明底保留透明度，白底和黑底填充透明区域";
        Choices(bg, "export-background", 0, i => { background = i; Refresh(); }, Backgrounds);
        var size = Row("分辨率");
        size.tooltip = "按长边像素等比缩放";
        Choices(size, "export-size", 0, i => { resolution = i; Refresh(); }, Sizes);
        var output = Row("文件名");
        output.Add(file);
        output.Add(new Label(".png") { name = "file-suffix" });
        body.Add(dimensions);
        confirm.text = "导出 PNG";
        file.RegisterValueChangedCallback(_ => Validate());
    }

    public void Open()
    {
        if (!bar.Loaded) { bar.ShowFeedback("请先拖入模型或打开工程"); return; }
        Refresh();
        Show("导出贴图");
    }

    protected override void Confirm()
    {
        if (Export((int)scope, background, Pixels(resolution), file.value.Trim())) Close();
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
        string scale = pixels == bar.ImageSize ? "原图尺寸" :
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
        string warning = scope == Scope.WithoutBase && layers.VisiblePaintCount == 0 ? "没有可见绘制层"
            : string.IsNullOrWhiteSpace(file.value) ? "请输入文件名"
            : file.value.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0 ? "文件名含无效字符" : null;
        notice.text = T(warning ?? (LgcStudioSettingsDialog.Automatic(true) ? "导出到默认图片路径" : "下一步选择保存位置"));
        confirm.SetEnabled(warning == null);
    }
}
#endif
