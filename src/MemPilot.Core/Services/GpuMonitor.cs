using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// 显存采样器（v0.3.4）：独立定时器，默认 30 秒一次，与 UI 刷新节奏解耦
/// （窗口最小化到托盘时刷新会降到 30 秒+，但显存尖峰不能被这个节奏带着走）。
///
/// 只采样与落盘，不做任何处置与告警——阈值等真实数据攒够再定。
/// </summary>
public sealed class GpuMonitor : IDisposable
{
    public const int MinIntervalSeconds = 15;
    public const int MaxIntervalSeconds = 300;

    private readonly GpuMemoryService _mem = new();
    private readonly GpuInfoService _info = new();
    private readonly GpuRecorder _recorder;

    private Timer? _timer;
    private int _ticking;
    private bool _reportedUnavailable;
    private readonly Dictionary<int, string> _pidNames = new();

    /// <summary>AI 会话检测（v0.5.0）：N-of-M + 滞回，只观测不处置。</summary>
    public AiSessionDetector Session { get; } = new();
    // v0.31.0：删掉了 AiSessionActive 包装属性——全仓库零消费者，内部用的是 Session.Active。
    /// <summary>会话开始/结束（summary, started）。30 秒采样驱动，池线程触发。</summary>
    public event Action<AiSessionSummary, bool>? AiSessionChanged;
    private int _intervalSeconds = 30;
    /// <summary>v0.27.0：配置间隔（会话不活跃时的基准）。</summary>
    private int _baseIntervalSeconds = 30;
    /// <summary>v0.27.0：本次采样实际使用的间隔（候选期/会话期会降到 15s）。</summary>
    private int _effectiveIntervalSeconds = 30;
    private Func<bool> _enabled = () => true;
    private Func<IReadOnlyList<ProcessInfo>>? _procs;
    private Func<IReadOnlyDictionary<int, double>>? _gpuPercent;
    private Func<double?>? _commitFreePct;

    /// <summary>最近一条样本（主页/诊断可读）。</summary>
    public GpuSample? Last { get; private set; }
    /// <summary>最近一次显存快照（含逐进程明细，VM 用它填进程页列）。</summary>
    public GpuMemorySnapshot? LastSnapshot { get; private set; }
    /// <summary>最近一次失败原因（成功时为空）。</summary>
    public string LastError { get; private set; } = "";

    private readonly string _sessionFile;

    public GpuMonitor(string dataDir, int retentionDays = 30)
    {
        _recorder = new GpuRecorder(dataDir, retentionDays);
        _sessionFile = System.IO.Path.Combine(dataDir, "ai-session.json");
        TryRestoreSession();
    }

    // ---- AI 会话状态持久化（v0.13.0，四轮复盘）----
    // 实测 11 个"开始"无"结束"全是重启 artifact。会话开始时落盘、结束时删除、
    // 启动时恢复——重启不再把一个 312 分钟的会话劈成两段。

    private void TryRestoreSession()
    {
        try
        {
            if (!System.IO.File.Exists(_sessionFile)) return;
            var summary = System.Text.Json.JsonSerializer.Deserialize<AiSessionSummary>(
                System.IO.File.ReadAllText(_sessionFile));
            if (summary != null && Session.TryRestore(summary))
                LastError = ""; // 恢复成功不打扰用户；决策记录由 VM 在下一次结束时给出完整时长
        }
        catch (Exception ex)
        {
            try { Helpers.Diag.Record("ai-session-restore", ex); } catch { }
        }
    }

    private void SaveSessionState(AiSessionSummary? summary)
    {
        try
        {
            if (summary == null)
            {
                if (System.IO.File.Exists(_sessionFile)) System.IO.File.Delete(_sessionFile);
                return;
            }
            System.IO.File.WriteAllText(_sessionFile,
                System.Text.Json.JsonSerializer.Serialize(summary));
        }
        catch (Exception ex)
        {
            try { Helpers.Diag.Record("ai-session-save", ex); } catch { }
        }
    }

