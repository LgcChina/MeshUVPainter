#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

// 像素以直通 Alpha、sRGB 字节保存。历史只复制图层元数据，写入时才复制被编辑的层。
internal sealed partial class LgcStudioDocument : IDisposable
{
    public enum Blend { 正常, 正片叠底, 滤色, 叠加, 柔光, 颜色减淡 }
    public sealed class Layer
    {
        public string Name;
        public string SourcePath;
        // 撤销快照浅拷贝时沿用；新建或复制层另起标识，不持有像素、不写入文件。
        public object ExportKey = new object();
        public bool Locked, Hidden;
        public int Opacity = 100;
        public Blend Mode;
        public Color32[] Pixels, RampPixels;
        public Stamp Art;
        public Symmetry Pair;
        public bool Linked => Pair != null || Art?.Mirror == true || Gradient?.Mirror == true;
        public bool HasEffects => Pair != null || Art != null || Gradient != null;
        public Ramp Gradient;
        public Color32[] Visible => RampPixels ?? Pixels;
        public Layer Copy() => (Layer)MemberwiseClone();
    }

    private sealed class State
    {
        public List<Layer> Layers = new List<Layer>();
        public int Index;
        // 多选只在编辑会话及撤销记录中传递，不改变工程格式。0 表示只有当前层。
        public ulong Selection;
        public int Anchor = -1;
        public int Serial = 1;
        public BaseSource Base = new BaseSource();
        public State Copy()
        {
            var next = new State { Index = Index, Serial = Serial, Base = Base, Selection = Selection, Anchor = Anchor };
            foreach (var item in Layers) next.Layers.Add(item.Copy());
            return next;
        }
    }

    private State state = new State();
    private State saved;
    private readonly List<State> undo = new List<State>();
    private readonly List<State> redo = new List<State>();
    private bool editing;
    private int opacityIndex = -1;
    private double opacityTime;
    private const long Budget = 256L * 1024 * 1024;
    private const long LayerBudget = 512L * 1024 * 1024;
    public IReadOnlyList<Layer> Layers => state.Layers;
    public int Index => state.Index;
    public Layer Current => Layers[Index];
    private bool referencesChanged;
    public bool Dirty => saved != state || referencesChanged;
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public readonly int Width, Height;
    public readonly Texture2D Preview;
    public string Name { get; private set; }
    public string Path { get; private set; }
    public event Action<bool> Changed;
    public event Action BeforeLayerChange;
    public event Action SelectionChanged;

    public LgcStudioDocument(int w, int h, string name, Color32[] pixels)
    {
        ValidateSize(w, h);
        Width = w;
        Height = h;
        Name = name;
        state.Layers.Add(new Layer { Name = "绘制层 1" });
        state.Layers.Add(new Layer { Name = "主色底图", Locked = true, Pixels = pixels });
        saved = state;
        Preview = CreateTexture(w, h);
        Refresh();
    }

    // 8192² 的两层 RGBA32 共占 512 MiB。
    public static int MaxEdge => Mathf.Min(8192, SystemInfo.maxTextureSize);
    public static Vector2Int FitOriginal(int width, int height)
    {
        float scale = Mathf.Min(1, MaxEdge / (float)Mathf.Max(width, height));
        return new Vector2Int(Mathf.Max(1, Mathf.RoundToInt(width * scale)), Mathf.Max(1, Mathf.RoundToInt(height * scale)));
    }

    private static void ValidateSize(int w, int h)
    {
        if (w < 1 || h < 1 || w > MaxEdge || h > MaxEdge)
            throw new ArgumentException(LgcStudioLocale.T("尺寸超出范围") + " 1–" + MaxEdge + " px");
    }

    public static Texture2D CreateTexture(int w, int h) => new Texture2D(w, h, TextureFormat.RGBA32, false, false)
    {
        hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, name = "LGC Studio Canvas"
    };

    public void Dispose()
    {
        if (Preview) UnityEngine.Object.DestroyImmediate(Preview);
        undo.Clear();
        redo.Clear();
        compositeBuffer = null;
        Changed = null;
        BeforeLayerChange = SelectionChanged = null;
    }

