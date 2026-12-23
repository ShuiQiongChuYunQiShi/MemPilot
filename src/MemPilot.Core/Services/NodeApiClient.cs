using System.Net;
using System.Net.Http;
using System.Text;

namespace MemPilot.Services;

/// <summary>
/// v0.81.0：算力节点（Linux <c>mempilot web</c>）的 HTTP 客户端。
/// 与 <see cref="LeaseHttp"/> 同构：Status=0 表示连不上（与"服务端拒绝了请求"区分）；
/// 局域网直连不走系统代理（本机 FlClash 时开时关，继承代理会卡到超时）。
/// 明文 http 只允许回环/私有地址，公网必须 https。
/// </summary>
public sealed class NodeApiClient : INodeApi
{
    public const int DefaultPort = 52718;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    /// <summary>响应体上限（v0.84.0）：节点 API 的正常响应远小于此。</summary>
    private const int MaxResponseBytes = 4 * 1024 * 1024;

    /// <summary>HTTP 结果。Status=0 表示连不上。</summary>
    public sealed record Result(int Status, string Body)
    {
        public bool Ok => Status is >= 200 and < 300;
    }

    private readonly HttpClient _http;

    public string Endpoint { get; }
    public string Token { get; }
    public bool HasToken => !string.IsNullOrEmpty(Token);

    public NodeApiClient(string endpoint, string? token = null, HttpClient? http = null)
    {
        Endpoint = NormalizeEndpoint(endpoint);
        Token = token ?? "";
        // v0.84.0（R-06）：不跟随重定向（重定向目标不会再经过 ValidateEndpoint 的
        // https/私网检查），并限制响应体大小，避免恶意节点把内存吃满。
        _http = http ?? new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false
        })
        { Timeout = Timeout, MaxResponseContentBufferSize = MaxResponseBytes };
    }

    public static string NormalizeEndpoint(string? endpoint)
    {
        var e = (endpoint ?? "").Trim().TrimEnd('/');
        if (e.Length == 0) return "";
        if (!e.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !e.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            e = "http://" + e;
        return e;
    }

    /// <summary>明文 http 只允许回环或私有地址；公网必须 https。返回错误原因或 null。</summary>
    public static string? ValidateEndpoint(string? endpoint)
    {
        var e = NormalizeEndpoint(endpoint);
        if (e.Length == 0) return "endpoint is empty";
        if (!Uri.TryCreate(e, UriKind.Absolute, out var uri)) return "endpoint is not a valid URL";
        if (uri.Scheme == Uri.UriSchemeHttps) return null;
        if (uri.Scheme != Uri.UriSchemeHttp) return "unsupported scheme: " + uri.Scheme;
        if (uri.IsLoopback) return null;
        if (IPAddress.TryParse(uri.Host, out var ip) && IsPrivate(ip)) return null;
        return "plain http is only allowed for loopback/private addresses; use https for " + uri.Host;
    }

    private static bool IsPrivate(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        // v0.84.0（R-06）：链路本地（169.254/16、fe80::/10）不是私有可用网络，
        // 它是云元数据等敏感端点的常见地址，必须拒绝。
        if (b.Length != 4) return (b[0] & 0xFE) == 0xFC;   // 仅 fc00::/7 unique-local
        return b[0] == 10
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168);
    }

    public Task<Result> GetAsync(string path, CancellationToken ct = default)
        => SendAsync(HttpMethod.Get, path, null, ct);

    public Task<Result> PostAsync(string path, string json, CancellationToken ct = default)
        => SendAsync(HttpMethod.Post, path, json, ct);

    private async Task<Result> SendAsync(HttpMethod method, string path, string? json, CancellationToken ct)
    {
        if (Endpoint.Length == 0) return new Result(0, "node endpoint is not configured");
        var invalid = ValidateEndpoint(Endpoint);
        if (invalid != null) return new Result(0, invalid);
        try
        {
            using var req = new HttpRequestMessage(method, Endpoint + path);
            if (HasToken) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Token);
            if (json != null) req.Content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            var body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            return new Result((int)resp.StatusCode, body);
        }
        catch (Exception ex)
        {
            return new Result(0, ex.Message);
        }
    }

    public string Explain(Result r) => ExplainStatic(r);

    /// <summary>节点 JSON 是 camelCase；大小写不敏感反序列化，坏 JSON 返回 null。</summary>
    public static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static T? Deserialize<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return System.Text.Json.JsonSerializer.Deserialize<T>(json, JsonOptions); }
        catch { return null; }
    }

    public static string ExplainStatic(Result r) => r.Status switch
    {
        0 => "Cannot reach the compute node: " + Trimmed(r.Body)
             + " (is 'mempilot web' running and the endpoint correct?)",
        401 => "Unauthorized: the node token does not match (see node-token.txt on the node).",
        403 => "The node is running in read-only mode; freeze/unfreeze is disabled there.",
        404 => "Not found: " + Trimmed(r.Body),
        503 => "The node has no cgroup access: " + Trimmed(r.Body),
        _ => r.Ok ? "ok" : "HTTP " + r.Status + ": " + Trimmed(r.Body)
    };

    private static string Trimmed(string? body)
        => string.IsNullOrWhiteSpace(body) ? "(empty body)" : body.Length > 300 ? body[..300] + "..." : body;
}
