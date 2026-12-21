using System.Net.Http;
using System.Text;
using System.Text.Json;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.72.0 租约 API 的项目身份规范化：`project` 命中外部项目清单 id（忽略大小写）时，
/// `/api/lease` 与 `/api/plan` 都把它规范化为清单里的规范 Id；未命中保留自由字符串；
/// 未注入 resolver 时行为与旧版一致。
/// </summary>
public class LeaseProjectIdentityTests : IDisposable
{
    private const string Token = "test-token-project-identity";
    private readonly LeaseManager _manager = new();
    private readonly LeaseApiService _api;
    private readonly int _port;
    private LeaseRequest? _lastPlanReq;

    private static readonly IReadOnlyList<ExternalProjectSpec> Specs = ExternalProjectSource.Parse("""
    { "schemaVersion": 1, "projects": [
      { "id": "zhishiku", "name": "知库", "memoryBudgetMb": 256 },
      { "id": "videoai", "name": "videoAi", "memoryBudgetMb": 9216 } ] }
    """).Projects;

    public LeaseProjectIdentityTests()
    {
        _api = new LeaseApiService(
            mem: () => new SystemMemoryInfo
            {
                AvailablePhysicalBytes = 10L << 30,
                TotalPhysicalBytes = 32L << 30,
                TotalCommitLimitBytes = 55L << 30,
                TotalCommittedBytes = 30L << 30
            },
            reliefExecutor: (req, policy) =>
                (new LeaseReliefResult(10, 10, "fake relief"), new List<LeaseSuspendedProcess>()),
            manager: _manager,
            token: () => Token,
            port: () => 0,
            planExecutor: (req, policy) =>
            {
                _lastPlanReq = req;
                return new LeasePlan
                {
                    TargetAvailableGb = req.TargetAvailableGb,
                    CurrentAvailableGb = 10,
                    ProjectedAvailableGb = 10,
                    ShortfallGb = 0,
                    Feasible = true,
                    Policy = "soft",
                    ProjectionBasis = "current-only"
                };
            },
            canonicalizeProject: p => ExternalProjectSource.CanonicalizeProject(Specs, p));
        Assert.True(_api.Start());
        _port = _api.BoundPort;
    }

    public void Dispose() => _api.Dispose();

    private async Task<(int status, string body)> Call(string method, string path, string? body = null)
    {
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var req = new HttpRequestMessage(new HttpMethod(method), $"http://127.0.0.1:{_port}{path}");
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Token);
        if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var resp = await http.SendAsync(req);
        return ((int)resp.StatusCode, await resp.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Acquire_CanonicalisesProjectId_CaseInsensitive()
    {
        var (status, body) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":4,"requester":"agent","project":"  ZhiShiKu  "}""");

        Assert.Equal(200, status);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("zhishiku", doc.RootElement.GetProperty("project").GetString());
        Assert.Equal("zhishiku", Assert.Single(_manager.List(DateTime.UtcNow)).Project);
    }

    [Fact]
    public async Task Acquire_UnknownProject_IsKeptAsTrimmedFreeString()
    {
        var (status, body) = await Call("POST", "/api/lease",
            """{"targetAvailableGb":4,"requester":"agent","project":"  my-custom-job  "}""");

        Assert.Equal(200, status);
        using var doc = JsonDocument.Parse(body);
        Assert.Equal("my-custom-job", doc.RootElement.GetProperty("project").GetString());
    }

    [Fact]
    public async Task Plan_CanonicalisesProjectId()
    {
        var (status, _) = await Call("POST", "/api/plan",
            """{"targetAvailableGb":4,"project":"VIDEOAI"}""");

        Assert.Equal(200, status);
        Assert.NotNull(_lastPlanReq);
        Assert.Equal("videoai", _lastPlanReq!.Project);
    }

    [Fact]
    public async Task Status_AdvertisesProjectCanonicalCapability()
    {
        var (status, body) = await Call("GET", "/api/status");
        Assert.Equal(200, status);
        Assert.Contains("lease.project-canonical", body);
    }

    [Fact]
    public async Task WithoutResolver_LegacyBehaviourIsUnchanged()
    {
        // 未注入 resolver（旧宿主/测试）→ project 仅 trim，不做大小写规范化
        using var legacy = new LeaseApiService(
            mem: () => new SystemMemoryInfo
            {
                AvailablePhysicalBytes = 10L << 30,
                TotalPhysicalBytes = 32L << 30,
                TotalCommitLimitBytes = 55L << 30,
                TotalCommittedBytes = 30L << 30
            },
            reliefExecutor: (req, policy) =>
                (new LeaseReliefResult(10, 10, "fake"), new List<LeaseSuspendedProcess>()),
            manager: new LeaseManager(),
            token: () => Token,
            port: () => 0);
        Assert.True(legacy.Start());
        try
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
            using var req = new HttpRequestMessage(HttpMethod.Post,
                $"http://127.0.0.1:{legacy.BoundPort}/api/lease");
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Token);
            req.Content = new StringContent("""{"targetAvailableGb":4,"requester":"agent","project":"ZHISHIKU"}""",
                Encoding.UTF8, "application/json");
            using var resp = await http.SendAsync(req);
            Assert.Equal(200, (int)resp.StatusCode);
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
            Assert.Equal("ZHISHIKU", doc.RootElement.GetProperty("project").GetString());
            using var statusReq = new HttpRequestMessage(HttpMethod.Get,
                $"http://127.0.0.1:{legacy.BoundPort}/api/status");
            statusReq.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Token);
            using var st = await http.SendAsync(statusReq);
            Assert.Equal(200, (int)st.StatusCode);
            Assert.DoesNotContain("lease.project-canonical", await st.Content.ReadAsStringAsync());
        }
        finally { legacy.Dispose(); }
    }
}
