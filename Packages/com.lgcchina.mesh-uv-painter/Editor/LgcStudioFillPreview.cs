#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.UIElements;

internal sealed partial class LgcStudioCanvas
{
    // 与 StartPaint 共用同一份像素连通区域、边界扩展和权限。只在换岛时上传，不进入文档。
    private Texture2D fillPreview;
    private int hoverIsland, hoverTwin;
    private bool IslandTool => tool()=="填充" && Choice("fill-scope", "按UV边界");
    private bool CanHighlight => !Projecting && capture<0 && IslandTool && doc!=null && target?.Mesh &&
        doc.Editable && doc.Current.Art?.Projection==null && doc.Current.Art?.IsText!=true && !CanAdjustAxis && Number("fill-opacity")>0;

    private void ConfigureFill()
    {
        viewport.FillActive=()=>tool()=="填充";
        viewport.FillHover=()=>CanHighlight;
        viewport.OnFillHover=uv=>HoverFill(Vector2.Scale(uv,new Vector2(doc.Width,doc.Height)));
        viewport.ClearHover=ClearFillHover;
        viewport.FillMask=()=>hoverIsland>0 ? fillPreview : null;
        viewport.OnFill=uv=>
        {
            if (capture>=0 || !PixelWritable()) return;
            ApplyTransform(); FlushBoundary();
            if (PixelWritable()) StartPaint(Vector2.Scale(uv,new Vector2(doc.Width,doc.Height)));
            Repaint();
        };
        foreach (var option in options.Q("fill-scope").Query<Button>().ToList()) option.clicked+=ClearFillHover;
    }

    private void ClearFillHover()
    {
        if (hoverIsland==0) return;
        hoverIsland=hoverTwin=0;
        Repaint();
    }

    private void ReleaseFillPreview()
    {
        ClearFillHover();
        if (fillPreview) UnityEngine.Object.DestroyImmediate(fillPreview);
        fillPreview=null;
    }

    private void HoverFill(Vector2 point)
    {
        if (!CanHighlight || point.x<0 || point.y<0 || point.x>doc.Width || point.y>doc.Height)
        { ClearFillHover(); return; }
        EnsureMask(Expansion);
        int seed=Math.Min((int)point.y,doc.Height-1)*doc.Width+Math.Min((int)point.x,doc.Width-1);
        var ids=mask.Id;
        int id=ids[seed];
        bool Allowed(int index) => (selection==null || selection[index]) && CanPaintUV(index);
        if (id<=0 || !Allowed(seed)) { ClearFillHover(); return; }
        int opposite=MirrorEnabled ? MirrorPixel(seed) : -1;
        int twin=opposite>=0 && Allowed(opposite) ? ids[opposite] : 0;
        if (id==hoverIsland && twin==hoverTwin) return;
        if (!fillPreview)
            fillPreview=new Texture2D(doc.Width,doc.Height,TextureFormat.Alpha8,false,true)
            {
                name="LGC UV Fill Hover", hideFlags=HideFlags.HideAndDontSave,
                filterMode=FilterMode.Point, wrapMode=TextureWrapMode.Clamp
            };
        var data=fillPreview.GetPixelData<byte>(0);
        for (int i=0;i<ids.Length;i++)
            data[i]=(byte)((ids[i]==id || twin>0 && ids[i]==twin) && Allowed(i) ? 255 : 0);
        fillPreview.Apply(false,false);
        hoverIsland=id; hoverTwin=twin;
        Repaint();
    }
}

internal sealed partial class LgcStudioViewport
{
    public Func<bool> FillActive, FillHover;
    public Func<Texture2D> FillMask;
    public Action<Vector2> OnFillHover, OnFill;
    public Action ClearHover;
    private bool FillHit(Vector2 point,out Vector2 uv)
    {
        uv=default;
        return contentRect.Contains(point) && target?.Valid==true && PickSurface(point,out _,out uv) &&
            uv.x>=0 && uv.x<=1 && uv.y>=0 && uv.y<=1;
    }
    private void HoverSurface(Vector2 point,bool alt)
    {
        if (Active && pointer<0 && !alt && !Projecting && FillHover?.Invoke()==true && FillHit(point,out var uv))
            OnFillHover(uv);
        else ClearHover?.Invoke();
    }
}
#endif
