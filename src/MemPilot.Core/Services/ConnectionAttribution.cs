namespace MemPilot.Services;

/// <summary>一个占用对象（项目 / 应用族 / 未归属）的连接/端点计数（v0.77.0）。</summary>
public sealed class NetworkObjectConnections
{
    public const string KindUnattributed = "unattributed";

    /// <summary>行键：<c>project:&lt;id&gt;</c>、<c>app:&lt;family&gt;</c> 或 <c>unattributed</c>。</summary>
    public string Key { get; set; } = "";
    /// <summary>project / app / unattributed。</summary>
    public string Kind { get; set; } = KindUnattributed;
    public string DisplayName { get; set; } = "";
    public int TcpConnections { get; set; }
    public int TcpEstablished { get; set; }
    public int UdpEndpoints { get; set; }
    /// <summary>有连接的进程数（按 PID 去重）。</summary>
    public int ProcessCount { get; set; }
    public int TotalConnections => TcpConnections + UdpEndpoints;
}

/// <summary>按对象连接归属的只读快照（v0.77.0；纯数据）。</summary>
public sealed class NetworkAttributionSnapshot
{
    public List<NetworkObjectConnections> Rows { get; set; } = new();
    public int TotalConnections { get; set; }
    public int AttributedConnections { get; set; }
    public int UnattributedConnections { get; set; }
}

/// <summary>
/// 按对象连接归属（v0.77.0，纯函数，无 IO/无 P/Invoke/不执行动作）。
///
/// 输入：<see cref="NetworkConnections.Snapshot"/> 的连接列表 + <see cref="OccupancyLedger"/> 的行
/// （同一套项目优先 → 应用族 → 不猜的归属；一个 PID 只属于一个对象）。
/// 未匹配到任何对象的连接聚合为一行 <see cref="NetworkObjectConnections.KindUnattributed"/>，不猜测。
/// 排序：连接总数（TCP + UDP）降序、DisplayName 升序。
/// </summary>
public static class ConnectionAttribution
{
    private const int TcpStateEstablished = 5;

    public static NetworkAttributionSnapshot Build(
        IReadOnlyList<ConnectionEntry>? connections,
        IReadOnlyList<OccupancyRow>? occupancyRows)
    {
        var snapshot = new NetworkAttributionSnapshot();
        if (connections == null || connections.Count == 0) return snapshot;

        var pidToRow = new Dictionary<int, OccupancyRow>();
        if (occupancyRows != null)
        {
            foreach (var row in occupancyRows)
            {
                if (row?.Processes == null) continue;
                foreach (var p in row.Processes)
                    if (p.Pid > 0) pidToRow[p.Pid] = row;
            }
        }

        var byKey = new Dictionary<string, NetworkObjectConnections>(StringComparer.OrdinalIgnoreCase);
        var pidsByKey = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in connections)
        {
            if (c == null) continue;
            snapshot.TotalConnections++;
            NetworkObjectConnections obj;
            if (c.Pid > 0 && pidToRow.TryGetValue(c.Pid, out var row))
            {
                snapshot.AttributedConnections++;
                if (!byKey.TryGetValue(row.Key, out obj!))
                    byKey[row.Key] = obj = new NetworkObjectConnections
                        { Key = row.Key, Kind = row.Kind, DisplayName = row.DisplayName };
            }
            else
            {
                snapshot.UnattributedConnections++;
                if (!byKey.TryGetValue(NetworkObjectConnections.KindUnattributed, out obj!))
                    byKey[NetworkObjectConnections.KindUnattributed] = obj = new NetworkObjectConnections
                        { Key = NetworkObjectConnections.KindUnattributed, Kind = NetworkObjectConnections.KindUnattributed };
            }

            if (c.Protocol == "tcp")
            {
                obj.TcpConnections++;
                if (c.State == TcpStateEstablished) obj.TcpEstablished++;
            }
            else if (c.Protocol == "udp")
            {
                obj.UdpEndpoints++;
            }

            if (c.Pid > 0)
            {
                if (!pidsByKey.TryGetValue(obj.Key, out var pids))
                    pidsByKey[obj.Key] = pids = new HashSet<int>();
                pids.Add(c.Pid);
            }
        }

        foreach (var (key, obj) in byKey)
            obj.ProcessCount = pidsByKey.TryGetValue(key, out var pids) ? pids.Count : 0;

        snapshot.Rows = byKey.Values
            .OrderByDescending(r => r.TotalConnections)
            .ThenBy(r => r.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return snapshot;
    }
}
