#if UNITY_EDITOR
using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using UnityEngine;
using Object = UnityEngine.Object;

internal sealed partial class LgcStudioDocument
{
    // 工程保存图层像素、参数和引用标识，不反序列化场景对象。固定大小块避免一次性分配整个工程。
    private const int Magic = 0x5043474c;
    private const int Format = 5;

    public static Color32[] ReadSource(Texture source, int width, int height)
    {
        if (!source)
        {
            var white = new Color32[width * height];
            Array.Fill(white, new Color32(255, 255, 255, 255));
            return white;
        }
        var copy = Readback(source, width, height);
        try { return copy.GetPixels32(); }
        finally { Object.DestroyImmediate(copy); }
    }

    private static Texture2D Readback(Texture source, int width, int height)
    {
        var active = RenderTexture.active;
        bool previous = GL.sRGBWrite;
        var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var result = CreateTexture(width, height);
        try
        {
            GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Graphics.Blit(source, rt);
            RenderTexture.active = rt;
            result.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
            return result;
        }
        catch { Object.DestroyImmediate(result); throw; }
        finally
        {
            GL.sRGBWrite = previous;
            RenderTexture.active = active;
            RenderTexture.ReleaseTemporary(rt);
        }
    }

    public byte[] Png(int scope, int background, Vector2Int size)
    {
        ValidateSize(size.x, size.y);
        var output = CreateTexture(Width, Height);
        Texture2D scaled = null;
        try
        {
            Composite(output, new RectInt(0, 0, Width, Height), scope, background);
            if (Width == size.x && Height == size.y) return output.EncodeToPNG();
            scaled = CreateTexture(size.x, size.y);
            scaled.SetPixels32(ScalePixels(output.GetPixels32(), Width, Height, size.x, size.y));
            scaled.Apply(false);
            return scaled.EncodeToPNG();
        }
        finally
        {
            if (scaled) Object.DestroyImmediate(scaled);
            Object.DestroyImmediate(output);
        }
    }

