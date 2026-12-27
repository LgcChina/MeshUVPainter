#if UNITY_EDITOR
using System;
using UnityEngine;
using static LgcStudioLocale;

internal sealed partial class LgcStudioDocument
{
    // 0 普通像素，1 原笔画，2 投影。RGBA 仍可直接合成，变换时按同一对称轴反算两侧。
    public sealed class Symmetry
    {
        public Vector2 Axis, Normal;
        public byte[] Tags;
        // 仅镜像位置时，两侧像素相差固定向量，不能再对每个像素做轴反射。
        public Vector2? Translation;
        // 只有手动建立的联动才随复选框即时更新。旧工程没有记录来源，须先点「镜像当前内容」。
        public bool Manual;
        public Symmetry Copy() => new Symmetry { Axis = Axis, Normal = Normal, Translation = Translation, Manual = Manual, Tags = (byte[])Tags.Clone() };
        public Vector2 Reflect(Vector2 p) => p - 2 * Vector2.Dot(p - Axis, Normal) * Normal;
        public int Other(int i, int w, int h)
        {
            var p = new Vector2(i % w + .5f, h - i / w - .5f);
            Vector2 q = Translation.HasValue ? p + (Tags[i] == 2 ? -Translation.Value : Translation.Value) : Reflect(p);
            return q.x < 0 || q.x >= w || q.y < 0 || q.y >= h ? -1 : (h - 1 - (int)q.y) * w + (int)q.x;
        }
    }

    private static void DiscardEmptyPair(Layer layer)
    {
        var tags = layer.Pair?.Tags;
        if (tags == null) return;
        for (int i = 0; i < tags.Length; i++) if (tags[i] != 0) return;
        layer.Pair = null;
    }

    public bool CanMerge => Editable && Index + 1 < Layers.Count && !Layers[Index+1].Locked && !Layers[Index+1].Hidden;

    public void Bake()
    {
        if (!Editable || editing || !Current.HasEffects) return;
        EnsureRamp(Current, Full);
        var image = Current.Visible;
        Record(false);
        ClearEffects(Current, image);
        ResetRange();
        Finish(true);
    }

    private static void ClearEffects(Layer layer, Color32[] image)
    {
        layer.Pixels = image;
        layer.RampPixels = null;
        layer.Gradient = null;
        layer.Art = null;
        layer.Pair = null;
        layer.SourcePath = null;
    }

    public void Duplicate()
    {
        if (editing || !CanAdd) return;
        Record(false);
        var copy = Current.Copy();
        copy.ExportKey = new object();
        copy.Name = LayerName(copy.Name) + " · " + T("副本");
        copy.Locked = copy.Hidden = false;
        copy.RampPixels = null;
        state.Layers.Insert(Index, copy);
        ResetRange();
        Finish(true);
    }

    public void MergeDown()
    {
        if (editing || !CanMerge) return;
        var top = Current;
        var bottom = Layers[Index + 1];
        EnsureRamp(top, Full);
        EnsureRamp(bottom, Full);
        var a = top.Visible;
        var b = bottom.Visible;
        var image = new Color32[Width * Height];
        Rows(Full, y =>
        {
            for (int i = y * Width, end = i + Width; i < end; i++)
            {
                Color32 under = b == null ? default : Over(default, b[i], bottom.Opacity * .01f);
                image[i] = a == null ? under : Over(under, a[i], top.Opacity * .01f, top.Mode);
            }
        });
        Record(false);
        state.Layers.RemoveAt(Index);
        ClearEffects(Current, image);
        Current.Opacity = 100;
        ResetRange();
        Finish(true);
    }

    public Color32[] LayerImage(Layer layer)
    {
        EnsureRamp(layer, Full);
        return layer.Visible;
    }

    public void InsertPixels(Color32[] image, string title, bool[] extract = null)
    {
        if (editing || !CanAdd || extract != null && !Editable) return;
        var previous = extract == null ? null : LayerImage(Current);
        Record(false);
        if (previous != null)
        {
            var left = (Color32[])previous.Clone();
            for (int i = 0; i < left.Length; i++) if (extract[i]) left[i] = default;
            ClearEffects(Current, left);
        }
        state.Layers.Insert(Index, new Layer { Pixels = image, Name = title });
        ResetRange();
        Finish(true);
    }

    public void ChangeArt(Stamp art, Color32[] image, bool replacePath = false, string sourcePath = null)
    {
        if (!Editable || Current.Art == null || editing || image == null) return;
        Record(false);
        if (replacePath) Current.SourcePath = sourcePath;
        Current.Art = art;
        Current.Pixels = image;
        Current.RampPixels = null;
        Finish(false);
    }
}
#endif
