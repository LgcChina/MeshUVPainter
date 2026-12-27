#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;
using Stamp = LgcStudioDocument.Stamp;
using ColorField = UnityEditor.UIElements.ColorField;

internal sealed partial class LgcStudioCanvas
{
    private Action<Stamp,bool,string> projectText;
    private TextField textInput;
    private DropdownField textFont;
    private ColorField textColor;
    private LgcStudioNumber textSize;

    public void ConfigureText()
    {
        textInput = options.Q<TextField>("text-value");
        textFont = options.Q<DropdownField>("text-font");
        textColor = options.Q<ColorField>("text-color");
        textSize = options.Q<LgcStudioNumber>("text-size");
        options.Q<Button>("新建文字图层").clicked += () => EditText(true);
        options.Q<Button>("更新当前文字").clicked += () => EditText(false);
    }

    public void SyncText()
    {
        if (textInput == null) return;
        var stamp = doc?.Current.Art;
        options.Q<Button>("更新当前文字").SetEnabled(stamp?.IsText == true && doc.Editable);
        if (stamp?.IsText != true) return;
        textInput.SetValueWithoutNotify(stamp.Text);
        if (textFont.choices.Contains(stamp.FontName)) textFont.SetValueWithoutNotify(stamp.FontName);
        textSize.Value = stamp.FontSize;
        textColor.SetValueWithoutNotify(stamp.Ink);
    }

    public void EditPattern(Stamp stamp, bool create, string title, string path)
    {
        FinishOperation();
        if (doc == null || create && !doc.CanAdd) return;
        if (create)
        {
            stamp.Center = new Vector2(doc.Width, doc.Height) * .5f;
            var natural = new Vector2(stamp.Width, stamp.Height);
            // 限制初始显示大小，而非先把可编辑原图缩到画布的三分之一。
            stamp.Size = natural * Mathf.Min(1, Mathf.Max(1, Mathf.Min(doc.Width,doc.Height)/3) / (float)Mathf.Max(stamp.Width,stamp.Height));
            stamp.Axis = new Vector2(axisOrigin.x, doc.Height - axisOrigin.y);
            stamp.Normal = new Vector2(axisNormal.x, -axisNormal.y);
            stamp.Mirror = MirrorEnabled;
            stamp.ReflectImage = Checked("镜像素材方向");
            stamp.Angle = 0;
            stamp.FlipX = stamp.FlipY = false;
        }
        else
        {
            var old = doc.Current.Art;
            if (!Writable() || old == null || old.IsText) return;
            stamp.Center = old.Center;
            float factor = Mathf.Max(old.Width,old.Height)/(float)Mathf.Max(stamp.Width,stamp.Height);
            stamp.Size = Vector2.Scale(new Vector2(stamp.Width,stamp.Height)*factor,new Vector2(old.Size.x/old.Width,old.Size.y/old.Height));
            stamp.Axis = old.Axis; stamp.Normal = old.Normal;
            stamp.Mirror = old.Mirror; stamp.ReflectImage = old.ReflectImage;
            stamp.Angle = old.Angle; stamp.FlipX = old.FlipX; stamp.FlipY = old.FlipY;
        }
        PaintArt(stamp, create, title, path);
    }

    private void PaintArt(Stamp stamp, bool create, string title = null, string path = null)
    {
        if (create)
        {
            ClearSelection();
            Reset();
        }
        InvalidateBox();
        art = stamp;
        box = new Rect(stamp.Center - new Vector2(stamp.Width, stamp.Height)*.5f, new Vector2(stamp.Width, stamp.Height));
        RestorePose();
        RenderStamp(true, create);
        var image = draft;
        draft = null;
        InvalidateBox();
        if (create) doc.AddArt(image, stamp, title ?? LgcStudioLocale.T("文本") + " · " + stamp.Text.Replace('\n',' '), path);
        else doc.ChangeArt(stamp, image, title != null, path);
        SyncText();
        host.Focus();
    }

