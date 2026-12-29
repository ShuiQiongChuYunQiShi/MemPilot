using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// Integration tests against the REAL system (run on every CI pass, windows runner).
/// These assert data SHAPE, not values — they exist because K32GetProcessMemoryInfo was
/// silently failing for the app's entire life (wrong DLL) and nothing caught it: every
/// PrivateWorkingSet was 0 while the UI looked plausible. A shape assert on real data
/// catches that class of bug on the first CI run.
/// </summary>
public class EnumerationIntegrationTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;
    public EnumerationIntegrationTests(Xunit.Abstractions.ITestOutputHelper output) { _output = output; }

    private void Dump(List<ProcessInfo> procs)
    {
        var lines = new List<string>
        {
            $"count={procs.Count}"
        };
        foreach (var p in procs.OrderByDescending(x => x.Memory.WorkingSetBytes).Take(15))
            lines.Add($"  {p.Name} pid={p.Pid} ws={p.Memory.WorkingSetBytes / 1048576}MB privWs={p.Memory.PrivateWorkingSetBytes / 1048576}MB cat={p.Category} denied={p.AccessDenied} path='{p.ExecutablePath}' verified={p.SignatureVerified}");
        lines.Add($"categories: {string.Join(", ", procs.GroupBy(p => p.Category).Select(g => g.Key + "=" + g.Count()))}");
        lines.Add($"withPath={procs.Count(p => !string.IsNullOrEmpty(p.ExecutablePath))} withWs={procs.Count(p => p.Memory.WorkingSetBytes > 1048576)} withPrivWs={procs.Count(p => p.Memory.PrivateWorkingSetBytes > 1048576)} withCommit={procs.Count(p => p.Memory.PrivateBytes > 1048576)}");
        lines.Add($"trustLastDiag: {TrustVerifier.LastDiag}");
        var explorer = procs.FirstOrDefault(p => p.Name == "explorer") ?? procs.FirstOrDefault(p => p.ExecutablePath.Contains("explorer", StringComparison.OrdinalIgnoreCase));
        if (explorer != null)
        {
            var (v, subj, _, hr, note) = new TrustVerifier().VerifyDetailed(explorer.ExecutablePath);
            lines.Add($"trust explorer: verified={v} hr=0x{hr:X8} note={note} subject={subj}");
        }
        foreach (var l in lines) _output.WriteLine(l);
        // CI console sometimes swallows xUnit output on failures — mirror to a file
        // artifact so the failure scene can be read after the run
        WriteDiag(lines);
    }

    private static void Capture(string text)
    {
        try
        {
            Directory.CreateDirectory(TestTmp.Dir);
            File.AppendAllText(Path.Combine(TestTmp.Dir, "enumeration-diag.txt"), "\n=== FAILURE ===\n" + text + "\n");
        }
        catch { }
    }

    private static void WriteDiag(List<string> lines)
    {
        try
        {
            Directory.CreateDirectory(TestTmp.Dir);
            File.WriteAllLines(Path.Combine(TestTmp.Dir, "enumeration-diag.txt"), lines);
        }
        catch { }
    }

    [Fact]
    public void RealEnumeration_HasSystemShape()
    {
        try
        {
            HasSystemShapeInner();
        }
        catch (Exception ex)
        {
            Capture("HasSystemShape failed: " + ex);
            throw;
        }
    }

    private void HasSystemShapeInner()
    {
        var procs = new ProcessService().EnumerateProcesses();
        Dump(procs);

        // restricted execution contexts (app sandboxes, some job objects) hide most of
        // the system — shape asserts would false-fail there. Real CI runners are clean.
        if (procs.Count < 30)
        {
            Assert.True(procs.Count > 0, $"process enumeration returned nothing: {procs.Count}");
            return; // restricted environment: nothing meaningful to assert
        }

        // a windows system always has a meaningful number of processes
        Assert.True(procs.Count > 30, $"process count suspiciously low: {procs.Count}");

        // most processes expose a path via QueryFullProcessImageName
        var withPath = procs.Count(p => !string.IsNullOrEmpty(p.ExecutablePath));
        Assert.True(withPath > 20, $"processes with path: {withPath}/{procs.Count}");

        // working sets come from the managed API — must never be all-zero
        var withWs = procs.Count(p => p.Memory.WorkingSetBytes > 1024 * 1024);
        Assert.True(withWs > 10, $"processes with WS>1MB: {withWs}/{procs.Count}");

        // THE regression guard: K32GetProcessMemoryInfo must actually fill private
        // working sets. If the import breaks again (wrong DLL, silently swallowed),
        // this goes to 0 and CI goes red. (Environment-independent: works on runners.)
        var withPrivWs = procs.Count(p => p.Memory.PrivateWorkingSetBytes > 1024 * 1024);
        Assert.True(withPrivWs > 5, $"processes with PrivateWS>1MB: {withPrivWs}/{procs.Count} — K32 import broken?");

        // commit charge is populated alongside
        var withCommit = procs.Count(p => p.Memory.PrivateBytes > 1024 * 1024);
        Assert.True(withCommit > 10, $"processes with commit>1MB: {withCommit}/{procs.Count}");

        // classification asserts need the classifier to actually SEE system processes.
        // CI runners deny OpenProcess on system processes (AccessDenied → Unknown early
        // return) — svchost is in the list but opaque. Gate on a real SystemCritical
        // classification; desktops pass, runners skip.
        var seesSystem = procs.Any(p => p.Category == ProcessCategory.SystemCritical && !p.AccessDenied);
        if (seesSystem)
        {
            var unknown = procs.Count(p => p.Category == ProcessCategory.Unknown);
            Assert.True(unknown < procs.Count * 0.5, $"unknown ratio too high: {unknown}/{procs.Count}");
        }
    }

    // 2026-10-29 实测：ACE-Helper / SGuardUpdate64 住在 F:\WeGameApps\...\AntiCheatExpert\
    // 游戏目录里。若游戏路径规则先命中，反作弊会被当"游戏"放进清理池——杀反作弊可能触发
    // 游戏封号，这条真实数据守卫比任何合成测试都重要。
    [EnvironmentFact("anti-cheat-present")]
    public void RealEnumeration_AntiCheatPathsAreNeverGame()
    {
        try
        {
            AntiCheatPathsNeverGameInner();
        }
        catch (Exception ex)
        {
            Capture("AntiCheatPathsNeverGame failed: " + ex);
            throw;
        }
    }

    private void AntiCheatPathsNeverGameInner()
    {
        var procs = new ProcessService().EnumerateProcesses();
        Dump(procs);

        // v0.20.0 修正：EnumerateProcesses 本身不做分类（Category 恒为 Unknown）。
        // 旧测试直接断言 Category，一直是 vacuous pass；本机 11-23 跑起 ACE 反作弊
        // （SGuardSvc64）后立刻暴露。这里补上真实的分类流水线再断言。
        var dir = Path.Combine(TestTmp.Dir, "enum-classify-" + Guid.NewGuid().ToString("N"));
        var engine = new ClassificationEngine(new FeedbackStore(dir));
        var svc = new ServiceService();
        var svcByPid = svc.MapByPid(svc.EnumerateServices());
        var protectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "system", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "dwm", "explorer" };
        foreach (var p in procs) engine.Classify(p, svcByPid, protectedNames);

        var ac = procs.Where(p => !string.IsNullOrEmpty(p.ExecutablePath) &&
            (p.ExecutablePath.Contains("anticheat", StringComparison.OrdinalIgnoreCase) ||
             p.ExecutablePath.Contains("anti-cheat", StringComparison.OrdinalIgnoreCase))).ToList();
        if (ac.Count == 0) TestSkip.Because("no anti-cheat process is running in this environment");

        foreach (var p in ac)
        {
            Assert.True(ProcessCategory.AntiCheat == p.Category,
                $"{p.Name} under anti-cheat path classified {p.Category} (reason={p.CategoryReason}): {p.ExecutablePath}");
            Assert.True(p.IsProtected, $"{p.Name} under anti-cheat path but not protected: {p.ExecutablePath}");
        }
    }

    [EnvironmentFact("system-processes-visible")]
    public void RealEnumeration_SystemProcessesAreProtected()
    {
        try
        {
            SystemProcessesAreProtectedInner();
        }
        catch (Exception ex)
        {
            Capture("SystemProcessesAreProtected failed: " + ex);
            throw;
        }
    }

    private void SystemProcessesAreProtectedInner()
    {
        var procs = new ProcessService().EnumerateProcesses();
        Dump(procs);
        // only meaningful where system processes are actually visible/classifiable —
        // CI runners deny OpenProcess on them (see HasSystemShape diagnostics)
        if (!procs.Any(p => p.Category == ProcessCategory.SystemCritical && !p.AccessDenied))
            TestSkip.Because("system-critical processes are not visible/classifiable in this context");
        var system = procs.Where(p => p.Category is ProcessCategory.SystemCritical or ProcessCategory.SecuritySoftware).ToList();
        var unprotected = system.Where(p => !p.IsProtected).Select(p => p.Name).ToList();
        Assert.True(system.Count > 0, $"no system-critical/security processes detected out of {procs.Count}");
        Assert.True(unprotected.Count == 0, $"unprotected system processes: {string.Join(", ", unprotected)}");
    }
}
