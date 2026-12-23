using System.Diagnostics;
using System.Runtime.InteropServices;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>场景识别与模式切换（v0.3.9 从 ResidentEngine god-class 拆出）：打分、影子记录、滞回切换、切换时的挂起恢复。</summary>
public partial class ResidentEngine
{

    // ---- mode switching with hysteresis ----

    // ---- 场景识别 v2（v0.2.2）：多信号打分 + 影子模式 + 自动切换 ----

    private void EvaluateScene(List<ProcessInfo> procs)
    {
        try
        {
            var gpuMap = _gpuUsage.Sample();
            LastGpuPercent = gpuMap; // v0.3.4：供显存采样器记录逐进程 GPU%（复用同一次 PDH 采集）
            var now = DateTime.UtcNow;
            double idle = InputActivity.IdleSeconds();
            _inputSamples.Add((now, idle));
            _inputSamples.RemoveAll(x => (now - x.utc).TotalSeconds > 120);
            double inputRatio = _inputSamples.Count == 0 ? 0
                : (double)_inputSamples.Count(x => x.idle < 5) / _inputSamples.Count;

            var fg = procs.FirstOrDefault(p => p.Pid == _lastForegroundPid);
            double FgGpu(int pid) => gpuMap.TryGetValue(pid, out var g) ? g : -1;
            double aiGpu = procs.Where(p => p.Category == ProcessCategory.AiImageVideo)
                                .Select(p => FgGpu(p.Pid)).DefaultIfEmpty(-1).Max();
            double aiCpu = procs.Where(p => p.Category == ProcessCategory.AiImageVideo)
                                .Sum(p => p.Memory.CpuPercent);

            var signals = new SceneSignals
            {
                ForegroundFullscreen = ForegroundFullscreen,
                ForegroundTitle = fg?.MainWindowTitle ?? "",
                ForegroundCategory = fg?.Category ?? ProcessCategory.Unknown,
                ForegroundGpu = fg != null ? FgGpu(fg.Pid) : -1,
                AnyAntiCheat = procs.Any(p => p.Category == ProcessCategory.AntiCheat),
                GameProcessBusy = procs.Any(p => p.Category == ProcessCategory.Game &&
                    (p.Memory.CpuPercent > 5 || FgGpu(p.Pid) > 10)),
                AiProcessResident = procs.Any(p => p.Category == ProcessCategory.AiImageVideo &&
                    p.Memory.PrivateBytes > 512L * 1024 * 1024),
                AiGpu = aiGpu,
                AiBusy = aiCpu > 30 || aiGpu > 20,
                // v0.31.0：显存会话信号。引擎不持有 GpuMonitor，由 VM 在
                // AiSessionChanged 里回写 AiSessionActive——这是既有的单向数据流，
                // 不为了这个信号新增反向依赖。
                AiSessionActive = AiSessionActive,
                AudioActive = procs.Any(p => p.AudioActive),
                InputIdleSeconds = idle,
                RecentInputRatio = inputRatio,
                DevForeground = fg?.Category == ProcessCategory.DevTool,
                DevCompileActive = procs.Any(p => p.Category == ProcessCategory.DevTool &&
                    (p.Memory.CpuPercent > 10 || FgGpu(p.Pid) > 5)),
            };

            var decision = SceneDetector.Evaluate(signals);
            LastSceneDecision = decision;

            var cfg = _config.Config;
            if (cfg.AutoModeSwitch)
            {
                ApplySceneDecision(decision);
            }
            else if (cfg.SceneShadowEnabled && decision.Decisive && decision.Target.HasValue)
            {
                // 影子模式：只记录"如果自动切换，会切到哪"，绝不动作；目标变化且距上次 ≥5 分钟才记
                if (decision.Target != _lastShadowTarget && (now - _lastShadowLogUtc).TotalSeconds >= 300)
                {
                    _lastShadowTarget = decision.Target;
                    _lastShadowLogUtc = now;
                    _decisions.Log(new DecisionEntry
                    {
                        Kind = "SceneShadow",
                        Target = decision.Target.Value.ToString(),
                        Decision = "如果自动切换：会切",
                        Code = "scene.shadow",
                        // v0.88.0（R23-10）：reason/信号是中文自由文本，只在 Reason 里保留；Args 放稳定枚举。
                        Args = new[] { decision.Target.Value.ToString(),
                                       string.Join(",", decision.Signals.Take(6)) },
                        Reason = decision.Reason + "；信号：" + string.Join("、", decision.Signals.Take(6))
                    });
                }
            }
        }
        catch (Exception ex) { Diag.Record("scene", ex); } // v0.3.9：场景评估失败不再无声
    }

