#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

internal sealed partial class LgcStudioCanvas
{
    private bool gradientDragging, adjustStart;
    private double nextGradientPreview;
    private Vector2 gradientA, gradientB;
    private LgcStudioDocument.Ramp workingRamp;
    private bool gradientPending => doc?.Current.Gradient != null;
    private bool syncingGradient, erasingRamp;
    private Gradient lastRamp;
    private int lastOpacity;
    private bool lastErase;
    private bool wasEditingRamp;
    private Vector2 dragStart, dragEnd;
    private GradientField ramp;
    private Button applyRamp, cancelRamp;


    private void ConfigureGradient()
    {
        ramp = options.Q<GradientField>("gradient-ramp");
        ramp.RegisterValueChangedCallback(_ => RenderGradient());
        options.Q<LgcStudioNumber>("gradient-opacity").Changed += _ => RenderGradient();
        foreach (var mode in options.Q("gradient-mode").Query<Button>().ToList())
            mode.clicked += () =>
            {
                bool erase = mode.name == "渐变擦除";
                if (erase == erasingRamp) return;
                erasingRamp = erase;
                if (ramp.value.alphaKeys.Length == 2)
                {
                    var g = ramp.value;
                    var keys = g.alphaKeys;
                    if (keys[0].time == 0 && keys[1].time == 1 && keys[1].alpha == 1 &&
                        keys[0].alpha == (erase ? 1 : 0))
                    {
                        keys[0].alpha = erase ? 0 : 1;
                        g.SetKeys(g.colorKeys, keys);
                        ramp.SetValueWithoutNotify(g);
                    }
                }
                RenderGradient();
            };
        options.Q<Button>("反转渐变").clicked += () =>
        {
            var g = ramp.value;
            var colors = g.colorKeys;
            var alpha = g.alphaKeys;
            for (int i = 0; i < colors.Length; i++) colors[i].time = 1 - colors[i].time;
            for (int i = 0; i < alpha.Length; i++) alpha[i].time = 1 - alpha[i].time;
            Array.Reverse(colors);
            Array.Reverse(alpha);
            g.SetKeys(colors, alpha);
            ramp.value = g;
        };
        applyRamp = options.Q<Button>("应用渐变");
        cancelRamp = options.Q<Button>("取消渐变");
        applyRamp.clicked += () => FinishGradient(true);
        cancelRamp.clicked += () => FinishGradient(false);
        EnableRamp(false);
    }

    private void EnableRamp(bool value)
    {
        applyRamp.SetEnabled(value);
        cancelRamp.SetEnabled(value);
    }

    private static Gradient CopyRamp(Gradient value)
    {
        var copy = new Gradient { mode = value.mode, colorSpace = value.colorSpace };
        copy.SetKeys(value.colorKeys, value.alphaKeys);
        return copy;
    }

    public void SyncGradient()
    {
        if (ramp == null) return;
        var effect = doc?.Current.Gradient;
        workingRamp = effect;
        gradientDragging = false;
        syncingGradient = true;
        if (effect != null)
        {
            gradientA = effect.Start;
            gradientB = effect.End;
            SetGradientControls(effect.Colors, effect.Opacity, effect.Erase);
        }
        else if (wasEditingRamp && lastRamp != null) SetGradientControls(lastRamp, lastOpacity, lastErase);
        wasEditingRamp = effect != null;
        syncingGradient = false;
        EnableRamp(effect != null && doc.Editable);
        Repaint();
    }

    private void SetGradientControls(Gradient colors, int opacity, bool erase)
    {
        erasingRamp = erase;
        ramp.SetValueWithoutNotify(CopyRamp(colors));
        options.Q<LgcStudioNumber>("gradient-opacity").Value = opacity;
        foreach (var mode in options.Q("gradient-mode").Query<Button>().ToList())
            mode.EnableInClassList("selected", (mode.name == "渐变擦除") == erase);
    }

