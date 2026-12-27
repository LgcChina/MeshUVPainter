#if UNITY_EDITOR
using System;
using System.IO;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using static LgcStudioLocale;

internal sealed partial class LgcStudioSettingsDialog
{
    private const string BackupPreference = "LGC.UVStudio.Backup";
    private const string MainPreference = "LGC.UVStudio.AutoSave";
    public bool AutoSave { get; private set; } = EditorPrefs.GetBool(MainPreference, false);
    public int SaveMinutes { get; private set; } = Mathf.Clamp(EditorPrefs.GetInt(MainPreference + ".Minutes", 10), 1, 120);
    public bool AutoBackup { get; private set; } = EditorPrefs.GetBool(BackupPreference, true);
    public int Minutes { get; private set; } = Mathf.Clamp(EditorPrefs.GetInt(BackupPreference + ".Minutes", 5), 1, 120);
    public Action<bool,bool> BackupChanged;
    public Func<string> BackupFile;
    public Action RestoreSnapshot;

    private void BackupSettings()
    {
        var main = new Toggle { name = "autosave-enabled", text = T("启用自动保存工程"), value = AutoSave };
        body.Add(main);
        var interval = new IntegerField { name = "autosave-minutes", value = SaveMinutes };
        interval.SetEnabled(main.value);
        Row("间隔（分钟）").Add(interval);
        main.RegisterValueChangedCallback(e => interval.SetEnabled(e.newValue));
        Note("autosave-info", "仅更新已保存的 .lgcpaint 主文件。新建或恢复后请先另存工程。").AddToClassList("bind-hint");
        var enabled = new Toggle { name = "backup-enabled", text = T("启用定时暂存"), value = AutoBackup };
        enabled.style.marginTop = 12;
        body.Add(enabled);
        var row = Row("间隔（分钟）");
        var input = new IntegerField { name = "backup-minutes", value = Minutes };
        input.style.width = 76;
        input.SetEnabled(enabled.value);
        row.Add(input);
        enabled.RegisterValueChangedCallback(e => input.SetEnabled(e.newValue));
        Note("backup-note", "保存、撤销或放弃不会清除暂存。切换工程后重新计时，到期替换上一份。").AddToClassList("bind-hint");
        var path=BackupFile();
        Note("backup-path", "Library/LgcStudio.lgcpaint.bak").tooltip=path;
        bool found=File.Exists(path);
        var restore=new Button(()=>{ Close(); RestoreSnapshot(); }) { name="backup-restore",
            text=found ? T("恢复暂存")+"  ·  "+File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm") : T("尚无暂存") };
        restore.SetEnabled(found); body.Add(restore);
        // 低高度窗口也能滚到恢复按钮，页脚的应用 / 取消始终可见。
        var scroll = new ScrollView(ScrollViewMode.Vertical) { name="timers-scroll", horizontalScrollerVisibility=ScrollerVisibility.Hidden };
        while (body.childCount>0) scroll.Add(body[0]);
        body.Add(scroll);
        notice.text = T("间隔（分钟）") + "  1–120";
        apply = () =>
        {
            bool changeMain = AutoSave!=main.value || SaveMinutes!=Mathf.Clamp(interval.value,1,120);
            bool changeBackup = AutoBackup!=enabled.value || Minutes!=Mathf.Clamp(input.value,1,120);
            EditorPrefs.SetBool(MainPreference, AutoSave = main.value);
            EditorPrefs.SetInt(MainPreference + ".Minutes", SaveMinutes = Mathf.Clamp(interval.value, 1, 120));
            EditorPrefs.SetBool(BackupPreference, AutoBackup = enabled.value);
            EditorPrefs.SetInt(BackupPreference + ".Minutes", Minutes = Mathf.Clamp(input.value, 1, 120));
            BackupChanged?.Invoke(changeMain,changeBackup);
        };
    }
}

public sealed partial class LgcUVPainterStudioWindow
{
    private string backupPath;
    private string BackupPath => backupPath ??= Path.GetFullPath(Path.Combine("Library", "LgcStudio.lgcpaint.bak"));
    private double nextBackup, nextSave;
    private Task mainJob;
    private bool changedDuringSave;
    private Action<bool> completeMain;
    private void ScheduleSave() => nextSave = EditorApplication.timeSinceStartup + settings.SaveMinutes * 60;
    private void ResetTimers() { ScheduleSave(); ScheduleBackup(); }
    private bool backupNeeded, keepFailedBackup;
    private Button restoreStart;
    private Task backupJob;

    private void ScheduleBackup() => nextBackup = EditorApplication.timeSinceStartup + settings.Minutes * 60;

