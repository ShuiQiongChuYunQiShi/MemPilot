using System.Net;
using System.Text;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// <see cref="UpdateService"/> 的网络层测试（v0.33.0）。
/// 全部走假 <see cref="HttpMessageHandler"/>，**不联网**——所以可以在 CI 里稳定跑，
/// 也证明了"检查失败不影响主流程"这条设计。
/// </summary>
public class UpdateServiceTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode, string)> Routes { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> RequestedUrls { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var url = request.RequestUri!.ToString();
            RequestedUrls.Add(url);
            if (Routes.TryGetValue(url, out var r))
                return Task.FromResult(new HttpResponseMessage(r.Item1)
                {
                    Content = new StringContent(r.Item2, Encoding.UTF8, "application/json"),
                });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private static HttpClient Client(FakeHandler h) => new(h) { Timeout = TimeSpan.FromSeconds(5) };

    private static string ReleaseJson(string tag, params (string name, string url, long size)[] assets)
    {
        var arr = string.Join(",", assets.Select(a =>
            $$"""{"name":"{{a.name}}","browser_download_url":"{{a.url}}","size":{{a.size}}}"""));
        return $$"""
            { "tag_name": "{{tag}}",
              "body": "notes here",
              "html_url": "https://github.com/o/r/releases/tag/{{tag}}",
              "assets": [ {{arr}} ] }
            """;
    }

    // ---- 检查 ----

    [Fact]
    public async Task Check_FindsNewerVersionAndBothAssets()
    {
        var h = new FakeHandler();
        h.Routes[UpdateService.LatestReleaseApi] = (HttpStatusCode.OK, ReleaseJson("v0.34.0",
            ("MemPilot-0.34.0-win-x64.exe", "https://x/1", 1234),
            ("SHA256SUMS.txt", "https://x/sums", 100)));

        var svc = new UpdateService(Client(h));
        var r = await svc.CheckAsync("0.33.0");

        Assert.True(r.Checked);
        Assert.Equal("0.34.0", r.LatestVersion);
        Assert.True(r.UpdateAvailable);
        Assert.Equal("MemPilot-0.34.0-win-x64.exe", r.AssetName);
        Assert.Equal("https://x/sums", r.ChecksumsUrl);
        Assert.Equal(1234, r.AssetSizeBytes);
        Assert.Null(r.Error);
    }

    [Fact]
    public async Task Check_DoesNotOfferUpdate_ForSameOrOlderVersion()
    {
        foreach (var tag in new[] { "v0.33.0", "v0.32.0" })
        {
            var h = new FakeHandler();
            h.Routes[UpdateService.LatestReleaseApi] = (HttpStatusCode.OK, ReleaseJson(tag,
                ("MemPilot-x-win-x64.exe", "https://x/1", 10), ("SHA256SUMS.txt", "https://x/s", 10)));
            var r = await new UpdateService(Client(h)).CheckAsync("0.33.0");
            Assert.True(r.Checked);
            Assert.False(r.UpdateAvailable);
        }
    }

    [Fact]
    public async Task Check_IsNotAvailable_WhenReleaseHasNoChecksumFile()
    {
        // 没有 SHA256SUMS = 无法校验 = 拒绝安装（但检查本身成功）
        var h = new FakeHandler();
        h.Routes[UpdateService.LatestReleaseApi] = (HttpStatusCode.OK, ReleaseJson("v0.34.0",
            ("MemPilot-0.34.0-win-x64.exe", "https://x/1", 10)));

        var r = await new UpdateService(Client(h)).CheckAsync("0.33.0");

        Assert.True(r.Checked);
        Assert.False(r.UpdateAvailable);
        Assert.Contains("SHA256SUMS", r.Error);
    }

    [Fact]
    public async Task Check_IsNotAvailable_WhenReleaseHasNoExeAsset()
    {
        var h = new FakeHandler();
        h.Routes[UpdateService.LatestReleaseApi] = (HttpStatusCode.OK, ReleaseJson("v0.34.0",
            ("SHA256SUMS.txt", "https://x/s", 10)));

        var r = await new UpdateService(Client(h)).CheckAsync("0.33.0");

        Assert.False(r.UpdateAvailable);
        Assert.Contains("win-x64.exe", r.Error);
    }

    [Fact]
    public async Task Check_ReturnsUnchecked_OnHttpFailure()
    {
        var h = new FakeHandler();
        h.Routes[UpdateService.LatestReleaseApi] = (HttpStatusCode.Forbidden, "{}");

        var r = await new UpdateService(Client(h)).CheckAsync("0.33.0");

        Assert.False(r.Checked);
        Assert.False(r.UpdateAvailable);
        Assert.Contains("403", r.Error);
    }

