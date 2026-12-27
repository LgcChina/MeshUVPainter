#if UNITY_EDITOR
using System;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using ColorField = UnityEditor.UIElements.ColorField;
using Trace = LgcStudioProjector.BrushTrace;

internal sealed partial class LgcStudioViewport
{
    public float StrokeSmoothing;
    public Func<int> Diameter;
    public Func<bool> PrepareStroke;
    public Action<LgcStudioProjector,Vector2,Vector2,float> PaintSegment;
    public Action FinishModelStroke;
    private bool painting;
    private Vector2 ringCenter;
    private bool ringVisible;
    private readonly VisualElement brushRing=new VisualElement { pickingMode=PickingMode.Ignore };
    private int BrushDiameter() => !Projecting && Active ? Diameter?.Invoke() ?? 0 : 0;
    public void RefreshBrushRing() => brushRing.MarkDirtyRepaint();
    private void BuildBrushRing()
    {
        brushRing.style.position=Position.Absolute;
        brushRing.style.top=brushRing.style.bottom=brushRing.style.left=brushRing.style.right=0;
        Add(brushRing);
        RegisterCallback<PointerLeaveEvent>(_=> { ringVisible=false; RefreshBrushRing(); });
        brushRing.generateVisualContent+=ctx=>
        {
            if (!ringVisible || pointer>=0 && !painting) return;
            float size=BrushDiameter();
            if (size<=0) return;
            var pen=ctx.painter2D;
            for (int i=0;i<2;i++)
            {
                pen.lineWidth=i==0 ? 3 : 1;
                pen.strokeColor=i==0 ? new Color(0,0,0,.7f) : Color.white;
                pen.BeginPath(); pen.Arc(ringCenter-brushRing.layout.position,size*.5f,Angle.Degrees(0),Angle.Degrees(360)); pen.Stroke();
            }
        };
    }
    private void UpdateBrushRing(Vector2 point,bool alt)
    {
        if (!ringVisible && BrushDiameter()==0) return;
        ringVisible=!alt && contentRect.Contains(point); ringCenter=point; RefreshBrushRing();
    }
    private bool BeginModelStroke(Vector2 point)
    {
        if (target?.Valid!=true || !Pick(point,out _) || PrepareStroke?.Invoke()!=true) return false;
        last=point; PaintTo(point);
        return true;
    }
    private void PaintTo(Vector2 point)
    {
        float pixelsPerUnit=orthographic ? 1/Units : Mathf.Max(1,contentRect.height)/(2*Slope);
        PaintSegment(Projector(rotation,Eye,orthographic),RayPoint(last),RayPoint(point),pixelsPerUnit);
    }
}

internal sealed partial class LgcStudioCanvas
{
    private bool modelStroke,hasInk;
    private Trace trace;
    private int strokeMargin;
    private bool PenTool => tool()=="画笔" || tool()=="橡皮";
    private void ConfigureModelBrush()
    {
        viewport.Diameter=()=>PenTool && doc!=null && doc.Current.Art?.Projection==null ? Number(tool()=="橡皮" ? "eraser-size" : "brush-size") : 0;
        viewport.PrepareStroke=PrepareStroke;
        viewport.PaintSegment=PaintSegment;
        viewport.FinishModelStroke=FinishModelStroke;
        options.Q<LgcStudioNumber>("brush-size").Changed+=_=>viewport.RefreshBrushRing();
        options.Q<LgcStudioNumber>("eraser-size").Changed+=_=>viewport.RefreshBrushRing();
    }
    public void SyncModelBrush()
    {
        options.Q("eraser-mode").style.display=ModelOnly ? DisplayStyle.None : DisplayStyle.Flex;
        viewport.RefreshBrushRing();
    }
    private bool PrepareStroke()
    {
        if (Projecting || capture>=0 || !PenTool || !PixelWritable()) return false;
        ApplyTransform(); FlushBoundary();
        if (!PixelWritable()) return false;
        erase=tool()=="橡皮"; symmetric=reflecting=false;
        alphaLock=!erase && Checked("锁定透明像素");
        initial=doc.Current.Pixels;
        if ((erase || alphaLock) && initial==null) { bar.ShowFeedback("当前图层没有可绘制的像素"); return false; }
        color=options.Q<ColorField>("brush-color").value;
        string prefix=erase ? "eraser" : "brush";
        opacity=Number(prefix+"-opacity")*.01f;
        if (opacity<=0) { initial=null; return false; }
        strokeMargin=ExportMargin;
        if (HasUVRules || strokeMargin!=0) EnsureMask(strokeMargin,strokeMargin>0);
        if (strength==null) strength=new byte[doc.Width*doc.Height];
        else Array.Clear(strength,0,strength.Length);
        viewport.StrokeSmoothing=Number(prefix+"-smooth")*.01f;
        float diameter=Number(prefix+"-size");
        trace=new Trace(doc.Height,strength) { Radius=diameter*.5f,Opacity=opacity,
            Feather=Mathf.Max(1,diameter*.5f*(1-Number(prefix+"-hardness")*.01f)) };
        modelStroke=true; hasInk=false;
        return true;
    }
    private void PaintSegment(LgcStudioProjector source,Vector2 from,Vector2 to,float pixelsPerUnit)
    {
        trace.PixelsPerUnit=pixelsPerUnit;
        var area=source.Paint(trace,from,to,selection,editableUV,strokeMargin<0 ? mask.Id : null);
        if (area.width==0) return;
        // 射线未命中或整笔处于保护区时不产生空历史，也不破坏盖印的编辑联动。
        void Apply(int i)
        {
            if ((alphaLock || erase) && initial[i].a==0) return;
            if (!hasInk)
            {
                if (doc.Current.Art!=null) bar.ShowFeedback("已转为像素图层，可撤销恢复盖印联动");
                doc.BeginPixels(); hasInk=true; linePixels=null;
            }
            PaintPixel(i,strength[i],doc.Current.Pixels);
        }
        foreach (var band in trace.Changes) foreach (int i in band) Apply(i);
        if (strokeMargin>0) area=mask.PadStroke(strength,area,selection,Apply);
        if (!hasInk) return;
        doc.Refresh(area); Repaint();
        if (bar.Live) SceneView.RepaintAll();
    }
    private void FinishModelStroke()
    {
        modelStroke=false; trace=null; initial=null;
        if (hasInk) doc.EndPixels();
        hasInk=false; Repaint();
    }
}
#endif
