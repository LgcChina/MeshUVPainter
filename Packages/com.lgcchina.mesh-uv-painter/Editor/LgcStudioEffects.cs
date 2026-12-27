#if UNITY_EDITOR
using System;
using System.Threading.Tasks;
using UnityEngine;

internal sealed partial class LgcStudioDocument
{
    // 图层历史共享不可变参数和裁剪后的原图。预览缓存不写入工程或历史。
    public sealed class Stamp
    {
        public int Width, Height;
        public Color32[] Image;
        public int Tint, Alpha = 100;
        public Color32 Ink = Color.white;
        public string Text, FontName;
        public int FontSize;
        public bool IsText => !string.IsNullOrEmpty(Text);
        public Vector2 Center, Size, Axis, Normal;
        public float Angle;
        public bool FlipX, FlipY, Mirror, ReflectImage;
        public ProjectionPose Projection;
        public Stamp Copy()
        {
            var copy = (Stamp)MemberwiseClone();
            copy.Projection = Projection?.Copy();
            return copy;
        }
        public Vector2 ReflectPoint(Vector2 point) => point - 2 * Vector2.Dot(point - Axis, Normal) * Normal;
    }

    // 投影锚点、长度均相对当前材质范围的包围盒对角线，不依赖窗口、贴图尺寸或场景位置。
    public sealed class ProjectionPose
    {
        public Vector3 Anchor, Eye;
        public Quaternion Rotation;
        public float Span;
        // 正交相机的半高，0 表示原有透视投影。与图案的模型空间跨度分别保存。
        public float OrthoSize;
        // 曲面起点保存原网格顶点编号，不保存临时可见面列表中的偏移。
        public bool Curved, Bilateral;
        public int WrapAngle = 180, Conform = 100, WidthPercent = 100;
        public bool Extended => Bilateral || Curved && (WrapAngle != 180 || Conform != 100 || WidthPercent != 100);
        public int SeedA = -1, SeedB = -1, SeedC = -1;
        public int Slot, VertexCount, Layout;
        public bool CurrentOnly;
        public ProjectionPose Copy() => (ProjectionPose)MemberwiseClone();
    }

    public sealed class Ramp
    {
        public Vector2 Start, End, Axis, Normal;
        public Gradient Colors;
        public int Opacity;
        public bool Erase, Mirror;
        // 每像素 2 bit，分别允许主方向和镜像方向。null 表示整个画布可编辑。
        public byte[] Coverage;
        public int Access(int i) => Coverage == null ? 3 : (Coverage[i >> 2] >> ((i & 3) * 2)) & 3;
        public void Restrict(int i, int value)
        {
            int shift = (i & 3) * 2;
            Coverage[i >> 2] = (byte)((Coverage[i >> 2] & ~(3 << shift)) | value << shift);
        }
        public Ramp Copy() => (Ramp)MemberwiseClone();
        public Vector2 ReflectPoint(Vector2 point) => point - 2 * Vector2.Dot(point - Axis, Normal) * Normal;

        public void Render(Color32[] pixels, Color32[] output, int width, RectInt rect)
        {
            var table = new Color32[2049];
            for (int k = 0; k < table.Length; k++)
            {
                var color = Colors.Evaluate(k / 2048f);
                color.a *= Opacity * .01f;
                table[k] = color;
            }
            Vector2 delta = End - Start;
            Vector2 slope = delta / Mathf.Max(delta.sqrMagnitude, .00001f);
            Vector2 other = ReflectPoint(Start), reflectedSlope = slope - 2 * Vector2.Dot(slope, Normal) * Normal;
            bool erase = Erase;
            void Row(int y)
            {
                float sy = y + .5f - Start.y, oy = y + .5f - other.y;
                int i = y * width + rect.xMin;
                for (int x = rect.xMin; x < rect.xMax; ++x, ++i)
                {
                    var before = pixels == null ? default : pixels[i];
                    float sx = x + .5f - Start.x, ox = x + .5f - other.x;
                    bool reflected = Mirror && ox * ox + oy * oy < sx * sx + sy * sy;
                    if ((Access(i) & (reflected ? 2 : 1)) == 0) { output[i] = before; continue; }
                    float t = reflected ? ox * reflectedSlope.x + oy * reflectedSlope.y : sx * slope.x + sy * slope.y;
                    int key = t <= 0 ? 0 : t >= 1 ? 2048 : (int)(t * 2048 + .5f);
                    var c = table[key];
                    if (!erase) output[i] = Over(before, c, 1);
                    else
                    {
                        before.a = (byte)((before.a * (255 - c.a) + 127) / 255);
                        output[i] = before.a == 0 ? default : before;
                    }
                }
            }
            Rows(rect, Row);
        }
    }

