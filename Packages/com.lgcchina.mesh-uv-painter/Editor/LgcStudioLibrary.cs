#if UNITY_EDITOR
using System;
using System.IO;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEngine.UIElements;
using static LgcStudioLocale;

internal sealed partial class LgcStudioPanels
{
    public event Action LinksChanged;
    public event Action<LgcStudioDocument.Stamp, bool, string, string> EditAsset;
    private readonly LgcStudioNumber tint = new LgcStudioNumber("asset-tint", "颜色叠加浓度", 0, 100, 0, "%");
    private readonly LgcStudioNumber assetAlpha = new LgcStudioNumber("asset-alpha", "图案不透明度", 0, 100, 100, "%");
    private readonly UnityEditor.UIElements.ColorField assetColor = new UnityEditor.UIElements.ColorField
        { name = "asset-color", showAlpha = false, hdr = false, value = Color.white };
    private readonly Button createAsset = new Button { name = "asset-create", text = "新建盖印" };
    private readonly Button updateAsset = new Button { name = "asset-update", text = "更新盖印" };
    private int choice = -1;
    private string choicePath;
    private Button chosenAsset;
    private void ChooseAsset(Button tile, int shape, string path)
    {
        choice = shape;
        choicePath = path;
        chosenAsset = tile;
        if (tile != null) Select(tile);
        else foreach (var element in grid.Children()) element.RemoveFromClassList("chosen");
        AssetButtons();
    }

    private void AssetButtons()
    {
        bool live = document?.Current.Art != null && !document.Current.Art.IsText;
        createAsset.SetEnabled(document != null && document.CanAdd && (choice >= 0 || live));
        bool projected = document?.Current.Art?.Projection != null;
        updateAsset.style.display=projected ? DisplayStyle.None : DisplayStyle.Flex;
        reproject.style.display=projected ? DisplayStyle.Flex : DisplayStyle.None;
        updateAsset.SetEnabled(live && document.Editable && !projected);
        reproject.SetEnabled(projected && document.Editable && !document.Multi);
        createAsset.tooltip=T(modelView ? "选图后在模型表面定位，重叠 UV 共享像素" : "选中图案后创建新的盖印图层");
    }

    private void SyncAsset()
    {
        var stamp = document?.Current.Art;
        if (stamp != null && !stamp.IsText)
        {
            tint.Value = stamp.Tint;
            assetAlpha.Value = stamp.Alpha;
            assetColor.SetValueWithoutNotify(stamp.Ink);
            // 没有重新挑选图案时，直接使用图层保存的原图，文件离线也可以调色。
            ChooseAsset(null, -1, null);
        }
        AssetButtons();
    }

    public bool LibrarySource(string path) => paths.Exists(source=>string.Equals(Path.GetFullPath(source),path,StringComparison.OrdinalIgnoreCase));

    public bool CanRead(string path)
    {
        if (!File.Exists(path)) return false;
        try { var image = ReadAsset(path); UnityEngine.Object.DestroyImmediate(image); return true; }
        catch { return false; }
    }

    public void Relink(string oldPath, string newPath)
    {
        if (oldPath != newPath && paths.Remove(oldPath))
        {
            foreach (var tile in grid.Children())
                if (tile.name == "asset" && tile.tooltip == oldPath)
                {
                    var old = tile.Q<Image>()?.image as Texture2D;
                    if (old) { thumbs.Remove(old); UnityEngine.Object.DestroyImmediate(old); }
                    if (chosenAsset == tile) ChooseAsset(null, -1, null);
                    tile.RemoveFromHierarchy();
                    break;
                }
        }
        if (!paths.Contains(newPath)) AddAsset(newPath, true);
        EditorPrefs.SetString(PathKey, string.Join("\n", paths));
        document.Redirect(oldPath, newPath);
        LinksChanged?.Invoke();
    }
    private static readonly string[] Shapes = { "星形", "花朵", "菱形", "圆环" };
    private readonly List<Texture2D> thumbs = new List<Texture2D>();
    private readonly List<string> paths = new List<string>();
    private readonly VisualElement grid = new VisualElement { name = "asset-grid", focusable = true };
    private static string PathKey => "LGC.UVStudio.Assets." + Application.dataPath;

