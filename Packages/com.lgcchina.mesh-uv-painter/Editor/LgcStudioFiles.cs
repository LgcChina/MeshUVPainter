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
    private const int Format = 10;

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

    internal static void WriteFile(string path, Action<Stream> write) => CommitFile(path,write,true);
    internal static void CommitFile(string path, Action<Stream> write, bool overwrite)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write)) write(stream);
            if (overwrite && File.Exists(path)) File.Replace(temp, path, null);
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
        if (path != Path) fileBytes = fileTime = 0;
        Path = path;
        saved = null;
    }

    // 利用文档的写时复制。只捕获不可变像素/原图及单独复制的元数据，不访问活动编辑器。
    public Action Snapshot(string path)
    {
        var write = CaptureWriter();
        return () => WriteFile(path, write);
    }

    // 只计压缩后的字节数；不生成临时工程，也不在内存中保留第二份压缩文件。
    private sealed class SizeCounter : Stream
    {
        public System.Threading.CancellationToken Token;
        private long length;
        public override long Length => length;
        public override long Position { get => length; set => throw new NotSupportedException(); }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override void Write(byte[] b, int offset, int count) { Token.ThrowIfCancellationRequested(); length += count; }
        public override void Flush() { }
        public override int Read(byte[] b, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    public System.Threading.Tasks.Task<long> MeasureProject(System.Threading.CancellationToken token)
    {
        var write = CaptureWriter();
        return System.Threading.Tasks.Task.Run(() =>
        {
            using var stream = new SizeCounter { Token = token };
            write(stream);
            return stream.Length;
        },token);
    }

    private Action<Stream> CaptureWriter()
    {
        if (editing) throw new InvalidOperationException();
        State data = state.Copy();
        string link = Link == null ? "" : JsonUtility.ToJson(Link);
        int width = Width, height = Height;
        string name = Name, mainName = state.Base.MainName;
        var main = state.Base.Main;
        var assets = new System.Collections.Generic.Dictionary<string, byte[]>();
        foreach (var id in AssetPaths()) if (IsPacked(id)) assets[id] = sources.Assets[id];
        byte[][] headers = new byte[data.Layers.Count][];
        for (int i = 0; i < headers.Length; ++i)
        {
            var layer = data.Layers[i];
            layer.RampPixels = null;
            headers[i] = RampHeader(layer.Gradient);
        }
        return stream =>
        {
            using var zip = new GZipStream(stream, System.IO.Compression.CompressionLevel.Fastest, true);
            using var writer = new BinaryWriter(zip);
            writer.Write(Magic);
            int version = data.Layers.Exists(layer => layer.Art?.Projection != null && layer.Art.IsText) ? Format :
                data.Layers.Exists(layer => layer.Art?.Projection?.Extended == true) ? 9 :
                data.Layers.Exists(layer => layer.Art?.Projection?.Curved == true) ? 8 :
                data.Layers.Exists(layer => layer.Art?.Projection?.OrthoSize > 0) ? 7 :
                data.Layers.Exists(layer => layer.Art?.Projection != null) ? 6 :
                data.Layers.Exists(layer => layer.Pair?.Translation != null) ? 5 : 4;
            writer.Write(version);
            writer.Write(width);
            writer.Write(height);
            WriteText(writer, name);
            writer.Write(data.Serial);
            writer.Write(data.Index);
            writer.Write(data.Layers.Count);
            WriteText(writer, link);
            var block = new byte[65536];
            for (int i = 0; i < data.Layers.Count; i++)
            {
                var layer = data.Layers[i];
                WriteText(writer, layer.Name);
                WriteText(writer, layer.SourcePath ?? "");
                writer.Write(layer.Hidden);
                writer.Write((byte)layer.Opacity);
                writer.Write((byte)layer.Mode);
                writer.Write(layer.Pixels != null);
                if (layer.Pixels != null) Transfer(zip, layer.Pixels, block, false);
                WriteEffects(writer, layer, block, headers[i]);
                WriteProperties(writer, layer, version);
            }
            WriteSources(writer, mainName, main, assets);
            writer.Write(Magic);
        };
    }

    public void Save(string path, bool temporary = false)
    {
        Snapshot(path)();
        if (temporary) return;
        Path = path;
        TrackFile();
        Saved();
    }

    // 若磁盘上的主文件被替换、删除或另行修改，自动保存不应擅自覆盖。
    private long fileBytes, fileTime;
    private void TrackFile()
    {
        var f = new FileInfo(Path);
        fileBytes = f.Length;
        fileTime = f.LastWriteTimeUtc.Ticks;
    }

    public void FileStamp(out long bytes, out long time) { bytes=fileBytes; time=fileTime; }
    public void RestoreFileStamp(long bytes,long time) { fileBytes=bytes; fileTime=time; }

    public Action MainSnapshot(out Action<bool> complete)
    {
        var path = Path;
        long size = fileBytes, time = fileTime;
        // 冻结撤销基线。后台写入期间若又编辑/撤销，不能误将新状态当成已保存，
        // 也不能把磁盘上被替换的旧版本继续当成已保存。
        var snapshot = state;
        adjusting = null;
        opacityIndex = -1;
        var write = CaptureWriter();
        long writtenBytes = 0, writtenTime = 0;
        complete = unchanged =>
        {
            fileBytes = writtenBytes; fileTime = writtenTime;
            saved = snapshot;
            if (unchanged) referencesChanged = false;
            Changed?.Invoke(false);
        };
        return () =>
        {
            CommitFile(path, stream =>
            {
                write(stream);
                var f = new FileInfo(path);
                if (!f.Exists || f.Length != size || f.LastWriteTimeUtc.Ticks != time)
                    throw new IOException("Project file changed on disk.");
            },true);
            var result = new FileInfo(path);
            writtenBytes = result.Length; writtenTime = result.LastWriteTimeUtc.Ticks;
        };
    }

    private void Saved()
    {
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
        result.TrackFile();
        result.saved = result.state = data;
        result.Refresh();
        return result;
    }
}
#endif
