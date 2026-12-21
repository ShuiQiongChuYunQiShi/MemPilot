using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.72.0 外部项目清单商店：mtime 缓存、id 查找（忽略大小写）、项目身份规范化、
/// 过期判定（24h 边界）与文件时间戳。
/// </summary>
public class ExternalProjectStoreTests
{
    private const string ManifestA = """
    {
      "schemaVersion": 1,
      "projects": [
        { "id": "zhishiku", "name": "知库", "memoryBudgetMb": 256 },
        { "id": "videoai", "name": "videoAi", "memoryBudgetMb": 9216 }
      ]
    }
    """;

    private const string ManifestB = """
    {
      "schemaVersion": 1,
      "projects": [ { "id": "other", "memoryBudgetMb": 128 } ]
    }
    """;

    private static string NewDir()
    {
        var dir = Path.Combine(TestTmp.Dir, "ext-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Refresh_ParsesAndCachesByMtime_ReReadsAfterChange()
    {
        var dir = NewDir();
        try
        {
            var path = Path.Combine(dir, "external-projects.json");
            File.WriteAllText(path, ManifestA);
            var store = new ExternalProjectStore();

            var first = store.Refresh(path);
            Assert.True(first.Ok, first.Error);
            Assert.Equal(2, first.Projects.Count);
            Assert.NotNull(first.FileMtimeUtc);

            // 文件未变：命中缓存（同一个结果对象，不重读）
            var again = store.Refresh(path);
            Assert.Same(first, again);

            // 改了文件时间与内容：重新解析
            File.WriteAllText(path, ManifestB);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5));
            var changed = store.Refresh(path);
            Assert.NotSame(first, changed);
            Assert.Equal("other", Assert.Single(changed.Projects).Id);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void Refresh_MissingFile_ReturnsNotFound_AndDoesNotThrow()
    {
        var dir = NewDir();
        try
        {
            var store = new ExternalProjectStore();
            var r = store.Refresh(Path.Combine(dir, "missing.json"));
            Assert.False(r.Ok);
            Assert.Equal("not_found", r.Error);
            Assert.Null(r.FileMtimeUtc);
            Assert.Null(store.FindById("zhishiku"));
            Assert.False(store.IsStale(DateTime.UtcNow));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void FindById_IsCaseInsensitive_AndTrims()
    {
        var dir = NewDir();
        try
        {
            var path = Path.Combine(dir, "external-projects.json");
            File.WriteAllText(path, ManifestA);
            var store = new ExternalProjectStore();
            store.Refresh(path);

            Assert.Equal("zhishiku", store.FindById("  ZhiShiKu  ")?.Id);
            Assert.Equal("videoai", store.FindById("VIDEOAI")?.Id);
            Assert.Null(store.FindById("nope"));
            Assert.Null(store.FindById(""));
            Assert.Null(store.FindById(null));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void CanonicalizeProject_MatchesExternalId_UnknownKeptAsFreeString()
    {
        var dir = NewDir();
        try
        {
            var path = Path.Combine(dir, "external-projects.json");
            File.WriteAllText(path, ManifestA);
            var store = new ExternalProjectStore();
            store.Refresh(path);

            Assert.Equal("zhishiku", store.CanonicalizeProject("ZHISHIKU"));
            Assert.Equal("zhishiku", store.CanonicalizeProject("  zHiShiKu "));
            // 未命中：保留自由字符串（trim，超长截断 64），向后兼容
            Assert.Equal("my-custom-job", store.CanonicalizeProject("  my-custom-job  "));
            Assert.Equal(64, store.CanonicalizeProject(new string('x', 80))!.Length);
            Assert.Null(store.CanonicalizeProject("   "));
            Assert.Null(store.CanonicalizeProject(null));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void IsStale_ThresholdIs24Hours_NullIsNotStale()
    {
        var now = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);
        Assert.False(ExternalProjectSource.IsStale(null, now));
        Assert.False(ExternalProjectSource.IsStale(now.AddHours(-23), now));
        Assert.False(ExternalProjectSource.IsStale(now.AddHours(-24), now));     // 恰好 24h 不算过期
        Assert.True(ExternalProjectSource.IsStale(now.AddHours(-24).AddSeconds(-1), now));

        var dir = NewDir();
        try
        {
            var path = Path.Combine(dir, "external-projects.json");
            File.WriteAllText(path, ManifestA);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-25));
            var store = new ExternalProjectStore();
            store.Refresh(path);
            Assert.True(store.IsStale(DateTime.UtcNow));

            File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
            store.Refresh(path);
            Assert.False(store.IsStale(DateTime.UtcNow));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
