using System.Text.Json;
using MemPilot.App.Cli;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// A06-C2（2026-12-15 执行手册）：脱敏报告按字段白名单生成，原始记录保持原样，用户可取消。
///
/// 在路径、备注、嵌套字段、命令行、令牌里注入标记值，脱敏输出必须零命中；
/// 预览/取消不落盘、输出目录失败不得误报成功。
/// </summary>
public class RedactedReportTests : IDisposable
{
    private readonly string _dir;
    private static readonly DateTime Base = new(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc);

    public RedactedReportTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "a06-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static readonly string[] Markers =
    {
        @"C:\Users\Alice\SecretProj\prompt.txt",
        "SECRET_USER_ALICE",
        "SECRET_PROC_NAME",
        "SECRET_CMDLINE --token abc",
        "SECRET_PROMPT_BODY",
        "SECRET_NESTED_VALUE",
        "SECRET_TOKEN_123",
    };

    private static string MarkerBlob => string.Join(" | ", Markers) + " | {\"nested\":\"SECRET_NESTED_VALUE\"}";

    private static (List<DecisionEntry> decisions, List<AuditEntry> audits) SampleRaw()
    {
        var decisions = new List<DecisionEntry>
        {
            new()
            {
                TimestampUtc = Base,
                Kind = "Lease",
                Target = "comfyui-job-42 (PID 1234) " + MarkerBlob,
                Decision = "开始",
                Code = "lease.started",
                Reason = "申请 12 GB " + MarkerBlob,
                Args = new[] { MarkerBlob },
            },
            new()
            {
                TimestampUtc = Base.AddMinutes(1),
                Kind = "SECRET_KIND",
                Target = MarkerBlob,
                Decision = "SECRET_DECISION",
                Code = "SECRET_CODE",
                Reason = MarkerBlob,
                Args = new[] { "SECRET_ARG" },
            },
        };
        var audits = new List<AuditEntry>
        {
            new()
            {
                TimestampUtc = Base.AddSeconds(5),
                Action = "L1TrimAll",
                Target = "-",
                Level = "L1Trim",
                Result = "压缩 3 个 " + MarkerBlob,
                Details = MarkerBlob,
                MemoryBeforeBytes = 1000L * 1048576,
                MemoryAfterBytes = 500L * 1048576,
            },
            new()
            {
                TimestampUtc = Base.AddMinutes(2),
                Action = "SECRET_ACTION",
                Target = MarkerBlob,
                Level = "SECRET_LEVEL",
                Result = "SECRET_RESULT " + MarkerBlob,
                Details = MarkerBlob,
                MemoryBeforeBytes = 0,
                MemoryAfterBytes = 0,
            },
        };
        return (decisions, audits);
    }

