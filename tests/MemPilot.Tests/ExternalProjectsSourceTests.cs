using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.71.0 外部项目清单解析：合法形状、未知字段忽略、缺省容错、错误码、
/// 大小/数量上限与默认路径解析。
/// </summary>
public class ExternalProjectsSourceTests
{
    private const string Valid = """
    {
      "schemaVersion": 1,
      "generatedAt": "2026-12-20T08:00:00Z",
      "source": "wharf",
      "unknownTopField": 123,
      "projects": [
        {
          "id": "zhishiku",
          "name": "知…",
          "kind": "service",
          "root": "D:\\work\\zhishiku",
          "memoryBudgetMb": 256,
          "vramBudgetMb": null,
          "ports": [7801, 0, 99999, "x"],
          "units": [
            { "id": "server", "pids": [ { "pid": 1234, "startTime": "2026-12-20T07:59:30Z" }, 1235 ] }
          ],
          "extra": true
        },
        { "id": "guiyi", "memoryBudgetMb": 0, "ports": [100] }
      ]
    }
    """;

    [Fact]
    public void Parse_ValidManifest_KeepsKnownFieldsAndDefaults()
    {
        var r = ExternalProjectSource.Parse(Valid);

        Assert.True(r.Ok, r.Error);
        Assert.Equal("wharf", r.DeclaredSource);
        Assert.Equal("2026-12-20T08:00:00Z", r.GeneratedAt);
        Assert.Equal(2, r.Projects.Count);

        var z = r.Projects[0];
        Assert.Equal("zhishiku", z.Id);
        Assert.Equal("知…", z.Name);
        Assert.Equal("service", z.Kind);
        Assert.Equal(@"D:\work\zhishiku", z.Root);
        Assert.Equal(256, z.MemoryBudgetMb);
        Assert.Null(z.VramBudgetMb);
        Assert.Equal(new[] { 7801 }, z.Ports);           // 0 / 99999 / 非数字被过滤
        Assert.Single(z.Units);
        Assert.Equal("server", z.Units[0].Id);
        Assert.Equal(2, z.Units[0].Pids.Count);
        Assert.Equal(1234, z.Units[0].Pids[0].Pid);
        Assert.Equal(new DateTime(2026, 12, 20, 7, 59, 30, DateTimeKind.Utc), z.Units[0].Pids[0].StartTimeUtc);
        Assert.Equal(1235, z.Units[0].Pids[1].Pid);
        Assert.Null(z.Units[0].Pids[1].StartTimeUtc);

        var g = r.Projects[1];
        Assert.Equal("guiyi", g.Id);
        Assert.Equal("guiyi", g.Name);                   // name 缺省回落 id
        Assert.Null(g.MemoryBudgetMb);                   // 非正预算 → null
        Assert.Null(g.Root);
        Assert.Empty(g.Units);
    }

    [Fact]
    public void Parse_EpochMillisStartTime_IsAccepted()
    {
        var json = """
        { "schemaVersion": 1, "projects": [
          { "id": "p", "units": [ { "id": "u", "pids": [ { "pid": 7, "startTime": 1797754041632 } ] } ] } ] }
        """;
        var r = ExternalProjectSource.Parse(json);
        Assert.True(r.Ok);
        var st = r.Projects[0].Units[0].Pids[0].StartTimeUtc;
        Assert.NotNull(st);
        Assert.Equal(2026, st!.Value.Year);
        Assert.Equal(DateTimeKind.Utc, st.Value.Kind);
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("{ not json", "invalid_json")]
    [InlineData("[]", "invalid_root")]
    [InlineData("{}", "missing_schema")]
    [InlineData("""{"schemaVersion": 2, "projects": []}""", "unsupported_schema: 2")]
    [InlineData("""{"schemaVersion": 1}""", "missing_projects")]
    public void Parse_Errors_ReturnShortCodesNeverThrow(string json, string expectedError)
    {
        var r = ExternalProjectSource.Parse(json);
        Assert.False(r.Ok);
        Assert.Equal(expectedError, r.Error);
        Assert.Empty(r.Projects);
    }

    [Fact]
    public void Parse_TooManyProjects_IsRejected()
    {
        var json = "{\"schemaVersion\":1,\"projects\":[" +
                   string.Join(",", Enumerable.Repeat("{\"id\":\"x\"}", ExternalProjectSource.MaxProjects + 1)) + "]}";
        var r = ExternalProjectSource.Parse(json);
        Assert.False(r.Ok);
        Assert.Equal("too_many_projects", r.Error);
    }

    [Fact]
    public void Parse_TooLarge_IsRejectedBeforeParsing()
    {
        var big = new string('a', ExternalProjectSource.MaxBytes + 1);
        var r = ExternalProjectSource.Parse(big);
        Assert.False(r.Ok);
        Assert.Equal("too_large", r.Error);
    }

    [Fact]
    public void LoadFile_Missing_ReturnsNotFound_AndValidFileParses()
    {
        var dir = Path.Combine(TestTmp.Dir, "external-projects-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var missing = Path.Combine(dir, "missing.json");
            Assert.Equal("not_found", ExternalProjectSource.LoadFile(missing).Error);

            var path = Path.Combine(dir, "external-projects.json");
            File.WriteAllText(path, Valid);
            var ok = ExternalProjectSource.LoadFile(path);
            Assert.True(ok.Ok, ok.Error);
            Assert.Equal(2, ok.Projects.Count);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void ResolveDefaultPath_ConfiguredWins_OtherwiseDataDirFile()
    {
        Assert.Equal(@"X:\custom.json",
            ExternalProjectSource.ResolveDefaultPath(@"  X:\custom.json  ", @"C:\data"));
        Assert.Equal(Path.Combine(@"C:\data", "external-projects.json"),
            ExternalProjectSource.ResolveDefaultPath("", @"C:\data"));
        Assert.Equal(Path.Combine(@"C:\data", "external-projects.json"),
            ExternalProjectSource.ResolveDefaultPath(null, @"C:\data"));
    }
}
