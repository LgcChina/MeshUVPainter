#if UNITY_EDITOR
using System;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UIElements;
using static LgcStudioLocale;

internal sealed partial class LgcStudioSettingsDialog
{
    private static readonly string[] SponsorUrls =
    {
        "https://vrc.lvgc.cn/cloud/?action=raw&key=private%2FLGC%E7%BD%91%E6%A0%BCUV%E7%BB%98%E7%94%BB%E5%B7%A5%E5%85%B7%E8%B5%9E%E5%8A%A9%E5%90%8D%E5%8D%95.txt",
        "https://raw.githubusercontent.com/LgcChina/MeshUVPainter/refs/heads/main/LGC%E7%BD%91%E6%A0%BCUV%E7%BB%98%E7%94%BB%E5%B7%A5%E5%85%B7%E8%B5%9E%E5%8A%A9%E5%90%8D%E5%8D%95"
    };
    private UnityWebRequest sponsorRequest;
    private Texture2D sponsorTexture;

    private void Sponsor()
    {
        cancel.style.display = DisplayStyle.None;
        confirm.text = T("关闭");
        var scroll = new ScrollView(ScrollViewMode.Vertical) { name = "sponsor-scroll" };
        var names = new Label(T("正在加载赞助名单…")) { name = "sponsor-names", enableRichText = false };
        scroll.Add(names);
        body.Add(scroll);
        var slogan = Note("sponsor-line", "");
        slogan.enableRichText = false;
        slogan.style.display = DisplayStyle.None;
        var codes = new VisualElement { name = "sponsor-codes" };
        body.Add(codes);
        var image = new Image { name = "sponsor-image", scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
        if (ReadSponsorImage())
        {
            image.image = sponsorTexture;
            codes.Add(image);
        }
        else codes.Add(new Label(T("赞助图片无法读取")));
        void Layout(float height)
        {
            float available = Mathf.Max(170, height * .95f - 150);
            float listHeight = Mathf.Clamp(available * .28f, 58, 166);
            float imageHeight = Mathf.Min(available - listHeight, 420);
            scroll.style.height = listHeight;
            codes.style.height = image.style.height = imageHeight;
            if (sponsorTexture) image.style.width = imageHeight * sponsorTexture.width / sponsorTexture.height;
        }
        Layout(resolvedStyle.height > 0 ? resolvedStyle.height : 360);
        EventCallback<GeometryChangedEvent> resize = e => Layout(e.newRect.height);
        RegisterCallback(resize);
        codes.RegisterCallback<DetachFromPanelEvent>(_ => UnregisterCallback(resize));
        LoadSponsors(names, slogan, 0);
    }

    // 直接解码整张原始 JPEG，避免 Unity 的非二次幂导入设置改变图片比例。
    private bool ReadSponsorImage()
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(Path.Combine(SponsorFolder(), "icon", "赞助二维码.jpeg"));
            sponsorTexture = new Texture2D(2, 2, TextureFormat.RGBA32, false)
                { name = "赞助二维码", hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
            if (sponsorTexture.LoadImage(bytes, true)) return true;
        }
        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is UnityException)
        {
            Debug.LogWarning(T("赞助图片无法读取") + " · " + e.Message);
        }
        ReleaseSponsorImage();
        return false;
    }

    private void ReleaseSponsorImage()
    {
        if (sponsorTexture) UnityEngine.Object.DestroyImmediate(sponsorTexture);
        sponsorTexture = null;
    }

    internal void StopSponsorRequest()
    {
        ReleaseSponsorImage();
        var pending = sponsorRequest;
        sponsorRequest = null;
        if (pending == null) return;
        pending.Abort();
        pending.Dispose();
    }

    // 主、备用地址共用格式。只识别独占一行的标记，兼容中英文引号和旧版纯名单。
    internal static string ParseSponsors(string value, out string slogan)
    {
        slogan = "";
        var lines = value.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        int count = 0;
        foreach (string raw in lines)
        {
            string line = raw.Trim();
            if (line.Length >= 4 && line.StartsWith("【《", StringComparison.Ordinal) &&
                line.EndsWith("》】", StringComparison.Ordinal))
            {
                string text = line.Substring(2, line.Length - 4).Trim();
                if (text.Length >= 2 && (text[0] == '“' || text[0] == '"') &&
                    (text[text.Length - 1] == '”' || text[text.Length - 1] == '"'))
                    text = text.Substring(1, text.Length - 2).Trim();
                slogan = text;
            }
            else lines[count++] = raw;
        }
        return string.Join("\n", lines, 0, count).Trim();
    }

    private string SponsorFolder()
    {
        var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(scriptPath);
        return package == null ? Path.GetDirectoryName(scriptPath) : Path.Combine(package.resolvedPath, "Editor");
    }

    // 只响应当前打开的赞助页，关闭、切页和脚本重载均释放进行中的请求。
    private void LoadSponsors(Label names, Label slogan, int index)
    {
        if (index >= SponsorUrls.Length)
        {
            names.text = T("感谢每一位支持本工具的朋友！");
            LoadLocalSponsors(names,slogan);
            return;
        }
        UnityWebRequest request = null;
        try
        {
            request = UnityWebRequest.Get(SponsorUrls[index]);
            request.timeout = 7;
            sponsorRequest = request;
            request.SendWebRequest().completed += _ =>
            {
                if (sponsorRequest != request) return;
                sponsorRequest = null;
                string value = null;
                using (request)
                {
                    if (request.result == UnityWebRequest.Result.Success && request.downloadedBytes <= 256 * 1024)
                        value = request.downloadHandler.text?.TrimStart('\uFEFF').Trim();
                }
                if (string.IsNullOrEmpty(value) || value.StartsWith("<", StringComparison.Ordinal) ||
                    value.StartsWith("{", StringComparison.Ordinal)) LoadSponsors(names, slogan, index + 1);
                else
                {
                    names.text = ParseSponsors(value, out var line);
                    slogan.text = line;
                    slogan.style.display = line.Length == 0 ? DisplayStyle.None : DisplayStyle.Flex;
                }
            };
        }
        catch (Exception)
        {
            sponsorRequest = null;
            request?.Dispose();
            LoadSponsors(names, slogan, index + 1);
        }
    }

    // 两个在线源均不可用时保留本地名单或感谢语，二维码不依赖网络。
    private void LoadLocalSponsors(Label names, Label slogan)
    {
        try
        {
            var file = new FileInfo(Path.Combine(SponsorFolder(), "LGC网格UV绘画工具赞助名单.txt"));
            if (!file.Exists || file.Length > 256 * 1024) return;
            string text = ParseSponsors(File.ReadAllText(file.FullName), out var line);
            if (text.Length>0) names.text=text;
            slogan.text=line;
            slogan.style.display=line.Length==0 ? DisplayStyle.None : DisplayStyle.Flex;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        { names.tooltip=ex.Message; }
    }
}
#endif
