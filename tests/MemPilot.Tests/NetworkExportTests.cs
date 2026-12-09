using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.48.0：断连现场导出。核心约束是**只读源目录**——
/// 导出顺手清理历史会毁掉唯一的现场。
/// </summary>
public class NetworkExportTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(TestTmp.Dir, "mt-tests-netexport-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void ExportIncidentBundle_CopiesFiles_WithoutPruningHistory()
    {
        var history = Path.Combine(_dir, "history");
        Directory.CreateDirectory(history);
        var recent = Path.Combine(history, "netinc-20261209-120000.jsonl");
        var stale = Path.Combine(history, "netinc-20200101-000000.jsonl");
        File.WriteAllText(recent, "{\"TcpPorts\":1}");
        File.WriteAllText(stale, "{\"TcpPorts\":1}");
        File.WriteAllText(Path.Combine(_dir, "audit.json"), "[]");

        var rec = new NetworkHealthRecorder(_dir, pruneOnCreate: false);
        var outDir = Path.Combine(_dir, "export");
        var result = rec.ExportIncidentBundle(outDir, maxIncidents: 10);

        Assert.Equal(outDir, result);
        Assert.True(File.Exists(stale), "导出不得清理源目录（过期文件也必须原样保留）");
        Assert.True(File.Exists(Path.Combine(outDir, Path.GetFileName(recent))));
        Assert.True(File.Exists(Path.Combine(outDir, "audit.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "MANIFEST.txt")));
    }

    [Fact]
    public void ExportIncidentBundle_NothingToExport_ReturnsNull()
    {
        Directory.CreateDirectory(_dir);
        var rec = new NetworkHealthRecorder(_dir, pruneOnCreate: false);

        Assert.Null(rec.ExportIncidentBundle(Path.Combine(_dir, "export")));
    }
}
