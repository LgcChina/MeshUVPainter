#if UNITY_EDITOR
using System;
using UnityEngine;
using static LgcStudioLocale;
using Object = UnityEngine.Object;

internal sealed partial class LgcStudioDocument
{
    private static bool SamePixel(Color32 a,Color32 b) => a.r==b.r && a.g==b.g && a.b==b.b && a.a==b.a;
    private bool Included(int k,int scope) => scope==1 ? k==Index : !Layers[k].Hidden && (scope!=2 || k!=Layers.Count-1);
    public bool HasExportArt(int scope)
    {
        for (int k=0;k<Layers.Count;++k) if (Included(k,scope) && Layers[k].Art!=null) return true;
        return false;
    }

    // 逐层计算并立即合成，内存不随高清图层数线性增大。绝不替换当前工程的像素或历史。
    public byte[] SourcePng(int scope,int background,Vector2Int size,LgcStudioTarget target,int margin)
    {
        int w=size.x,h=size.y;
        ValidateSize(w,h);
        var full=new RectInt(0,0,w,h);
        var scale=new Vector2(w/(float)Width,h/(float)Height);
        var result=new Color32[w*h];
        Mesh temp=null;
        Texture2D texture=null;
        Vector3[] vertices=null; int[] faces=null;
        LgcStudioMask nativeMask=null, exportMask=null;
        var error=T("请绑定原模型或关闭高清重绘");
        Color32[] Draw(Stamp stamp, bool large)
        {
            int width=large?w:Width,height=large?h:Height;
            var p=stamp.Projection;
            if (p==null)
            {
                if (large)
                {
                    stamp.Center=Vector2.Scale(stamp.Center,scale); stamp.Size=Vector2.Scale(stamp.Size,scale);
                    stamp.Axis=Vector2.Scale(stamp.Axis,scale);
                }
                return LgcStudioCanvas.RenderSource(stamp,width,height);
            }
            if (target?.Valid!=true || p.Slot!=target.Slot || p.Layout!=target.LayoutKey() ||
                p.VertexCount!=target.UV.Length || target.Shared && p.CurrentOnly!=target.CurrentOnly)
                throw new InvalidOperationException(error);
            if (!temp)
            {
                temp=new Mesh { hideFlags=HideFlags.HideAndDontSave };
                LgcStudioViewport.BuildModel(target,target.Active,temp,out vertices,out faces);
            }
            int padding=large ? Mathf.RoundToInt(margin*Mathf.Max(scale.x,scale.y)) : margin;
            var mask=large?exportMask:nativeMask;
            if (padding!=0 && mask==null)
            {
                mask=new LgcStudioMask(target,width,height);
                mask.Build(target.Active,Mathf.Clamp(padding,-128,128),null,null,padding>0);
                if (large) exportMask=mask; else nativeMask=mask;
            }
            var projector=new LgcStudioProjector(vertices,faces,target.UV,p.Rotation,p.Eye,width,height,p.OrthoSize>0);
            var data=new Color32[width*height];
            var area=projector.Raster(stamp,data,null,null,padding<0?mask.Id:null);
            if (area.width==0 && large && stamp.Alpha>0) throw new InvalidOperationException(error);
            mask?.PadProjection(data,area,null);
            return data;
        }
        try
        {
            for (int k=Layers.Count-1;k>=0;--k)
            {
                var layer=Layers[k];
                if (!Included(k,scope) || layer.Opacity==0) continue;
                var low=LayerImage(layer);
                if (low==null) continue;
                Color32[] high=null,reference=null;
                if (layer.Art!=null)
                {
                    // 原分辨率复算结果与已保存像素不一致时，以已保存的局部为准。
                    // 这包括曾被选区、隐藏面、UV 保护排除的像素；不能在导出时重新印回来。
                    reference=Draw(layer.Art.Copy(),false);
                    high=Draw(layer.Art.Copy(),true);
                    if (layer.Gradient!=null)
                    {
                        var ramp=layer.Gradient.Copy();
                        ramp.Start=Vector2.Scale(ramp.Start,scale); ramp.End=Vector2.Scale(ramp.End,scale);
                        ramp.Axis=Vector2.Scale(ramp.Axis,scale);
                        if (ramp.Coverage!=null)
                        {
                            ramp.Coverage=new byte[(w*h+3)/4];
                            for (int i=0;i<w*h;++i) ramp.Restrict(i,layer.Gradient.Access((int)((i/w+.5f)/scale.y)*Width+(int)((i%w+.5f)/scale.x)));
                        }
                        ramp.Render(high,high,w,full);
                    }
                }
                Rows(full,y=>
                {
                    float sy=(y+.5f)/scale.y; int row=(int)sy*Width;
                    for (int x=0,i=y*w;x<w;++x,++i)
                    {
                        float sx=(x+.5f)/scale.x;
                        int src=row+(int)sx;
                        Color32 c=high==null ? Sample(low,Width,Height,sx-.5f,sy-.5f) :
                            SamePixel(reference[src],layer.Pixels[src]) ? high[i] : low[src];
                        if (c.a!=0) result[i]=Over(result[i],c,layer.Opacity*.01f,layer.Mode);
                    }
                });
            }
            if (background!=0)
            {
                Color32 bg=background==1?Color.white:Color.black;
                Rows(full,y=> { for (int i=y*w,end=i+w;i<end;++i) result[i]=Over(bg,result[i],1); });
            }
            texture=CreateTexture(w,h);
            texture.SetPixels32(result);
            return texture.EncodeToPNG();
        }
        finally
        {
            if (texture) Object.DestroyImmediate(texture);
            if (temp) Object.DestroyImmediate(temp);
        }
    }
}
#endif
