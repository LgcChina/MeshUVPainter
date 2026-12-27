#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;

internal sealed partial class LgcStudioDocument
{
    private static void WritePoint(BinaryWriter writer, Vector2 point)
    {
        writer.Write(point.x);
        writer.Write(point.y);
    }

    private static float ReadNumber(BinaryReader reader, float max)
    {
        float value = reader.ReadSingle();
        if (float.IsNaN(value) || Mathf.Abs(value) > max) throw new InvalidDataException("工程效果参数异常");
        return value;
    }

    private static Vector2 ReadPoint(BinaryReader reader) =>
        new Vector2(ReadNumber(reader, 1e7f), ReadNumber(reader, 1e7f));

    private static Vector2 ReadNormal(BinaryReader reader)
    {
        var value = ReadPoint(reader);
        if (Mathf.Abs(value.sqrMagnitude - 1) > .001f) throw new InvalidDataException("对称轴参数异常");
        return value;
    }

    // Gradient 是 Unity 原生对象。主线程先把色标等小块数据编码好，再交给压缩线程。
    private static byte[] RampHeader(Ramp ramp)
    {
        if (ramp == null) return null;
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        WritePoint(writer, ramp.Start);
        WritePoint(writer, ramp.End);
        WritePoint(writer, ramp.Axis);
        WritePoint(writer, ramp.Normal);
        writer.Write((byte)ramp.Opacity);
        writer.Write(ramp.Mirror);
        writer.Write(ramp.Erase);
        writer.Write((int)ramp.Colors.mode);
        writer.Write((int)ramp.Colors.colorSpace);
        var colors = ramp.Colors.colorKeys;
        writer.Write((byte)colors.Length);
        foreach (var key in colors)
        {
            writer.Write(key.color.r);
            writer.Write(key.color.g);
            writer.Write(key.color.b);
            writer.Write(key.time);
        }
        var alpha = ramp.Colors.alphaKeys;
        writer.Write((byte)alpha.Length);
        foreach (var key in alpha)
        {
            writer.Write(key.alpha);
            writer.Write(key.time);
        }
        return data.ToArray();
    }

    private static void WriteEffects(BinaryWriter writer, Layer layer, byte[] block, byte[] header)
    {
        var stamp = layer.Art;
        writer.Write(stamp != null);
        if (stamp != null)
        {
            writer.Write(stamp.Width);
            writer.Write(stamp.Height);
            WritePoint(writer, stamp.Center);
            WritePoint(writer, stamp.Size);
            WritePoint(writer, stamp.Axis);
            WritePoint(writer, stamp.Normal);
            writer.Write(stamp.Angle);
            writer.Write(stamp.FlipX);
            writer.Write(stamp.FlipY);
            writer.Write(stamp.Mirror);
            writer.Write(stamp.ReflectImage);
            Transfer(writer.BaseStream, stamp.Image, block, false);
        }
        var ramp = layer.Gradient;
        writer.Write(ramp != null);
        if (ramp == null) return;
        writer.Write(header);
        writer.Write(ramp.Coverage != null);
        if (ramp.Coverage != null) writer.Write(ramp.Coverage);
    }

    private static void ReadEffects(BinaryReader reader, Layer layer, int w, int h, byte[] block, ref long bytes)
    {
        if (reader.ReadBoolean())
        {
            var s = new Stamp { Width = reader.ReadInt32(), Height = reader.ReadInt32(),
                Center = ReadPoint(reader), Size = ReadPoint(reader), Axis = ReadPoint(reader), Normal = ReadNormal(reader),
                Angle = ReadNumber(reader, 360), FlipX = reader.ReadBoolean(), FlipY = reader.ReadBoolean(),
                Mirror = reader.ReadBoolean(), ReflectImage = reader.ReadBoolean() };
            if (layer.Locked || layer.Pixels == null || s.Width < 1 || s.Height < 1 || s.Width > 8192 || s.Height > 8192 ||
                s.Size.x <= 0 || s.Size.y <= 0 || (bytes += (long)s.Width * s.Height * 4) > LayerBudget)
                throw new InvalidDataException("盖印尺寸异常");
            s.Image = new Color32[s.Width * s.Height];
            Transfer(reader.BaseStream, s.Image, block, true);
            layer.Art = s;
        }
        if (!reader.ReadBoolean()) return;
        var effect = new Ramp { Start = ReadPoint(reader), End = ReadPoint(reader), Axis = ReadPoint(reader), Normal = ReadNormal(reader),
            Opacity = reader.ReadByte(), Mirror = reader.ReadBoolean(), Erase = reader.ReadBoolean() };
        var mode = (GradientMode)reader.ReadInt32();
        var space = (ColorSpace)reader.ReadInt32();
        int count = reader.ReadByte();
        if (layer.Locked || effect.Opacity > 100 || !Enum.IsDefined(typeof(GradientMode), mode) ||
            !Enum.IsDefined(typeof(ColorSpace), space) || count < 2 || count > 8)
            throw new InvalidDataException("渐变参数异常");
        var colors = new GradientColorKey[count];
        for (int i = 0; i < count; ++i)
            colors[i] = new GradientColorKey(new Color(ReadNumber(reader, 65536), ReadNumber(reader, 65536),
                ReadNumber(reader, 65536)), ReadNumber(reader, 1));
        count = reader.ReadByte();
        if (count < 2 || count > 8) throw new InvalidDataException("渐变透明度异常");
        var alpha = new GradientAlphaKey[count];
        for (int i = 0; i < count; ++i) alpha[i] = new GradientAlphaKey(ReadNumber(reader, 1), ReadNumber(reader, 1));
        effect.Colors = new Gradient { mode = mode, colorSpace = space };
        effect.Colors.SetKeys(colors, alpha);
        if (reader.ReadBoolean())
        {
            int length = (w * h + 3) / 4;
            effect.Coverage = reader.ReadBytes(length);
            if (effect.Coverage.Length != length) throw new EndOfStreamException();
        }
        layer.Gradient = effect;
    }
}
#endif
