#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using static LgcStudioLocale;

// 引用仅作重新绑定，工程中的底图和素材图层始终自带像素。场景对象只按稳定 ID 恢复。
internal sealed partial class LgcStudioDocument
{
    [Serializable]
    public sealed class ModelLink
    {
        public string rootId, rendererId, materialId, meshId, location, description, mainTexture;
        public int slot;
        private static string Id(UnityEngine.Object obj)
        {
            var id = GlobalObjectId.GetGlobalObjectIdSlow(obj);
            return id.identifierType == 0 ? "" : id.ToString();
        }

        private static UnityEngine.Object Resolve(string id) =>
            !string.IsNullOrEmpty(id) && GlobalObjectId.TryParse(id, out var value)
                ? GlobalObjectId.GlobalObjectIdentifierToObjectSlow(value) : null;

        public ModelLink(GameObject root, LgcStudioTarget target)
        {
            mainTexture = target.Source ? AssetDatabase.GetAssetPath(target.Source) : "";
            rootId = Id(root);
            rendererId = Id(target.Renderer);
            meshId = Id(target.Mesh);
            materialId = Id(target.Material);
            location = EditorUtility.IsPersistent(root) ? AssetDatabase.GetAssetPath(root) : root.scene.path;
            description = root.name + " / " + target.Label;
            slot = target.Slot;
        }

        public bool ResolveTarget(out GameObject model, out LgcStudioTarget binding)
        {
            model = null;
            binding = null;
            try
            {
                var root = Resolve(rootId) as GameObject;
                var renderer = Resolve(rendererId) as Renderer;
                if (!root || !renderer || !renderer.transform.IsChildOf(root.transform)) return false;
                if (!string.IsNullOrEmpty(meshId) && Id(LgcStudioTarget.MeshOf(renderer)) != meshId) return false;
                foreach (var choice in LgcStudioTarget.Slots(root))
                {
                    if (choice.renderer != renderer || choice.slot != slot) continue;
                    if (!string.IsNullOrEmpty(materialId) && Id(renderer.sharedMaterials[slot]) != materialId) return false;
                    binding = new LgcStudioTarget(renderer, slot);
                    model = root;
                    return true;
                }
            }
            catch (Exception) { /* 失效引用可手动重定向，仍允许打开分层像素。 */ }
            return false;
        }
    }

    public ModelLink Link { get; private set; }
    public void Remember(GameObject root, LgcStudioTarget binding, bool modified)
    {
        Link = new ModelLink(root, binding);
        if (modified) referencesChanged = true;
    }

    public IEnumerable<string> AssetPaths()
    {
        var seen = new HashSet<string>();
        foreach (var layer in Layers)
            if (!string.IsNullOrEmpty(layer.SourcePath) && seen.Add(layer.SourcePath)) yield return layer.SourcePath;
    }

    public void Redirect(string from, string to)
    {
        if (string.IsNullOrEmpty(from) || from == to || string.IsNullOrEmpty(to)) return;
        void Update(State snapshot)
        {
            foreach (var layer in snapshot.Layers)
                if (layer.SourcePath == from) layer.SourcePath = to;
        }
        Update(state);
        // 重定向只更改引用，不能把旧文件的打包字节标记成另一份来源。
        sources.Assets.Remove(from);
        foreach (var s in undo) Update(s);
        foreach (var s in redo) Update(s);
        referencesChanged = true;
        Changed?.Invoke(false);
    }

    public LgcStudioDocument Resized(int width, int height)
    {
        ValidateSize(width, height);
        if ((long)width * height * 4 * Layers.Count > LayerBudget)
            throw new InvalidOperationException(T("图层总大小超过 512 MiB，请减小尺寸"));
        var next = state.Copy();
        var scale = new Vector2((float)width / Width, (float)height / Height);
        foreach (var layer in next.Layers)
        {
            if (layer.Pixels != null) layer.Pixels = ScalePixels(layer.Pixels, Width, Height, width, height);
            if (layer.Art != null)
            {
                var stamp = layer.Art = layer.Art.Copy();
                stamp.Center = Vector2.Scale(stamp.Center, scale);
                stamp.Size = Vector2.Scale(stamp.Size, scale);
                stamp.Axis = Vector2.Scale(stamp.Axis, scale);
            }
            if (layer.Pair != null)
            {
                var prev = layer.Pair;
                var nextPair = layer.Pair = new Symmetry { Axis = Vector2.Scale(prev.Axis,scale),
                    Normal = prev.Normal, Manual = prev.Manual, Tags = new byte[width * height],
                    Translation = prev.Translation.HasValue ? (Vector2)Vector2Int.RoundToInt(Vector2.Scale(prev.Translation.Value, scale)) : (Vector2?)null };
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                        nextPair.Tags[y*width+x] = prev.Tags[(int)((y+.5f)*Height/height)*Width+(int)((x+.5f)*Width/width)];
            }
            layer.RampPixels = null;
            if (layer.Gradient == null) continue;
            var ramp = layer.Gradient = layer.Gradient.Copy();
            ramp.Start = Vector2.Scale(ramp.Start, scale);
            ramp.End = Vector2.Scale(ramp.End, scale);
            ramp.Axis = Vector2.Scale(ramp.Axis, scale);
            if (ramp.Coverage == null) continue;
            var old = ramp.Copy();
            ramp.Coverage = new byte[(width * height + 3) / 4];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                    ramp.Restrict(y * width + x, old.Access((int)((y + .5f) * Height / height) * Width +
                        (int)((x + .5f) * Width / width)));
        }
        var resized = new LgcStudioDocument(width, height, Name, next.Layers[next.Layers.Count - 1].Pixels)
        {
            state = next, Path = Path, Link = Link, sources = sources, fileBytes = fileBytes, fileTime = fileTime
        };
        resized.Refresh();
        return resized;
    }

    // 先按 Alpha 加权再插值，避免全透明像素的黑色渗入边缘。
    public static Color32 Sample(Color32[] pixels, int w, int h, float x, float y, bool[] allowed = null)
    {
        x = Mathf.Clamp(x, 0, w - 1);
        y = Mathf.Clamp(y, 0, h - 1);
        int x0 = (int)x, y0 = (int)y;
        int a = y0 * w + x0, b = x0 + 1 < w ? a + 1 : a, dy = y0 + 1 < h ? w : 0;
        float fx = x - x0, fy = y - y0;
        float alpha = 0, r = 0, g = 0, blue = 0;
        void AddSample(int index, float weight)
        {
            if (weight <= 0 || (allowed != null && !allowed[index])) return;
            Color32 c = pixels[index];
            weight *= c.a;
            alpha += weight; r += weight * c.r; g += weight * c.g; blue += weight * c.b;
        }
        AddSample(a, (1 - fx) * (1 - fy)); AddSample(b, fx * (1 - fy));
        AddSample(a + dy, (1 - fx) * fy); AddSample(b + dy, fx * fy);
        return alpha < .5f ? default : new Color32((byte)Mathf.RoundToInt(r / alpha), (byte)Mathf.RoundToInt(g / alpha),
            (byte)Mathf.RoundToInt(blue / alpha), (byte)Mathf.RoundToInt(alpha));
    }

    internal static Color32[] ScalePixels(Color32[] pixels, int w, int h, int width, int height)
    {
        var dst = new Color32[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                dst[y * width + x] = Sample(pixels, w, h, (x + .5f) * w / width - .5f, (y + .5f) * h / height - .5f);
        return dst;
    }
}
#endif
