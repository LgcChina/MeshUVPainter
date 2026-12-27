#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

public sealed partial class LgcUVPainterStudioWindow
{
    // 单独记录协议修订，不随工具的小版本反复询问。阅读其他语言不改变编辑器偏好。
    private const string TermsKey = "LGC.UVStudio.Terms.Accepted.3";

    private void ShowTerms(VisualElement studio, VisualElement workspace, bool first)
    {
        if (studio.Q("terms-overlay")!=null) return;
        popup.Close();
        dock.CancelDrag();
        bar.SetEnabled(false);
        workspace.SetEnabled(false);
        var overlay=AddRegion(studio,"terms-overlay");
        overlay.AddToClassList("studio-overlay");
        var dialog=AddRegion(overlay,"terms-dialog");
        dialog.AddToClassList("studio-dialog");
        var header=AddRegion(dialog,"terms-header");
        header.AddToClassList("dialog-header");
        var heading=new Label(); header.Add(heading);
        var languages=new [] { "简体中文", "日本語", "English" };
        var language=new DropdownField(new System.Collections.Generic.List<string>(languages),Language) { name="terms-language" };
        header.Add(language);
        var scroll=new ScrollView(ScrollViewMode.Vertical) { name="terms-scroll", horizontalScrollerVisibility=ScrollerVisibility.Hidden };
        dialog.Add(scroll);
        var actions=AddRegion(dialog,"terms-actions");
        actions.AddToClassList("dialog-actions");
        actions.Add(new Label("Mesh UV Painter  ·  LGC"));
        void Dismiss()
        {
            overlay.RemoveFromHierarchy();
            workspace.SetEnabled(true);
            bar.SetEnabled(true);
            bar.Q<Button>(first ? "文件" : "设置")?.Focus();
        }
        var exit=new Button(()=>Close()) { name="terms-exit" };
        if (first) actions.Add(exit);
        var accept=new Button(()=>
        {
            if (first) EditorPrefs.SetBool(TermsKey,true);
            Dismiss();
        }) { name=first ? "terms-accept" : "terms-close" };
        accept.AddToClassList("primary");
        actions.Add(accept);
        void Render()
        {
            string Tr(string text)=>Translate(text,language.index);
            heading.text=Tr("个人小工具使用说明");
            exit.text=Tr("退出工具");
            accept.text=Tr(first ? "同意并继续" : "关闭");
            scroll.Clear();
            void Paragraph(string text)
            {
                var label=new Label(Tr(text)) { enableRichText=false };
                label.AddToClassList("terms-paragraph");
                scroll.Add(label);
            }
            Paragraph("本工具为个人开发的免费工具，仅供学习和个人使用。");
            Paragraph("使用风险自担：工具按现状提供，不保证完全稳定、准确，也不保证持续可用。使用前请备份重要数据，因使用工具造成的损失由使用者自行承担。");
            Paragraph("素材与内容合规：请确保有权使用导入的模型、字体、图片等素材；不得利用本工具生成、传播违法或侵权内容。");
            Paragraph("免费使用，禁止倒卖：本工具免费提供。未经作者许可，不得转售、收费分发、捆绑售卖或变相出售本工具及其修改版。此限制不适用于你合法创作的作品。");
            Paragraph("数据说明：仅在打开赞助页面时联网获取赞助名单，不上传你的模型、图片或绘画工程。导出的 PNG 等文件仅保存在本地设备，请自行保管。");
            Paragraph("工具可能随时更新或停止：无需提前通知。");
            Paragraph("使用提示（如工具具备相应功能）：操作前请备份原始文件，导出前核对目标路径；定时暂存仅保留一份，不能替代正式保存。");
            Paragraph("继续使用即表示你已了解并同意以上说明。");
            scroll.scrollOffset=Vector2.zero;
        }
        language.RegisterValueChangedCallback(_=>Render());
        Render();
        if (!first) overlay.RegisterCallback<KeyDownEvent>(evt=>
        {
            if (evt.keyCode!=KeyCode.Escape) return;
            evt.StopPropagation(); Dismiss();
        });
        language.Focus();
    }
}
#endif
