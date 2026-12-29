using System.Net;
using System.Net.Sockets;
using System.Text;

namespace MemPilot.Node.Web;

/// <summary>
/// 极简 HTTP/1.1 服务（TcpListener 手写，零依赖），只服务看板与 /api/node/*。
/// 沿用 Windows LeaseApiService 的约定：并发上限、请求超时、请求体上限、Connection: close。
/// 只绑定调用方给的地址（默认由 WebCommand 限定为 127.0.0.1）。
/// </summary>
internal sealed class NodeWebServer : IDisposable
{
    private const int MaxConcurrentConnections = 32;
    private const int RequestTimeoutMs = 15000;
    private const int MaxRequestBytes = 64 * 1024;
    private const int MaxHeaderBytes = 16 * 1024;

    private readonly NodeWebContext _ctx;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private SemaphoreSlim? _gate;
    private Task? _acceptLoop;

    public NodeWebServer(NodeWebContext ctx, IPAddress address, int port)
    {
        _ctx = ctx;
        _listener = new TcpListener(address, port);
    }

    public IPEndPoint Endpoint => (IPEndPoint)_listener.LocalEndpoint;

    public void Start()
    {
        _listener.Start();
        _gate = new SemaphoreSlim(MaxConcurrentConnections);
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    private async Task AcceptLoopAsync()
    {
        var gate = _gate!;
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { break; }

            try { await gate.WaitAsync(_cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { client.Dispose(); break; }

            _ = Task.Run(async () =>
            {
                try { await HandleConnectionAsync(client).ConfigureAwait(false); }
                catch { }
                finally
                {
                    gate.Release();
                    try { client.Dispose(); } catch { }
                }
            });
        }
    }

    private async Task HandleConnectionAsync(TcpClient client)
    {
        using var timeout = new CancellationTokenSource(RequestTimeoutMs);
        var ct = timeout.Token;
        await using var stream = client.GetStream();

        var header = await ReadHeaderAsync(stream, ct).ConfigureAwait(false);
        if (header == null) return;

        var lines = header.Split("\r\n");
        if (lines.Length == 0) return;
        var requestParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (requestParts.Length < 2) return;
        var method = requestParts[0];
        var target = requestParts[1];

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var idx = line.IndexOf(':');
            if (idx > 0) headers[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }

        var path = target;
        var query = "";
        var q = target.IndexOf('?');
        if (q >= 0) { path = target[..q]; query = target[(q + 1)..]; }

        string? body = null;
        if (headers.TryGetValue("Content-Length", out var lenText) &&
            int.TryParse(lenText, out var len) && len > 0)
        {
            // 传输层上限先判（与路由/鉴权无关）。
            if (len > MaxRequestBytes)
            {
                await WriteAsync(stream, 413, NodeWebRoutes.JsonContentType,
                    "{\"error\":\"payload_too_large\"}", ct).ConfigureAwait(false);
                return;
            }
        }

        // v0.104.0（D02）：所有 /api 请求（含 GET）先校验 Host，防 DNS rebinding 读取
        // /api/node/sessions 等只读接口（含 Argv/Cwd）。
        // v0.88.0（R23-04）：写请求的浏览器防护移到读 body 之前、对所有写方法无条件执行。
        // 旧实现只挂在 Content-Length > 0 的分支里——空 body / 缺 Content-Length 的 POST
        // 可以完全绕过 Content-Type / Origin / Host 校验。
        if (path.StartsWith("/api", StringComparison.Ordinal))
        {
            var localAddress = (IPAddress)((IPEndPoint)_listener.LocalEndpoint).Address;
            var loopback = IPAddress.IsLoopback(localAddress);
            var hostReject = ValidateReadRequest(headers, loopback);
            if (hostReject != null)
            {
                var (code, message) = hostReject.Value;
                await WriteAsync(stream, code, NodeWebRoutes.JsonContentType,
                    message, ct).ConfigureAwait(false);
                return;
            }
            if (IsWriteMethod(method))
            {
                var reject = ValidateWriteRequest(headers, loopback);
                if (reject != null)
                {
                    var (code, message) = reject.Value;
                    await WriteAsync(stream, code, NodeWebRoutes.JsonContentType,
                        message, ct).ConfigureAwait(false);
                    return;
                }
            }
        }

        if (headers.TryGetValue("Content-Length", out lenText) &&
            int.TryParse(lenText, out len) && len > 0)
        {
            body = await ReadBodyAsync(stream, len, ct).ConfigureAwait(false);
        }
        else if (string.Equals(headers.GetValueOrDefault("Transfer-Encoding"), "chunked", StringComparison.OrdinalIgnoreCase))
        {
            await WriteAsync(stream, 411, NodeWebRoutes.JsonContentType,
                "{\"error\":\"length_required\"}", ct).ConfigureAwait(false);
            return;
        }

        headers.TryGetValue("Authorization", out var authorization);
        var (status, contentType, responseBody) =
            NodeWebRoutes.Handle(_ctx, method, path, query, body, authorization);
        await WriteAsync(stream, status, contentType, responseBody, ct).ConfigureAwait(false);
    }

    private static bool IsWriteMethod(string method)
        => method is "POST" or "PUT" or "PATCH" or "DELETE";

    /// <summary>
    /// v0.104.0（D02）：读接口的 Host 校验（防 DNS rebinding）。所有 /api 请求都要过这一关：
    /// - 缺 Host → 400 host_required；
    /// - 监听回环时 Host 必须是回环名（127.0.0.1/localhost/::1），否则 403 forbidden_host；
    ///   浏览器访问恶意域名时 Host 是攻击者域名，即便 DNS 指向 127.0.0.1 也会被拒。
    /// </summary>
    public static (int Status, string Body)? ValidateReadRequest(
        IReadOnlyDictionary<string, string> headers, bool loopback)
    {
        var host = (headers.GetValueOrDefault("Host") ?? "").Trim();
        if (host.Length == 0) return (400, "{\"error\":\"host_required\"}");
        if (loopback && !IsLoopbackHost(HostOnly(NormalizeAuthority(host))))
            return (403, "{\"error\":\"forbidden_host\"}");
        return null;
    }

    /// <summary>
    /// 写请求校验（v0.84.0，可单测）：返回 (HTTP 状态, JSON 错误体) 或 null。
    /// - Content-Type 必须是 application/json：浏览器跨站「简单请求」只能发 text/plain、
    ///   form-urlencoded 或 multipart，强制 JSON 就挡住了无预检的 CSRF；
    /// - Origin（若有）必须与 Host 同源；
    /// - 监听回环时 Host 必须是回环名，防 DNS rebinding。
    /// </summary>
    public static (int Status, string Body)? ValidateWriteRequest(
        IReadOnlyDictionary<string, string> headers, bool loopback)
    {
        var contentType = headers.GetValueOrDefault("Content-Type") ?? "";
        if (contentType.IndexOf("application/json", StringComparison.OrdinalIgnoreCase) < 0)
            return (415, "{\"error\":\"unsupported_media_type\",\"detail\":\"send Content-Type: application/json\"}");

        var host = (headers.GetValueOrDefault("Host") ?? "").Trim();
        if (host.Length == 0) return (400, "{\"error\":\"host_required\"}");
        var hostAuthority = NormalizeAuthority(host);

        // v0.88.0（R23-04）：比较完整 authority（含端口）——旧实现去掉端口，
        // 同主机不同端口（如 52718 → 52719 的恶意页面）会被当成同源通过。
        if (headers.TryGetValue("Origin", out var origin) && !string.IsNullOrWhiteSpace(origin))
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var o)
                || (o.Scheme != Uri.UriSchemeHttp && o.Scheme != Uri.UriSchemeHttps)
                || !string.Equals(NormalizeAuthority(o.Authority), hostAuthority, StringComparison.OrdinalIgnoreCase))
                return (403, "{\"error\":\"forbidden_origin\"}");
        }

