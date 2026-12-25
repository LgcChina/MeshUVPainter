#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;

internal sealed partial class LgcStudioCanvas
{
    private ComputeShader brushShader;
    private ComputeBuffer sourceBuffer, resultBuffer;
    private Color32[] upload;
    private struct BrushPixel { public Color32 color; public uint coverage; }
    private BrushPixel[] readback;
    private bool gpuUnavailable;

    public void ReleaseBuffers()
    {
        sourceBuffer?.Release();
        resultBuffer?.Release();
        sourceBuffer = resultBuffer = null;
        upload = null;
        readback = null;
    }

    private bool ComputeStroke(RectInt rect, Vector2 from, Vector2 to, float feather)
    {
        // 小笔尖直接走 CPU，避免传输和同步等待。大区域沿用画布的选区与 UV 掩码。
        int size = rect.width * rect.height;
        if (size < 65536 || size > 4194304 || gpuUnavailable || !SystemInfo.supportsComputeShaders ||
            !BitConverter.IsLittleEndian) return false;
        try
        {
            if (!brushShader)
                brushShader = AssetDatabase.LoadAssetAtPath<ComputeShader>("Packages/com.lgcchina.mesh-uv-painter/Editor/LgcStudioBrush.compute");
            if (!brushShader || !brushShader.HasKernel("StudioStroke")) { gpuUnavailable = true; return false; }
            if (upload == null || upload.Length < size)
            {
                ReleaseBuffers();
                int capacity = Mathf.NextPowerOfTwo(size);
                upload = new Color32[capacity];
                readback = new BrushPixel[capacity];
                sourceBuffer = new ComputeBuffer(capacity, 4);
                resultBuffer = new ComputeBuffer(capacity, 8);
            }
            if (initial == null) Array.Clear(upload, 0, size);
            else for (int y = 0; y < rect.height; ++y)
                Array.Copy(initial, (rect.y + y) * doc.Width + rect.x, upload, y * rect.width, rect.width);
            int kernel = brushShader.FindKernel("StudioStroke");
            sourceBuffer.SetData(upload, 0, 0, size);
            brushShader.SetBuffer(kernel, "Source", sourceBuffer);
            brushShader.SetBuffer(kernel, "Output", resultBuffer);
            brushShader.SetInts("Size", rect.width, rect.height);
            brushShader.SetVector("Segment", new Vector4(from.x - rect.x, from.y - rect.y, to.x - rect.x, to.y - rect.y));
            brushShader.SetVector("Ink", (Color)color);
            brushShader.SetVector("Brush", new Vector4(radius, feather, opacity, 0));
            brushShader.SetInt("Erase", erase ? 1 : 0);
            brushShader.Dispatch(kernel, (rect.width + 7) / 8, (rect.height + 7) / 8, 1);
            resultBuffer.GetData(readback, 0, 0, size);
        }
        catch (Exception)
        {
            ReleaseBuffers();
            gpuUnavailable = true;
            return false;
        }
        var pixels = doc.Current.Pixels;
        int k = 0;
        for (int y = rect.y; y < rect.yMax; ++y)
            for (int x = rect.x; x < rect.xMax; ++x, ++k)
            {
                int i = y * doc.Width + x;
                var sample = readback[k];
                if (sample.coverage <= strength[i] || !Allowed(i)) continue;
                strength[i] = (byte)sample.coverage;
                pixels[i] = sample.color;
                TagPaint(i);
            }
        return true;
    }
}
#endif
