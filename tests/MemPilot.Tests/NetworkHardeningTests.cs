using System.Net;
using System.Text;
using MemPilot.Helpers;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 联网查询加固（v0.3.8，棱镜 security/network）：
/// ① API 密钥必须加密落盘（DPAPI），config.json 里不许出现明文；
/// ② 端点必须是 https 或 localhost，否则密钥会明文过网——这条在发请求之前就要拒掉。
/// v0.105.0 (S4): OnlineLookupService cache is per-instance (per data dir), so these tests
/// no longer need a non-parallel collection.
/// </summary>
public class NetworkHardeningTests : IDisposable
{
    private readonly string _dir;

    public NetworkHardeningTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-net-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Dpapi_RoundTrips_AndMarksValue()
    {
        const string secret = "sk-test-1234567890";
        var protectedValue = Dpapi.Protect(secret);

        Assert.True(Dpapi.IsProtected(protectedValue));
        Assert.DoesNotContain(secret, protectedValue);
        Assert.Equal(secret, Dpapi.Unprotect(protectedValue));
    }

    [Fact]
    public void Dpapi_LegacyPlaintext_IsReturnedAsIs()
    {
        Assert.Equal("plain-key", Dpapi.Unprotect("plain-key"));
        Assert.False(Dpapi.IsProtected("plain-key"));
        Assert.Equal("", Dpapi.Unprotect(""));
    }

    [Fact]
    public void ConfigStore_SavesKeyEncrypted_AndLoadsPlaintext()
    {
        var store = new ConfigStore(_dir);
        store.Config.OnlineLookupApiKey = "sk-secret-abc";
        store.Save();

        var json = File.ReadAllText(Path.Combine(_dir, "config.json"));
        Assert.DoesNotContain("sk-secret-abc", json);   // 明文绝不落盘

        var reloaded = new ConfigStore(_dir);           // 读回来必须是明文，UI/请求直接用
        Assert.Equal("sk-secret-abc", reloaded.Config.OnlineLookupApiKey);
    }

    [Fact]
    public async Task Lookup_WithoutEndpointOrKey_ShortCircuits()
    {
        var store = new ConfigStore(_dir);
        store.Config.OnlineLookupEnabled = true;      // 开关开着但什么都没配
        store.Config.OnlineLookupEndpoint = "";
        store.Config.OnlineLookupApiKey = "";

        var svc = new OnlineLookupService { Config = store.Config };
        var p = new ProcessInfo { Pid = 1, Name = "x.exe", ExecutablePath = Path.Combine(_dir, "missing.exe") };
        var res = await svc.LookupAsync(p);

        Assert.Equal("not_configured", res.Status);
        Assert.Contains("未配置", res.Summary);
    }

