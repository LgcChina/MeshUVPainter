#if UNITY_EDITOR
using System;
using System.IO;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

internal sealed partial class LgcStudioSettingsDialog
{
    public Func<LgcStudioDocument> Document;
    public Action PackagingChanged;
    public Func<GameObject> Model;
    public Func<LgcStudioTarget> Binding;
    public Func<GameObject, Renderer, int, bool> Attach;
    public Func<string, int, int, int, bool> CreateProject;
    public Func<Vector2Int, bool> Resize;
    public Func<Vector2Int> OriginalSize;
    public int RightButton { get; private set; } = EditorPrefs.GetInt("LGC.UVStudio.RightButton", 0);
    private Func<bool> submit;

    public enum BindMode { ReplaceBase, UVOnly, Restart }

    public void ChooseBinding(GameObject root, Renderer renderer, int slot, Func<GameObject, Renderer, int, BindMode, bool> bind)
    {
        var slots = LgcStudioTarget.Slots(root);
        int selected = slots.FindIndex(s => s.renderer == renderer && s.slot == slot);
        if (selected < 0) { bar.ShowFeedback("请重新拖入模型"); return; }
        PrepareDialog();
        confirm.style.display = DisplayStyle.None;
        var names = slots.ConvertAll(s => s.label);
        for (int i = 0; i < names.Count; i++) names[i] = (i + 1) + " · " + names[i];
        var picker = new DropdownField(names, selected) { name = "bind-slot" };
        Row("网格与槽").Add(picker);
        Button replace = null;
        Button Option(BindMode mode, string label, string description)
        {
            var button = new Button(() =>
            {
                if (picker.index < 0 || picker.index >= slots.Count) return;
                var chosen = slots[picker.index];
                if (bind(root, chosen.renderer, chosen.slot, mode)) Close();
                else CheckSource();
            }) { name = "bind-" + mode, text = T(label) };
            button.AddToClassList("bind-action");
            body.Add(button);
            Note("hint-" + mode, description).AddToClassList("bind-hint");
            return button;
        }
        replace = Option(BindMode.ReplaceBase, "使用模型主色作为底图", "适配当前画布尺寸，保留绘制层。可撤销底图替换。");
        replace.AddToClassList("primary");
        Option(BindMode.UVOnly, "仅绑定模型 UV", "保留画布尺寸、底图及全部绘制层。");
        Option(BindMode.Restart, "从模型重新开始", "按绘制精度新建工程，清空当前画布及历史。");
        void CheckSource()
        {
            bool available = false;
            if (picker.index >= 0 && picker.index < slots.Count)
            {
                var chosen = slots[picker.index];
                var materials = chosen.renderer ? chosen.renderer.sharedMaterials : null;
                if (materials != null && chosen.slot < materials.Length && materials[chosen.slot])
                {
                    var material = materials[chosen.slot];
                    var property = LgcStudioTarget.FindMainTexturePropertyName(material);
                    available = property != null && material.GetTexture(property);
                }
            }
            replace.SetEnabled(available);
            notice.text = available ? "" : T("此材质槽没有主色贴图");
        }
        picker.RegisterValueChangedCallback(_ => CheckSource());
        CheckSource();
        Show("绑定模型");
    }

    private void NewCanvas()
    {
        var nameField = new TextField { name = "new-name", value = T("未命名工程"), maxLength = 80 };
        Row("工程名称").Add(nameField);
        var w = new IntegerField { name = "new-width", value = 1024 };
        var h = new IntegerField { name = "new-height", value = 1024 };
        Row("宽度").Add(w);
        Row("高度").Add(h);
        int bg = 0;
        Choices(Row("背景"), "new-background", 0, i => bg = i, "透明底", "白底", "黑底");
        notice.text = T("长边上限") + " " + LgcStudioDocument.MaxEdge + " px";
        confirm.text = T("新建");
        submit = () =>
        {
            if (w.value < 1 || w.value > LgcStudioDocument.MaxEdge || h.value < 1 || h.value > LgcStudioDocument.MaxEdge || string.IsNullOrWhiteSpace(nameField.value))
            {
                notice.text = T("请输入工程名和有效尺寸");
                return false;
            }
            return CreateProject(nameField.value.Trim(), w.value, h.value, bg);
        };
    }