    public bool Multi => state.Selection != 0;
    public bool Selected(int index) => index == Index || (state.Selection & (1UL << index)) != 0;
    private bool Selectable(int index) => !Layers[index].Locked && !Layers[index].Hidden;
    public void Select(int index) => SelectRange(index, false, false);

    public void SelectRange(int index, bool toggle, bool range)
    {
        if (editing || (uint)index >= Layers.Count) return;
        if (!range && !toggle && !Multi && index == Index) { state.Anchor = index; return; }
        if ((range || toggle) && !Selectable(index)) return;
        int anchor = state.Anchor < 0 || !Selectable(state.Anchor) ? Index : state.Anchor;
        ulong bits = 0;
        if (toggle && Selectable(Index)) bits = Multi ? state.Selection : 1UL << Index;
        if (range)
        {
            for (int i = Math.Min(anchor, index); i <= Math.Max(anchor, index); i++)
                if (Selectable(i)) bits |= 1UL << i;
        }
        else
        {
            if (toggle && Selected(index))
            {
                if (!Multi) return;
                bits &= ~(1UL << index);
                index = Index;
                if ((bits & (1UL << index)) == 0)
                    for (index = 0; (bits & (1UL << index)) == 0; ++index) { }
            }
            else bits |= 1UL << index;
            anchor = index;
        }
        BeforeLayerChange?.Invoke();
        adjusting = null;
        state.Selection = bits == (1UL << index) ? 0 : bits;
        state.Index = index;
        state.Anchor = anchor;
        opacityIndex = -1;
        SelectionChanged?.Invoke();
    }

    private void ResetRange()
    {
        state.Selection = 0;
        state.Anchor = state.Index;
    }

    private void Record(bool applyTransform = true)
    {
        if (applyTransform) BeforeLayerChange?.Invoke();
        adjusting = null;
        undo.Add(state);
        var old = state;
        state = state.Copy();
        foreach (var layer in old.Layers) layer.RampPixels = null;
        redo.Clear();
        opacityIndex = -1;
    }

    private void Trim()
    {
        // 多层变换可能单步超过历史预算，仍保证最后一步可以撤销。
        // 每个像素数组只计一次，包括裁剪后的盖印原图与渐变覆盖范围。
        var seen = new HashSet<Array>();
        long bytes = 0;
        void Count(Layer layer)
        {
            if (layer.Pixels != null && seen.Add(layer.Pixels)) bytes += layer.Pixels.LongLength * 4;
            if (layer.Art != null && layer.Art.Image != null && seen.Add(layer.Art.Image)) bytes += layer.Art.Image.LongLength * 4;
            var tags = layer.Pair?.Tags;
            if (tags != null && seen.Add(tags)) bytes += tags.LongLength;
            var cover = layer.Gradient?.Coverage;
            if (cover != null && seen.Add(cover)) bytes += cover.LongLength;
        }
        foreach (var layer in Layers) Count(layer);
        bytes = 0;
        for (int i = undo.Count - 1; i >= 0; --i)
        {
            foreach (var layer in undo[i].Layers) Count(layer);
            if (i == undo.Count - 1 || undo.Count - i <= 50 && bytes <= Budget) continue;
            undo.RemoveRange(0, i + 1);
            break;
        }
    }

    public void History(bool forward)
    {
        BeforeLayerChange?.Invoke();
        var from = forward ? redo : undo;
        if (from.Count == 0 || editing) return;
        adjusting = null;
        foreach (var layer in Layers) layer.RampPixels = null;
        (forward ? undo : redo).Add(state);
        state = from[from.Count - 1];
        from.RemoveAt(from.Count - 1);
        opacityIndex = -1;
        Refresh();
        Changed?.Invoke(true);
    }

    // 底图及其打包原图一起撤销，绑定的 UV 和其他图层保持不变。
    public void ReplaceBase(Color32[] pixels)
    {
        if (editing || pixels == null || pixels.Length != Width * Height) throw new InvalidOperationException();
        Record();
        state.Layers[Layers.Count - 1] = new Layer { Name = "主色底图", Locked = true, Pixels = pixels };
        state.Base = new BaseSource();
        Finish(true);
    }

    public void Add() => AddArt(null, null, null, null);

