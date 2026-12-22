namespace MemPilot.Services;

/// <summary>
/// v0.81.0：算力节点 HTTP API 的抽象。存在的理由与 <see cref="ILeaseApi"/> 相同——
/// 让 ViewModel 能被单测（Fake 返回预设 JSON，不用起真 HTTP 或真 Linux 节点）。
/// 生产实现是 <see cref="NodeApiClient"/>。
/// </summary>
public interface INodeApi
{
    string Endpoint { get; }
    bool HasToken { get; }
    Task<NodeApiClient.Result> GetAsync(string path, CancellationToken ct = default);
    Task<NodeApiClient.Result> PostAsync(string path, string json, CancellationToken ct = default);
}
