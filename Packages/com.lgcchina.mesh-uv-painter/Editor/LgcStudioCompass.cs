#if UNITY_EDITOR
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

internal sealed partial class LgcStudioViewport
{
    // 与 Unity 的 Scene 方向一致：从 +X、+Y、+Z 看向模型分别为右、上、前。
    private static readonly Quaternion[] Directions =
    {
        Quaternion.Euler(0,-90,0), Quaternion.Euler(90,0,0), Quaternion.Euler(0,180,0),
        Quaternion.Euler(0,90,0), Quaternion.Euler(-90,0,0), Quaternion.identity
    };
    private static readonly string[] ViewNames = { "右视图", "俯视图", "前视图", "左视图", "仰视图", "后视图" };
    private static readonly Color[] AxisColors = { new Color32(247,103,108,255), new Color32(143,213,99,255), new Color32(96,169,255,255) };
    private readonly VisualElement compass = new VisualElement { name = "view-compass", pickingMode = PickingMode.Ignore };
    private readonly Button[] axes = new Button[6];
    private readonly Button cube = new Button { name = "view-cube", tooltip = "切换透视与正交" };
    private readonly Button viewMenu = new Button { name = "view-directions", tooltip = "切换视角" };
    private readonly Button viewMode = new Button { name = "view-mode", tooltip = "切换透视与正交" };
    private readonly Vector2[] tips = new Vector2[6];
    private readonly Vector3[] basis = new Vector3[3];
    private Quaternion compassRotation;
    private bool compassOrtho;
    private int compassLanguage = -1, aligned = -1;
    private static readonly Vector2 CompassCenter = new Vector2(51,43);

    private void BuildCompass()
    {
        Add(compass);
        compass.generateVisualContent += DrawCompass;
        // 不让方向按钮的右键、滚轮或左键冒泡到模型，特别是投影定位时。
        compass.RegisterCallback<PointerDownEvent>(evt =>
        {
            if (evt.button == 1 && pointer < 0) ShowDirections();
            evt.StopPropagation();
        });
        compass.RegisterCallback<WheelEvent>(evt => evt.StopPropagation());
        for (int i = 0; i < axes.Length; ++i)
        {
            int side = i;
            string axis = "XYZ"[i%3].ToString();
            var button = axes[i] = new Button(() => SnapView(side))
            {
                name = "view-axis-" + (i < 3 ? "plus-" : "minus-") + axis,
                text = (i < 3 ? "" : "−") + axis, tooltip = ViewNames[i]
            };
            button.AddToClassList("compass-axis");
            Color color = AxisColors[i%3];
            if (i < 3) button.style.backgroundColor = color;
            else { button.style.color = color; button.AddToClassList("negative"); }
            compass.Add(button);
        }
        cube.clicked += ToggleProjection;
        viewMode.clicked += ToggleProjection;
        viewMenu.clicked += ShowDirections;
        compass.Add(cube);
        compass.Add(viewMode);
        compass.Add(viewMenu);
    }

    private void ShowDirections()
    {
        bar.OpenViewMenu(viewMenu, menu =>
        {
            for (int i = 0; i < Directions.Length; i++)
            {
                int side = i;
                menu.AddItem(ViewNames[i], aligned == i, () => SnapView(side));
            }
            menu.AddSeparator();
            menu.AddItem("透视", !orthographic, () => { if (orthographic) ToggleProjection(); });
            menu.AddItem("正交", orthographic, () => { if (!orthographic) ToggleProjection(); });
        });
    }

