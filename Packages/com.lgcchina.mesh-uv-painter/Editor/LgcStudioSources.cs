#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using static LgcStudioLocale;

internal sealed partial class LgcStudioDocument
{
    // 像素快照始终存在。打包另存原始文件字节，解包不自动写出文件。
    private sealed class BaseSource
    {
        public byte[] Main;
        public string MainName;
    }
    private sealed class Sources
    {
        public Dictionary<string, byte[]> Assets = new Dictionary<string, byte[]>();
    }
    private Sources sources = new Sources();
    public long PackedSize => state.Base.Main?.LongLength ?? 0;
    public long PackedAssetSize(string path) => sources.Assets.TryGetValue(path, out var data) ? data.LongLength : 0;
    public bool PackedBase => state.Base.Main != null;
    public string MainName => state.Base.MainName;
    public bool IsPacked(string path) => sources.Assets.ContainsKey(path);
    public bool PackedAssets
    {
        get
        {
            bool any = false;
            foreach (string path in AssetPaths()) { if (!IsPacked(path)) return false; any = true; }
            return any;
        }
    }
    private const long PackLimit = 512L*1024*1024;
    private void SourceChanged()
    {
        referencesChanged = true;
        Changed?.Invoke(false);
    }

    public void ToggleBase(Texture source)
    {
        if (PackedBase) { state.Base.Main = null; state.Base.MainName = null; }
        else
        {
            string file = Link?.mainTexture;
            byte[] bytes;
            if (source && !string.IsNullOrEmpty(file) && File.Exists(file) &&
                (file.EndsWith(".png",StringComparison.OrdinalIgnoreCase) || file.EndsWith(".jpg",StringComparison.OrdinalIgnoreCase)
                || file.EndsWith(".jpeg",StringComparison.OrdinalIgnoreCase)))
            {
                if (new FileInfo(file).Length > PackLimit) throw new IOException(T("原始素材过大"));
                bytes = File.ReadAllBytes(file);
                state.Base.MainName = System.IO.Path.GetFileName(file);
            }
            else
            {
                int w = source ? source.width : Width, h = source ? source.height : Height;
                ValidateSize(w,h);
                var image = CreateTexture(w,h);
                try
                {
                    image.SetPixels32(source ? ReadSource(source,w,h) : Layers[Layers.Count-1].Pixels);
                    image.Apply(false);
                    bytes = image.EncodeToPNG();
                    state.Base.MainName = "Main.png";
                }
                finally { UnityEngine.Object.DestroyImmediate(image); }
            }
            if (bytes == null || bytes.Length == 0 || bytes.Length > PackLimit) throw new IOException(T("素材无法读取"));
            state.Base.Main = bytes;
        }
        SourceChanged();
    }

    public void ToggleAssets()
    {
        var next = new Dictionary<string, byte[]>();
        if (!PackedAssets)
        {
            long bytes = 0;
            foreach (string path in AssetPaths())
            {
                if (sources.Assets.TryGetValue(path,out var existing))
                { bytes += existing.Length; next.Add(path,existing); }
                else
                {
                    if (!File.Exists(path)) throw new IOException(T("缺失") + " · " + System.IO.Path.GetFileName(path));
                    if ((bytes += new FileInfo(path).Length) > PackLimit) throw new IOException(T("原始素材过大"));
                    var data = File.ReadAllBytes(path);
                    if (data.Length == 0) throw new IOException(T("素材无法读取"));
                    next.Add(path,data);
                }
                if (bytes > PackLimit) throw new IOException(T("原始素材过大"));
            }
        }
        sources.Assets = next;
        SourceChanged();
    }

    public void ExtractFile(string id, string path)
    {
        var data = id == null ? state.Base.Main : sources.Assets[id];
        // 提取的可能是旧快照，不能回写同名的原图。提交时也使用仅新建，防止写入期间发生重名。
        if (File.Exists(path)) throw new IOException(T("文件已存在，请另选名称提取原图"));
        CommitFile(path, stream => stream.Write(data,0,data.Length), false);
    }
    private static void WriteSources(BinaryWriter writer, string name, byte[] main, Dictionary<string, byte[]> assets)
    {
        writer.Write(main != null);
        if (main != null)
        {
            WriteText(writer, name);
            writer.Write(main.Length);
            writer.Write(main);
        }
        writer.Write(assets.Count);
        foreach (var item in assets)
        {
            WriteText(writer, item.Key);
            writer.Write(item.Value.Length);
            writer.Write(item.Value);
        }
    }

    private static Sources ReadSources(BinaryReader reader, BaseSource original)
    {
        var value = new Sources();
        long bytes = 0;
        byte[] Take()
        {
            int count = reader.ReadInt32();
            if (count <= 0 || (bytes += count) > PackLimit) throw new InvalidDataException(T("原始素材过大"));
            var data = reader.ReadBytes(count);
            if (data.Length != count) throw new EndOfStreamException();
            return data;
        }
        if (reader.ReadBoolean()) { original.MainName = ReadText(reader); original.Main = Take(); }
        int n = reader.ReadInt32();
        bytes = 0;
        if (n < 0 || n > 64) throw new InvalidDataException();
        for (int i=0;i<n;i++) value.Assets.Add(ReadText(reader), Take());
        return value;
    }

