using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>设置页：程序清单、影子校准与落盘诊断文本。</summary>
public partial class MainViewModel
{
    // ---- 程序清单（v0.3.0）----

    public ProgramCatalogService ProgramCatalog { get; private set; }

    private string _programCatalogInfo = "";
    public string ProgramCatalogInfo
    {
        get => _programCatalogInfo;
        private set { _programCatalogInfo = value; OnPropertyChanged(); }
    }

    // ---- 场景影子校准（v0.3.2）：影子只写不读 → 这里给出结算，设置页可见 ----

    private string _shadowCalibrationText = UiStrings.Get("Settings_ShadowNotYet");
    public string ShadowCalibrationText
    {
        get => _shadowCalibrationText;
        private set { _shadowCalibrationText = value; OnPropertyChanged(); }
    }

    /// <summary>重算近 7 天影子结算文本。失败要说出来，不能静默留旧值。</summary>
    public void RefreshShadowCalibration(int days = 7)
    {
        try
        {
            var report = SceneShadowReport.Build(Decisions.Recent(1000), Audit.Recent(500), DateTime.UtcNow, days);
            ShadowCalibrationText = report.Text;
        }
        catch (Exception ex)
        {
            ShadowCalibrationText = UiStrings.Get("Settings_ShadowFailed") + ex.Message;
        }
    }

    // ---- 持久化诊断（v0.3.2）：JsonFileStore 的失败计数，设置页可见 ----

    private string _storeDiagnosticsText = "";
    public string StoreDiagnosticsText
    {
        get => _storeDiagnosticsText;
        private set { _storeDiagnosticsText = value; OnPropertyChanged(); }
    }

    public void RefreshDiagnostics()
    {
        var summary = MemPilot.Helpers.Diag.Summary();
        var recent = MemPilot.Helpers.Diag.Recent().FirstOrDefault();
        StoreDiagnosticsText = recent == null ? summary : summary + "\n" + UiStrings.Get("Settings_DiagRecent") + recent;
    }

    private void BuildProgramCatalogInBackground()
    {
        try
        {
            // v0.36.0：进度写 RefreshStatus（刷新噪音轨），不是 Status（动作轨）。
            // 这条扫描是构造函数自动发起的，不是用户操作的结果——写动作轨会占掉 60 秒
            // 优先窗口，把用户真正该看到的反馈（"已标记用途"/错误）压下去。
            // 真机现象：启动后状态栏闪「程序清单：注册表 N 条」，而这就是它。
            // 测试现象：MainViewModelGoldenTests 的双轨断言被这条后台文案覆盖（CI 并行时必现）。
            var built = ProgramCatalogService.Build(msg => RefreshStatus(msg));
            built.Save(ConfigStore.DataDirectory);
            System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                ProgramCatalog = built;
                Classification.Catalog = built;
                ProgramCatalogInfo = UiStrings.F("Settings_CatalogInfo", built.Count, built.BuiltUtc.ToLocalTime().ToString("MM-dd HH:mm"));
            });
        }
        catch { }
    }

    /// <summary>手动重建程序清单（设置页按钮）：注册表 + 开始菜单 + 安装根。</summary>
    public async Task<string> RebuildProgramCatalogAsync()
    {
        Status = UiStrings.Get("Settings_CatalogBuilding");
        var built = await Task.Run(() => ProgramCatalogService.Build(msg => SetUi(() => Status = msg))).ConfigureAwait(true);
        built.Save(ConfigStore.DataDirectory);
        ProgramCatalog = built;
        Classification.Catalog = built;
        ProgramCatalogInfo = UiStrings.F("Settings_CatalogInfo", built.Count, built.BuiltUtc.ToLocalTime().ToString("MM-dd HH:mm"));
        Status = UiStrings.F("Settings_CatalogRebuilt", built.Count, built.DirectoryIndexCount);
        return Status;
    }
}