    internal static void Rows(RectInt region, Action<int> row)
    {
        if (region.width * region.height >= 131072) Parallel.For(region.yMin, region.yMax, row);
        else for (int y = region.yMin; y < region.yMax; ++y) row(y);
    }

    private RectInt Full => new RectInt(0, 0, Width, Height);
    private State adjusting;
    // 调整同一条渐变不为每个鼠标位置复制历史。保存、切层或其他修改均结束合并。
    public void EditRamp(Ramp value)
    {
        if (!Editable || editing) return;
        var buffer = Current.RampPixels;
        if (state != adjusting || state == saved)
        {
            Record(false);
            Trim();
            adjusting = state;
        }
        Current.Gradient = value;
        Current.RampPixels = buffer ?? new Color32[Width * Height];
        value.Render(Current.Pixels, Current.RampPixels, Width, Full);
        Refresh();
        Changed?.Invoke(false);
    }

    public void EndRamp(bool apply)
    {
        if (!Editable || Current.Gradient == null) return;
        EnsureRamp(Current, Full);
        var previous = adjusting == state && undo.Count > 0 ? undo[undo.Count - 1] : null;
        bool fresh = previous != null && (uint)Index < (uint)previous.Layers.Count && previous.Layers[Index].Gradient == null;
        if (!apply && fresh)
        {
            state = previous;
            undo.RemoveAt(undo.Count - 1);
        }
        else
        {
            var pixels = Current.RampPixels;
            if (!fresh) Record(false);
            if (apply) { Current.Pixels = pixels; Current.Art = null; Current.Pair = null; }
            Current.Gradient = null;
            Current.RampPixels = null;
        }
        adjusting = null;
        Finish(false);
    }

    public bool DeletePixels(bool[] selected, bool[] allowed)
    {
        if (!Editable || editing || selected == null || Current.Art?.IsText == true) return false;
        var source = Current.Pixels;
        var effect = Current.Gradient;
        bool Hit(int i) => selected[i] && (allowed == null || allowed[i]);
        int start = 0;
        while (start < selected.Length && (!Hit(start) || ((source == null || source[start].a == 0) &&
            (effect == null || effect.Access(start) == 0)))) start++;
        if (start == selected.Length) return false;
        Record(false);
        Current.Pair = Current.Pair?.Copy();
        Current.Art = null;
        if (source != null) Current.Pixels = (Color32[])source.Clone();
        if (effect != null)
        {
            var next = effect.Copy();
            next.Coverage = effect.Coverage == null ? new byte[(selected.Length + 3) / 4] : (byte[])effect.Coverage.Clone();
            if (effect.Coverage == null) Array.Fill(next.Coverage, (byte)255);
            Current.Gradient = next;
            Current.RampPixels = null;
        }
        for (int i = start; i < selected.Length; ++i)
        {
            if (!Hit(i)) continue;
            if (source != null) Current.Pixels[i] = default;
            if (Current.Pair != null) Current.Pair.Tags[i] = 0;
            Current.Gradient?.Restrict(i, 0);
        }
        DiscardEmptyPair(Current);
        Finish(false);
        return true;
    }

    private void EnsureRamp(Layer layer, RectInt rect)
    {
        if (layer.Gradient == null) return;
        if (layer.RampPixels == null)
        {
            layer.RampPixels = new Color32[Width * Height];
            rect = Full;
        }
        else if (!editing || layer != Current) return;
        layer.Gradient.Render(layer.Pixels, layer.RampPixels, Width, rect);
    }
}
#endif
