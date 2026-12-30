using System.Text.Json;
using MemPilot.App.Cli;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// A05 交付守卫：docs/samples 下的公开合成样例必须与 Preflight.Evaluate 的判定一致
/// （v0.106.0 起四个 Evaluate 样例 + 一个匿名失败样例）；另一人只用样例 + 文档即可复核；
/// 这里防止文档样例与实现漂移，并扫描样例不含敏感标记。
/// </summary>
public class PreflightSampleTests
{
    private static readonly string[] Samples =
    {
        "sample-01-insufficient",
        "sample-02-device-unknown",
        "sample-03-meets-but-job-failed",
        "sample-04-single-gpu-usage-unavailable",
    };

    [Theory]
    [InlineData("sample-01-insufficient")]
    [InlineData("sample-02-device-unknown")]
    [InlineData("sample-03-meets-but-job-failed")]
    [InlineData("sample-04-single-gpu-usage-unavailable")]
    public void Sample_MatchesPreflightEvaluation(string name)
    {
        var dir = Path.Combine(TestTmp.RepoRoot, "docs", "samples", name);
        using var inputDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "input.json")));
        using var expectedDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "expected.json")));
        var input = inputDoc.RootElement;
        var expected = expectedDoc.RootElement;

        var snapEl = input.GetProperty("snapshot");
        var snap = new Preflight.MachineSnapshot
        {
            SampledAtUtc = ParseUtc(snapEl.GetProperty("sampledAtUtc").GetString()!),
            AvailableRamGib = ReadNullableDouble(snapEl.GetProperty("availableRamGib")),
            CommitHeadroomGib = ReadNullableDouble(snapEl.GetProperty("commitHeadroomGib")),
            SingleGpuFreeGib = ReadNullableDouble(snapEl.GetProperty("singleGpuFreeGib")),
            GpuSource = snapEl.GetProperty("gpuSource").GetString()!,
            GpuUnknownReason = snapEl.TryGetProperty("gpuUnknownReason", out var r) && r.ValueKind != JsonValueKind.Null
                ? r.GetString() : null,
        };
        var req = input.GetProperty("requirements");
        var now = ParseUtc(input.GetProperty("nowUtc").GetString()!);

        var actual = Preflight.Evaluate(snap,
            ReadNullableDouble(req.GetProperty("ramGib")),
            ReadNullableDouble(req.GetProperty("commitGib")),
            ReadNullableDouble(req.GetProperty("vramGib")),
            now);

        Assert.Equal(expected.GetProperty("assessment").GetString(), actual.Assessment);
        Assert.Equal(
            expected.GetProperty("reasons").EnumerateArray().Select(x => x.GetString()!).ToArray(),
            actual.Reasons.ToArray());

        AssertDim(expected.GetProperty("ram"), actual.Ram);
        AssertDim(expected.GetProperty("commitHeadroom"), actual.CommitHeadroom);
        AssertDim(expected.GetProperty("targetGpu"), actual.TargetGpu);

        // 样例页面承诺的公开形状：JSON 可序列化且字段完整
        var json = Preflight.Serialize(actual);
        Assert.Contains("\"schemaVersion\":1", json);
        Assert.Contains("\"actionsTaken\":[]", json);
    }

    [Fact]
    public void AllDeclaredSamplesExist_WithInputAndExpected()
    {
        foreach (var name in Samples)
        {
            var dir = Path.Combine(TestTmp.RepoRoot, "docs", "samples", name);
            Assert.True(File.Exists(Path.Combine(dir, "input.json")), $"{name}: missing input.json");
            Assert.True(File.Exists(Path.Combine(dir, "expected.json")), $"{name}: missing expected.json");
        }
        Assert.True(File.Exists(Path.Combine(TestTmp.RepoRoot, "docs", "samples", "README.md")));
        Assert.True(File.Exists(Path.Combine(TestTmp.RepoRoot, "docs", "samples", "README.en.md")));
    }

    // v0.106.0（D36）：匿名失败样例存在，且所有 samples/sample-* 文件都不含真实路径/凭据标记。
    [Fact]
    public void Sample05_AnonymizedFailure_Exists_AndSamplesHaveNoSensitiveMarkers()
    {
        var samplesRoot = Path.Combine(TestTmp.RepoRoot, "docs", "samples");
        var report = Path.Combine(samplesRoot, "sample-05-anonymized-failure", "failure-report.md");
        Assert.True(File.Exists(report), "sample-05 failure-report.md missing");
        var text = File.ReadAllText(report);
        Assert.Contains("synthetic", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("anonym", text, StringComparison.OrdinalIgnoreCase);

        var markers = new[]
        {
            "C:\\Users\\", "/home/", "Bearer ", "api_key", "token", "password", "secret"
        };
        foreach (var file in Directory.EnumerateFiles(samplesRoot, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(samplesRoot, file).Replace('\\', '/');
            if (!rel.StartsWith("sample-", StringComparison.Ordinal)) continue;
            var content = File.ReadAllText(file);
            foreach (var marker in markers)
            {
                // sample-05 明确写了 "without ... tokens"? 这里统一禁止样例数据出现这些标记值；
                // 文档说明放在 README（不在 sample-* 目录内）。
                Assert.False(content.Contains(marker, StringComparison.OrdinalIgnoreCase),
                    $"{rel}: contains sensitive marker '{marker}'");
            }
        }
    }

    private static void AssertDim(JsonElement exp, Preflight.DimResult actual)
    {
        Assert.Equal(ReadNullableDouble(exp.GetProperty("observed")), actual.Observed);
        Assert.Equal(ReadNullableDouble(exp.GetProperty("required")), actual.Required);
        Assert.Equal(ReadNullableDouble(exp.GetProperty("shortfall")), actual.Shortfall);
        Assert.Equal(exp.GetProperty("state").GetString(), actual.State);
        if (exp.TryGetProperty("source", out var src))
            Assert.Equal(src.GetString(), actual.Source);
    }

    private static double? ReadNullableDouble(JsonElement e)
        => e.ValueKind == JsonValueKind.Null ? null : e.GetDouble();

    private static DateTime ParseUtc(string s)
        => DateTime.Parse(s, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();
}