    private void MarkBackup(bool layout)
    {
        // 与主工程的已保存标志无关。手动保存不会抢先更新、取消或延后下一次暂存。
        if (doc != null && !savingMain) backupNeeded = true;
        if (mainJob != null) changedDuringSave = true;
        if (nextSave == 0 && settings != null) ScheduleSave();
        if (nextBackup == 0 && settings != null) ScheduleBackup();
    }

    private void BackupTick()
    {
        if (mainJob != null)
        {
            if (!mainJob.IsCompleted) return;
            WaitForMain();
        }
        if (backupJob != null)
        {
            if (!backupJob.IsCompleted) return;
            WaitForBackup();
        }
        if (doc == null || settings == null) return;
        double now = EditorApplication.timeSinceStartup;
        bool mainDue = settings.AutoSave && now >= nextSave;
        bool backupDue = !keepFailedBackup && settings.AutoBackup && now >= nextBackup;
        if (!(mainDue || backupDue) || EditorApplication.isCompiling || EditorApplication.isUpdating ||
            canvas == null || canvas.Busy || !bar.enabledInHierarchy ||
            rootVisualElement.panel?.GetCapturingElement(PointerId.mousePointerId) != null) return;
        if (mainDue)
        {
            ScheduleSave();
            if (doc.Dirty && doc.Path?.EndsWith(".lgcpaint", StringComparison.OrdinalIgnoreCase) == true)
            {
                try
                {
                    if (target != null && target.Renderer && target.Material && model) doc.Remember(model, target, false);
                    changedDuringSave = false;
                    var write = doc.MainSnapshot(out completeMain);
                    mainJob = Task.Run(write);
                    return;
                }
                catch (Exception ex) { MainFailed(ex); }
            }
        }
        if (!backupDue) return;
        ScheduleBackup();
        if (!backupNeeded) return;
        try
        {
            if (target != null && target.Renderer && target.Material && model) doc.Remember(model, target, false);
            var save = doc.Snapshot(BackupPath);
            backupJob = Task.Run(save);
            backupNeeded = false;
        }
        catch (Exception ex) { BackupFailed(ex); }
    }

    private void MainFailed(Exception ex)
    {
        bar?.ShowFeedback("自动保存失败，请检查文件并另存工程");
        Debug.LogWarning(Title + " " + T("自动保存失败，请检查文件并另存工程") + " " + ex.Message);
    }

    private void WaitForMain()
    {
        if (mainJob == null) return;
        try
        {
            mainJob.GetAwaiter().GetResult();
            mainJob = null;
            savingMain = true;
            completeMain(!changedDuringSave && !canvas.Busy);
            bar?.ShowFeedback("工程已自动保存");
        }
        catch (Exception ex) { MainFailed(ex); }
        finally { mainJob = null; completeMain = null; savingMain = false; }
    }

    private void WaitForBackup()
    {
        WaitForMain();
        if (backupJob == null) return;
        try { backupJob.GetAwaiter().GetResult(); }
        catch (Exception ex) { BackupFailed(ex); }
        finally { backupJob = null; SyncRecovery(); }
    }

    private void BackupFailed(Exception ex)
    {
        backupNeeded = true;
        bar?.ShowFeedback("暂存失败，请手动保存");
        Debug.LogWarning(Title + " " + T("暂存失败，请手动保存") + " " + ex.Message);
    }

    private bool savingMain;
    private void SyncRecovery()
    {
        if (restoreStart==null) return;
        bool available=File.Exists(BackupPath);
        restoreStart.style.display=available ? DisplayStyle.Flex : DisplayStyle.None;
        if (available) restoreStart.tooltip=T("恢复暂存")+"  ·  "+File.GetLastWriteTime(BackupPath).ToString("yyyy-MM-dd HH:mm");
    }

    private void RequestRecovery()
    {
        WaitForBackup();
        if (!File.Exists(BackupPath)) { bar.ShowFeedback("尚无暂存"); return; }
        if (!MayReplace()) return;
        try { RestoreBackup(); }
        catch (Exception ex)
        {
            keepFailedBackup=true; // 无法读取的恢复文件不应被悄悄覆盖。
            Error(ex); bar.ShowFeedback("读取暂存失败，已暂停暂存，请检查文件后重新启用");
        }
    }

    private void RestoreBackup()
    {
        var recovered = LgcStudioDocument.Load(BackupPath);
        // 始终作为未另存的新工程恢复，避免直接写回较旧的工程或 .bak。
        recovered.Recovered(null);
        if (recovered.Link != null && recovered.Link.ResolveTarget(out var root, out var binding))
            Replace(recovered, root, binding);
        else Replace(recovered);
        keepFailedBackup=false;
        backupNeeded = false;
        bar.ShowFeedback("已恢复暂存，请另存工程");
    }
}
#endif