    internal static void WriteFile(string path, Action<Stream> write)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) write(stream);
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void Transfer(Stream stream, Color32[] pixels, byte[] block, bool read)
    {
        var handle = GCHandle.Alloc(pixels, GCHandleType.Pinned);
        try
        {
            for (int offset = 0; offset < pixels.Length * 4; offset += block.Length)
            {
                int length = Math.Min(block.Length, pixels.Length * 4 - offset);
                var ptr = IntPtr.Add(handle.AddrOfPinnedObject(), offset);
                if (read)
                {
                    int filled = 0;
                    while (filled < length)
                    {
                        int n = stream.Read(block, filled, length - filled);
                        if (n == 0) throw new EndOfStreamException();
                        filled += n;
                    }
                    Marshal.Copy(block, 0, ptr, length);
                }
                else
                {
                    Marshal.Copy(ptr, block, 0, length);
                    stream.Write(block, 0, length);
                }
            }
        }
        finally { handle.Free(); }
    }

    private static void WriteText(BinaryWriter writer, string value)
    {
        byte[] bytes = System.Text.Encoding.UTF8.GetBytes(value);
        if (bytes.Length > 4096) throw new InvalidDataException("名称过长");
        writer.Write((ushort)bytes.Length);
        writer.Write(bytes);
    }

    private static string ReadText(BinaryReader reader)
    {
        int length = reader.ReadUInt16();
        if (length > 4096) throw new InvalidDataException("名称过长");
        return System.Text.Encoding.UTF8.GetString(reader.ReadBytes(length));
    }

    public void Recovered(string path)
    {
        Path = path;
        saved = null;
    }

    public void Save(string path, bool temporary = false)
    {
        WriteFile(path, stream =>
        {
            using var zip = new GZipStream(stream, System.IO.Compression.CompressionLevel.Fastest, true);
            using var writer = new BinaryWriter(zip);
            writer.Write(Magic);
            // 普通工程仍按格式 4 输出，只有同向联动像素需要额外的位置向量。
            int version = state.Layers.Exists(layer => layer.Pair?.Translation != null) ? Format : 4;
            writer.Write(version);
            writer.Write(Width);
            writer.Write(Height);
            WriteText(writer, Name);
            writer.Write(state.Serial);
            writer.Write(Index);
            writer.Write(Layers.Count);
            WriteText(writer, Link == null ? "" : JsonUtility.ToJson(Link));
            var block = new byte[65536];
            foreach (var layer in Layers)
            {
                WriteText(writer, layer.Name);
                WriteText(writer, layer.SourcePath ?? "");
                writer.Write(layer.Hidden);
                writer.Write((byte)layer.Opacity);
                writer.Write((byte)layer.Mode);
                writer.Write(layer.Pixels != null);
                if (layer.Pixels != null) Transfer(zip, layer.Pixels, block, false);
                WriteEffects(writer, layer, block);
                WriteProperties(writer, layer, version);
            }
            WriteSources(writer);
            writer.Write(Magic);
        });
        if (temporary) return;
        Path = path;
        referencesChanged = false;
        saved = state;
        adjusting = null;
        opacityIndex = -1;
        Changed?.Invoke(false);
    }

    public static LgcStudioDocument Load(string path)
    {
        using var file = File.OpenRead(path);
        using var zip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new BinaryReader(zip);
        if (reader.ReadInt32() != Magic) throw new InvalidDataException("无法识别的绘画工程或版本");
        int version = reader.ReadInt32();
        if (version < 1 || version > Format)
            throw new InvalidDataException("无法识别的绘画工程或版本");
        int w = reader.ReadInt32(), h = reader.ReadInt32();
        ValidateSize(w, h);
        string name = ReadText(reader);
        var data = new State { Serial = reader.ReadInt32(), Index = reader.ReadInt32() };
        int count = reader.ReadInt32();
        if (count < 1 || count > 64 || (long)w * h * 4 * count > LayerBudget || data.Index < 0 || data.Index >= count || data.Serial < 1)
            throw new InvalidDataException("图层信息异常");
        string link = version >= 2 ? ReadText(reader) : "";
        var model = link.Length > 0 ? JsonUtility.FromJson<ModelLink>(link) : null;
        var block = new byte[65536];
        long bytes = 0, artBytes = 0;
        for (int i = 0; i < count; i++)
        {
            var layer = new Layer { Name = ReadText(reader), SourcePath = version >= 2 ? ReadText(reader) : null, Hidden = reader.ReadBoolean(),
                Opacity = reader.ReadByte(), Mode = (Blend)reader.ReadByte(), Locked = i == count - 1 };
            if (layer.Opacity > 100 || !Enum.IsDefined(typeof(Blend), layer.Mode))
                throw new InvalidDataException("不支持的图层参数");
            if (reader.ReadBoolean())
            {
                bytes += (long)w * h * 4;
                if (bytes > LayerBudget) throw new InvalidDataException("工程超过图层内存上限");
                layer.Pixels = new Color32[w * h];
                Transfer(zip, layer.Pixels, block, true);
            }
            if (version >= 3) ReadEffects(reader, layer, w, h, block, ref artBytes);
            if (version >= 4) ReadProperties(reader, layer, w, h, version);
            data.Layers.Add(layer);
        }
        var sources = version >= 4 ? ReadSources(reader, data.Base) : new Sources();
        if (reader.ReadInt32() != Magic || zip.ReadByte() != -1 || data.Layers[count - 1].Pixels == null)
            throw new InvalidDataException("工程内容不完整");
        var result = new LgcStudioDocument(w, h, name, data.Layers[count - 1].Pixels);
        result.sources = sources;
        result.Link = model;
        result.Path = path;
        result.saved = result.state = data;
        result.Refresh();
        return result;
    }
}
#endif