    public void AddArt(Color32[] pixels, Stamp art, string sourceName, string sourcePath)
    {
        if (!CanAdd || editing || (pixels != null && pixels.Length != Width * Height)) return;
        Record();
        string name = sourceName;
        if (string.IsNullOrWhiteSpace(name))
        {
            do name = "绘制层 " + ++state.Serial;
            while (state.Layers.Exists(layer => layer.Name == name));
        }
        else
        {
            int number = 1;
            while (state.Layers.Exists(layer => layer.Name == name))
                name = sourceName + " (" + ++number + ")";
        }
        state.Layers.Insert(0, new Layer { Name = name, Pixels = pixels, Art = art, SourcePath = sourcePath });
        state.Index = 0;
        ResetRange();
        Finish(true);
    }

    public void Rename(int index, string text)
    {
        if (editing || (uint)index >= Layers.Count || Layers[index].Locked || string.IsNullOrWhiteSpace(text)) return;
        string name = text.Trim().Replace('\n', ' ').Replace('\r', ' ');
        if (name == Layers[index].Name || System.Text.Encoding.UTF8.GetByteCount(name) > 4096) return;
        Record(false);
        Layers[index].Name = name;
        Trim();
        Changed?.Invoke(false);
    }

    public void Delete()
    {
        if (!Editable || editing) return;
        Record();
        state.Layers.RemoveAt(Index);
        state.Index = Mathf.Min(Index, Mathf.Max(0, Layers.Count - 2));
        ResetRange();
        Finish(true);
    }

    public void Move(int before)
    {
        if (editing || Current.Locked || before < 0 || before >= Layers.Count) return;
        if (before > Index) before--;
        if (before == Index) return;
        Record();
        var item = Current;
        state.Layers.RemoveAt(Index);
        state.Layers.Insert(before, item);
        state.Index = before;
        ResetRange();
        Finish(true);
    }

    public void Visibility(int index)
    {
        if (editing) return;
        Record();
        Layers[index].Hidden = !Layers[index].Hidden;
        if (Selected(index)) ResetRange();
        Finish(true);
    }

    public void SetBlend(Blend mode)
    {
        if (editing || Current.Locked || Current.Mode == mode) return;
        Record();
        Current.Mode = mode;
        Finish(true);
    }

    public void SetOpacity(int value, Color32[] draft, Layer[] batch)
    {
        value = Mathf.Clamp(value, 0, 100);
        if (editing || Current.Locked || Current.Opacity == value) return;
        // 调不透明度只改图层属性。变换草稿继续参与预览，不提前写回像素。
        double now = UnityEditor.EditorApplication.timeSinceStartup;
        if (opacityIndex != Index || now - opacityTime > 0.45 || !Dirty) Record(false);
        opacityIndex = Index;
        opacityTime = now;
        Current.Opacity = value;
        Trim();
        ShowDraft(draft, Full, batch);
        Changed?.Invoke(false);
    }

    private void Finish(bool layout)
    {
        Trim();
        Refresh();
        Changed?.Invoke(layout);
    }

    public bool Editable => !Current.Locked && !Current.Hidden;
    public bool CanAdd => Layers.Count < 64 && (long)(Layers.Count + 1) * Width * Height * 4 <= LayerBudget;
    public void BeginPixels(Symmetry symmetry = null)
    {
        if (editing || !Editable) return;
        Record();
        Current.Pair = symmetry ?? Current.Pair?.Copy();
        Current.Art = null;
        Current.Pixels = Current.Pixels == null ? new Color32[Width * Height] : (Color32[])Current.Pixels.Clone();
        editing = true;
        Trim();
    }

    public void EndPixels()
    {
        if (!editing) return;
        editing = false;
        DiscardEmptyPair(Current);
        Changed?.Invoke(false);
    }

    // 变换草稿只参与画布合成。确认时接管草稿数组，历史仍引用未改动的原图。
    public void ShowDraft(Color32[] draft, RectInt region, Layer[] batch = null)
    {
        if (region.width < 1 || region.height < 1) return;
        Composite(Preview, region, 0, 0, draft, batch);
        Preview.Apply(false, false);
    }

