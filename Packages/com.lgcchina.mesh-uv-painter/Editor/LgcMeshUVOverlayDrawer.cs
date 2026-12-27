#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

// 每个画布持有独立的归一化坐标和线段索引。平移、缩放和改变线条颜色只更新绘制状态。
internal sealed class LgcMeshUVOverlayDrawer
{
    private readonly Vector3[] points;
    private int[] activeFaces, referenceFaces, pickedFaces;
    private int[] activeLines, referenceLines, pickedLines;

    public LgcMeshUVOverlayDrawer(Vector2[] uv)
    {
        points = new Vector3[uv.Length];
        for (int i = 0; i < uv.Length; ++i)
            points[i] = new Vector3(uv[i].x, 1f - uv[i].y);
    }

    // 绑定时已验证三角面。切换材质、隐藏和框选会替换索引数组，视图操作复用原数组。
    private static void SetLines(int[] faces, ref int[] source, ref int[] lines)
    {
        if (ReferenceEquals(source, faces)) return;
        if (faces == null || faces.Length == 0)
        {
            lines = null;
            source = faces;
            return;
        }
        var result = new int[checked(faces.Length * 2)];
        for (int i = 0, p = 0; i < faces.Length; i += 3)
        {
            int a = faces[i], b = faces[i + 1], c = faces[i + 2];
            result[p++] = a; result[p++] = b;
            result[p++] = b; result[p++] = c;
            result[p++] = c; result[p++] = a;
        }
        lines = result;
        source = faces;
    }

    public void SetTriangles(int[] active, int[] reference, int[] picked)
    {
        SetLines(active, ref activeFaces, ref activeLines);
        SetLines(reference, ref referenceFaces, ref referenceLines);
        if (picked != null && ReferenceEquals(active, picked))
        {
            pickedFaces = picked;
            pickedLines = activeLines;
        }
        else SetLines(picked, ref pickedFaces, ref pickedLines);
    }

    public void Draw(Rect area, Color color, float alpha, Vector3[] boundary, Matrix4x4 view)
    {
        if (area.width <= 0 || area.height <= 0 ||
            (activeLines == null && referenceLines == null && pickedLines == null && boundary == null)) return;
        var previousMatrix = Handles.matrix;
        var previousColor = Handles.color;
        Handles.BeginGUI();
        try
        {
            bool clip = view.isIdentity;
            if (clip) GUI.BeginClip(area);
            try
            {
                // 旋转后使用外层画布的裁剪，UV 与贴图共用同一视图矩阵。
                Handles.matrix = previousMatrix * (clip ? Matrix4x4.identity : view * Matrix4x4.Translate(area.position)) * Matrix4x4.Scale(new Vector3(area.width, area.height, 1));
                float opacity = Mathf.Clamp01(alpha);
                if (referenceLines != null && opacity > 0)
                {
                    color.a = opacity * .22f;
                    Handles.color = color;
                    Handles.DrawLines(points, referenceLines);
                }
                if (activeLines != null && opacity > 0)
                {
                    color.a = opacity;
                    Handles.color = color;
                    Handles.DrawLines(points, activeLines);
                }
                if (pickedLines != null)
                {
                    var matrix = Handles.matrix;
                    Handles.color = new Color(.10f, 1f, .31f, .96f);
                    Handles.DrawLines(points, pickedLines);
                    Handles.matrix = Matrix4x4.Translate(new Vector3(.65f, .65f)) * matrix;
                    Handles.DrawLines(points, pickedLines);
                    Handles.matrix = matrix;
                }
                if (boundary != null && boundary.Length > 0)
                {
                    Handles.color = new Color(0, .72f, 1f, .95f);
                    Handles.DrawLines(boundary);
                }
            }
            finally { if (clip) GUI.EndClip(); }
        }
        finally
        {
            Handles.matrix = previousMatrix;
            Handles.color = previousColor;
            Handles.EndGUI();
        }
    }
}
#endif
