#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

internal sealed partial class LgcStudioPanels
{
    public event Action BeforeCommand, ExportLayer;
    private readonly Func<string,Texture2D> loadIcon;
    private readonly List<Texture2D> previews = new List<Texture2D>();
    private void LayerMenu(Button item, Vector2 point)
    {
        popup.Open(item, menu =>
        {
            void Add(string cmd, bool on) => menu.Command(cmd, on, () => LayerAction(cmd));
            Add("应用图层为像素", document.Editable && (document.Current.HasEffects || HasDraft?.Invoke() == true));
            Add("导出图层为图片", true);
            Add("向下合并图层", document.CanMerge);
            Add("复制图层", document.CanAdd);
            menu.AddSeparator();
            Add("删除图层", document.Editable);
        }, point);
    }
    public Func<bool> HasDraft;
    private void LayerAction(string id)
    {
        if (document == null) return;
        BeforeCommand?.Invoke();
        switch (id)
        {
            case "应用图层为像素": document.Bake(); break;
            case "导出图层为图片": ExportLayer?.Invoke(); break;
            case "向下合并图层": document.MergeDown(); break;
            case "复制图层": document.Duplicate(); break;
            case "删除图层": if (document.Editable) document.Delete(); break;
        }
    }

    private void EffectIcons(Button item, LgcStudioDocument.Layer layer)
    {
        var group = item.Q("layer-effects");
        int flags = (layer.Art == null ? 0 : (layer.Art.IsText ? 1 : 2) | (layer.Art.Projection != null ? 16 : 0)) | (layer.Gradient != null ? 4 : 0) | (layer.Linked ? 8 : 0);
        if (group != null && (int)group.userData == flags) return;
        group?.RemoveFromHierarchy();
        if (flags == 0) return;
        group = new VisualElement { name = "layer-effects", userData = flags, pickingMode = PickingMode.Ignore };
        void Mark(string icon, string hint, Color color)
        {
            var badge = new Image { name = "badge-" + icon, image = loadIcon(icon), tintColor = color, tooltip = T(hint),
                scaleMode = ScaleMode.ScaleToFit };
            group.Add(badge);
        }
        if ((flags & 1) != 0) Mark("文本输入", "可编辑文字", new Color(.91f,.72f,1));
        if ((flags & 2) != 0) Mark("盖印", "可编辑盖印", new Color(1,.72f,.36f));
        if ((flags & 16) != 0) group.Add(new Label("3D") { name="projection-badge", tooltip=T("可编辑投影"), pickingMode=PickingMode.Ignore });
        if ((flags & 4) != 0) Mark("渐变", "渐变待应用", new Color(.33f,.78f,1));
        if ((flags & 8) != 0) Mark("镜像", "对称联动", new Color(.37f,.94f,.69f));
        item.Add(group);
    }

    private void ReleaseLayerImages()
    {
        foreach (var image in previews) if (image) UnityEngine.Object.DestroyImmediate(image);
        previews.Clear();
    }

    private Image LayerThumb(LgcStudioDocument.Layer layer)
    {
        var tex = LgcStudioDocument.CreateTexture(64,48);
        previews.Add(tex);
        UpdateThumb(tex,layer);
        var image = new Image { name = "layer-preview", image = tex, scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
        image.AddToClassList("thumbnail");
        return image;
    }

    // 固定采样预算，避免为缩略图复制或上传整层 4K 纹理。
    private void UpdateThumb(Texture2D texture, LgcStudioDocument.Layer layer)
    {
        int w = document.Width, h = document.Height;
        float scale = Mathf.Max(w / 64f, h / 48f);
        var pixels = layer.Visible;
        var result = texture.GetPixelData<Color32>(0);
        for (int y = 0; y < 48; y++)
            for (int x = 0; x < 64; x++)
            {
                byte g = (byte)(((x/6 + y/6) % 2 == 0) ? 73 : 96);
                var bg = new Color32(g,g,g,255);
                float cx = (x - 31.5f) * scale + w * .5f, cy = (y - 23.5f) * scale + h * .5f;
                if (pixels != null && cx >= 0 && cy >= 0 && cx < w && cy < h)
                {
                    var px = pixels[(int)cy*w+(int)cx];
                    if (px.a == 0 && scale > 2)
                        for (int j = -1; j <= 1 && px.a == 0; j++)
                            for (int i = -1; i <= 1 && px.a == 0; i++)
                                px = pixels[Mathf.Clamp((int)(cy + j*scale*.33f),0,h-1)*w + Mathf.Clamp((int)(cx+i*scale*.33f),0,w-1)];
                    bg = LgcStudioDocument.Over(bg,px,1);
                }
                result[y * 64 + x] = bg;
            }
        texture.Apply(false);
    }
}
#endif