    private void BuildLibrary()
    {
        var controls = new VisualElement { name = "asset-controls" };
        var import = new Button(() =>
        {
            var path = EditorUtility.OpenFilePanelWithFilters(T("导入素材"), "", new[] { "PNG / JPEG", "png,jpg,jpeg" });
            if (!string.IsNullOrEmpty(path)) AddAsset(path, true);
        }) { text = "＋  导入素材…", name = "add-asset" };
        import.AddToClassList("panel-action");
        controls.Add(import);
        var colorRow = new VisualElement { name = "asset-ink" };
        colorRow.Add(new Label("颜色"));
        colorRow.Add(assetColor);
        controls.Add(colorRow);
        tint.tooltip = "0 保留图案原色，100 完全使用所选颜色";
        controls.Add(tint);
        controls.Add(assetAlpha);
        var commands = new VisualElement { name = "asset-commands" };
        createAsset.clicked += () => SubmitAsset(true,modelView);
        updateAsset.clicked += () => SubmitAsset(false);
        createAsset.tooltip = "选中图案后创建新的盖印图层";
        updateAsset.tooltip = "保留位置、变换和镜像，更新所选盖印图层";
        commands.Add(createAsset);
        commands.Add(updateAsset);
        commands.Add(reproject);
        AddProjectionControls(controls);
        var scroll = new ScrollView(ScrollViewMode.Vertical) { name = "asset-list" };
        scroll.horizontalScrollerVisibility=ScrollerVisibility.Hidden;
        scroll.Add(grid);
        library.Add(scroll);
        var settings=new ScrollView(ScrollViewMode.Vertical) { name="asset-settings" };
        settings.horizontalScrollerVisibility=ScrollerVisibility.Hidden;
        settings.style.flexShrink=1; settings.style.minHeight=0; settings.style.flexBasis=130;
        settings.Add(controls); library.Add(settings);
        library.Add(commands);
        library.Add(commitProjection);
        int index = 0;
        foreach (string label in Shapes)
        {
            int shape = ++index;
            if (EditorPrefs.GetBool(PathKey + ".Hide." + label)) continue;
            var tile = new Button() { name = label, tooltip = label };
            tile.AddToClassList("asset-tile");
            tile.Add(Thumbnail(shape));
            tile.clicked += () => ChooseAsset(tile, shape, null);
            tile.Add(new Label(label) { pickingMode = PickingMode.Ignore });
            AssetMenu(tile, null);
            grid.Add(tile);
        }
        foreach (var path in EditorPrefs.GetString(PathKey, "").Split('\n'))
            if (!string.IsNullOrWhiteSpace(path)) AddAsset(path, false);
        library.RegisterCallback<DragUpdatedEvent>(e =>
        {
            if (projecting || DraggedImages().Count == 0) return;
            DragAndDrop.visualMode = DragAndDropVisualMode.Link;
            e.StopPropagation();
        });
        library.RegisterCallback<DragPerformEvent>(e =>
        {
            if (projecting) return;
            var batch = DraggedImages();
            if (batch.Count == 0) return;
            DragAndDrop.AcceptDrag();
            e.StopPropagation();
            foreach (var file in batch) AddAsset(file, true);
        });
    }