    public void Start(int intervalSeconds, Func<bool> enabled,
        Func<IReadOnlyList<ProcessInfo>>? procs = null,
        Func<IReadOnlyDictionary<int, double>>? gpuPercent = null,
        Func<double?>? commitFreePct = null)
    {
        _commitFreePct = commitFreePct;
        _baseIntervalSeconds = Math.Clamp(intervalSeconds, MinIntervalSeconds, MaxIntervalSeconds);
        _intervalSeconds = _baseIntervalSeconds;
        _effectiveIntervalSeconds = _baseIntervalSeconds;
        _enabled = enabled ?? (() => true);
        _procs = procs;
        _gpuPercent = gpuPercent;
        Stop();
        // v0.27.0：一次性定时器，每次 Tick 末尾按"是否候选/会话活跃"决定下次间隔。
        // 旧实现是固定周期，AI 会话的检测延迟被 30s 采样节奏钉死在 2–2.5 分钟。
        _timer = new Timer(_ => Tick(), null, TimeSpan.Zero, Timeout.InfiniteTimeSpan);
    }

    /// <summary>
    /// 构造"明确不是 AI 会话"的进程名集合（v0.31.0）。
    /// 判据用分类结果：Game / GameLauncher / AntiCheat。这三类进程占显存时，
    /// 那是在玩游戏或反作弊在工作，不是 AI 生成任务。
    /// </summary>
    private static IReadOnlySet<string> BuildNonAiNames(IReadOnlyList<ProcessInfo> procs)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in procs)
        {
            if (p.Category is ProcessCategory.Game or ProcessCategory.GameLauncher or ProcessCategory.AntiCheat)
                if (!string.IsNullOrEmpty(p.Name)) set.Add(p.Name);
        }
        return set;
    }

    /// <summary>
    /// v0.37.0：PID → AI 身份显示名（如 "ComfyUI (python)"）。
    ///
    /// 为什么需要：检测器只看显存数字，`DominantName` 只能记到进程名。python 跑 ComfyUI 时
    /// 日志里永远只有 `python`，用户看不出到底在跑什么。分类修好之后这里就能拿到身份。
    /// 只有 AiImageVideo 且有实际证据（catalog 显示名或 AI 分类原因）的进程才进来。
    /// </summary>
    private static IReadOnlyDictionary<int, string> BuildAiIdentities(IReadOnlyList<ProcessInfo> procs)
    {
        var map = new Dictionary<int, string>();
        foreach (var p in procs)
        {
            if (p.Category != ProcessCategory.AiImageVideo) continue;
            if (string.IsNullOrEmpty(p.Name)) continue;
            map[p.Pid] = DescribeAiIdentity(p);
        }
        return map;
    }

    /// <summary>把 AI 进程描述成"用户在跑什么"，而不是"运行的是哪个 exe"。</summary>
    private static string DescribeAiIdentity(ProcessInfo p)
    {
        // v0.37.0：分类层识别出的身份最准确（ComfyUI / SD WebUI / InvokeAI ...）
        if (!string.IsNullOrWhiteSpace(p.AiIdentityName)
            && !string.Equals(p.AiIdentityName, p.Name, StringComparison.OrdinalIgnoreCase))
            return $"{p.AiIdentityName} ({p.Name})";

        // 程序清单里有显示名就用它
        var display = p.ProgramDisplayName;
        if (!string.IsNullOrWhiteSpace(display)
            && !string.Equals(display, p.Name, StringComparison.OrdinalIgnoreCase))
            return $"{display} ({p.Name})";

        // 命令行能看出框架名（ai_interpreter[cmd:comfyui]）
        var reason = p.CategoryReason ?? "";
        const string cmdMarker = "cmd:";
        int idx = reason.IndexOf(cmdMarker, StringComparison.Ordinal);
        if (idx >= 0)
        {
            int end = reason.IndexOfAny(new[] { ',', ']' }, idx);
            var kw = end > idx ? reason.Substring(idx + cmdMarker.Length, end - idx - cmdMarker.Length)
                               : reason[(idx + cmdMarker.Length)..];
            if (!string.IsNullOrWhiteSpace(kw))
                return $"{TitleCase(kw)} ({p.Name})";
        }
        return p.Name;
    }

    private static string TitleCase(string s)
        => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public void Stop()
    {
        _timer?.Dispose();
        _timer = null;
    }

    private void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return;
        try
        {
            if (!_enabled())
            {
                // v0.9.0：采样被关掉时若会话仍"进行中"，会永久置 AiSessionActive=true，
                // 而 CommitReliefPolicy 见到它就一律不动作 → 提交兜底静默失效直到重启。
                // v0.31.0：旧实现只改 summary 的 EndUtc、没清 _current，于是每 tick 重复触发
                // "结束"（决策日志每轮一条、主页文本反复覆盖且时长递增）。改调 Abandon()，
                // 它会把状态真正清空，因此这里只会触发一次。
                var abandoned = Session.Abandon(DateTime.UtcNow);
                if (abandoned != null)
                {
                    SaveSessionState(null);
                    AiSessionChanged?.Invoke(abandoned, false);
                }
                return;
            }
            var snap = _mem.Sample();
            LastSnapshot = snap;
            var procs = _procs?.Invoke() ?? Array.Empty<ProcessInfo>();
            foreach (var p in procs) _pidNames[p.Pid] = p.Name;      // 名称缓存：进程快照缺项时兜底
            // v0.14：按存活集合裁剪（旧实现只在 >4096 时整体清空，死 PID 条目常驻）
            if (_pidNames.Count > 512)
            {
                var alive = new System.Collections.Generic.HashSet<int>(procs.Select(x => x.Pid));
                var dead = _pidNames.Keys.Where(k => !alive.Contains(k)).ToList();
                foreach (var k in dead) _pidNames.Remove(k);
            }
            var adapters = _info.GetAdapters(snap); // 10s 缓存 + PDH 兜底
            Last = _recorder.Write(snap,
                procs,
                adapters,
                _gpuPercent?.Invoke(),
                _effectiveIntervalSeconds,
                DateTime.UtcNow,
                pid => _pidNames.TryGetValue(pid, out var n) ? n : null);

            // AI 会话检测（用刚写出的样本，保证与会话历史一致）
            // v0.31.0：传入"明确不是 AI 会话"的进程名（游戏/启动器/反作弊）。
            // 没有这个集合时，DeltaForce 的 8.0–8.6 GB 显存会稳定撞上 8GB 阈值——
            // 实测 244 次「AI 会话开始」里 9 次主导进程是游戏。
            var nonAiNames = BuildNonAiNames(procs);
            var aiIdentities = BuildAiIdentities(procs);
            var update = Session.Push(Last.Used, Last.Total, Last.T, Last.Top, _commitFreePct?.Invoke(), nonAiNames, aiIdentities);
            if (update.Event == AiSessionEvent.Started)
            {
                SaveSessionState(update.Summary);
                AiSessionChanged?.Invoke(update.Summary!, true);
            }
            else if (update.Event == AiSessionEvent.Ended)
            {
                SaveSessionState(null);
                AiSessionChanged?.Invoke(update.Summary!, false);
            }
            LastError = snap.Available ? "" : (_mem.LastDiag.Length > 0 ? _mem.LastDiag : "gpu memory unavailable");
            if (!snap.Available && !_reportedUnavailable)
            {
                _reportedUnavailable = true;                       // 只记一次，可用后复位
                Helpers.Diag.Record("gpu-mem", LastError);
            }
            else if (snap.Available) _reportedUnavailable = false;
        }
        catch (Exception ex) { LastError = ex.GetType().Name + ": " + ex.Message; }
        finally
        {
            Interlocked.Exchange(ref _ticking, 0);
            ScheduleNext();
        }
    }

    /// <summary>
    /// 决定下一次采样间隔（v0.27.0）：最近样本高位或会话活跃 → 15s；其余 → 配置间隔。
    /// 这样 5 个样本的 quorum 从约 2.5 分钟缩到约 1.2 分钟，且只在需要时加密采样，
    /// 不改变 gpu-*.jsonl 在普通时段的体积。
    /// </summary>
    private void ScheduleNext()
    {
        bool high = Last?.Used >= AiSessionDetector.StartThresholdBytes;
        _effectiveIntervalSeconds = (_enabled() && (high || Session.Active))
            ? MinIntervalSeconds
            : _baseIntervalSeconds;
        try { _timer?.Change(TimeSpan.FromSeconds(_effectiveIntervalSeconds), Timeout.InfiniteTimeSpan); }
        catch (ObjectDisposedException) { }
    }

    public List<GpuSample> ReadWindow(TimeSpan window) => _recorder.ReadWindow(window);

    public void Dispose()
    {
        Stop();
        _mem.Dispose();
    }
}
