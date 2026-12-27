#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// 只读取共享网格和材质，临时场景预览通过当前槽位的属性块实现。
internal sealed class LgcStudioTarget
{
    public readonly Renderer Renderer;
    public readonly Mesh Mesh;
    public readonly int Slot;
    public readonly Material Material;
    public readonly string Property;
    public readonly Texture Source;
    // 线框、选区和掩码使用同一份只读 UV 快照。刷新材质或重新绑定时一并替换。
    public readonly Vector2[] UV;
    private readonly int[] single, shared, different;
    private readonly List<int> sharedSlots = new List<int>();
    public bool CurrentOnly { get; private set; } = true;
    public bool Shared => sharedSlots.Count > 1;
    public bool Multiple => Shared || different.Length != 0;
    public bool TextureConflict { get; private set; }
    public int[] Active => CurrentOnly ? single : shared;
    // 在失联重绑后校验拓扑与 UV，而不是依赖重载后可能变化的实例 ID。
    public int LayoutKey()
    {
        unchecked
        {
            int hash = 17;
            foreach (int i in Active) hash = 31 * hash + i;
            foreach (var p in UV)
            {
                hash = 31 * hash + p.x.GetHashCode();
                hash = 31 * hash + p.y.GetHashCode();
            }
            return hash;
        }
    }
    public int[] Other => CurrentOnly ? null : different;
    public string Label => Renderer.name + "  /  " + Slot + " · " + Material.name;
    private sealed class PreviewSlot
    {
        public readonly int Index;
        public readonly MaterialPropertyBlock Original = new MaterialPropertyBlock();
        public readonly MaterialPropertyBlock Proxy = new MaterialPropertyBlock();
        public bool OnProxy;

        public PreviewSlot(int index) => Index = index;
    }

    private readonly List<PreviewSlot> previewSlots = new List<PreviewSlot>();
    private readonly List<Material> materials = new List<Material>();
    private readonly MaterialPropertyBlock block = new MaterialPropertyBlock();
    private Renderer proxy;
    private Camera proxyCamera;
    private Texture preview;

    public static Mesh MeshOf(Renderer renderer) => renderer is SkinnedMeshRenderer skinned
        ? skinned.sharedMesh : renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>()?.sharedMesh : null;