    // 浮图单独绘制，回编时只在预览纹理中略过原层。无需创建整张透明草稿或更改图层状态。
    public void PreviewWithoutCurrent()
    {
        CompositeLarge(Preview, Full, 0, 0, null, null, omitCurrent: true);
        Preview.Apply(false, false);
    }

    public bool CanStoreArt(Stamp stamp, bool create)
    {
        long bytes = stamp.Image.LongLength * 4;
        for (int i = 0; i < Layers.Count; ++i)
            if (create || i != Index) bytes += (Layers[i].Art?.Image?.LongLength ?? 0) * 4;
        return bytes <= LayerBudget;
    }

    public void CommitBatch(Layer[] batch)
    {
        Record(false);
        for (int i = 0; i < batch.Length; i++)
        {
            var result = batch[i];
            if (result == null) continue;
            var layer = Layers[i];
            layer.Pixels = result.Pixels;
            layer.Pair = result.Pair;
            layer.Art = result.Art;
            DiscardEmptyPair(layer);
        }
        // 预览已经包含每层最终像素。一次刷新图层列表以更新全部缩略图。
        Trim();
        Changed?.Invoke(true);
    }

    public void CommitDraft(Color32[] pixels, Stamp art, Symmetry pair = null)
    {
        if (!Editable || editing || pixels == null || pixels == Current.Pixels) return;
        Record();
        Current.Pixels = pixels;
        Current.Art = art;
        Current.Pair = pair;
        DiscardEmptyPair(Current);
        Current.RampPixels = null;
        if (Current.Gradient != null) Refresh();
        Trim();
        Changed?.Invoke(false);
    }

    private static float Channel(float d, float s, Blend mode)
    {
        switch (mode)
        {
            case Blend.正片叠底: return d * s;
            case Blend.滤色: return d + s - d * s;
            case Blend.叠加: return d < .5f ? 2 * d * s : 1 - 2 * (1 - d) * (1 - s);
            case Blend.柔光:
                float g = d <= .25f ? ((16 * d - 12) * d + 4) * d : Mathf.Sqrt(d);
                return s <= .5f ? d - (1 - 2 * s) * d * (1 - d) : d + (2 * s - 1) * (g - d);
            case Blend.颜色减淡: return d == 0 ? 0 : s >= 1 ? 1 : Mathf.Min(1, d / (1 - s));
            default: return s;
        }
    }

    public static Color32 Over(Color32 dst, Color32 src, float opacity, Blend mode = Blend.正常)
    {
        if (src.a == 0 || opacity <= 0) return dst;
        if (mode == Blend.正常 && src.a == 255 && opacity >= 1) return src;
        float sa = src.a * opacity / 255f, da = dst.a / 255f;
        float a = sa + da * (1 - sa);
        byte Mix(byte back, byte front)
        {
            float f = mode == Blend.正常 ? front :
                front * (1 - da) + da * 255 * Channel(back / 255f, front / 255f, mode);
            return (byte)Mathf.Clamp(Mathf.RoundToInt((sa * f + da * (1 - sa) * back) / a), 0, 255);
        }
        return new Color32(Mix(dst.r, src.r), Mix(dst.g, src.g), Mix(dst.b, src.b), (byte)Mathf.RoundToInt(a * 255));
    }

    public void Refresh() => Refresh(new RectInt(0, 0, Width, Height));
    public void Refresh(RectInt rect)
    {
        Composite(Preview, rect, 0, 0);
        Preview.Apply(false, false);
    }

    private Color32[] compositeBuffer;

