#if UNITY_EDITOR
using System;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;
using Stamp = LgcStudioDocument.Stamp;

internal sealed partial class LgcStudioPanels
{
    public Func<Stamp,bool,string,string,bool> ProjectAsset;
    public Action<int,int,int,int,Color> SetProjection;
    public Action<bool> FinishProjection;
    public Action ReturnToProjection, ProjectFromView;
    private readonly VisualElement viewActions = new VisualElement { name = "projection-view-actions" };

    private readonly Button restoreView = new Button { name = "projection-return", text = "返回投影视角", tooltip = "恢复原投影视角并对齐浮图" };
    private readonly VisualElement commitProjection = new VisualElement { name="project-actions" };
    private readonly Button applyProjection = new Button { name = "projection-apply", text = "确认投影" };

    public void SyncProjectionMode(bool editing, bool keepPose)
    {
        restoreView.style.display = editing ? DisplayStyle.Flex : DisplayStyle.None;
        applyProjection.text = T(keepPose ? "原位应用" : "确认投影");
        applyProjection.tooltip = T(keepPose ? "只改外观时沿用原投影；移动浮图或镜头后按新视角投影" : "按当前视角投影");
    }

    public void SyncProjectionFields(int percent, int angle)
    {
        scaleProjection.Value = percent;
        angleProjection.Value = angle;
    }

    public void EditSelectedProjection()
    {
        // 点模型回编始终沿用图层原图，不能被素材库中刚选中的其他素材替换。
        if (projecting || document?.Current.Art?.Projection == null || !document.Editable) return;
        Show("素材库");
        SyncAsset();
        var art=document.Current.Art;
        if (art.IsText) ProjectText(art.Copy(),false,document.Current.Name);
        else SubmitAsset(false,true);
    }
    private bool modelView;
    public void SetModelView(bool active3D)
    {
        modelView=active3D;
        AssetButtons();
    }
    private Action restoreAssetStyle;
    public void ProjectText(Stamp stamp,bool create,string title)
    {
        if (projecting) return;
        Show("素材库");
        int strength=tint.Value, opacity=assetAlpha.Value;
        var ink=assetColor.value;
        restoreAssetStyle=()=>
        {
            tint.Value=strength; assetAlpha.Value=opacity; assetColor.SetValueWithoutNotify(ink);
            restoreAssetStyle=null;
        };
        tint.Value=stamp.Tint; assetAlpha.Value=stamp.Alpha;
        assetColor.SetValueWithoutNotify(stamp.Ink);
        StartProjection(stamp,create,title,null);
    }
    private void StartProjection(Stamp stamp,bool create,string title,string path)
    {
        if (!ProjectAsset(stamp,create,title,path)) { restoreAssetStyle?.Invoke(); return; }
        if (create) stamp.Projection.Bilateral=mirrorNew;
        BindPose(stamp.Projection);
        SyncProjectionFields(100,Mathf.RoundToInt(stamp.Angle));
    }
    private readonly Button reproject = new Button { name = "asset-reproject", text = "编辑投影" };
    private readonly VisualElement editProjection = new VisualElement { name = "projection-options" };
    private readonly LgcStudioNumber scaleProjection = new LgcStudioNumber("projection-scale","投影大小",1,500,100,"%");
    private readonly LgcStudioNumber angleProjection = new LgcStudioNumber("projection-angle","旋转角度",-180,180,0,"°");
    private bool projecting;
    private LgcStudioDocument.ProjectionPose draftPose;
    private bool mirrorNew;
    public void ResetProjectionDefaults() => mirrorNew=false;

    public Action ProjectionOptionsChanged;
    public readonly Toggle GPUPreview=new Toggle { name="projection-gpu", text="GPU 实时预览",
        tooltip="在模型上预览，遮挡和图层混合以确认为准。关闭后仅显示浮图。" };
    private readonly Toggle bilateral = new Toggle { name="projection-symmetry", text="左右对称投影", tooltip="以模型范围中心的 X 平面镜像投影，双侧共用一个图层" };
    private readonly Foldout wrapSettings = new Foldout { name="surface-options", text="曲面参数", value=false };
    private readonly LgcStudioNumber wrapAngle = new LgcStudioNumber("surface-limit","包裹角度",1,180,180,"°");
    private readonly LgcStudioNumber conform = new LgcStudioNumber("surface-fit","曲面强度",0,100,0,"%",true)
        { tooltip="0% 为平面投影，增大后沿相连表面包裹" };
    private readonly LgcStudioNumber stretch = new LgcStudioNumber("surface-width","横向修正",25,200,100,"%");