    [Fact]
    public void Build_FieldAllowlist_ZeroMarkerLeak_AndOriginalUntouched()
    {
        var (decisions, audits) = SampleRaw();
        var before = JsonSerializer.Serialize(new { decisions, audits });

        var report = RedactedReport.Build(decisions, audits, "0.0.0-test", Base.AddMinutes(5));
        var json = JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        });

        foreach (var marker in Markers)
            Assert.DoesNotContain(marker, json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SECRET_ARG", json);
        Assert.DoesNotContain("SECRET_KIND", json);
        Assert.DoesNotContain("SECRET_DECISION", json);
        Assert.DoesNotContain("SECRET_CODE", json);
        Assert.DoesNotContain("SECRET_ACTION", json);
        Assert.DoesNotContain("SECRET_RESULT", json);

        // 原始记录保持原样（未修改/未被替换）
        var after = JsonSerializer.Serialize(new { decisions, audits });
        Assert.Equal(before, after);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("MemPilot", root.GetProperty("tool").GetString());
        Assert.Equal("0.0.0-test", root.GetProperty("toolVersion").GetString());
        Assert.Equal(Base.ToString("O"), root.GetProperty("timeRange").GetProperty("fromUtc").GetString());
        Assert.Equal(Base.AddMinutes(2).ToString("O"), root.GetProperty("timeRange").GetProperty("toUtc").GetString());
        Assert.Equal(2, root.GetProperty("counts").GetProperty("decisions").GetInt32());
        Assert.Equal(2, root.GetProperty("counts").GetProperty("audits").GetInt32());
        Assert.Equal(1, root.GetProperty("counts").GetProperty("decisionsByCategory").GetProperty("lease").GetInt32());
        Assert.Equal(1, root.GetProperty("counts").GetProperty("decisionsByCategory").GetProperty("other").GetInt32());
        Assert.Equal(1, root.GetProperty("counts").GetProperty("decisionsByOutcome").GetProperty("executed").GetInt32());
        Assert.Equal(1, root.GetProperty("counts").GetProperty("decisionsByOutcome").GetProperty("unknown").GetInt32());
        Assert.Equal(1, root.GetProperty("counts").GetProperty("auditsByAction").GetProperty("trim").GetInt32());
        Assert.Equal(1, root.GetProperty("counts").GetProperty("auditsByAction").GetProperty("other").GetInt32());

        var rr = root.GetProperty("resourceRange");
        Assert.Equal(1, rr.GetProperty("samples").GetInt32());
        Assert.Equal(500L * 1048576, rr.GetProperty("minAvailableBytes").GetInt64());
        Assert.Equal(1000L * 1048576, rr.GetProperty("maxAvailableBytes").GetInt64());

        var events = root.GetProperty("events");
        Assert.Equal(4, events.GetArrayLength());
        foreach (var e in events.EnumerateArray())
        {
            Assert.Contains(e.GetProperty("category").GetString(),
                new[] { "lease", "other", "trim" });
            Assert.Contains(e.GetProperty("outcome").GetString(),
                new[] { "executed", "unknown" });
        }
    }

    [Fact]
    public void Build_AuditOutcome_PrefersCodeOverChineseText()
    {
        // v0.83.0：有 Code 时按 Code 判定，不再依赖中文 Result 前缀。
        var audits = new List<AuditEntry>
        {
            new() { TimestampUtc = Base, Action = "Trim", Result = "已执行", Code = "guard.rejected", Args = new[] { "#Guard_self" } },
            new() { TimestampUtc = Base, Action = "Trim", Result = "失败", Code = "cleanup.resume_ok" },
            new() { TimestampUtc = Base, Action = "Trim", Result = "失败" },   // 无 code -> 文本判定
        };
        var report = RedactedReport.Build(new List<DecisionEntry>(), audits, "0.0.0-test", Base.AddMinutes(5));
        Assert.Equal(2, report.Counts.AuditsByOutcome["failed"]);
        Assert.Equal(1, report.Counts.AuditsByOutcome["executed"]);
    }

    // ---------- v0.88.0（R23-06）：显式 code → outcome 映射 ----------

    [Fact]
    public void Build_AuditCodeMap_IsExplicit_AndBlockedIsFailed()
    {
        // 旧实现按前缀/后缀猜：resume.blocked 归 skipped、resume.retry / resume.gave_up 归 executed。
        // 新实现：显式映射表；未登记的 code → unknown（不再猜测）。
        var audits = new List<AuditEntry>
        {
            new() { TimestampUtc = Base, Action = "Resume", Code = "resume.blocked", Result = "恢复被阻塞" },
            new() { TimestampUtc = Base, Action = "Resume", Code = "resume.retry", Result = "恢复重试" },
            new() { TimestampUtc = Base, Action = "Resume", Code = "resume.gave_up", Result = "恢复放弃" },
            new() { TimestampUtc = Base, Action = "Resume", Code = "resume.cancelled", Result = "恢复取消" },
            new() { TimestampUtc = Base, Action = "Resume", Code = "cleanup.resume_skipped", Result = "跳过" },
            new() { TimestampUtc = Base, Action = "Resume", Code = "resume.auto", Result = "自动恢复" },
            new() { TimestampUtc = Base, Action = "Trim", Code = "commit.floor_trim_mild", Result = "温和压缩" },
            new() { TimestampUtc = Base, Action = "Trim", Code = "some.future_code", Result = "未来 code" },
        };
        var report = RedactedReport.Build(new List<DecisionEntry>(), audits, "0.0.0-test", Base.AddMinutes(5));

        Assert.Equal(3, report.Counts.AuditsByOutcome["failed"]);   // blocked / retry / gave_up
        Assert.Equal(2, report.Counts.AuditsByOutcome["skipped"]);  // cancelled / resume_skipped
        Assert.Equal(2, report.Counts.AuditsByOutcome["executed"]); // resume.auto / floor_trim_mild
        Assert.Equal(1, report.Counts.AuditsByOutcome["unknown"]);  // some.future_code — 不猜
    }

    [Fact]
    public void Build_DaysFilter_KeepsOnlyWindow()
    {
        var (decisions, audits) = SampleRaw();
        var report = RedactedReport.Build(decisions, audits, "v", Base.AddDays(2), days: 1);
        Assert.Equal(0, report.Counts.Decisions);
        Assert.Equal(0, report.Counts.Audits);
        Assert.Equal(0, report.ResourceRange.Samples);
        Assert.Equal(1, report.TimeRange.WindowDays);
    }

    private static (int code, string stdout, string stderr) RunCli(string[] args, string? input = null)
    {
        var so = new StringWriter();
        var se = new StringWriter();
        var code = RedactedReportExport.RunWithIO(args, new StringReader(input ?? ""), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private string WriteDataDir()
    {
        var (decisions, audits) = SampleRaw();
        var data = Path.Combine(_dir, "data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "decisions.json"), JsonSerializer.Serialize(decisions));
        File.WriteAllText(Path.Combine(data, "audit.json"), JsonSerializer.Serialize(audits));
        return data;
    }

    [Fact]
    public void Cli_CancelDoesNotWriteOrCreateDirectories_CancelKeepsOriginal()
    {
        var data = WriteDataDir();
        var outPath = Path.Combine(_dir, "newdir", "redacted.json");

        var (code, stdout, stderr) = RunCli(new[]
        {
            "report", "export", "--data-dir", data, "--out", outPath
        }, input: "n\n");

        Assert.Equal(0, code);
        Assert.False(File.Exists(outPath));
        Assert.False(Directory.Exists(Path.Combine(_dir, "newdir")));
        Assert.Contains("已取消：未写入任何文件", stderr);
        Assert.Contains("schemaVersion", stdout);          // 预览已展示
        foreach (var marker in Markers) Assert.DoesNotContain(marker, stdout);
    }

    [Fact]
    public void Cli_ConfirmWritesRedactedFileOnlyAfterYes()
    {
        var data = WriteDataDir();
        var outPath = Path.Combine(_dir, "newdir", "redacted.json");

        var (code, stdout, stderr) = RunCli(new[]
        {
            "report", "export", "--data-dir", data, "--out", outPath
        }, input: "y\n");

        Assert.Equal(0, code);
        Assert.True(File.Exists(outPath));
        Assert.Contains("已导出脱敏报告", stdout);
        var written = File.ReadAllText(outPath);
        foreach (var marker in Markers) Assert.DoesNotContain(marker, written);
        using var doc = JsonDocument.Parse(written);
        Assert.Equal(2, doc.RootElement.GetProperty("counts").GetProperty("decisions").GetInt32());
        Assert.DoesNotContain("错误", stderr);
    }

    [Fact]
    public void Cli_PreviewNeverWrites_EvenWithOut()
    {
        var data = WriteDataDir();
        var outPath = Path.Combine(_dir, "preview-only.json");
        var (code, stdout, stderr) = RunCli(new[]
        {
            "report", "export", "--data-dir", data, "--out", outPath, "--preview", "--yes"
        });
        Assert.Equal(0, code);
        Assert.False(File.Exists(outPath));
        Assert.Contains("schemaVersion", stdout);
    }

    [Fact]
    public void Cli_WriteFailureIsReported_NotTreatedAsSuccess()
    {
        var data = WriteDataDir();
        var blocker = Path.Combine(_dir, "blocked");
        File.WriteAllText(blocker, "x");   // 让父路径无法作为目录创建
        var outPath = Path.Combine(blocker, "report.json");

        var (code, stdout, stderr) = RunCli(new[]
        {
            "report", "export", "--data-dir", data, "--out", outPath, "--yes"
        });

        Assert.Equal(1, code);
        Assert.Contains("导出失败", stderr);
        Assert.DoesNotContain("已导出脱敏报告", stdout);
    }

    [Fact]
    public void Cli_InvalidArgsReturnUsageCode_AndMissingDataDirIsNotCreated()
    {
        var (code, _, stderr) = RunCli(new[] { "report", "export", "--days", "0" });
        Assert.Equal(2, code);
        Assert.Contains("--days", stderr);

        var missing = Path.Combine(_dir, "never-created");
        var (code2, stdout2, _) = RunCli(new[] { "report", "export", "--data-dir", missing });
        Assert.Equal(0, code2);
        Assert.False(Directory.Exists(missing));
        Assert.Contains("\"decisions\":0", stdout2.Replace(" ", ""));
    }

    [Fact]
    public void AppEntry_IsBeforeSingleInstance_AndAuditExportUntouched()
    {
        var app = File.ReadAllText(Path.Combine(TestTmp.RepoRoot, "src", "MemPilot.App", "App.xaml.cs"));
        int reportBranch = app.IndexOf("Cli.RedactedReportExport.Run", StringComparison.Ordinal);
        Assert.True(reportBranch > 0);
        int mutex = app.IndexOf("_singleInstance = new Mutex", StringComparison.Ordinal);
        Assert.True(mutex > reportBranch, "report export 必须在单实例互斥之前拦截");
        Assert.Contains("Cli.AuditExport.Run", app);   // 本地完整报告入口保留
    }
}