    private void BeginGradient(Vector2 point)
    {
        if (gradientPending)
        {
            adjustStart = Vector2.Distance(gradientA, point) * Ratio < 10;
            if (!adjustStart && Vector2.Distance(gradientB, point) * Ratio >= 10)
            {
                bar.ShowFeedback("拖动端点调整，应用后可新建渐变");
                return;
            }
            dragStart = gradientA;
            dragEnd = gradientB;
            gradientDragging = true;
            return;
        }
        limit = target != null && Checked("UV 边界限制");
        if (limit || HasUVRules) EnsureMask(limit ? Number("uv-expand") : 0);
        int w = doc.Width, h = doc.Height;
        int index = Mathf.Clamp((int)point.y, 0, h - 1) * w + Mathf.Clamp((int)point.x, 0, w - 1);
        if (selection != null && !selection[index]) { bar.ShowFeedback("请在选区内落笔"); return; }
        if (!CanPaintUV(index)) { bar.ShowFeedback("当前 UV 不允许绘画"); return; }
        if (limit && mask.Id[index] == 0) { bar.ShowFeedback("请在 UV 内落笔，或关闭 UV 边界限制"); return; }
        lastRamp = CopyRamp(ramp.value);
        lastOpacity = Number("gradient-opacity");
        lastErase = Choice("gradient-mode", "渐变擦除");
        workingRamp = new LgcStudioDocument.Ramp { Mirror = MirrorEnabled, Axis = axisOrigin, Normal = axisNormal };
        if (limit || selection != null || editableUV != null)
        {
            workingRamp.Coverage = new byte[(w * h + 3) / 4];
            bool isolate = limit && Checked("孤岛隔离");
            int other = workingRamp.Mirror ? MirrorPixel(index) : -1;
            int id = isolate ? mask.Id[index] : 0;
            int otherId = isolate && other >= 0 ? mask.Id[other] : 0;
            for (int i = 0; i < w * h; ++i)
            {
                if ((selection != null && !selection[i]) || !CanPaintUV(i) || (limit && mask.Id[i] == 0)) continue;
                workingRamp.Restrict(i, (!isolate || mask.Id[i] == id ? 1 : 0) | (!isolate || mask.Id[i] == otherId ? 2 : 0));
            }
        }
        adjustStart = false;
        dragStart = dragEnd = gradientA = gradientB = point;
        gradientDragging = true;
    }

    private void MoveGradient(Vector2 point)
    {
        if (adjustStart) gradientA = point;
        else gradientB = point;
        if (doc.Width * doc.Height > 1048576 || EditorApplication.timeSinceStartup < nextGradientPreview ||
            (gradientB - gradientA).sqrMagnitude * Ratio * Ratio < 4) return;
        RenderGradient();
        nextGradientPreview = EditorApplication.timeSinceStartup + .05;
    }

    private void EndGradient()
    {
        if ((gradientB - gradientA).sqrMagnitude * Ratio * Ratio < 4)
        {
            gradientA = dragStart;
            gradientB = dragEnd;
            if (dragStart == dragEnd) { gradientDragging = false; FinishGradient(false); return; }
        }
        if (workingRamp != null && (workingRamp.Start != gradientA || workingRamp.End != gradientB)) RenderGradient();
        gradientDragging = false;
    }

    private void RenderGradient()
    {
        if (syncingGradient || doc == null || workingRamp == null || (!gradientPending && !gradientDragging)) return;
        if (!doc.Editable) { SyncGradient(); Writable(); return; }
        var effect = workingRamp.Copy();
        effect.Start = gradientA;
        effect.End = gradientB;
        effect.Colors = CopyRamp(ramp.value);
        effect.Opacity = Number("gradient-opacity");
        effect.Erase = Choice("gradient-mode", "渐变擦除");
        doc.EditRamp(effect);
        workingRamp = effect;
        wasEditingRamp = true;
        EnableRamp(true);
        Repaint();
    }

    public bool HandleGradientKey(KeyCode key)
    {
        if (tool() != "渐变" || (!gradientPending && !gradientDragging)) return false;
        if (key == KeyCode.Escape) FinishGradient(false);
        else if (key == KeyCode.Return || key == KeyCode.KeypadEnter)
        {
            if (gradientDragging) Stop();
            FinishGradient(true);
        }
        else return false;
        return true;
    }

    private void FinishGradient(bool apply)
    {
        gradientDragging = false;
        if (gradientPending && !Writable()) return;
        if (apply && gradientPending)
        {
            lastRamp = CopyRamp(ramp.value);
            lastOpacity = Number("gradient-opacity");
            lastErase = Choice("gradient-mode", "渐变擦除");
        }
        doc?.EndRamp(apply);
        SyncGradient();
        InvalidateBox();
    }

    private void DrawGradient(Rect area)
    {
        if (tool() != "渐变" || !doc.Editable || (!gradientPending && !gradientDragging)) return;
        Vector2 Point(Vector2 pos) => ScreenPoint(area.position + new Vector2(pos.x, doc.Height - pos.y) * Ratio);
        void Direction(Vector2 a, Vector2 b)
        {
            var start = Point(a);
            var end = Point(b);
            Handles.color = Color.black;
            Handles.DrawAAPolyLine(3f, start, end);
            Handles.color = Color.white;
            Handles.DrawAAPolyLine(1f, start, end);
            Handles.DrawSolidDisc(start, Vector3.forward, 5);
            Handles.color = new Color(.2f, .63f, 1);
            Handles.DrawSolidDisc(end, Vector3.forward, 5);
        }
        Direction(gradientA, gradientB);
        if (workingRamp?.Mirror == true) Direction(workingRamp.ReflectPoint(gradientA), workingRamp.ReflectPoint(gradientB));
    }
}
#endif
