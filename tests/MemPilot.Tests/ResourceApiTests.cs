using System.Net.Sockets;
using System.Text;
using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.100.0：`GET /api/resources` 三域治理快照（provider 未注入 503；status capabilities 增 resources）。</summary>
public class ResourceApiTests : IDisposable
{
    private const string Token = "test-token-0123456789abcdef";
    private readonly LeaseApiService _api;
    private readonly int _port;
    private readonly ResourceGovernanceSnapshot _snapshot = new()
    {
        SchemaVersion = 1,
        NodeId = "node-a",
        CapturedUtc = new DateTime(2026, 12, 28, 13, 0, 0, DateTimeKind.Utc),
        TotalPhysicalGb = 32,
        AvailablePhysicalGb = 12,
        ProcessCount = 3,
        Domains = new List<ResourceDomainSummary>
        {
            new() { Domain = ResourceDomain.System, ProcessCount = 1, WorkingSetBytes = 100, WorkingSetPercent = 20 },
            new() { Domain = ResourceDomain.ThirdParty, ProcessCount = 1, WorkingSetBytes = 200, WorkingSetPercent = 40 },
            new() { Domain = ResourceDomain.Project, ProcessCount = 1, WorkingSetBytes = 200, WorkingSetPercent = 40 }
        }
    };

    public ResourceApiTests()
    {
        _api = new LeaseApiService(
            mem: () => new SystemMemoryInfo
            {
                AvailablePhysicalBytes = (long)(12.0 * 1073741824.0),
                TotalPhysicalBytes = (long)(32.0 * 1073741824.0)
            },
            reliefExecutor: (req, policy) => (new LeaseReliefResult(2, 8, "fake"), new List<LeaseSuspendedProcess>()),
            manager: new LeaseManager(),
            token: () => Token,
            port: () => 0,
            resourceProvider: () => _snapshot);
        Assert.True(_api.Start());
        _port = _api.BoundPort;
    }

    public void Dispose() => _api.Dispose();

    private async Task<(int status, string body)> Call(string method, string path)
    {
        using var client = new TcpClient("127.0.0.1", _port);
        using var stream = client.GetStream();
        var sb = new StringBuilder();
        sb.Append($"{method} {path} HTTP/1.1\r\nHost: 127.0.0.1\r\nAuthorization: Bearer {Token}\r\n\r\n");
        await stream.WriteAsync(Encoding.UTF8.GetBytes(sb.ToString()));
        var buf = new byte[64 * 1024];
        using var ms = new MemoryStream();
        int n;
        while ((n = await stream.ReadAsync(buf)) > 0) ms.Write(buf, 0, n);
        var raw = Encoding.UTF8.GetString(ms.ToArray());
        var line1 = raw.Split("\r\n")[0];
        int status = int.TryParse(line1.Split(' ').ElementAtOrDefault(1), out var s) ? s : -1;
        int idx = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return (status, idx < 0 ? "" : raw[(idx + 4)..]);
    }

    [Fact]
    public async Task ResourcesEndpoint_ReturnsThreeDomainSnapshot_AndCapability()
    {
        var (status, body) = await Call("GET", "/api/resources");
        Assert.Equal(200, status);
        using var doc = System.Text.Json.JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
        Assert.Equal("node-a", root.GetProperty("nodeId").GetString());
        Assert.Equal(3, root.GetProperty("domains").GetArrayLength());
        Assert.Equal("system", root.GetProperty("domains")[0].GetProperty("domain").GetString());
        Assert.Equal("third_party", root.GetProperty("domains")[1].GetProperty("domain").GetString());
        Assert.Equal("project", root.GetProperty("domains")[2].GetProperty("domain").GetString());
        Assert.Equal(32, root.GetProperty("totalPhysicalGb").GetDouble());

        var (ss, sb) = await Call("GET", "/api/status");
        Assert.Equal(200, ss);
        Assert.Contains("\"resources\"", sb);
    }

    [Fact]
    public async Task ResourcesEndpoint_WithoutProvider_Is503_AndNotAdvertised()
    {
        using var api = new LeaseApiService(
            mem: () => new SystemMemoryInfo(),
            reliefExecutor: (req, policy) => (new LeaseReliefResult(2, 8, "fake"), new List<LeaseSuspendedProcess>()),
            manager: new LeaseManager(),
            token: () => Token,
            port: () => 0);
        Assert.True(api.Start());
        int port = api.BoundPort;
        using var client = new TcpClient("127.0.0.1", port);
        using var stream = client.GetStream();
        await stream.WriteAsync(Encoding.UTF8.GetBytes(
            $"GET /api/resources HTTP/1.1\r\nHost: 127.0.0.1\r\nAuthorization: Bearer {Token}\r\n\r\n"));
        var buf = new byte[8192];
        using var ms = new MemoryStream();
        int n;
        while ((n = await stream.ReadAsync(buf)) > 0) ms.Write(buf, 0, n);
        var raw = Encoding.UTF8.GetString(ms.ToArray());
        Assert.Contains("503", raw.Split("\r\n")[0]);
        Assert.Contains("resources_unavailable", raw);
    }
}
