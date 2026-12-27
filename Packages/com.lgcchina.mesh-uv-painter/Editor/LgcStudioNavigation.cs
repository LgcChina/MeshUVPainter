#if UNITY_EDITOR
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEngine.UIElements;

internal sealed partial class LgcStudioViewport
{
    private const float Fov = 45f, Slope = .41421356237f;
    private bool orthographic;
    private float distance;
    private float halfHeight => distance * Slope;
    // 正交缩放只改变画幅，眼点沿观察轴始终留在归一化模型之外，近看也不会切开模型。
    private Vector3 Eye
    {
        get
        {
            var forward = rotation * Vector3.forward;
            return pivot - forward * (orthographic ? 1f + Vector3.Dot(pivot, forward) : distance);
        }
    }
    private Vector2 RayPoint(Vector2 point)
    {
        var d = point - contentRect.center;
        return new Vector2(d.x,-d.y) * (orthographic ? Units : 2*Slope / Mathf.Max(1,contentRect.height));
    }
    private bool flying, dolly;
    private readonly HashSet<KeyCode> keys = new HashSet<KeyCode>();
    private double previousTime;
    private IVisualElementScheduledItem flight;
    private float speed = 1;
    private Vector3 orbitCenter;
    private readonly Label speedLabel = new Label { name = "flight-speed", pickingMode = PickingMode.Ignore };
    private IVisualElementScheduledItem hideSpeed;
    private bool shiftAtStart;
    private bool Boosted => shiftAtStart || keys.Contains(KeyCode.LeftShift) || keys.Contains(KeyCode.RightShift);
    private float FlightSpeed => speed * (Boosted ? 3f : 1f);

    private void UpdateSpeedLabel()
    {
        speedLabel.text = $"{LgcStudioLocale.T("移速")}  {FlightSpeed:0.00}×" + (Boosted ? "  ·  Shift" : "");
        speedLabel.EnableInClassList("boosted", Boosted);
    }

    private void ShowSpeedLabel()
    {
        UpdateSpeedLabel();
        speedLabel.style.display = DisplayStyle.Flex;
        if (hideSpeed == null) hideSpeed = schedule.Execute(HideSpeedLabel);
        hideSpeed.ExecuteLater(850);
    }

    private void HideSpeedLabel()
    {
        hideSpeed?.Pause();
        speedLabel.style.display = DisplayStyle.None;
    }

    private void StartFlight(bool shift)
    {
        flying = true;
        shiftAtStart = shift;
        HideSpeedLabel();
        previousTime = EditorApplication.timeSinceStartup;
        flight = schedule.Execute(Fly).Every(12);
    }

    public bool NavigationKey(KeyCode key, bool down)
    {
        if (!flying) return false;
        switch (key)
        {
            case KeyCode.W: case KeyCode.A: case KeyCode.S: case KeyCode.D:
            case KeyCode.Q: case KeyCode.E:
                if (down) keys.Add(key); else keys.Remove(key);
                return true;
            case KeyCode.LeftShift: case KeyCode.RightShift:
                bool boosted = Boosted;
                if (down) keys.Add(key);
                else { keys.Remove(key); shiftAtStart = false; }
                if (boosted != Boosted && speedLabel.style.display.value == DisplayStyle.Flex) UpdateSpeedLabel();
                return true;
            default: return false;
        }
    }

    private void Fly()
    {
        double now = EditorApplication.timeSinceStartup;
        float dt = Mathf.Clamp((float)(now-previousTime),0,.06f);
        previousTime = now;
        if (!Active || !flying || keys.Count == 0) return;
        float Key(KeyCode k) => keys.Contains(k) ? 1 : 0;
        float forward = Key(KeyCode.W)-Key(KeyCode.S), up = Key(KeyCode.E)-Key(KeyCode.Q);
        if (orthographic && forward != 0)
            distance = Mathf.Clamp(distance * Mathf.Exp(-forward * FlightSpeed * dt), .002f, 40f);
        Vector3 direction = rotation * new Vector3(Key(KeyCode.D)-Key(KeyCode.A),0,orthographic ? 0 : forward) +
            (orthographic ? rotation * Vector3.up : Vector3.up) * up;
        var step = direction.normalized * (FlightSpeed * dt * Mathf.Clamp(distance*.65f,.025f,.7f));
        if ((pivot + step).sqrMagnitude < 2500) pivot += step;
        Invalidate();
    }

