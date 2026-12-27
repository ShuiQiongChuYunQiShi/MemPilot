using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// v0.97.0：算力节点清单的规范化 / 旧单节点迁移 / 启停过滤。纯逻辑，便于单测与跨线程调用。
/// 所有会改 <see cref="AppConfig.NodeApiNodes"/> 的路径（设置页、迁移、节点页读取）都走同一把锁，
/// 避免后台刷新枚举列表与 UI 编辑并发修改。
/// </summary>
public static class NodeRegistry
{
    public const string LegacyNodeId = "default";
    public const int MaxNameLength = 64;
    private static readonly object Gate = new();

    /// <summary>
    /// 旧单节点配置迁移：列表为空且旧 NodeApiEndpoint 合法时，生成 id=default 的节点。
    /// 幂等；返回 true 表示发生了迁移（调用方据此决定是否落盘）。
    /// </summary>
    public static bool MigrateLegacy(AppConfig config)
    {
        if (config == null) return false;
        lock (Gate)
        {
            config.NodeApiNodes ??= new List<NodeApiNode>();
            NormalizeList(config.NodeApiNodes);
            if (config.NodeApiNodes.Count > 0) return false;
            var endpoint = NodeApiClient.NormalizeEndpoint(config.NodeApiEndpoint);
            if (endpoint.Length == 0 || NodeApiClient.ValidateEndpoint(endpoint) != null) return false;
            config.NodeApiNodes.Add(new NodeApiNode
            {
                Id = LegacyNodeId,
                Name = SuggestedName(endpoint),
                Endpoint = endpoint,
                Token = config.NodeApiToken ?? "",
                Enabled = true,
                AllowWrites = true,
                ExpectedNodeId = ""
            });
            return true;
        }
    }

    /// <summary>规范化内存中的节点清单（补 id/name、裁空白、去重、剔除空 endpoint），返回副本。</summary>
    public static List<NodeApiNode> Normalize(AppConfig config)
    {
        if (config == null) return new List<NodeApiNode>();
        lock (Gate)
        {
            EnsureLegacy(config);
            NormalizeList(config.NodeApiNodes);
            return config.NodeApiNodes.Select(Clone).ToList();
        }
    }

    /// <summary>可用于连接/刷新的节点：启用且 endpoint 合法（按校验错误同样会在节点页单行显示）。</summary>
    public static List<NodeApiNode> Active(AppConfig config)
    {
        if (config == null) return new List<NodeApiNode>();
        lock (Gate)
        {
            EnsureLegacy(config);
            NormalizeList(config.NodeApiNodes);
            return config.NodeApiNodes.Where(n => n.Enabled).Select(Clone).ToList();
        }
    }

    public static NodeApiNode? Find(AppConfig config, string id)
    {
        if (config == null || string.IsNullOrEmpty(id)) return null;
        lock (Gate)
        {
            EnsureLegacy(config);
            NormalizeList(config.NodeApiNodes);
            var n = config.NodeApiNodes.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
            return n == null ? null : Clone(n);
        }
    }