    // 只控制本工具的预览相机。六向与右上角方向轴共用同一套定义。
    public bool ViewKey(KeyCode key, bool reverse)
    {
        if (!Active || pointer >= 0) return false;
        if (key>=KeyCode.Keypad1 && key<=KeyCode.KeypadPeriod) ClearHover?.Invoke();
        switch (key)
        {
            case KeyCode.Keypad1: SnapView(reverse ? 5 : 2); return true;
            case KeyCode.Keypad3: SnapView(reverse ? 3 : 0); return true;
            case KeyCode.Keypad7: SnapView(reverse ? 4 : 1); return true;
        }
        if (reverse) return false;
        switch (key)
        {
            case KeyCode.Keypad5: ToggleProjection(); return true;
            case KeyCode.KeypadPeriod: Frame(); return true;
            case KeyCode.Keypad9:
                if (aligned >= 0) { rotation = Directions[(aligned + 3) % 6]; break; }
                rotation *= Quaternion.Euler(0,180,0); break;
            case KeyCode.Keypad2: case KeyCode.Keypad8:
                rotation *= Quaternion.Euler(key == KeyCode.Keypad8 ? 15 : -15,0,0); break;
            case KeyCode.Keypad4: case KeyCode.Keypad6:
                rotation = Quaternion.AngleAxis(key == KeyCode.Keypad6 ? 15 : -15,Vector3.up) * rotation; break;
            default: return false;
        }
        Invalidate(); Focus(); return true;
    }

    private void SnapView(int side)
    {
        if (!Active) return;
        Stop();
        ClearHover?.Invoke();
        rotation = Directions[side];
        orthographic = true;
        Invalidate(); Focus();
    }

    private void ToggleProjection()
    {
        if (!Active) return;
        Stop();
        ClearHover?.Invoke();
        orthographic = !orthographic;
        Invalidate(); Focus();
    }

    public void SyncCompass()
    {
        if (!Active || compassRotation.Equals(rotation) && compassOrtho == orthographic && compassLanguage == Language) return;
        compassRotation = rotation; compassOrtho = orthographic; compassLanguage = Language;
        var inv = Quaternion.Inverse(rotation);
        basis[0] = inv * Vector3.right; basis[1] = inv * Vector3.up; basis[2] = inv * Vector3.forward;
        aligned = -1;
        for (int i = 0; i < axes.Length; ++i)
        {
            var axis = basis[i%3] * (i < 3 ? 1 : -1);
            if (axis.z < -.99999f) aligned = i;
            var delta = new Vector2(axis.x,-axis.y) * 32;
            // 正对观察者的轴与中心重合，交由六向菜单选择，保证中心始终可点。
            bool visible = delta.sqrMagnitude > 18*18;
            var button = axes[i];
            button.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
            tips[i] = CompassCenter + (visible ? delta : Vector2.zero);
            button.style.left = tips[i].x - 10;
            button.style.top = tips[i].y - 10;
            if (axis.z < 0) button.BringToFront();
        }
        cube.BringToFront();
        viewMode.text = T(orthographic ? "正交" : "透视");
        viewMenu.text = T(aligned < 0 ? "自由视角" : ViewNames[aligned]) + " ▾";
        compass.MarkDirtyRepaint();
    }

    private void DrawCompass(MeshGenerationContext ctx)
    {
        var pen = ctx.painter2D;
        for (int i = 0; i < tips.Length; ++i)
        {
            if (tips[i] == CompassCenter) continue;
            pen.strokeColor = i < 3 ? AxisColors[i] : new Color(.76f,.78f,.81f,.85f);
            pen.lineWidth = 2;
            pen.BeginPath(); pen.MoveTo(CompassCenter); pen.LineTo(tips[i]); pen.Stroke();
        }
        Vector2 Point(Vector3 p) => CompassCenter + new Vector2(p.x,-p.y) * 7.5f;
        for (int i = 0; i < 3; ++i)
        {
            var normal = basis[i];
            if (Mathf.Abs(normal.z) < .0001f) continue;
            var c = normal.z > 0 ? -normal : normal;
            var a = basis[(i+1)%3]; var b = basis[(i+2)%3];
            pen.BeginPath(); pen.MoveTo(Point(c-a-b)); pen.LineTo(Point(c+a-b));
            pen.LineTo(Point(c+a+b)); pen.LineTo(Point(c-a+b)); pen.ClosePath();
            pen.fillColor = Color.Lerp(new Color(.48f,.53f,.61f),Color.white,-c.z);
            pen.Fill(); pen.lineWidth = 1; pen.strokeColor = new Color(.13f,.15f,.19f,.88f); pen.Stroke();
        }
    }
}
#endif