        if (loopback && !IsLoopbackHost(HostOnly(hostAuthority)))
            return (403, "{\"error\":\"forbidden_host\"}");

        return null;
    }

    /// <summary>归一化 authority（host[:port]）：去空白、转小写；IPv6 保留方括号与端口。</summary>
    private static string NormalizeAuthority(string authority) => (authority ?? "").Trim().ToLowerInvariant();

    /// <summary>去掉端口与括号，只留主机名。</summary>
    private static string HostOnly(string hostPort)
    {
        var h = (hostPort ?? "").Trim();
        if (h.StartsWith("[", StringComparison.Ordinal))
        {
            var end = h.IndexOf(']');
            return end > 0 ? h[1..end] : h;
        }
        var colon = h.LastIndexOf(':');
        return colon > 0 ? h[..colon] : h;
    }

    private static bool IsLoopbackHost(string host)
        => string.Equals(host, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
        || string.Equals(host, "::1", StringComparison.OrdinalIgnoreCase);

    private static async Task<string?> ReadHeaderAsync(Stream stream, CancellationToken ct)
    {
        var buffer = new List<byte>(512);
        var single = new byte[1];
        while (buffer.Count < MaxHeaderBytes)
        {
            var n = await stream.ReadAsync(single.AsMemory(0, 1), ct).ConfigureAwait(false);
            if (n == 0) return buffer.Count == 0 ? null : Encoding.ASCII.GetString(buffer.ToArray());
            buffer.Add(single[0]);
            var c = buffer.Count;
            if (c >= 4 && buffer[c - 4] == '\r' && buffer[c - 3] == '\n' && buffer[c - 2] == '\r' && buffer[c - 1] == '\n')
                return Encoding.ASCII.GetString(buffer.ToArray());
        }
        return null;
    }

    private static async Task<string?> ReadBodyAsync(Stream stream, int length, CancellationToken ct)
    {
        var buffer = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read, length - read), ct).ConfigureAwait(false);
            if (n == 0) break;
            read += n;
        }
        return Encoding.UTF8.GetString(buffer, 0, read);
    }

    private static async Task WriteAsync(Stream stream, int status, string contentType, string body, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = "HTTP/1.1 " + status.ToString() + " " + Reason(status)
            + "\r\nContent-Type: " + contentType
            + "\r\nContent-Length: " + bytes.Length.ToString()
            + "\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        411 => "Length Required",
        413 => "Payload Too Large",
        503 => "Service Unavailable",
        _ => "Error"
    };

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { }
        try { _listener.Stop(); } catch { }
        try { _acceptLoop?.Wait(2000); } catch { }
        _gate?.Dispose();
        _cts.Dispose();
    }
}