    private static void WriteProperties(BinaryWriter writer, Layer layer, int version)
    {
        var art = layer.Art;
        if (art != null)
        {
            writer.Write((byte)art.Tint); writer.Write((byte)art.Alpha);
            writer.Write(art.Ink.r); writer.Write(art.Ink.g); writer.Write(art.Ink.b); writer.Write(art.Ink.a);
            WriteText(writer, art.Text ?? ""); WriteText(writer,art.FontName ?? ""); writer.Write(art.FontSize);
            if (version >= 6)
            {
                var p = art.Projection;
                writer.Write(p != null);
                if (p != null)
                {
                    writer.Write(p.Slot); writer.Write(p.CurrentOnly); writer.Write(p.VertexCount); writer.Write(p.Layout);
                    writer.Write(p.Eye.x); writer.Write(p.Eye.y); writer.Write(p.Eye.z);
                    writer.Write(p.Anchor.x); writer.Write(p.Anchor.y); writer.Write(p.Anchor.z);
                    writer.Write(p.Rotation.x); writer.Write(p.Rotation.y); writer.Write(p.Rotation.z); writer.Write(p.Rotation.w);
                    writer.Write(p.Span);
                    if (version >= 7) writer.Write(p.OrthoSize);
                    if (version >= 8)
                    {
                        writer.Write(p.Curved);
                        if (p.Curved) { writer.Write(p.SeedA); writer.Write(p.SeedB); writer.Write(p.SeedC); }
                    }
                    if (version >= 9)
                    {
                        writer.Write(p.Bilateral); writer.Write((byte)p.WrapAngle);
                        writer.Write((byte)p.Conform); writer.Write((byte)p.WidthPercent);
                    }
                }
            }
        }
        writer.Write(layer.Pair != null);
        if (layer.Pair != null)
        {
            WritePoint(writer,layer.Pair.Axis);
            WritePoint(writer,layer.Pair.Normal);
            writer.Write(layer.Pair.Tags);
            if (version >= 5)
            {
                writer.Write(layer.Pair.Manual);
                writer.Write(layer.Pair.Translation.HasValue);
                if (layer.Pair.Translation.HasValue) WritePoint(writer, layer.Pair.Translation.Value);
            }
        }
    }

    private static void ReadProperties(BinaryReader reader, Layer layer, int w, int h, int version)
    {
        var art = layer.Art;
        if (art != null)
        {
            art.Tint = reader.ReadByte(); art.Alpha = reader.ReadByte();
            art.Ink = new Color32(reader.ReadByte(),reader.ReadByte(),reader.ReadByte(),reader.ReadByte());
            art.Text = ReadText(reader); art.FontName = ReadText(reader); art.FontSize = reader.ReadInt32();
            if (version >= 6 && reader.ReadBoolean())
            {
                var p = art.Projection = new ProjectionPose
                {
                    Slot = reader.ReadInt32(), CurrentOnly = reader.ReadBoolean(), VertexCount = reader.ReadInt32(), Layout = reader.ReadInt32(),
                    Eye = new Vector3(ReadNumber(reader, 110),ReadNumber(reader, 110),ReadNumber(reader, 110)),
                    Anchor = new Vector3(ReadNumber(reader, 1),ReadNumber(reader, 1),ReadNumber(reader, 1)),
                    Rotation = new Quaternion(ReadNumber(reader, 1.01f),ReadNumber(reader, 1.01f),ReadNumber(reader, 1.01f),ReadNumber(reader, 1.01f)),
                    Span = ReadNumber(reader, 8),
                    OrthoSize = version >= 7 ? ReadNumber(reader, 25) : 0
                };
                if (version >= 8 && reader.ReadBoolean())
                {
                    p.Curved = true;
                    p.SeedA = reader.ReadInt32(); p.SeedB = reader.ReadInt32(); p.SeedC = reader.ReadInt32();
                    if ((uint)p.SeedA >= p.VertexCount || (uint)p.SeedB >= p.VertexCount || (uint)p.SeedC >= p.VertexCount)
                        throw new InvalidDataException("图层信息异常");
                }
                if (version >= 9)
                {
                    p.Bilateral=reader.ReadBoolean(); p.WrapAngle=reader.ReadByte();
                    p.Conform=reader.ReadByte(); p.WidthPercent=reader.ReadByte();
                    if (p.WrapAngle<1 || p.WrapAngle>180 || p.Conform>100 || p.WidthPercent<25 || p.WidthPercent>200)
                        throw new InvalidDataException("图层信息异常");
                }
                if (p.OrthoSize < 0 || p.OrthoSize > 0 && p.OrthoSize < .0008f ||
                    (Quaternion.Inverse(p.Rotation) * (p.Anchor - p.Eye)).z < .0009f || (art.IsText && version < 10) || art.Mirror || art.FlipX || art.FlipY || p.Slot < 0 || p.VertexCount < 3 || p.Span < .00001f ||
                    Mathf.Abs(Quaternion.Dot(p.Rotation,p.Rotation)-1) > .001f) throw new InvalidDataException("图层信息异常");
            }
            if (art.Tint > 100 || art.Alpha > 100 || art.IsText && (art.FontSize < 6 || art.FontSize > 384))
                throw new InvalidDataException("图层信息异常");
        }
        if (reader.ReadBoolean())
        {
            if (layer.Pixels == null || layer.Locked || art != null) throw new InvalidDataException("图层信息异常");
            layer.Pair = new Symmetry { Axis = ReadPoint(reader), Normal = ReadNormal(reader), Tags = reader.ReadBytes(w*h) };
            if (version >= 5)
            {
                layer.Pair.Manual = reader.ReadBoolean();
                if (reader.ReadBoolean()) layer.Pair.Translation = ReadPoint(reader);
            }
            if (layer.Pair.Tags.Length != w*h || Array.Exists(layer.Pair.Tags,x => x > 2)) throw new InvalidDataException("图层信息异常");
        }
    }
}
#endif