    private void BindPose(LgcStudioDocument.ProjectionPose pose)
    {
        draftPose=pose;
        if (pose.Conform==0) pose.Curved=false;
        bilateral.SetValueWithoutNotify(pose.Bilateral);
        wrapAngle.Value=pose.WrapAngle; conform.Value=pose.Curved ? pose.Conform : 0; stretch.Value=pose.WidthPercent;
        PreviewSwitch(pose.Bilateral);
        wrapSettings.value=false;
        ProjectionOptionsChanged?.Invoke();
    }

    // 对称时自动显示两侧，退出后恢复用户自己的单侧预览偏好。
    private bool singlePreview;
    private void PreviewSwitch(bool mirror)
    {
        GPUPreview.SetValueWithoutNotify(mirror || singlePreview);
        GPUPreview.SetEnabled(!mirror);
    }
    private void AddProjectionControls(VisualElement controls)
    {
        reproject.clicked+=()=>
        {
            if (document?.Current.Art?.IsText==true) EditSelectedProjection();
            else SubmitAsset(false,true);
        };
        editProjection.Add(bilateral);
        editProjection.Add(scaleProjection);
        editProjection.Add(angleProjection);
        editProjection.Add(conform);
        wrapSettings.AddToClassList("uv-group");
        wrapSettings.Add(wrapAngle); wrapSettings.Add(stretch);
        editProjection.Add(wrapSettings);
        editProjection.Add(GPUPreview);
        GPUPreview.RegisterValueChangedCallback(e=>singlePreview=e.newValue);
        void Parameters(int _)
        {
            if (draftPose==null) return;
            draftPose.Bilateral=bilateral.value;
            draftPose.Curved=conform.Value>0;
            draftPose.Conform=conform.Value; draftPose.WrapAngle=wrapAngle.Value; draftPose.WidthPercent=stretch.Value;
            ProjectionOptionsChanged?.Invoke();
        }
        bilateral.RegisterValueChangedCallback(e =>
        {
            mirrorNew=e.newValue;
            Parameters(0);
            PreviewSwitch(e.newValue);
        });
        wrapAngle.Changed+=Parameters; conform.Changed+=Parameters; stretch.Changed+=Parameters;
        restoreView.clicked += () => ReturnToProjection();
        viewActions.Add(restoreView);
        viewActions.Add(new Button(() => ProjectFromView()) { name = "projection-from-view", text = "浮图居中", tooltip = "在当前画面中央重新定位投影" });
        editProjection.Add(viewActions);
        commitProjection.style.display=DisplayStyle.None;
        applyProjection.clicked += () => FinishProjection(true);
        commitProjection.Add(applyProjection);
        commitProjection.Add(new Button(() => FinishProjection(false)) { name = "projection-cancel", text = "取消" });
        editProjection.Add(new Label(LgcStudioViewport.PlaceTip) { name = "projection-tip" });
        controls.Add(editProjection);
        editProjection.style.display = DisplayStyle.None;
        void Adjust(int _) { if (projecting) SetProjection(scaleProjection.Value,angleProjection.Value,assetAlpha.Value,tint.Value,assetColor.value); }
        tint.Changed += Adjust; assetAlpha.Changed += Adjust;
        assetColor.RegisterValueChangedCallback(_ => Adjust(0));
        scaleProjection.Changed += Adjust; angleProjection.Changed += Adjust;
    }

    public void ProjectionMode(bool activeNow)
    {
        projecting = activeNow;
        commitProjection.style.display=projecting ? DisplayStyle.Flex : DisplayStyle.None;
        var settings=library.Q<ScrollView>("asset-settings");
        settings.style.flexGrow=projecting ? 1 : 0;
        settings.style.flexBasis=projecting ? 0 : 130;
        settings.scrollOffset=Vector2.zero;
        library.Q("asset-list").style.display=projecting ? DisplayStyle.None : DisplayStyle.Flex;
        toolbar.SetEnabled(!projecting);
        panel.Q("panel-header").SetEnabled(!projecting);
        library.Q("asset-list").SetEnabled(!projecting);
        library.Q("add-asset").style.display = library.Q("asset-commands").style.display = projecting ? DisplayStyle.None : DisplayStyle.Flex;
        editProjection.style.display = projecting ? DisplayStyle.Flex : DisplayStyle.None;
        if (!projecting) { PreviewSwitch(false); draftPose=null; restoreAssetStyle?.Invoke(); SyncAsset(); LinksChanged?.Invoke(); }
    }
}
#endif