    private void ProjectInfo()
    {
        var doc = Document();
        cancel.style.display = DisplayStyle.None;
        confirm.text = T("关闭");
        if (doc == null) { Note("project-empty", "请先拖入模型或打开工程"); return; }
        string path = doc.Path;
        string size = File.Exists(path) ? T("上次保存") + " " + EditorUtility.FormatBytes(new FileInfo(path).Length) : T("尚未保存工程");
        var info = Note("project-summary", $"{doc.Width} × {doc.Height} px   ·   {size}   ·   " +
            (string.IsNullOrEmpty(path) ? doc.Name : Path.GetFileName(path)));
        info.enableRichText = false;
        info.tooltip = path ?? info.text;
        long packedBytes = doc.PackedSize;
        foreach (string asset in doc.AssetPaths()) packedBytes += doc.PackedAssetSize(asset);
        var liveSize = Note("project-size", T("当前工程") + "  …  ·  " + T("打包原图") + "  " + EditorUtility.FormatBytes(packedBytes));
        liveSize.style.flexShrink = 0;
        var cancelMeasure = new System.Threading.CancellationTokenSource();
        liveSize.RegisterCallback<DetachFromPanelEvent>(_ => cancelMeasure.Cancel());
        void Measure()
        {
            System.Threading.Tasks.Task<long> task;
            try { task = doc.MeasureProject(cancelMeasure.Token); }
            catch (Exception e) { liveSize.text = T("无法计算工程大小"); liveSize.tooltip=e.Message; return; }
            IVisualElementScheduledItem poll = null;
            poll = liveSize.schedule.Execute(() =>
            {
                if (!task.IsCompleted) return;
                poll.Pause();
                string result = task.Status == System.Threading.Tasks.TaskStatus.RanToCompletion ? EditorUtility.FormatBytes(task.Result) : "—";
                liveSize.text = T("当前工程") + "  " + result + "  ·  " + T("打包原图") + "  " + EditorUtility.FormatBytes(packedBytes);
                liveSize.tooltip = task.Exception?.GetBaseException().Message ?? (task.IsCanceled ? "—" :
                    T("当前工程") + "  " + task.Result.ToString("N0") + " B  ·  " + T("打包原图") + "  " + packedBytes.ToString("N0") + " B");
            }).Every(100);
        }
        liveSize.schedule.Execute(Measure).StartingIn(100);
        var binding = Binding();
        string description = doc.Link?.description ?? T("尚未绑定模型");
        var source = Note("project-model", description);
        source.enableRichText = false;
        source.tooltip = description + "\n" + doc.Link?.location;
        if (doc.Link != null && (binding == null || !binding.Valid))
        {
            source.AddToClassList("missing");
            notice.text = T("打开原场景或重新指定模型");
        }
        var obj = new ObjectField { name = "repair-model", objectType = typeof(GameObject), allowSceneObjects = true, value = Model() };
        Row("模型").Add(obj);
        var row = Row("网格与槽");
        var choices = new DropdownField { name = "repair-slot" };
        row.Add(choices);
        var bind = new Button { name = "repair-bind", text = T("重新绑定") };
        row.Add(bind);
        var slots = LgcStudioTarget.Slots(obj.value as GameObject);
        void Rebuild()
        {
            slots = LgcStudioTarget.Slots(obj.value as GameObject);
            var names = new List<string>();
            int active = 0;
            foreach (var s in slots)
            {
                if (s.renderer == binding?.Renderer && s.slot == binding.Slot) active = names.Count;
                names.Add((names.Count + 1) + " · " + s.label);
            }
            choices.choices = names;
            choices.index = names.Count == 0 ? -1 : active;
            bind.SetEnabled(names.Count > 0);
        }
        obj.RegisterValueChangedCallback(_ => Rebuild());
        Rebuild();
        bind.clicked += () =>
        {
            if (choices.index < 0 || choices.index >= slots.Count) return;
            var slot = slots[choices.index];
            if (Attach(obj.value as GameObject, slot.renderer, slot.slot)) Open("工程信息");
            else notice.text = T("请重新拖入模型");
        };
        var refs = new ScrollView { name = "project-assets" };
        var pack = new VisualElement { name = "pack-actions" };
        pack.AddToClassList("dialog-options");
        body.Add(pack);
        body.Add(refs);
        bool hasAssets = false;
        foreach (string asset in doc.AssetPaths()) { hasAssets = true; break; }
        void Pack(string id, bool original, bool on)
        {
            var button = new Button(() =>
            {
                try
                {
                    if (original) doc.ToggleBase(binding?.Source);
                    else doc.ToggleAssets();
                    PackagingChanged?.Invoke();
                    Open("工程信息");
                    notice.text = T("保存工程后生效");
                }
                catch (Exception e) { notice.text = e.Message; notice.tooltip = e.Message; }
            }) { name = id, text = T(on ? original ? "取消打包主色" : "取消打包盖印" : original ? "打包模型主色" : "打包盖印素材"),
                tooltip = T("将原始图片写入 .lgcpaint，再次点击取消打包") };
            button.SetEnabled(original || hasAssets);
            button.EnableInClassList("selected", on);
            pack.Add(button);
        }
        Pack("pack-base",true,doc.PackedBase);
        Pack("pack-assets",false,doc.PackedAssets);
        VisualElement Entry(string title, string file, bool packed, string key)
        {
            var entry = new VisualElement();
            entry.AddToClassList("reference-row");
            bool exists = File.Exists(file);
            var label = new Label((packed ? T("已打包") + " · " : exists ? "" : T("缺失") + " · ") + title)
                { tooltip = file ?? title, enableRichText = false };
            if (!exists && !packed) label.AddToClassList("missing");
            entry.Add(label);
            if (packed)
            {
                var extract = new Button(() =>
                {
                    try
                    {
                        string filename = Path.GetFileName(key ?? doc.MainName);
                        string ext = Path.GetExtension(filename).TrimStart('.').ToLowerInvariant();
                        if (ext != "png" && ext != "jpg" && ext != "jpeg") return;
                        string to = EditorUtility.SaveFilePanel(T("提取原图"),"",Path.GetFileNameWithoutExtension(filename),ext);
                        if (string.IsNullOrEmpty(to)) return;
                        if (!Path.GetExtension(to).Equals("."+ext,StringComparison.OrdinalIgnoreCase))
                        { notice.text = T("请保留原图扩展名") + " ." + ext; return; }
                        doc.ExtractFile(key,to);
                        notice.text = T("已导出") + "  " + to;
                        Locate(to);
                    }
                    catch (Exception e) { notice.text = e.Message; }
                }) { text = T("提取原图") };
                entry.Add(extract);
            }
            var locate = new Button(() => Locate(file)) { text = T("定位"), tooltip = file };
            locate.SetEnabled(exists);
            entry.Add(locate);
            refs.Add(entry);
            return entry;
        }
        if (!string.IsNullOrEmpty(path)) Entry(Path.GetFileName(path),path,false,null);
        if (!string.IsNullOrEmpty(doc.Link?.location)) Entry(doc.Link.description,doc.Link.location,false,null);
        string main = doc.Link?.mainTexture;
        if (!string.IsNullOrEmpty(main) || doc.PackedBase)
            Entry(T("主色底图") + " · " + (doc.PackedBase ? doc.MainName : Path.GetFileName(main)), main,doc.PackedBase,null);
        foreach (string asset in doc.AssetPaths())
        {
            var entry = Entry(Path.GetFileName(asset), asset, doc.IsPacked(asset), asset);
            entry.Add(new Button(() =>
            {
                string next = EditorUtility.OpenFilePanelWithFilters(T("重定向"), "", new[] { "PNG / JPEG", "png,jpg,jpeg" });
                if (string.IsNullOrEmpty(next)) return;
                if (!layers.CanRead(next)) { notice.text = T("素材无法读取"); return; }
                layers.Relink(asset, next);
                Open("工程信息");
            }) { text = T("重定向") });
        }
        if (refs.contentContainer.childCount == 0) refs.Add(new Label(T("没有外部素材引用")));
        if (string.IsNullOrEmpty(notice.text)) notice.text = T("重新绑定保留图层，记得保存工程");
    }
}
#endif