    private void StopFlight()
    {
        dolly = false;
        if (!flying) return;
        flying = shiftAtStart = false;
        keys.Clear();
        flight?.Pause(); flight = null;
        HideSpeedLabel();
    }

    // 导航只拾取一个点，不为每一帧相机运动重建投影栅格。
    private bool Pick(Vector2 point, out Vector3 hit)
        => PickSurface(point, out hit, out _);

    private bool PickSurface(Vector2 point, out Vector3 hit, out Vector2 uv)
    {
        return CastSurface(RayPoint(point),rotation,Eye,orthographic,out hit,out uv)>=0;
    }

    private int CastSurface(Vector2 ray,Quaternion turn,Vector3 eye,bool ortho,out Vector3 hit,out Vector2 uv)
    {
        uv=default; int face=-1;
        Vector3 dir=turn*(ortho ? Vector3.forward : new Vector3(ray.x,ray.y,1));
        if (ortho) eye+=turn*new Vector3(ray.x,ray.y,0);
        float depth = LgcStudioProjector.Far;
        for (int i=0; i<faces.Length; i+=3)
        {
            var a = vertices[faces[i]];
            var b = vertices[faces[i+1]]-a; var c = vertices[faces[i+2]]-a;
            var h = Vector3.Cross(dir,c);
            float det = Vector3.Dot(b,h);
            if (det <= 1e-14f) continue;
            var v = eye-a; float u = Vector3.Dot(v,h);
            if (u < 0 || u > det) continue;
            var q = Vector3.Cross(v,b); float t = Vector3.Dot(dir,q);
            if (t < 0 || t + u > det) continue;
            float z = Vector3.Dot(c,q)/det;
            if (z <= LgcStudioProjector.Near || z >= depth) continue;
            depth = z; face=i/3;
            // u、t 在相交测试中仍是行列式分子，插值前必须转回重心权重。
            u/=det; t/=det;
            var coords = target.UV;
            uv = coords[faces[i]] * (1-u-t) + coords[faces[i+1]] * u + coords[faces[i+2]] * t;
        }
        hit = eye + dir * depth;
        return face;
    }

    private void CenterDepth(Vector3 hit)
    {
        if (orthographic)
        {
            var forward = rotation * Vector3.forward;
            pivot += forward * Vector3.Dot(hit - pivot,forward);
            return;
        }
        Vector3 eye = Eye;
        distance = Mathf.Clamp(Vector3.Dot(hit-eye,rotation*Vector3.forward),.002f,60f);
        pivot = eye + rotation * Vector3.forward * distance;
    }

    private void Look(Vector2 delta)
    {
        var eye = Eye;
        float pitch = Mathf.DeltaAngle(0,rotation.eulerAngles.x);
        float next = Mathf.Clamp(pitch + delta.y * .25f,-89.9f,89.9f);
        var turn = Quaternion.Euler(next,rotation.eulerAngles.y + delta.x * .25f,0);
        if (flying)
        {
            if (!orthographic) pivot = eye + turn * Vector3.forward * distance;
        }
        else pivot = orbitCenter + turn * Quaternion.Inverse(rotation) * (pivot-orbitCenter);
        rotation = turn;
    }
}

internal sealed partial class LgcStudioCanvas
{
    public bool NavigationKey(KeyCode key,bool down) => viewport?.NavigationKey(key,down) == true;
}
#endif