    /// <summary>新增或更新节点（按 Id 匹配；Id 为空时分配新 id；更新时保留原 ExpectedNodeId 除非显式给空）。</summary>
    public static NodeApiNode Upsert(AppConfig config, NodeApiNode node)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(node);
        lock (Gate)
        {
            config.NodeApiNodes ??= new List<NodeApiNode>();
            EnsureLegacy(config);
            NormalizeList(config.NodeApiNodes);
            if (string.IsNullOrWhiteSpace(node.Id)) node.Id = NewId();
            node.Id = node.Id.Trim();
            node.Endpoint = NodeApiClient.NormalizeEndpoint(node.Endpoint);
            node.Name = CleanName(node.Name);
            if (node.Name.Length == 0) node.Name = SuggestedName(node.Endpoint);
            node.Token ??= "";
            node.ExpectedNodeId = (node.ExpectedNodeId ?? "").Trim();
            var existing = config.NodeApiNodes.FirstOrDefault(x => string.Equals(x.Id, node.Id, StringComparison.Ordinal));
            if (existing == null)
            {
                config.NodeApiNodes.Add(new NodeApiNode
                {
                    Id = node.Id,
                    Name = node.Name,
                    Endpoint = node.Endpoint,
                    Token = node.Token,
                    Enabled = node.Enabled,
                    AllowWrites = node.AllowWrites,
                    ExpectedNodeId = node.ExpectedNodeId
                });
            }
            else
            {
                existing.Name = node.Name;
                existing.Endpoint = node.Endpoint;
                existing.Token = node.Token;
                existing.Enabled = node.Enabled;
                existing.AllowWrites = node.AllowWrites;
                existing.ExpectedNodeId = node.ExpectedNodeId;
            }
            return Clone(config.NodeApiNodes.First(x => x.Id == node.Id));
        }
    }

    public static bool Remove(AppConfig config, string id)
    {
        if (config == null || string.IsNullOrEmpty(id)) return false;
        lock (Gate)
        {
            EnsureLegacy(config);
            return config.NodeApiNodes.RemoveAll(n => string.Equals(n.Id, id, StringComparison.Ordinal)) > 0;
        }
    }

    /// <summary>刷新时回写绑定的 nodeId（空 → 首次绑定）；返回是否变更。</summary>
    public static bool BindNodeId(AppConfig config, string id, string nodeId)
    {
        if (config == null || string.IsNullOrEmpty(id) || string.IsNullOrWhiteSpace(nodeId)) return false;
        lock (Gate)
        {
            var node = config.NodeApiNodes?.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.Ordinal));
            if (node == null) return false;
            var trimmed = nodeId.Trim();
            if (string.Equals(node.ExpectedNodeId, trimmed, StringComparison.Ordinal)) return false;
            if (!string.IsNullOrEmpty(node.ExpectedNodeId)) return false;   // 已有绑定：不自动改写，等用户确认
            node.ExpectedNodeId = trimmed;
            return true;
        }
    }

    public static string NewId() => "node-" + Guid.NewGuid().ToString("N")[..8];

    public static string SuggestedName(string? endpoint)
    {
        var e = NodeApiClient.NormalizeEndpoint(endpoint);
        if (e.Length == 0) return "node";
        if (Uri.TryCreate(e, UriKind.Absolute, out var uri) && !string.IsNullOrWhiteSpace(uri.Host))
            return CleanName(uri.Host);
        return "node";
    }

    public static string CleanName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var sb = new System.Text.StringBuilder();
        foreach (var ch in name.Trim())
        {
            if (char.IsControl(ch)) continue;
            sb.Append(ch);
            if (sb.Length >= MaxNameLength) break;
        }
        return sb.ToString().Trim();
    }

    public static string EndpointHostPort(string? endpoint)
    {
        var e = NodeApiClient.NormalizeEndpoint(endpoint);
        if (e.Length == 0) return "-";
        return Uri.TryCreate(e, UriKind.Absolute, out var uri) ? uri.Authority : e;
    }

    public static NodeApiNode Clone(NodeApiNode n) => new()
    {
        Id = n.Id,
        Name = n.Name,
        Endpoint = n.Endpoint,
        Token = n.Token,
        Enabled = n.Enabled,
        AllowWrites = n.AllowWrites,
        ExpectedNodeId = n.ExpectedNodeId
    };

    private static void EnsureLegacy(AppConfig config)
    {
        config.NodeApiNodes ??= new List<NodeApiNode>();
        NormalizeList(config.NodeApiNodes);
        if (config.NodeApiNodes.Count > 0) return;
        var endpoint = NodeApiClient.NormalizeEndpoint(config.NodeApiEndpoint);
        if (endpoint.Length == 0 || NodeApiClient.ValidateEndpoint(endpoint) != null) return;
        config.NodeApiNodes.Add(new NodeApiNode
        {
            Id = LegacyNodeId,
            Name = SuggestedName(endpoint),
            Endpoint = endpoint,
            Token = config.NodeApiToken ?? "",
            Enabled = true,
            AllowWrites = true,
            ExpectedNodeId = ""
        });
    }

    private static void NormalizeList(List<NodeApiNode> list)
    {
        list.RemoveAll(n => n == null || string.IsNullOrWhiteSpace(n.Endpoint));
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var n in list)
        {
            n.Endpoint = NodeApiClient.NormalizeEndpoint(n.Endpoint);
            n.Name = CleanName(n.Name);
            if (n.Name.Length == 0) n.Name = SuggestedName(n.Endpoint);
            n.Token ??= "";
            n.ExpectedNodeId = (n.ExpectedNodeId ?? "").Trim();
            var id = (n.Id ?? "").Trim();
            if (id.Length == 0 || seenIds.Contains(id)) id = NewId();
            n.Id = id;
            seenIds.Add(id);
        }
    }
}