    private void EditText(bool create)
    {
        if (doc == null) { Writable(); return; }
        if (!create && (!Writable() || doc.Current.Art?.IsText != true)) return;
        if (create && !doc.CanAdd) { bar.ShowFeedback("已达到当前尺寸的图层上限"); return; }
        var message = textInput.value.Replace("\r","").Replace("\t","    ");
        if (string.IsNullOrWhiteSpace(message)) { bar.ShowFeedback("请输入文字"); return; }
        try
        {
            FinishOperation();
            var old = create ? null : doc.Current.Art;
            if (!create && old?.IsText != true) return;
            var stamp = new Stamp
            {
                Text = message, FontName = textFont.value, FontSize = textSize.Value, Ink = textColor.value, Tint = 100,
                Axis = new Vector2(axisOrigin.x,doc.Height-axisOrigin.y), Normal = new Vector2(axisNormal.x,-axisNormal.y),
                Center = new Vector2(doc.Width,doc.Height)*.5f, Mirror = MirrorEnabled, ReflectImage = Checked("镜像素材方向")
            };
            DrawLetters(stamp);
            stamp.Size = new Vector2(stamp.Width,stamp.Height);
            if (old != null)
            {
                stamp.Center = old.Center;
                stamp.Axis = old.Axis; stamp.Normal = old.Normal; stamp.Alpha = old.Alpha;
                stamp.FlipX = old.FlipX; stamp.FlipY = old.FlipY; stamp.Angle = old.Angle;
                stamp.Mirror = old.Mirror; stamp.ReflectImage = old.ReflectImage;
                stamp.Size = Vector2.Scale(stamp.Size,new Vector2(old.Size.x/old.Width,old.Size.y/old.Height));
            }
            if (create ? In3D : old.Projection!=null)
            {
                string title = create ? LgcStudioLocale.T("文本")+" · "+message.Replace('\n',' ') : doc.Current.Name;
                projectText(stamp,create,title);
                return;
            }
            PaintArt(stamp,create);
        }
        catch (Exception ex) { bar.ShowFeedback(LgcStudioLocale.T("文字生成失败") + " · " + ex.Message); }
    }

    // 复制动态字体图集覆盖率，工程保留光栅副本，无须在接收机器安装原字体也能显示。
    private static void DrawLetters(Stamp stamp)
    {
        int size = stamp.FontSize;
        var font = Font.CreateDynamicFontFromOSFont(stamp.FontName, size);
        if (!font) throw new InvalidOperationException(stamp.FontName);
        try
        {
            font.RequestCharactersInTexture(stamp.Text.Replace("\n",""),size);
            var layout = new List<(CharacterInfo glyph,int x,int y)>();
            int x = 0, y = 0, minX = 0, maxX = 0, minY = 0, maxY = 0;
            foreach (char ch in stamp.Text)
            {
                if (ch == '\n') { x = 0; y -= Mathf.Max(size, font.lineHeight); continue; }
                if (!font.GetCharacterInfo(ch,out var glyph,size)) throw new InvalidOperationException(stamp.FontName + " · " + ch);
                if (glyph.maxX > glyph.minX && glyph.maxY > glyph.minY)
                {
                    minX = Mathf.Min(minX,x+glyph.minX); maxX = Mathf.Max(maxX,x+glyph.maxX);
                    minY = Mathf.Min(minY,y+glyph.minY); maxY = Mathf.Max(maxY,y+glyph.maxY);
                    layout.Add((glyph,x,y));
                }
                x += glyph.advance;
            }
            int w = stamp.Width = maxX-minX, h = stamp.Height = maxY-minY;
            if (w<1 || h<1 || w>8192 || h>8192 || w*h>16777216)
                throw new InvalidOperationException(LgcStudioLocale.T("尺寸超出范围"));
            Texture atlas = font.material.mainTexture;
            int aw = atlas.width, ah = atlas.height;
            var alpha = LgcStudioDocument.ReadSource(atlas,aw,ah);
            var pixels = stamp.Image = new Color32[w*h];
            foreach (var item in layout)
            {
                var glyph = item.glyph;
                int a = glyph.maxX-glyph.minX, b = glyph.maxY-glyph.minY;
                var originUV = glyph.uvBottomLeft;
                var du = (glyph.uvBottomRight-originUV)/a;
                var dv = (glyph.uvTopLeft-originUV)/b;
                for (int j = 0; j < b; ++j)
                    for (int i = 0; i < a; ++i)
                    {
                        var uv = originUV + du*(i+.5f) + dv*(j+.5f);
                        int index = (item.y+glyph.minY-minY+j)*w + item.x+glyph.minX-minX+i;
                        byte coverage = alpha[Mathf.Clamp((int)(uv.y*ah),0,ah-1)*aw + Mathf.Clamp((int)(uv.x*aw),0,aw-1)].a;
                        if (coverage > pixels[index].a) pixels[index] = new Color32(255,255,255,coverage);
                    }
            }
            if (!Array.Exists(pixels,c => c.a > 0)) throw new InvalidOperationException(stamp.FontName);
        }
        finally { UnityEngine.Object.DestroyImmediate(font); }
    }
}
#endif
