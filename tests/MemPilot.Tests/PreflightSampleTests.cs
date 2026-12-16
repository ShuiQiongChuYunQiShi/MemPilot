using System.Text.Json;
using MemPilot.App.Cli;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// A05 交付守卫：docs/samples 下的三组公开合成样例必须与 Preflight.Evaluate 的判定一致。
/// 另一人只用样例 + 文档即可复核；这里防止文档样例与实现漂移。
/// </summary>
public class PreflightSampleTests
{
    private static readonly string[] Samples =
    {
        "sample-01-insufficient",
        "sample-02-device-unknown",
        "sample-03-meets-but-job-failed",
    };

    [Theory]
    [InlineData("sample-01-insufficient")]
    [InlineData("sample-02-device-unknown")]
    [InlineData("sample-03-meets-but-job-failed")]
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