    [Fact]
    public async Task Lookup_RejectsPlainHttpEndpoint()
    {
        var store = new ConfigStore(_dir);
        store.Config.OnlineLookupEnabled = true;
        store.Config.OnlineLookupEndpoint = "http://example.com/lookup?name={name}";
        store.Config.OnlineLookupApiKey = "sk-secret-abc";

        var svc = new OnlineLookupService { Config = store.Config };
        var p = new ProcessInfo { Pid = 1, Name = "x.exe", ExecutablePath = Path.Combine(_dir, "missing.exe") };
        var res = await svc.LookupAsync(p);

        Assert.Equal("error", res.Status);
        Assert.Contains("https", res.Summary);
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public string Body { get; set; } = """{"category":"DevTool","summary":"known tool"}""";
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(Body, Encoding.UTF8, "application/json"),
            });
        }
    }

    [Fact]
    public void OnlineLookup_DefaultsToOff()
    {
        // v0.70.0：默认关闭——文档写"在线查询默认关闭"，代码默认值必须一致。
        Assert.False(new AppConfig().OnlineLookupEnabled);
    }

    [Fact]
    public async Task Lookup_CacheKeyIsHash_AndDoesNotStoreProcessNameOrPath()
    {
        // lookups.json 不保存明文路径/进程名：键是路径 SHA-256，缓存值不含 name 证据。
        var exe = Path.Combine(_dir, "Tools", "demo.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "not a real exe");

        var store = new ConfigStore(_dir);
        store.Config.OnlineLookupEnabled = true;
        store.Config.OnlineLookupEndpoint = "https://example.test/lookup?hash={hash}";
        var svc = new OnlineLookupService(new HttpClient(new FakeHandler())) { Config = store.Config };
        svc.LoadCache(_dir);   // 生产路径：启动时加载缓存并设置 lookups.json 路径
        var p = new ProcessInfo { Pid = 7, Name = "SecretProcessName.exe", ExecutablePath = exe };

        var res = await svc.LookupAsync(p);

        Assert.Equal("found", res.Status);
        Assert.False(string.IsNullOrEmpty(res.Evidence["hash"]));
        Assert.False(res.Evidence.ContainsKey("name"));

        var cachePath = Path.Combine(_dir, "lookups.json");
        Assert.True(File.Exists(cachePath));
        var json = File.ReadAllText(cachePath);
        Assert.DoesNotContain(exe, json);
        Assert.DoesNotContain("SecretProcessName", json);
        var expected = OnlineLookupService.CacheKey(exe);
        Assert.Equal(64, expected.Length);
        Assert.Contains(expected, json);
        Assert.DoesNotContain("demo.exe", json);
    }

    [Fact]
    public async Task Lookup_LoadCacheDropsLegacyPlaintextPathKeys()
    {
        // 旧版 lookups.json 用完整路径明文当键：加载时丢弃，避免继续把本机路径留在磁盘上。
        var exe = Path.Combine(_dir, "old", "legacy.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "x");
        var legacy = "{\"" + exe.Replace("\\", "\\\\") + "\":{\"Time\":\"2026-12-19T00:00:00Z\",\"Result\":{\"Status\":\"found\",\"Summary\":\"old\"}}}";
        File.WriteAllText(Path.Combine(_dir, "lookups.json"), legacy);

        var store = new ConfigStore(_dir);
        store.Config.OnlineLookupEnabled = true;
        store.Config.OnlineLookupEndpoint = "https://example.test/lookup?hash={hash}";
        var svc = new OnlineLookupService(new HttpClient(new FakeHandler())) { Config = store.Config };
        svc.LoadCache(_dir);
        var wrote = File.ReadAllText(Path.Combine(_dir, "lookups.json"));
        await svc.LookupAsync(new ProcessInfo { Pid = 8, Name = "legacy.exe", ExecutablePath = exe });
        var after = File.ReadAllText(Path.Combine(_dir, "lookups.json"));
        Assert.DoesNotContain(exe, after);
        Assert.Contains(OnlineLookupService.CacheKey(exe), after);
        Assert.Contains(exe.Replace("\\", "\\\\"), legacy);   // 旧文件曾经确实含明文路径（对照）
        _ = wrote;
    }

    /// <summary>v0.105.0 (S4)：缓存按实例隔离，两个服务实例不共享进程级静态缓存。</summary>
    [Fact]
    public async Task Lookup_CacheIsPerInstance_NotProcessWide()
    {
        var exe = Path.Combine(_dir, "Tools", "shared.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(exe)!);
        File.WriteAllText(exe, "shared exe");

        var dirA = Path.Combine(_dir, "inst-a");
        var dirB = Path.Combine(_dir, "inst-b");
        var storeA = new ConfigStore(dirA);
        var storeB = new ConfigStore(dirB);
        foreach (var s in new[] { storeA, storeB })
        {
            s.Config.OnlineLookupEnabled = true;
            s.Config.OnlineLookupEndpoint = "https://example.test/lookup?hash={hash}";
        }
        var handlerA = new FakeHandler();
        var handlerB = new FakeHandler();
        var svcA = new OnlineLookupService(new HttpClient(handlerA)) { Config = storeA.Config };
        var svcB = new OnlineLookupService(new HttpClient(handlerB)) { Config = storeB.Config };
        svcA.LoadCache(dirA);
        svcB.LoadCache(dirB);
        var p = new ProcessInfo { Pid = 9, Name = "shared.exe", ExecutablePath = exe };

        var a1 = await svcA.LookupAsync(p);
        var b1 = await svcB.LookupAsync(p);
        var a2 = await svcA.LookupAsync(p);

        Assert.Equal("found", a1.Status);
        Assert.Equal("found", b1.Status);
        Assert.Equal(1, handlerA.Calls);
        Assert.Equal(1, handlerB.Calls);   // B did not reuse A's process-wide cache
        Assert.Equal("found", a2.Status);
        Assert.Equal(1, handlerA.Calls);   // A's second call hits its own cache
    }
}