    [Fact]
    public async Task Check_ReturnsUnchecked_OnMalformedJson()
    {
        var h = new FakeHandler();
        h.Routes[UpdateService.LatestReleaseApi] = (HttpStatusCode.OK, "not json at all");

        var r = await new UpdateService(Client(h)).CheckAsync("0.33.0");

        Assert.False(r.Checked);            // 不抛异常
        Assert.NotNull(r.Error);
    }

    [Fact]
    public async Task Check_NeverSendsMachineIdentity()
    {
        // 唯一的出站请求，不能带机器名/用户名/token
        var h = new FakeHandler();
        h.Routes[UpdateService.LatestReleaseApi] = (HttpStatusCode.OK, ReleaseJson("v0.33.0"));

        await new UpdateService(Client(h)).CheckAsync("0.33.0");

        Assert.Single(h.RequestedUrls);
        Assert.Equal(UpdateService.LatestReleaseApi, h.RequestedUrls[0]);
        Assert.DoesNotContain("token", h.RequestedUrls[0], StringComparison.OrdinalIgnoreCase);
    }

    // ---- 下载与校验 ----

    private const string ExeContent = "pretend this is a new binary";
    private static readonly string ExeSha = UpdateService.ComputeSha256OfText(ExeContent);

    private static (FakeHandler, UpdateCheckResult) HappyPath(string? sumsOverride = null)
    {
        var h = new FakeHandler();
        h.Routes["https://x/exe"] = (HttpStatusCode.OK, ExeContent);
        h.Routes["https://x/sums"] = (HttpStatusCode.OK, sumsOverride ?? $"{ExeSha}  MemPilot-0.34.0-win-x64.exe\n");
        var check = new UpdateCheckResult
        {
            Checked = true, UpdateAvailable = true,
            CurrentVersion = "0.33.0", LatestVersion = "0.34.0",
            AssetUrl = "https://x/exe", AssetName = "MemPilot-0.34.0-win-x64.exe",
            ChecksumsUrl = "https://x/sums",
        };
        return (h, check);
    }

