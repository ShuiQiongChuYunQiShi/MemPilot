using System.Collections.ObjectModel;
using System.IO;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;

namespace MemPilot.ViewModels;

/// <summary>项目页资源预检卡片的一行（v0.100.0；只读建议快照）。</summary>
public sealed class ResourcePrecheckRow
{
    public string Kind { get; init; } = "project";
    public string Target { get; init; } = "";
    public string TargetText { get; init; } = "";
    public string Domain { get; init; } = ResourceDomain.Project;
    public string DomainText { get; init; } = "";
    public int Priority { get; init; }
    public string PriorityText { get; init; } = "";
    public string PressureAction { get; init; } = PolicyPressureActions.Inherit;
    public string PressureActionText { get; init; } = "";
    public string Action { get; init; } = "add";
    public string ActionText { get; init; } = "";
    public string ReasonCode { get; init; } = "";
    public string MemoryText { get; init; } = "";
    public string RunningText { get; init; } = "";
    public string LineText { get; init; } = "";
}

/// <summary>
/// 资源治理与预检（v0.100.0）：三域快照 + 预检建议卡片（自动分类/优先级建议，**用户确认才落盘**）。
/// 观测只读；预检不写盘；只有 ApplyResourcePrecheck（按钮）或 CLI --apply 才写 policies.json。
/// </summary>
public partial class MainViewModel
{
    private ResourceGovernanceSnapshot? _lastResourceGovernance;
    private ResourcePrecheckReport? _lastResourcePrecheck;

    /// <summary>最近一次三域资源治理快照（GET /api/resources 与诊断读取）。</summary>
    public ResourceGovernanceSnapshot? LastResourceGovernance => _lastResourceGovernance;

    private ObservableCollection<ResourcePrecheckRow> _resourcePrecheckRows = new();
    public ObservableCollection<ResourcePrecheckRow> ResourcePrecheckRows
    {
        get => _resourcePrecheckRows;
        private set
        {
            if (ReferenceEquals(_resourcePrecheckRows, value)) return;
            _resourcePrecheckRows = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasResourcePrecheckRows));
        }
    }
    public bool HasResourcePrecheckRows => ResourcePrecheckRows.Count > 0;

    private string _resourcePrecheckSummaryText = "";
    public string ResourcePrecheckSummaryText
    {
        get => _resourcePrecheckSummaryText;
        private set
        {
            if (_resourcePrecheckSummaryText == value) return;
            _resourcePrecheckSummaryText = value;
            OnPropertyChanged();
        }
    }

    private string _resourcePrecheckStatusText = "";
    public string ResourcePrecheckStatusText
    {
        get => _resourcePrecheckStatusText;
        private set
        {
            if (_resourcePrecheckStatusText == value) return;
            _resourcePrecheckStatusText = value;
            OnPropertyChanged();
        }
    }

    private static string DomainLabel(string domain) => UiStrings.Get(domain switch
    {
        ResourceDomain.System => "Resource_Domain_system",
        ResourceDomain.Project => "Resource_Domain_project",
        _ => "Resource_Domain_thirdParty",
    });

    private static ResourcePrecheckRow BuildResourcePrecheckRow(ResourcePrecheckSuggestion s)
    {
        string actionText = UiStrings.Get(s.Action == "add" ? "Resources_PrecheckActionAdd" : "Resources_PrecheckActionKeep");
        string priorityText = "P" + s.SuggestedPriority;
        string pressureText = UiStrings.Get(PolicyPressureActions.TextKey(s.SuggestedPressureAction));
        string domainText = DomainLabel(s.Domain);
        string memoryText = s.WorkingSetBytes is { } ws ? ByteFormat.Human(ws) : "—";
        string runningText = s.Running ? UiStrings.Get("Resources_PrecheckRunning") : "";
        string line = $"{s.Kind} {s.Target} · {domainText} · {priorityText} · {pressureText} · {actionText}" +
                      (s.Running ? " · " + runningText : "");
        return new ResourcePrecheckRow
        {
            Kind = s.Kind,
            Target = s.Target,
            TargetText = string.IsNullOrWhiteSpace(s.DisplayName) ? s.Target : $"{s.DisplayName} ({s.Target})",
            Domain = s.Domain,
            DomainText = domainText,
            Priority = s.SuggestedPriority,
            PriorityText = priorityText,
            PressureAction = s.SuggestedPressureAction,
            PressureActionText = pressureText,
            Action = s.Action,
            ActionText = actionText,
            ReasonCode = s.ReasonCode,
            MemoryText = memoryText,
            RunningText = runningText,
            LineText = line
        };
    }

    /// <summary>在 UI 线程把资源治理/预检结果发布到绑定属性（RefreshExternalProjectsCore 的 ApplyOnUi 内调用）。</summary>
    private void UpdateResourceInsightsView(ResourceGovernanceSnapshot? governance,
        ResourcePrecheckReport? report, List<ResourcePrecheckRow> rows)
    {
        _lastResourceGovernance = governance;
        _lastResourcePrecheck = report;
        string summary = report == null
            ? ""
            : UiStrings.F("Resources_PrecheckSummary", report.Suggestions.Count, report.AddCount, report.KeepCount);
        if (summary != _resourcePrecheckSummaryText)
        {
            _resourcePrecheckSummaryText = summary;
            OnPropertyChanged(nameof(ResourcePrecheckSummaryText));
        }
        ResourcePrecheckRows = new ObservableCollection<ResourcePrecheckRow>(rows);
    }

    /// <summary>重新计算三域快照与预检建议（只读，不写盘）。</summary>
    public string RefreshResourcePrecheck()
    {
        try
        {
            var now = DateTime.UtcNow;
            var source = _externalProjectStore.Result;
            var specs = source.Ok ? source.Projects : Array.Empty<ExternalProjectSpec>();
            var rules = Policies.Rules();
            var listening = ExternalProjectLedger.SnapshotListeningTcpPortsByPid();
            var governance = ResourceGovernance.Build(_lastProcs, specs, rules, ProjectBudgetOverrides(),
                _lastGpuMem, listening, SysMem, LeaseManager.List(now), ShadowLeases.List(), now);
            var report = ResourcePrecheck.Build(_lastProcs, specs, _lastExternalObservations, rules, now);
            var rows = report.Suggestions.Select(BuildResourcePrecheckRow).ToList();
            UpdateResourceInsightsView(governance, report, rows);
            string msg = report.Suggestions.Count == 0
                ? UiStrings.Get("Resources_PrecheckEmpty")
                : UiStrings.F("Resources_PrecheckSummary", report.Suggestions.Count, report.AddCount, report.KeepCount);
            ResourcePrecheckStatusText = msg;
            return msg;
        }
        catch (Exception ex)
        {
            try { Diag.Record("resources:precheck", ex); } catch { }
            return "";
        }
    }

    /// <summary>用户确认后落盘：把缺失的建议规则写入 policies.json（不覆盖既有规则），并刷新视图。</summary>
    public string ApplyResourcePrecheck()
    {
        try
        {
            if (_lastResourcePrecheck == null) RefreshResourcePrecheck();
            int applied = ResourcePrecheck.Apply(Policies, _lastResourcePrecheck);
            string msg = applied == 0
                ? UiStrings.Get("Resources_PrecheckNothingToApply")
                : UiStrings.F("Resources_PrecheckApplied", applied);
            RefreshResourcePrecheck();
            ResourcePrecheckStatusText = msg;
            Status = msg;
            return msg;
        }
        catch (Exception ex)
        {
            try { Diag.Record("resources:precheck-apply", ex); } catch { }
            return "";
        }
    }
}