    public static List<(Renderer renderer, int slot, string label)> Slots(GameObject root)
    {
        var result = new List<(Renderer, int, string)>();
        if (root == null) return result;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            var mesh = MeshOf(renderer);
            if (!mesh || !mesh.HasVertexAttribute(VertexAttribute.TexCoord0)) continue;
            var materials = renderer.sharedMaterials;
            for (int i = 0; i < materials.Length && i < mesh.subMeshCount; ++i)
                if (materials[i] && mesh.GetTopology(i) == MeshTopology.Triangles && mesh.GetIndexCount(i) >= 3)
                    result.Add((renderer, i, renderer.name + "  /  " + i + " · " + materials[i].name));
        }
        return result;
    }

    public LgcStudioTarget(Renderer renderer, int slot)
    {
        Renderer = renderer;
        Mesh = MeshOf(renderer);
        Slot = slot;
        var materials = renderer.sharedMaterials;
        if (!Mesh || slot < 0 || slot >= Mesh.subMeshCount || slot >= materials.Length || !materials[slot] ||
            Mesh.GetTopology(slot) != MeshTopology.Triangles || !Mesh.HasVertexAttribute(VertexAttribute.TexCoord0))
            throw new InvalidOperationException(LgcStudioLocale.T("请重新拖入模型"));
        Material = materials[slot];
        Property = FindMainTexturePropertyName(Material);
        Source = Property == null ? null : Material.GetTexture(Property);
        UV = Mesh.uv;
        if (UV == null || UV.Length != Mesh.vertexCount || UV.Length == 0)
            throw new InvalidOperationException(LgcStudioLocale.T("请选择带有 UV0 和材质的三角网格"));
        single = ReadTriangles(slot);
        if (single.Length == 0)
            throw new InvalidOperationException(LgcStudioLocale.T("该材质槽没有有效的 UV 三角面，请检查模型"));
        sharedSlots.Add(slot);
        List<int> same = null;
        var rest = new List<int>();
        for (int i = 0; i < Mesh.subMeshCount; i++)
        {
            if (i == slot || Mesh.GetTopology(i) != MeshTopology.Triangles) continue;
            var triangles = ReadTriangles(i);
            if (triangles.Length == 0) continue;
            var other = i < materials.Length ? materials[i] : null;
            if (other == Material)
            {
                sharedSlots.Add(i);
                if (same == null) same = new List<int>(single);
                same.AddRange(triangles);
            }
            else
            {
                rest.AddRange(triangles);
                string prop = FindMainTexturePropertyName(other);
                if (Source && prop != null && other.GetTexture(prop) == Source) TextureConflict = true;
            }
        }
        shared = same?.ToArray() ?? single;
        different = rest.ToArray();
    }

    // GetTriangles 返回独立数组。跳过坏面，避免越界索引或非有限坐标进入绘制和光栅化。
    private int[] ReadTriangles(int slot)
    {
        var indices = Mesh.GetTriangles(slot);
        bool Usable(int index)
        {
            if ((uint)index >= (uint)UV.Length) return false;
            var point = UV[index];
            return float.IsFinite(point.x) && float.IsFinite(point.y);
        }
        int count = 0;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            int a = indices[i], b = indices[i + 1], c = indices[i + 2];
            if (!Usable(a) || !Usable(b) || !Usable(c)) continue;
            if (i != count)
            {
                indices[count] = a;
                indices[count + 1] = b;
                indices[count + 2] = c;
            }
            count += 3;
        }
        if (count != indices.Length) Array.Resize(ref indices, count);
        return indices;
    }

    public LgcStudioDocument Create(int edge)
    {
        int w = Source ? Source.width : 1024, h = Source ? Source.height : 1024;
        int longest = Math.Max(w, h);
        float scale = (edge > 0 ? edge : Math.Min(LgcStudioDocument.MaxEdge, longest)) / (float)longest;
        w = Mathf.Max(1, Mathf.RoundToInt(w * scale));
        h = Mathf.Max(1, Mathf.RoundToInt(h * scale));
        return new LgcStudioDocument(w, h, Source ? Source.name : Material.name, LgcStudioDocument.ReadSource(Source, w, h));
    }

    public bool Valid
    {
        get
        {
            if (!Renderer || !Material || !Mesh || MeshOf(Renderer) != Mesh || Mesh.vertexCount != UV.Length ||
                !Mesh.HasVertexAttribute(VertexAttribute.TexCoord0)) return false;
            var slots = Renderer.sharedMaterials;
            return Slot < slots.Length && Slot < Mesh.subMeshCount && slots[Slot] == Material;
        }
    }

    public void SetCurrentOnly(bool value)
    {
        if (CurrentOnly == value) return;
        var texture = preview;
        Restore();
        CurrentOnly = value;
        if (texture) Preview(texture);
    }

    public void Preview(Texture texture)
    {
        Restore();
        if (!texture || !Renderer || Property == null || EditorUtility.IsPersistent(Renderer) ||
            EditorApplication.isPlayingOrWillChangePlaymode) return;
        Renderer.GetSharedMaterials(materials);
        preview = texture;
        foreach (int slot in sharedSlots)
        {
            if (CurrentOnly && slot != Slot || slot >= materials.Count || materials[slot] != Material) continue;
            var entry = new PreviewSlot(slot);
            previewSlots.Add(entry);
            ApplyBlock(Renderer, slot, entry.Original);
        }
        if (previewSlots.Count > 0 && NdmfPreview.Available)
        {
            Camera.onPreRender += BeforeRender;
            Camera.onPostRender += AfterRender;
        }
        SceneView.RepaintAll();
    }

    private void ApplyBlock(Renderer renderer, int slot, MaterialPropertyBlock saved)
    {
        renderer.GetPropertyBlock(saved, slot);
        if (saved.isEmpty) renderer.GetPropertyBlock(block);
        else renderer.GetPropertyBlock(block, slot);
        block.SetTexture(Property, preview);
        renderer.SetPropertyBlock(block, slot);
    }

    private void RestoreBlock(Renderer renderer, int slot, MaterialPropertyBlock saved)
    {
        if (slot >= materials.Count) return;
        renderer.GetPropertyBlock(block, slot);
        if (block.GetTexture(Property) == preview)
            renderer.SetPropertyBlock(saved.isEmpty ? null : saved, slot);
    }

    // NDMF 在剔除前隐藏原件，代理只复制序列化字段，不含属性块。只在本次场景渲染期间覆盖代理。
    private void BeforeRender(Camera camera)
    {
        if (camera.cameraType != CameraType.SceneView) return;
        RestoreProxy();
        if (!Renderer || !Renderer.forceRenderingOff || !preview || !Material) return;
        var replacement = NdmfPreview.Find(camera, Renderer);
        if (!replacement || replacement == Renderer || replacement.forceRenderingOff) return;
        proxy = replacement;
        proxyCamera = camera;
        proxy.GetSharedMaterials(materials);
        foreach (var entry in previewSlots)
        {
            int slot = entry.Index;
            entry.OnProxy = slot < materials.Count && materials[slot] == Material;
            if (entry.OnProxy) ApplyBlock(proxy, slot, entry.Proxy);
        }
    }

    private void AfterRender(Camera camera)
    {
        if (camera == proxyCamera) RestoreProxy();
    }

    private void RestoreProxy()
    {
        if (proxy)
        {
            proxy.GetSharedMaterials(materials);
            foreach (var entry in previewSlots)
                if (entry.OnProxy) RestoreBlock(proxy, entry.Index, entry.Proxy);
        }
        proxy = null;
        proxyCamera = null;
    }

    public void Restore()
    {
        if (previewSlots.Count == 0) return;
        Camera.onPreRender -= BeforeRender;
        Camera.onPostRender -= AfterRender;
        RestoreProxy();
        if (Renderer)
        {
            Renderer.GetSharedMaterials(materials);
            foreach (var entry in previewSlots) RestoreBlock(Renderer, entry.Index, entry.Original);
        }
        previewSlots.Clear();
        materials.Clear();
        block.Clear();
        preview = null;
        SceneView.RepaintAll();
    }

    // 可选兼容，不引用 NDMF 程序集。只缓存访问入口，代理可能随预览管线重建而更换。
    private static class NdmfPreview
    {
        private static readonly Type Session = Type.GetType("nadena.dev.ndmf.preview.PreviewSession, nadena.dev.ndmf");
        private const BindingFlags Access = BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly MethodInfo ForCamera = Session?.GetMethod("ForCamera", Access | BindingFlags.Static,
            null, new[] { typeof(Camera) }, null);
        private static readonly PropertyInfo Mapping = Session?.GetProperty("OriginalToProxyRenderer", Access | BindingFlags.Instance);
        private static readonly Func<Camera, object> Resolve = ForCamera == null ? null :
            Delegate.CreateDelegate(typeof(Func<Camera, object>), ForCamera, false) as Func<Camera, object>;
        public static bool Available => Resolve != null && Mapping?.CanRead == true;

        public static Renderer Find(Camera camera, Renderer original)
        {
            var session = Resolve(camera);
            if (session != null && Mapping.GetValue(session) is IReadOnlyDictionary<Renderer, Renderer> map &&
                map.TryGetValue(original, out var replacement)) return replacement;
            return null;
        }
    }

    private static readonly string[] MainTextureNames =
    {
        "_MainTex", "_BaseMap", "_BaseColorMap", "_BaseColorTexture", "_BaseTex",
        "_AlbedoMap", "_AlbedoTex", "_Albedo", "_DiffuseMap", "_DiffuseTex", "_Diffuse",
        "_MainTexture", "MainTex", "_BaseColorTex", "_ColorMap"
    };

    internal static string FindMainTexturePropertyName(Material mat)
    {
        if (mat == null || mat.shader == null) return null;
        // A declared main slot remains the main slot even when empty. Never borrow a
        // reflection, normal or mask texture just because it happens to be assigned.
        Shader shader = mat.shader;
        string fallback = null;
        int bestRank = int.MaxValue;
        for (int i = 0; i < shader.GetPropertyCount(); i++)
        {
            if (shader.GetPropertyType(i) != ShaderPropertyType.Texture ||
                shader.GetPropertyTextureDimension(i) != TextureDimension.Tex2D) continue;
            ShaderPropertyFlags flags = shader.GetPropertyFlags(i);
            string name = shader.GetPropertyName(i);
            if ((flags & ShaderPropertyFlags.MainTexture) != 0) return name;
            if ((flags & ShaderPropertyFlags.Normal) != 0) continue;
            int offset = (flags & ShaderPropertyFlags.HideInInspector) != 0 ? MainTextureNames.Length : 0;
            for (int j = 0; j < MainTextureNames.Length && offset + j < bestRank; j++)
            {
                if (!string.Equals(name, MainTextureNames[j], StringComparison.OrdinalIgnoreCase)) continue;
                bestRank = offset + j;
                fallback = name;
                break;
            }
        }
        return fallback;
    }
}
#endif