    // 大区域按横条并行合成，Unity 纹理只在主线程批量写入。
    private void CompositeLarge(Texture2D output, RectInt rect, int scope, int background, Color32[] draft, Layer[] batch, bool omitCurrent = false)
    {
        int stride = rect.width;
        int lines = Math.Min(rect.height, 1048576 / stride);
        int required = stride * lines;
        if (compositeBuffer == null || compositeBuffer.Length < required) compositeBuffer = new Color32[Mathf.NextPowerOfTwo(required)];
        var buffer = compositeBuffer;
        int capacity = Layers.Count;
        var srcs = new Color32[capacity][];
        var opacities = new float[capacity];
        var modes = new Blend[capacity];
        int count = 0;
        int first = scope == 1 ? Index : Layers.Count - (scope == 2 ? 2 : 1);
        int last = scope == 1 ? Index : 0;
        for (int k = first; k >= last; --k)
        {
            var item = Layers[k];
            if ((omitCurrent && k == Index) || (item.Hidden && scope != 1) || item.Opacity == 0) continue;
            EnsureRamp(item, rect);
            var source = k == Index && draft != null ? draft : batch?[k]?.Pixels ?? item.Visible;
            if (source == null) continue;
            srcs[count] = source;
            opacities[count] = item.Opacity * .01f;
            modes[count++] = item.Mode;
        }
        var back = background == 1 ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 255);
        var target = output.GetPixelData<Color32>(0);
        for (int y0 = rect.yMin; y0 < rect.yMax; y0 += lines)
        {
            int start = y0, end = Math.Min(y0 + lines, rect.yMax);
            Rows(new RectInt(rect.x, start, stride, end - start), y =>
            {
                int row = (y - start) * stride, src = y * Width + rect.x;
                if (count == 0) Array.Clear(buffer, row, stride);
                else if (opacities[0] == 1) Array.Copy(srcs[0], src, buffer, row, stride);
                else for (int x = 0; x < stride; ++x) buffer[row + x] = Over(default, srcs[0][src + x], opacities[0]);
                for (int k = 1; k < count; k++)
                {
                    var data = srcs[k];
                    float opacity = opacities[k];
                    var mode = modes[k];
                    if (mode == Blend.正常 && opacity == 1)
                    {
                        for (int x = 0; x < stride; ++x)
                        {
                            var pixel = data[src + x];
                            if (pixel.a == 0) continue;
                            buffer[row + x] = pixel.a == 255 || buffer[row + x].a == 0 ? pixel : Over(buffer[row + x], pixel, 1);
                        }
                    }
                    else for (int x = 0; x < stride; ++x)
                        if (data[src + x].a != 0) buffer[row + x] = Over(buffer[row + x], data[src + x], opacity, mode);
                }
                if (background != 0)
                    for (int x = row; x < row + stride; ++x)
                        if (buffer[x].a != 255) buffer[x] = Over(back, buffer[x], 1);
            });
            if (stride == Width) Unity.Collections.NativeArray<Color32>.Copy(buffer, 0, target, start * Width, (end - start) * Width);
            else for (int y = start; y < end; y++)
                Unity.Collections.NativeArray<Color32>.Copy(buffer, (y - start) * stride, target, y * Width + rect.x, stride);
        }
    }

    // 先合成图层，再填充透明部分，背景色不参与图层混合运算。
    private void Composite(Texture2D output, RectInt rect, int scope, int background, Color32[] draft = null, Layer[] batch = null)
    {
        if (rect.width * rect.height >= 131072)
        {
            CompositeLarge(output, rect, scope, background, draft, batch);
            return;
        }
        var data = output.GetPixelData<Color32>(0);
        var back = background == 1 ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 255);
        int first = scope == 1 ? Index : Layers.Count - (scope == 2 ? 2 : 1);
        int last = scope == 1 ? Index : 0;
        int right = rect.xMax, top = rect.yMax;
        bool empty = true;
        for (int k = first; k >= last; k--)
        {
            var item = Layers[k];
            EnsureRamp(item, rect);
            var src = k == Index && draft != null ? draft : batch?[k]?.Pixels ?? item.Visible;
            if ((item.Hidden && scope != 1) || src == null || item.Opacity == 0) continue;
            float opacity = item.Opacity * .01f;
            for (int y = rect.y; y < top; ++y)
            {
                int end = y * Width + right;
                for (int p = y * Width + rect.x; p < end; ++p)
                {
                    if (empty) data[p] = item.Opacity == 100 ? src[p] : Over(default, src[p], opacity);
                    else if (src[p].a != 0) data[p] = Over(data[p], src[p], opacity, item.Mode);
                }
            }
            empty = false;
        }
        if (!empty && background == 0) return;
        for (int y = rect.y; y < top; y++)
            for (int p = y * Width + rect.x; p < y * Width + right; ++p)
                data[p] = empty ? (background == 0 ? default : back) : Over(back, data[p], 1);
    }
}
#endif