    private static List<string> DraggedImages()
    {
        var batch = new List<string>();
        foreach (var path in DragAndDrop.paths)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            if ((ext == ".png" || ext == ".jpg" || ext == ".jpeg") && File.Exists(path)) batch.Add(Path.GetFullPath(path));
        }
        return batch;
    }

    private static Texture2D ReadAsset(string path)
    {
        var image = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            if (!image.LoadImage(File.ReadAllBytes(path))) throw new IOException(T("素材无法读取"));
            return image;
        }
        catch { UnityEngine.Object.DestroyImmediate(image); throw; }
    }

    private void AddAsset(string path, bool persist)
    {
        if (paths.Exists(p => string.Equals(path,p,StringComparison.OrdinalIgnoreCase))) return;
        Texture2D image = null, thumb = null;
        try
        {
            image = ReadAsset(path);
            float fit = Mathf.Min(1, 96f / Mathf.Max(image.width, image.height));
            int w = Mathf.Max(1, Mathf.RoundToInt(image.width * fit)), h = Mathf.Max(1, Mathf.RoundToInt(image.height * fit));
            thumb = LgcStudioDocument.CreateTexture(w, h);
            thumb.SetPixels32(LgcStudioDocument.ReadSource(image, w, h));
            thumb.Apply(false, true);
            thumbs.Add(thumb);
        }
        catch (Exception)
        {
            if (thumb) UnityEngine.Object.DestroyImmediate(thumb);
            thumb = null;
            if (persist) { feedback("素材无法读取"); return; }
        }
        finally { if (image) UnityEngine.Object.DestroyImmediate(image); }
        paths.Add(path);
        void Remember() => EditorPrefs.SetString(PathKey, string.Join("\n", paths));
        if (persist) Remember();
        var tile = new Button() { name = "asset", tooltip = path };
        tile.AddToClassList("asset-tile");
        var preview = new Image { image = thumb, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
        preview.AddToClassList("thumbnail");
        tile.Add(preview);
        tile.clicked += () => ChooseAsset(tile, 0, path);
        tile.Add(new Label(AssetName(path)) { pickingMode = PickingMode.Ignore, enableRichText = false });
        AssetMenu(tile, path);
        grid.Add(tile);
    }

    private static string AssetName(string path) => EditorPrefs.GetString(PathKey + ".Alias." + path, Path.GetFileNameWithoutExtension(path));
    private void AssetMenu(Button tile, string path)
    {
        tile.RegisterCallback<PointerDownEvent>(evt =>
        {
            if (evt.button != 1) return;
            evt.StopImmediatePropagation();
            evt.PreventDefault();
            popup.Open(tile, menu =>
            {
                if (path != null)
                {
                    menu.AddItem("重命名", false, () =>
                    {
                        var label = tile.Q<Label>();
                        var field = new TextField { value = AssetName(path), maxLength = 96, name = "asset-rename" };
                        label.style.display = DisplayStyle.None;
                        tile.Add(field);
                        void Finish(bool save)
                        {
                            if (field.parent == null) return;
                            var name = field.value.Trim();
                            if (save && name.Length > 0)
                            {
                                EditorPrefs.SetString(PathKey + ".Alias." + path, name);
                                label.text = name;
                            }
                            label.style.display = StyleKeyword.Null;
                            field.RemoveFromHierarchy();
                        }
                        field.RegisterCallback<FocusOutEvent>(_ => Finish(true));
                        field.RegisterCallback<PointerDownEvent>(e => e.StopPropagation());
                        field.RegisterCallback<KeyDownEvent>(e =>
                        {
                            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter || e.keyCode == KeyCode.Escape)
                            { e.StopImmediatePropagation(); Finish(e.keyCode != KeyCode.Escape); }
                        }, TrickleDown.TrickleDown);
                        field.schedule.Execute(() => { field.Focus(); field.SelectAll(); });
                    });
                    menu.Command("定位引用文件", File.Exists(path), () => LgcStudioSettingsDialog.Locate(path));
                }
                menu.AddItem("移出素材库", false, () => RemoveAsset(tile, path));
            }, evt.position);
        }, TrickleDown.TrickleDown);
    }

    public VisualElement Library => library;

    public void DeleteChosenAsset()
    {
        if (active != "素材库" || chosenAsset?.parent != grid) return;
        RemoveAsset(chosenAsset, choicePath);
        grid.Focus();
    }

    // 两个入口共用移除逻辑。这里只管理库记录和临时缩略图，绝不删除源文件。
    private void RemoveAsset(Button tile, string path)
    {
        if (tile.parent != grid) return;
        if (chosenAsset == tile) ChooseAsset(null, -1, null);
        tile.RemoveFromHierarchy();
        if (path == null) EditorPrefs.SetBool(PathKey + ".Hide." + tile.name, true);
        else
        {
            paths.Remove(path);
            EditorPrefs.SetString(PathKey, string.Join("\n", paths));
            var preview = tile.Q<Image>()?.image as Texture2D;
            if (preview && thumbs.Remove(preview)) UnityEngine.Object.DestroyImmediate(preview);
        }
    }

    public void RestoreDefaultArt()
    {
        int index = 0;
        foreach (var name in Shapes)
        {
            int shape = ++index;
            EditorPrefs.DeleteKey(PathKey + ".Hide." + name);
            if (grid.Q<Button>(name) != null) continue;
            var tile = new Button() { name = name, tooltip = T(name) };
            tile.AddToClassList("asset-tile");
            tile.Add(Thumbnail(shape));
            tile.clicked += () => ChooseAsset(tile, shape, null);
            tile.Add(new Label(T(name)) { pickingMode = PickingMode.Ignore });
            AssetMenu(tile, null);
            grid.Insert(index - 1, tile);
        }
    }

    public void DisposeAssets()
    {
        ReleaseLayerImages();
        foreach (var image in thumbs) if (image) UnityEngine.Object.DestroyImmediate(image);
        thumbs.Clear();
    }

    private void SubmitAsset(bool create, bool projection = false)
    {
        if (document == null) { feedback("请先拖入模型或打开工程"); return; }
        if (create && !document.CanAdd) { feedback("已达到当前尺寸的图层上限"); return; }
        var current = document.Current.Art;
        if ((!create || choice < 0) && (current == null || current.IsText)) return;
        string path = choice < 0 ? document.Current.SourcePath : choicePath;
        var stamp = choice < 0 ? current.Copy() : new LgcStudioDocument.Stamp();
        if (choice >= 0)
        {
            try { LoadPattern(stamp, choice, path, path == null ? 512 : 4096); }
            catch (Exception) { feedback("素材无法读取"); return; }
        }
        if (!Array.Exists(stamp.Image, pixel => pixel.a > 0)) { feedback("素材没有可见像素"); return; }
        if (!document.CanStoreArt(stamp,create)) { feedback("原始素材过大"); return; }
        stamp.Tint = tint.Value;
        stamp.Ink = assetColor.value;
        stamp.Alpha = assetAlpha.Value;
        string title = choice < 0 ? document.Current.Name : T("素材") + " · " +
            (path == null ? T(Shapes[choice - 1]) : AssetName(path));
        if (projection)
        {
            StartProjection(stamp,create,title,path);
            return;
        }
        if (!create && current?.Projection != null) return;
        stamp.Projection = null;
        EditAsset?.Invoke(stamp, create, title, path);
        SyncAsset();
        LinksChanged?.Invoke();
    }

    private static void LoadPattern(LgcStudioDocument.Stamp stamp, int shape, string path, int size)
    {
        if (path != null)
        {
            var image = ReadAsset(path);
            try
            {
                float fit = Mathf.Min(1, (float)size / Mathf.Max(image.width, image.height));
                stamp.Width = Mathf.Max(1, Mathf.RoundToInt(image.width * fit));
                stamp.Height = Mathf.Max(1, Mathf.RoundToInt(image.height * fit));
                stamp.Image = LgcStudioDocument.ReadSource(image, stamp.Width, stamp.Height);
            }
            finally { UnityEngine.Object.DestroyImmediate(image); }
            return;
        }
        stamp.Width = stamp.Height = size;
        stamp.Image = new Color32[size * size];
        for (int y = 0; y < size; ++y)
            for (int x = 0; x < size; ++x)
            {
                float u = (x + .5f) * 2 / size - 1, v = (y + .5f) * 2 / size - 1;
                float r = Mathf.Sqrt(u * u + v * v), angle = Mathf.Atan2(u, v);
                bool covered = shape == 1 ? r <= .7f + .29f * Mathf.Cos(5 * angle)
                    : shape == 2 ? r <= .8f + .2f * Mathf.Cos(6 * angle)
                    : shape == 3 ? Mathf.Abs(u) + Mathf.Abs(v) <= 1 : r >= .65f && r <= 1;
                if (covered) stamp.Image[y * size + x] = Color.white;
            }
    }
}
#endif
