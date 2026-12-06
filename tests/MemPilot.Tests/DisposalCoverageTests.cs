using System.Text.RegularExpressions;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 处置路径覆盖守卫（v0.30.0 引入，**v0.31.0 重写**）。
///
/// ## 为什么要重写
/// v0.30.0 的版本是这样的：
/// <code>
/// var auto = Read("...ResidentEngine.AutoActions.cs");
/// Assert.Contains("guard:", auto);          // 文件里任意一处有就通过
/// </code>
/// 而那个文件有 3 处 <c>Execute</c> 调用、只有 1 处传了 <c>guard:</c>。
/// 测试是绿的，两条绕过路（AutoCleanup 的 L1 与 L3）就活了下来，
/// 并在 v0.30.0 的发布说明里被写成"已接入"。
///
/// **文件级包含断言在"有多个调用点"时必然假绿。** 本版改为逐调用点断言：
/// 找出每一个调用表达式，检查**同一个调用内部**是否带了必需参数。
///
/// 另一层保障是编译期：<c>CleanupEngine.Execute</c> 的 guard 已改为必填参数，
/// 漏传根本编译不过。这里的测试是给"将来有人又加一个默认值"设的闸。
/// </summary>
public class DisposalCoverageTests
{
    private static string Src(params string[] parts)
        => Path.Combine(new[] { Directory.GetParent(TestTmp.Dir)!.FullName, "src" }.Concat(parts).ToArray());
    private static string Read(params string[] parts) => File.ReadAllText(Src(parts));

    private static readonly string[] SourceFiles = EnumerateSources();