    private void ApplySceneDecision(SceneDecision decision)
    {
        var cfg = _config.Config;
        if (!decision.Decisive || !decision.Target.HasValue)
        {
            _pendingMode = null;
            _modeStreak = 0;
            return;
        }
        var target = decision.Target.Value;

        // v0.31.0：切 AI 模式前的资源门槛（接上 AiModeMinAvailableBytes / AiModeMinCommitFreeBytes）。
        // 为什么需要：AI 模式的 profile 是唯一允许 L4 的（见 ConfigStore 默认值），
        // 在可用内存/提交余量都不足时切进去，会让"清理"变成"清到 OOM"。
        // 门槛不达标时降级到 Balanced（只 L0/L1），而不是照切 AI。
        string? aiDowngrade = null;
        if (target == AppMode.AiGeneration && cfg.CurrentMode != AppMode.AiGeneration)
        {
            var mem = _probe.GetSystemMemory();
            long commitFree = mem.TotalCommitLimitBytes - mem.TotalCommittedBytes;
            bool availOk = mem.AvailablePhysicalBytes >= cfg.AiModeMinAvailableBytes;
            bool commitOk = commitFree >= cfg.AiModeMinCommitFreeBytes;
            if (!availOk || !commitOk)
            {
                aiDowngrade = $"AI 模式资源门槛未达标（可用 {mem.AvailablePhysicalBytes / 1073741824.0:F1} GB"
                              + $"/要求 {cfg.AiModeMinAvailableBytes / 1073741824.0:F1} GB；"
                              + $"提交余量 {commitFree / 1073741824.0:F1} GB"
                              + $"/要求 {cfg.AiModeMinCommitFreeBytes / 1073741824.0:F1} GB），降级为平衡模式";
                target = AppMode.Balanced;
            }
        }

        if (target == cfg.CurrentMode)
        {
            _pendingMode = null;
            _modeStreak = 0;
            return;
        }
        if (_pendingMode == target) _modeStreak++;
        else { _pendingMode = target; _modeStreak = 1; }
        if (_modeStreak < 2 || (DateTime.UtcNow - _lastModeSwitchUtc).TotalSeconds < 60) return;

        var from = cfg.CurrentMode;
        cfg.CurrentMode = target;
        _config.Save();
        _lastModeSwitchUtc = DateTime.UtcNow;
        _pendingMode = null;
        _modeStreak = 0;
        _decisions.Log(new DecisionEntry
        {
            Kind = "ModeSwitch",
            Target = $"{from} → {target}",
            Decision = "自动切换",
            Code = "mode_switch.auto",
            // v0.88.0（R23-10）：decision.Reason / aiDowngrade 是中文自由文本，只在 Reason 里保留；
            // Args 只放模式枚举与降级标记。
            Args = new[] { from.ToString(), target.ToString(), aiDowngrade != null ? "ai_downgraded" : "" },
            Reason = $"{decision.Reason}（滞回确认 2 轮）" + (aiDowngrade != null ? "；" + aiDowngrade : "")
        });
        MaybeResumeSuspendedOnModeChange();
        ModeChanged?.Invoke(this, new ModeSwitchEventArgs { Mode = target, Reason = decision.Reason });
    }

    public event EventHandler<ModeSwitchEventArgs>? ModeChanged;

    private void MaybeResumeSuspendedOnModeChange()
    {
        if (!_config.Config.ResumeSuspendedOnModeChange) return;
        var records = _cleanup.Suspended.LiveRecords();
        foreach (var rec in records)
            _cleanup.ResumeRecord(rec);   // v0.18.0：走 (pid,startTime) 校验，不按裸 PID 恢复
        if (records.Count > 0)
            _decisions.Log(new DecisionEntry
            {
                Kind = "AutoCleanup",
                Target = $"{records.Count} 个挂起进程",
                Decision = "恢复",
                Code = "mode_switch.resumed_suspended",
                Args = new[] { records.Count.ToString() },
                Reason = "模式切换且开启了“切模式自动恢复挂起”"
            });
    }
}
