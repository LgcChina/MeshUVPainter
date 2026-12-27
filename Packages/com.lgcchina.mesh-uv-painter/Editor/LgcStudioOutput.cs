#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

internal sealed partial class LgcStudioSettingsDialog
{
    private static string Key(bool image) => "LGC.UVStudio." + Application.dataPath + (image ? ".Image" : ".Project");
    private static string Folder(bool image) => EditorPrefs.GetString(Key(image),
        image ? "Assets/LGC/Tools/UV绘画/输出图片" : "Assets/LGC/Tools/UV绘画/工程文件");
    internal static bool Automatic(bool image) => EditorPrefs.GetBool(Key(image)+".Auto",false);
    private static string OutputName(string suggested)
    {
        string name = LgcUVPainterStudioWindow.FileName(suggested).Trim().TrimEnd('.');
        if (string.IsNullOrEmpty(name)) name = "UV";
        if (name.Length > 96) name = name.Substring(0,96);
        return name;
    }
    public static string NextOutput(bool image,string suggested,string ext)
    {
        string folder=Path.GetFullPath(Folder(image));
        string name=OutputName(suggested);
        string path = Path.Combine(folder,name + "." + ext);
        for (int i = 2; File.Exists(path); ++i) path = Path.Combine(folder,name + " (" + i + ")." + ext);
        return path;
    }

    public string OutputPath(bool image, string title, string suggested, string ext)
    {
        string folder=Path.GetFullPath(Folder(image));
        Directory.CreateDirectory(folder);
        return Automatic(image) ? NextOutput(image,suggested,ext) : EditorUtility.SaveFilePanel(T(title),folder,OutputName(suggested),ext);
    }

    private const string ExplorerKey = "LGC.UVStudio.AlwaysUseExplorer";
    internal static void Locate(string file)
    {
        if (string.IsNullOrEmpty(file)) return;
        string absolute = Path.GetFullPath(file).Replace('\\','/');
        if (!EditorPrefs.GetBool(ExplorerKey))
        {
            string asset = FileUtil.GetProjectRelativePath(absolute);
            if (!string.IsNullOrEmpty(asset) && (asset.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) ||
                asset.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase)))
            {
                var item = AssetDatabase.LoadMainAssetAtPath(asset);
                if (!item && File.Exists(absolute))
                {
                    AssetDatabase.ImportAsset(asset, ImportAssetOptions.ForceSynchronousImport);
                    item = AssetDatabase.LoadMainAssetAtPath(asset);
                }
                if (!item) item = AssetDatabase.LoadMainAssetAtPath(Path.GetDirectoryName(asset).Replace('\\','/'));
                if (item)
                {
                    EditorUtility.FocusProjectWindow();
                    Selection.activeObject = item;
                    EditorGUIUtility.PingObject(item);
                    return;
                }
            }
        }
        EditorUtility.RevealInFinder(absolute);
    }

    private void Misc()
    {
        Action save = null;
        void PathControl(bool image, string label, string caption)
        {
            string folder = Folder(image);
            var row = Row(label);
            var name = new Label(folder) { tooltip = Path.GetFullPath(folder), enableRichText = false };
            name.AddToClassList("folder-path");
            row.Add(name);
            var choose = new Button(() =>
            {
                string selected = EditorUtility.OpenFolderPanel(T(label),Path.GetFullPath(folder),"");
                if (string.IsNullOrEmpty(selected)) return;
                string project = FileUtil.GetProjectRelativePath(selected);
                name.text = folder = string.IsNullOrEmpty(project) ? selected : project;
                name.tooltip = selected;
            }) { text = T("更改"), name = image ? "default-image" : "default-project" };
            row.Add(choose);
            var toggle = new Toggle { name = image ? "image-auto" : "project-auto", text = T(caption), value = Automatic(image),
                tooltip = T("跳过路径对话框，同名新文件自动编号") };
            body.Add(toggle);
            save += () => { EditorPrefs.SetString(Key(image),folder); EditorPrefs.SetBool(Key(image)+".Auto", toggle.value); };
        }
        PathControl(true,"图片输出路径","不选择图片输出路径");
        PathControl(false,"工程输出路径","不选择工程输出路径");
        var explorer = new Toggle { name = "use-explorer", text = T("始终使用Win文件对话框定位文件"),
            value = EditorPrefs.GetBool(ExplorerKey) };
        body.Add(explorer);
        save += () => EditorPrefs.SetBool(ExplorerKey, explorer.value);
        var restore = new Button { name = "restore-shapes",text = T("恢复默认盖印图案") };
        restore.clicked += () => { layers.RestoreDefaultArt(); notice.text = T("已恢复默认盖印图案"); };
        body.Add(restore);
        notice.text = T("跳过路径对话框，同名新文件自动编号");
        apply = save;
    }
}
#endif