    private static string[] EnumerateSources()
    {
        var root = Path.Combine(Directory.GetParent(TestTmp.Dir)!.FullName, "src");
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Replace('\\', '/').Contains("/obj/") && !p.Replace('\\', '/').Contains("/bin/"))
            .ToArray();
    }

    /// <summary>
    /// 找出所有 <paramref name="methodName"/> 的调用，返回每个调用的完整实参文本。
    /// 通过括号配对切分，能处理跨行、嵌套括号、lambda 实参。
    /// </summary>
    private static List<(string File, string Args)> FindCalls(string methodName)
    {
        var results = new List<(string, string)>();
        // 匹配 `.Method(` 或 `Method(`，但排除方法声明（public/internal/private ... Method(）
        var callPattern = new Regex(@"(?<![.\w])" + Regex.Escape(methodName) + @"\s*\(|\.\s*" + Regex.Escape(methodName) + @"\s*\(");

        foreach (var file in SourceFiles)
        {
            var text = File.ReadAllText(file);
            foreach (Match m in callPattern.Matches(text))
            {
                // 排除声明：往回看 90 字符里是否有访问修饰符紧跟方法名
                int back = Math.Max(0, m.Index - 90);
                var prefix = text[back..m.Index];
                if (Regex.IsMatch(prefix, @"(public|private|internal|protected|static)\s+[\w<>?,\[\]\s]*$")
                    && !prefix.Contains("=>"))
                    continue;

                // 排除接口实现：ICommand.Execute(object) / RelayCommand 等，不是我们的处置原语。
                // 判据：实参里只有一个 `object? parameter` 形态，或前文出现 ICommand/RelayCommand。
                if (prefix.Contains("ICommand") || prefix.Contains("RelayCommand")
                    || Regex.IsMatch(text, @"ICommand[\w\s]*\bExecute\b"))
                    continue;

                int open = text.IndexOf('(', m.Index);
                if (open < 0) continue;
                int depth = 0, i = open;
                for (; i < text.Length; i++)
                {
                    if (text[i] == '(') depth++;
                    else if (text[i] == ')') { depth--; if (depth == 0) break; }
                }
                if (depth != 0) continue;
                var args = text[(open + 1)..i];
                // ICommand.Execute(object? parameter) 的实参形态
                if (Regex.IsMatch(args.Trim(), @"^object\??\s+parameter$")) continue;
                results.Add((Path.GetFileName(file), args));
            }
        }
        return results;
    }

    [Fact]
    public void EveryExecuteCall_PassesGuard()
    {
        // Execute 的第一个参数之外必须有 guard —— v0.31.0 起它是必填形参，
        // 但调用方可能用位置参数传；这里断言实参文本里出现 guard/autoCtx/leaseGuard/sweepCtx 之一，
        // 或至少 4 个以上的顶层实参（位置传参形式）。
        var calls = FindCalls("Execute");
        Assert.NotEmpty(calls);
        var offenders = new List<string>();
        foreach (var (file, args) in calls)
        {
            bool named = Regex.IsMatch(args, @"\b(guard|autoCtx|sweepCtx|leaseGuard)\s*:");
            bool positional = CountTopLevelArgs(args) >= 4;
            if (!named && !positional) offenders.Add($"{file}: ({Trim(args)})");
        }
        Assert.True(offenders.Count == 0,
            "以下 Execute 调用没有传安全网关上下文：\n  " + string.Join("\n  ", offenders));
    }

    [Fact]
    public void EverySuspendTimedCall_PassesGuard()
    {
        var calls = FindCalls("SuspendTimed");
        // 定义处自身会被 FindCalls 过滤；这里只关心调用
        var offenders = calls
            .Where(c => !Regex.IsMatch(c.Args, @"\bguard\s*:") && CountTopLevelArgs(c.Args) < 4)
            .Select(c => $"{c.File}: ({Trim(c.Args)})")
            .ToList();
        Assert.True(offenders.Count == 0,
            "以下 SuspendTimed 调用没有传安全网关上下文：\n  " + string.Join("\n  ", offenders));
    }

    [Fact]
    public void BatchTrimCallers_PassGameStateAndHysteresis()
    {
        // BuildSafeTrimSet 的 gameActive / lastPostTrimBytes 是 v0.31.0 补的。
        // 断言每个调用点都显式传了（位置或命名均可），否则又是"参数留了口子但没接上"。
        var calls = FindCalls("BuildSafeTrimSet");
        Assert.NotEmpty(calls);
        var offenders = new List<string>();
        foreach (var (file, args) in calls)
        {
            bool gameState = args.Contains("gameActive") || args.Contains("GameActive")
                             || args.Contains("gameGuard") || args.Contains("leaseGameActive")
                             || args.Contains("floorGameActive");
            bool hysteresis = args.Contains("LastPostTrimBytes");
            if (!gameState || !hysteresis) offenders.Add($"{file}: ({Trim(args)})");
        }
        Assert.True(offenders.Count == 0,
            "以下 BuildSafeTrimSet 调用没有传 gameActive / lastPostTrimBytes：\n  " + string.Join("\n  ", offenders));
    }

    [Fact]
    public void BatchTrimCallers_PassAiState()
    {
        // v0.37.0：BuildSafeTrimSet 新增 aiActive（与 gameActive 对称）。
        // 游戏的收紧档已经存在，AI 没有——跑扩散模型时 CPU 常很低（在等 GPU），
        // 恰好落进"看起来没在干活"的区间，压它的工作集会让模型重新从页面文件读回。
        // 这条守卫保证每个批量压缩调用点都真的把 AI 态接上了，
        // 不会出现"参数加了但自动路径没传"（v0.30/0.31 踩过两次的坑）。
        var calls = FindCalls("BuildSafeTrimSet");
        Assert.NotEmpty(calls);
        var offenders = calls
            .Where(c => !c.Args.Contains("IsAiActive") && !c.Args.Contains("aiActive"))
            .Select(c => $"{c.File}: ({Trim(c.Args)})")
            .ToList();
        Assert.True(offenders.Count == 0,
            "以下 BuildSafeTrimSet 调用没有传 aiActive：\n  " + string.Join("\n  ", offenders));
    }

    [Fact]
    public void Execute_GuardParameter_HasNoDefault()
    {
        // 编译期保障的源码层投影：guard 一旦又变回可选参数，
        // "漏传能编译过"这件事就会悄悄回来。
        var engine = Read("MemPilot.Core", "Services", "CleanupEngine.cs");
        var decl = Regex.Match(engine, @"public\s+ActionResult\s+Execute\s*\([^)]*\)");
        Assert.True(decl.Success, "找不到 Execute 声明");
        Assert.DoesNotContain("DisposalContext? guard = null", decl.Value);
        Assert.Contains("DisposalContext guard", decl.Value);
    }

    [Fact]
    public void AutoCleanup_UsesDisposalGuard()
    {
        var auto = Read("MemPilot.Core", "Services", "ResidentEngine.AutoActions.cs");
        Assert.Contains("DisposalGuard.Check", auto);
        // 旧的硬编码 skip 链不能回来（它漏了 Game/Ai/Container/Workload）
        Assert.DoesNotContain("p.Category is ProcessCategory.Unknown or ProcessCategory.SystemCritical\n                    or ProcessCategory.SecuritySoftware", auto);
    }

    [Fact]
    public void AutoJunkSweep_UsesIsGameActive_NotOnlyFullscreen()
    {
        var auto = Read("MemPilot.Core", "Services", "ResidentEngine.AutoActions.cs");
        Assert.DoesNotContain("if (ForegroundFullscreen) return; // 游戏/全屏时不动作", auto);
        Assert.Contains("IsGameActive", auto);
    }

    [Fact]
    public void BuildPlan_UsesDisposalGuard_NotHandWrittenExclusions()
    {
        var engine = Read("MemPilot.Core", "Services", "CleanupEngine.cs");
        Assert.Contains("DisposalGuard.Check(p, DisposalKind.L3Close, guardCtx)", engine);
    }

    [Fact]
    public void TrimSelection_And_JunkSafetyFilter_ShareOneImplementation()
    {
        var trim = Read("MemPilot.Core", "Services", "TrimSelection.cs");
        Assert.Contains("DisposalGuard.Check", trim);
        var junk = Read("MemPilot.Core", "Services", "JunkSafetyFilter.cs");
        Assert.Contains("DisposalGuard.IsAllowed", junk);
    }

    [Fact]
    public void TrimSelection_PassesGameStateAndHysteresis()
    {
        // 源码守卫：ExplainUnsafe 构造的 ctx 必须含这两个字段。
        // v0.30.0 时两个都没有——批量压缩既不感知游戏态也不做迟滞。
        var trim = Read("MemPilot.Core", "Services", "TrimSelection.cs");
        Assert.Contains("GameActive = gameActive", trim);
        Assert.Contains("LastPostTrimBytes =", trim);
    }

    [Fact]
    public void GameActive_Thresholds_AreStricterThanNormal()
    {
        Assert.Equal(1.0, DisposalContext.GameActiveMaxCpuPercent);
        Assert.Equal(256 * 1024, DisposalContext.GameActiveMaxIoBytesPerSec);
        Assert.True(DisposalContext.GameActiveMaxCpuPercent < TrimSelection.MaxCpuPercent);
        Assert.True(DisposalContext.GameActiveMaxIoBytesPerSec < TrimSelection.MaxIoBytesPerSec);
    }

    [Fact]
    public void GrowthHysteresis_Is8Mb()
    {
        Assert.Equal(8L * 1024 * 1024, DisposalContext.GrowthHysteresisBytes);
    }

    // ---------------- 辅助 ----------------

    private static int CountTopLevelArgs(string args)
    {
        int depth = 0, count = args.Trim().Length == 0 ? 0 : 1;
        foreach (var ch in args)
        {
            if (ch is '(' or '[' or '{' or '<') depth++;
            else if (ch is ')' or ']' or '}' or '>') depth--;
            else if (ch == ',' && depth == 0) count++;
        }
        return count;
    }

    private static string Trim(string s)
        => s.Length <= 120 ? s.Replace('\n', ' ').Replace('\r', ' ') : s[..120].Replace('\n', ' ').Replace('\r', ' ') + "…";
}