    [Fact]
    public async Task Download_ReturnsPath_WhenChecksumMatches()
    {
        var (h, check) = HappyPath();
        var dir = Path.Combine(Path.GetTempPath(), "mp-upd-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var result = await new UpdateService(Client(h)).DownloadVerifiedAsync(check, dir);
            Assert.True(result.Success);
            Assert.True(File.Exists(result.Path));
            Assert.Equal(ExeContent, File.ReadAllText(result.Path!));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Download_DeletesFileAndReturnsNull_WhenChecksumMismatches()
    {
        // 最关键的一条：校验不过必须删除，不能留下半成品
        var (h, check) = HappyPath(sumsOverride: $"{new string('a', 64)}  MemPilot-0.34.0-win-x64.exe\n");
        var dir = Path.Combine(Path.GetTempPath(), "mp-upd-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var result = await new UpdateService(Client(h)).DownloadVerifiedAsync(check, dir);
            Assert.False(result.Success);
            Assert.Equal(UpdateDownloadError.HashMismatch, result.Error);
            if (Directory.Exists(dir))
                Assert.Empty(Directory.GetFiles(dir));   // 不留残骸
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _report;
        public SyncProgress(Action<T> report) => _report = report;
        public void Report(T value) => _report(value);
    }

    [Fact]
    public async Task Download_ReportsProgress_UpToTheRealSize()
    {
        // v0.55.0：62MB 的下载必须有进度，否则用户分不清"在下"和"卡死"。
        var (h, check) = HappyPath();
        var dir = Path.Combine(Path.GetTempPath(), "mp-upd-" + Guid.NewGuid().ToString("N")[..8]);
        var reports = new List<(long received, long? total)>();
        try
        {
            var result = await new UpdateService(Client(h)).DownloadVerifiedAsync(
                check, dir, new SyncProgress<(long, long?)>(t => reports.Add(t)));

            Assert.True(result.Success);
            Assert.NotEmpty(reports);
            Assert.Equal(new FileInfo(result.Path!).Length, reports[^1].received);
            Assert.True(reports.Zip(reports.Skip(1)).All(p => p.Second.received >= p.First.received),
                "进度必须单调不减");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Download_Refuses_WhenSumsMissingTheAsset()
    {
        var (h, check) = HappyPath(sumsOverride: $"{ExeSha}  SomeOtherFile.exe\n");
        var dir = Path.Combine(Path.GetTempPath(), "mp-upd-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var result = await new UpdateService(Client(h)).DownloadVerifiedAsync(check, dir);
            Assert.False(result.Success);
            Assert.Equal(UpdateDownloadError.AssetMissingFromList, result.Error);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task Download_Refuses_WhenNoChecksumsUrlAtAll()
    {
        var (h, check) = HappyPath();
        check = new UpdateCheckResult
        {
            Checked = true, UpdateAvailable = true, CurrentVersion = "0.33.0",
            AssetUrl = "https://x/exe", AssetName = "MemPilot-0.34.0-win-x64.exe",
            ChecksumsUrl = null,
        };
        var result = await new UpdateService(Client(h)).DownloadVerifiedAsync(check, Path.GetTempPath());
        Assert.False(result.Success);
        Assert.Equal(UpdateDownloadError.NoChecksumList, result.Error);
    }

    [Fact]
    public async Task Download_Refuses_WhenNotAvailable()
    {
        var (h, _) = HappyPath();
        var notAvailable = new UpdateCheckResult { Checked = true, UpdateAvailable = false };
        var result = await new UpdateService(Client(h)).DownloadVerifiedAsync(notAvailable, Path.GetTempPath());
        Assert.False(result.Success);
        Assert.Equal(UpdateDownloadError.NotAvailable, result.Error);
    }

    // ---- 节流与开关 ----

    [Fact]
    public void IsDue_Respects24HourWindow()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        Assert.True(UpdateService.IsDue(default, now));                          // 从未检查
        Assert.False(UpdateService.IsDue(now.AddHours(-1), now));               // 1h 前
        Assert.False(UpdateService.IsDue(now.AddHours(-23.9), now));
        Assert.True(UpdateService.IsDue(now.AddHours(-24), now));               // 正好到期
        Assert.True(UpdateService.IsDue(now.AddDays(-3), now));
    }

    [Fact]
    public void ShouldCheckNow_RequiresOptIn()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var svc = new UpdateService(utcNow: () => now);

        Assert.False(svc.ShouldCheckNow(new AppConfig { UpdateCheckEnabled = false }));
        Assert.True(svc.ShouldCheckNow(new AppConfig { UpdateCheckEnabled = true }));
        Assert.False(svc.ShouldCheckNow(new AppConfig
        {
            UpdateCheckEnabled = true,
            UpdateLastCheckUtc = now.AddHours(-2),
        }));
    }

    [Fact]
    public void MarkChecked_StampsTheInjectedClock()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var cfg = new AppConfig { UpdateCheckEnabled = true };
        new UpdateService(utcNow: () => now).MarkChecked(cfg);
        Assert.Equal(now, cfg.UpdateLastCheckUtc);
    }

    [Fact]
    public void CurrentVersion_MatchesCsprojVersion()
    {
        // v0.42.0（P0）：这条守卫以前是假的，现在是真的。
        //
        // 旧实现：
        //   var v = UpdateService.CurrentVersion;
        //   Assert.Matches(@"^\d+\.\d+", v);                    // "1.0.0" 完全符合
        //   Assert.False(UpdateLogicPlaceholder(), $"…");       // 那个函数恒返回 false
        //   static bool UpdateLogicPlaceholder() => false;
        // 两条断言都恒通过，所以「CurrentVersion 读到 Core 的 1.0.0」这个真缺陷
        // 从上线活到现在，而注释还写着「csproj 的 <Version> 必须被读出来」。
        //
        // 真守卫：从 csproj 读出 <Version>，与运行时读数逐字比对。
        var root = TestTmp.RepoRoot;
        var csproj = File.ReadAllText(
            Path.Combine(root, "src", "MemPilot.App", "MemPilot.App.csproj"));
        var m = System.Text.RegularExpressions.Regex.Match(csproj, @"<Version>([0-9]+\.[0-9]+\.[0-9]+)</Version>");
        Assert.True(m.Success, "App.csproj 里找不到 <Version>x.y.z</Version>");

        var declared = m.Groups[1].Value;
        var actual = UpdateService.CurrentVersion;

        Assert.Equal(declared, actual);
    }

    [Fact]
    public void CurrentVersion_IsNotCoreProjectDefault()
    {
        // 直接盯住那个具体缺陷：Core 没声明 <Version>，生成的 AssemblyInfo 是 1.0.0。
        // 如果 CurrentVersion 又回去读 GetExecutingAssembly()，就会重新变成字面量 1.0.0。
        //
        // 断言方式：**逐字等于 "1.0.0" 就是缺陷**（而不是比大小——0.41.0 < 1.0.0，
        // 用版本序比较会反过来把正常值判成异常）。
        var v = UpdateService.CurrentVersion;
        Assert.NotEqual("1.0.0", v);
        Assert.Matches(@"^\d+\.\d+\.\d+$", v);
    }
}
