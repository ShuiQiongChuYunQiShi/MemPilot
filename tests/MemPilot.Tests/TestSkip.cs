using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Sockets;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.105.0 (D27): explicit static skip based on environment, with a reported reason.
/// xunit 2.9's runner does not support dynamic SkipException, so we evaluate the
/// condition at discovery time and set FactAttribute.Skip (TRX shows NotExecuted + reason).
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class EnvironmentFactAttribute : FactAttribute
{
    public EnvironmentFactAttribute(string condition)
    {
        var reason = TestEnvironment.SkipReason(condition);
        if (reason != null) Skip = reason;
    }
}

internal static class TestEnvironment
{
    private static readonly Lazy<List<ProcessInfo>> RawProcesses =
        new(() => new ProcessService().EnumerateProcesses());

    private static readonly Lazy<bool> GpuUsageAvailable = new(() =>
    {
        using var svc = new GpuUsageService();
        svc.Sample();
        return svc.Available;
    });

    public static string? SkipReason(string condition) => condition switch
    {
        "windows-only" => OperatingSystem.IsWindows() ? null : "Windows-only test",
        "non-linux" => OperatingSystem.IsLinux() ? "This test targets non-Linux platforms" : null,
        "gpu-usage" => GpuUsageAvailable.Value ? null : "GPU per-process usage counters are unavailable in this environment",
        "display-adapters" => new GpuInfoService().GetAdapters().Count > 0 ? null
            : "no display adapters available: " + GpuInfoService.LastDiag,
        "real-behavior-ledger" => File.Exists(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MemPilot", "behavior.json"))
            ? null : "behavior.json not found under %APPDATA%\\MemPilot",
        "svchost" => File.Exists(Path.Combine(Environment.SystemDirectory, "svchost.exe"))
            ? null : "svchost.exe not found under SystemDirectory",
        "armoury-vivo-whitelist" => VerifiedProcessWhitelist.All.Any(e =>
            e.Members.Any(m => m.Contains("armoury", StringComparison.OrdinalIgnoreCase)
                            || m.Contains("vivo", StringComparison.OrdinalIgnoreCase)))
            ? null : "no Armoury/vivo flagshipped entry in the whitelist",
        "anti-cheat-present" => RawProcesses.Value.Any(p => !string.IsNullOrEmpty(p.ExecutablePath) &&
            (p.ExecutablePath.Contains("anticheat", StringComparison.OrdinalIgnoreCase) ||
             p.ExecutablePath.Contains("anti-cheat", StringComparison.OrdinalIgnoreCase)))
            ? null : "no anti-cheat process is running in this environment",
        "system-processes-visible" => RawProcesses.Value.Any(p =>
            p.Category == ProcessCategory.SystemCritical && !p.AccessDenied)
            ? null : "system-critical processes are not visible/classifiable in this context",
        "bash" => FindBashOrNull() != null ? null : "bash not found (set MEMTEST_BASH or install Git Bash)",
        "ipv6-loopback" => Ipv6LoopbackUsable() ? null : "IPv6 loopback socket is unavailable in this environment",
        _ => null
    };

    private static bool Ipv6LoopbackUsable()
    {
        try
        {
            if (!Socket.OSSupportsIPv6) return false;
            using var s = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
            s.Bind(new IPEndPoint(IPAddress.IPv6Loopback, 0));
            return true;
        }
        catch { return false; }
    }

    public static string? FindBashOrNull()
    {
        var candidates = new List<string>();
        var explicitBash = Environment.GetEnvironmentVariable("MEMTEST_BASH");
        if (!string.IsNullOrWhiteSpace(explicitBash)) candidates.Add(explicitBash.Trim());
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var root in new[] { pf, pf86 })
        {
            if (string.IsNullOrEmpty(root)) continue;
            candidates.Add(Path.Combine(root, "Git", "bin", "bash.exe"));
            candidates.Add(Path.Combine(root, "Git", "usr", "bin", "bash.exe"));
        }
        if (!string.IsNullOrEmpty(local))
        {
            candidates.Add(Path.Combine(local, "Programs", "Git", "bin", "bash.exe"));
            candidates.Add(Path.Combine(local, "Programs", "Git", "usr", "bin", "bash.exe"));
        }
        candidates.Add(@"C:\Program Files\Git\bin\bash.exe");
        candidates.Add(@"C:\Program Files\Git\usr\bin\bash.exe");
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var name in new[] { "bash.exe", "bash" })
            {
                try
                {
                    var c = Path.Combine(dir.Trim(), name);
                    var lower = c.ToLowerInvariant();
                    if (lower.Contains(@"\windows\system32\bash") || lower.Contains(@"\windowsapps\bash")) continue;
                    if (File.Exists(c)) candidates.Add(c);
                }
                catch { }
            }
        }
        if (File.Exists("/bin/bash")) candidates.Add("/bin/bash");
        if (File.Exists("/usr/bin/bash")) candidates.Add("/usr/bin/bash");
        return candidates.FirstOrDefault(File.Exists);
    }
}

/// <summary>Runtime guard for environment assumptions inside a running test.</summary>
internal static class TestSkip
{
    [DoesNotReturn]
    public static void Because(string reason)
    {
        // xunit 2.9 runner treats SkipException as a failure, so fail with an explicit
        // SKIP marker message instead of silently returning (tests should be gated by
        // [EnvironmentFact] at discovery; reaching here means the environment changed mid-run).
        Assert.Fail("SKIP: " + reason);
    }
}
