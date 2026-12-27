#if UNITY_EDITOR
using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

public sealed partial class LgcUVPainterStudioWindow
{
    private bool missingReferences;

    private void ConfigureProject()
    {
        settings.PackagingChanged = UpdateInfo;
        settings.Model = () => model;
        settings.Document = () => doc;
        settings.Binding = () => target;
        settings.Attach = AttachProject;
        settings.CreateProject = CreateBlank;
        settings.Resize = ResizeCurrent;
        settings.OriginalSize = () => target?.Source ? LgcStudioDocument.FitOriginal(target.Source.width, target.Source.height)
            : doc == null ? new Vector2Int(1024, 1024) : new Vector2Int(doc.Width, doc.Height);
        bar.RefreshRequested += () =>
        {
            if (target == null || !target.Renderer || !AttachProject(model, target.Renderer, target.Slot))
                bar.ShowFeedback("材质已变更，请到设置中的工程信息重新绑定");
            else bar.ShowFeedback("已刷新材质槽，保留当前图层");
        };
        dock.LinksChanged += UpdateInfo;
        dock.Options.Q<Toggle>("仅显示当前材质UV").RegisterValueChangedCallback(evt =>
        {
            if (target == null) return;
            canvas.FinishOperation();
            target.SetCurrentOnly(evt.newValue);
            canvas.ChangeScope();
            UpdateInfo();
        });
    }

    private void OnFocus()
    {
        if (doc == null || canvas == null || bar == null || !bar.enabledInHierarchy) return;
        if (rootVisualElement.focusController?.focusedElement == null) rootVisualElement.Q("canvas")?.Focus();
        if (target != null && (!model || !target.Valid || !target.Renderer.transform.IsChildOf(model.transform)))
        {
            canvas.FinishOperation();
            Replace(doc);
        }
        if (target == null && doc.Link != null && doc.Link.ResolveTarget(out var root, out var binding))
            Replace(doc, root, binding);
        RefreshInfo(true);
    }

    private void UpdateInfo() => RefreshInfo(false);

    private void RefreshInfo(bool preserveFeedback)
    {
        bar.UpdateProject(doc, doc != null && (doc.Dirty || canvas.PendingPixels));
        string tip = doc == null ? "将模型拖到此处或画布" : "就绪";
        if (target != null && target.Multiple)
            tip = target.CurrentOnly ? "当前仅显示所选材质槽的 UV，可在 UV 操作中展开" :
                target.Shared ? "共用材质的槽已合并绘制，其他材质仅显示 UV" : "已显示全部 UV，仅编辑当前材质";
        if (target?.TextureConflict == true) tip = T(tip) + "  ·  " + T("不同材质共用主贴图");
        missingReferences = doc?.Link != null && (target == null || !target.Valid);
        if (doc != null && !missingReferences)
            foreach (var path in doc.AssetPaths())
                if (!doc.IsPacked(path) && !File.Exists(path)) { missingReferences = true; break; }
        if (missingReferences) tip = "引用缺失，点击修复 · 设置 → 工程信息";
        bar.SetHint(tip, missingReferences, preserveFeedback);
    }

    private bool CreateBlank(string name, int w, int h, int background)
    {
        if (!MayReplace()) return false;
        var pixels = new Color32[w * h];
        if (background != 0) Array.Fill(pixels, background == 1 ? (Color32)Color.white : (Color32)Color.black);
        Replace(new LgcStudioDocument(w, h, name, pixels));
        return true;
    }

    private void OpenProject(string path)
    {
        var next = LgcStudioDocument.Load(path);
        if (next.Link != null && next.Link.ResolveTarget(out var root, out var binding))
            Replace(next, root, binding);
        else Replace(next);
        if (next.Link == null && !missingReferences) bar.ShowFeedback("工程已打开，可拖入模型绑定 UV");
    }

    private bool AttachProject(GameObject root, Renderer renderer, int slot)
    {
        if (doc == null || !root || !renderer || !renderer.transform.IsChildOf(root.transform)) return false;
        try
        {
            BindProject(root, new LgcStudioTarget(renderer, slot));
            return true;
        }
        catch (Exception ex) { Error(ex); return false; }
    }

    private bool BindCanvas(GameObject root, Renderer renderer, int slot, LgcStudioSettingsDialog.BindMode mode)
    {
        if (doc == null || !root || !renderer || !renderer.transform.IsChildOf(root.transform)) return false;
        try
        {
            // 选择框打开期间材质可能被修改，提交时重新读取网格及贴图。
            var next = new LgcStudioTarget(renderer, slot);
            if (mode == LgcStudioSettingsDialog.BindMode.Restart) return StartFromModel(root, next);
            if (mode == LgcStudioSettingsDialog.BindMode.ReplaceBase)
            {
                if (!next.Source) return false;
                var pixels = LgcStudioDocument.ReadSource(next.Source, doc.Width, doc.Height);
                canvas.FinishOperation();
                doc.ReplaceBase(pixels);
            }
            BindProject(root, next);
            return true;
        }
        catch (Exception ex) { Error(ex); return false; }
    }

    private void BindProject(GameObject root, LgcStudioTarget next)
    {
        canvas.FinishOperation();
        doc.Remember(root, next, true);
        Replace(doc, root, next);
    }

    private bool ResizeCurrent(Vector2Int size)
    {
        if (doc == null || size == bar.ImageSize) return true;
        try
        {
            canvas.FinishOperation();
            var mask = canvas.ResampleSelection(size.x, size.y);
            WaitForMain();
            var resized = doc.Resized(size.x, size.y);
            SwitchDocument(resized, model, target, true);
            canvas.RestoreSelection(mask);
            return true;
        }
        catch (Exception ex) { Error(ex); return false; }
    }
}
#endif
