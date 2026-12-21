using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// v0.77.0：按对象连接归属（纯函数）。复用占用账本的行；一个 PID 只进一个对象；
/// 未匹配的连接聚合成「未归属」一行，不猜测。
/// </summary>
public class ConnectionAttributionTests
{
    private static OccupancyRow Row(string key, string kind, string name, params int[] pids)
        => new()
        {
            Key = key,
            Kind = kind,
            DisplayName = name,
            ProcessCount = pids.Length,
            Processes = pids.Select(pid => new OccupancyProcess { Pid = pid, Name = "p" }).ToList(),
        };

    private static ConnectionEntry Tcp(int pid, int state = 5, int localPort = 50000, int remotePort = 443)
        => new("tcp", state, "10.0.0.2", localPort, "10.0.0.1", remotePort, pid);

    private static ConnectionEntry Udp(int pid, int localPort = 5353)
        => new("udp", 0, "0.0.0.0", localPort, null, null, pid);

    [Fact]
    public void Build_EmptyOrNull_ReturnsEmpty()
    {
        var a = ConnectionAttribution.Build(null, null);
        Assert.Empty(a.Rows);
        Assert.Equal(0, a.TotalConnections);

        var b = ConnectionAttribution.Build(Array.Empty<ConnectionEntry>(), new[] { Row("project:x", "project", "X", 1) });
        Assert.Empty(b.Rows);
        Assert.Equal(0, b.TotalConnections);
    }

    [Fact]
    public void Build_AttributesByPid_ToProjectAndAppRows()
    {
        var rows = new[]
        {
            Row("project:zhishiku", OccupancyLedger.KindProject, "知识库", 10),
            Row("app:weixin", OccupancyLedger.KindApp, "微信 / WeChat", 20, 21),
        };
        var conns = new ConnectionEntry[]
        {
            Tcp(10), Tcp(10, state: 8), Udp(10),
            Tcp(20), Udp(21),
        };

        var snap = ConnectionAttribution.Build(conns, rows);

        Assert.Equal(5, snap.TotalConnections);
        Assert.Equal(5, snap.AttributedConnections);
        Assert.Equal(0, snap.UnattributedConnections);
        Assert.Equal(2, snap.Rows.Count);
        Assert.Equal(new[] { "project:zhishiku", "app:weixin" }, snap.Rows.Select(r => r.Key).ToArray());

        var project = snap.Rows[0];
        Assert.Equal(OccupancyLedger.KindProject, project.Kind);
        Assert.Equal("知识库", project.DisplayName);
        Assert.Equal(2, project.TcpConnections);
        Assert.Equal(1, project.TcpEstablished);   // 只有 state 5 算已建立
        Assert.Equal(1, project.UdpEndpoints);
        Assert.Equal(3, project.TotalConnections);
        Assert.Equal(1, project.ProcessCount);

        var app = snap.Rows[1];
        Assert.Equal(OccupancyLedger.KindApp, app.Kind);
        Assert.Equal(1, app.TcpConnections);
        Assert.Equal(1, app.UdpEndpoints);
        Assert.Equal(2, app.ProcessCount);          // 两个不同 PID
    }

    [Fact]
    public void Build_UnknownPids_AggregatedIntoUnattributedRow()
    {
        var rows = new[] { Row("project:x", OccupancyLedger.KindProject, "X", 10) };
        var conns = new ConnectionEntry[]
        {
            Tcp(10),
            Tcp(999), Tcp(999, state: 8), Udp(998),
            Tcp(0),          // pid 0 / 系统未归属 → 计入未归属，但不计进程数
        };

        var snap = ConnectionAttribution.Build(conns, rows);

        Assert.Equal(5, snap.TotalConnections);
        Assert.Equal(1, snap.AttributedConnections);
        Assert.Equal(4, snap.UnattributedConnections);
        var un = snap.Rows.Single(r => r.Kind == NetworkObjectConnections.KindUnattributed);
        Assert.Equal("unattributed", un.Key);
        Assert.Equal("", un.DisplayName);
        Assert.Equal(3, un.TcpConnections);
        Assert.Equal(2, un.TcpEstablished);         // Tcp(999) 默认 state 5 + Tcp(0) 默认 state 5
        Assert.Equal(1, un.UdpEndpoints);
        Assert.Equal(2, un.ProcessCount);           // 999 + 998，不含 pid 0
        Assert.Equal(2, snap.Rows.Count);
    }

    [Fact]
    public void Build_NullRows_EverythingUnattributed()
    {
        var snap = ConnectionAttribution.Build(new ConnectionEntry[] { Tcp(5), Udp(5) }, null);
        Assert.Equal(2, snap.TotalConnections);
        Assert.Equal(0, snap.AttributedConnections);
        Assert.Equal(2, snap.UnattributedConnections);
        var row = Assert.Single(snap.Rows);
        Assert.Equal(NetworkObjectConnections.KindUnattributed, row.Kind);
    }

    [Fact]
    public void Build_SortsByTotalConnections_ThenDisplayName()
    {
        var rows = new[]
        {
            Row("app:alpha", OccupancyLedger.KindApp, "Alpha", 1),
            Row("app:beta", OccupancyLedger.KindApp, "Beta", 2),
            Row("app:gamma", OccupancyLedger.KindApp, "Gamma", 3),
        };
        var conns = new ConnectionEntry[]
        {
            Tcp(1), Tcp(2), Tcp(2), Tcp(2), Tcp(3), Udp(3),
        };

        var snap = ConnectionAttribution.Build(conns, rows);

        Assert.Equal(new[] { "app:beta", "app:gamma", "app:alpha" },
            snap.Rows.Select(r => r.Key).ToArray());   // 3 > 2 > 1
    }
}
