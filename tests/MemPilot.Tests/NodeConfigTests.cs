using MemPilot.Node.Cli;
using MemPilot.Node.Config;
using MemPilot.Node.Helpers;
using MemPilot.Node.Policy;
using Xunit;

namespace MemPilot.Tests;

/// <summary>v0.95.0：node.json 运行配置、默认值/钳制、来源判定与热重载（坏文件保留上次有效）。</summary>
public class NodeConfigTests : IDisposable
{
    private readonly string _dir = Path.Combine(TestTmp.Dir, "node-config-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Defaults_MatchDocumentedValues()
    {
        var c = NodeConfigFile.Defaults();
        Assert.Equal(1, c.SchemaVersion);
        Assert.Equal(5, c.Daemon.IntervalSeconds);
        Assert.Equal(30, c.Retention.SessionsDays);
        Assert.Equal(14, c.Retention.HistoryDays);
        Assert.Equal(FileRotation.DefaultMaxJsonlBytes, c.Retention.MaxJsonlBytes);
        Assert.Equal(FileRotation.DefaultMaxJsonlFiles, c.Retention.MaxJsonlFiles);
        Assert.Equal(FileRotation.DefaultLogMaxBytes, c.Logging.MaxBytes);
        Assert.Equal(FileRotation.DefaultLogMaxFiles, c.Logging.MaxFiles);
        Assert.Equal("127.0.0.1", c.Web.Host);
        Assert.Equal(52718, c.Web.Port);
        Assert.False(c.Web.ReadOnly);
    }

    [Fact]
    public void LoadWithStatus_MissingFile_IsDefault()
    {
        var (cfg, source) = NodeConfigFile.LoadWithStatus(Path.Combine(_dir, "missing"));
        Assert.Equal("default", source);
        Assert.Equal(5, cfg.Daemon.IntervalSeconds);
    }

    [Fact]
    public void LoadWithStatus_ParsesFile_AndClampsInvalidRanges()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(NodeConfigFile.PathFor(_dir), """
            {"schemaVersion":9,"daemon":{"intervalSeconds":0},
             "retention":{"sessionsDays":0,"historyDays":99999,"maxJsonlBytes":1,"maxJsonlFiles":99},
             "logging":{"maxBytes":-5,"maxFiles":0},
             "web":{"host":"  ","port":99999,"readOnly":true}}
            """);
        var (cfg, source) = NodeConfigFile.LoadWithStatus(_dir);
        Assert.Equal("file", source);
        Assert.Equal(1, cfg.SchemaVersion);
        Assert.Equal(1, cfg.Daemon.IntervalSeconds);
        Assert.Equal(1, cfg.Retention.SessionsDays);
        Assert.Equal(NodeConfigFile.MaxRetentionDays, cfg.Retention.HistoryDays);
        Assert.Equal(FileRotation.MinBytes, cfg.Retention.MaxJsonlBytes);
        Assert.Equal(FileRotation.MaxFiles, cfg.Retention.MaxJsonlFiles);
        Assert.Equal(FileRotation.MinBytes, cfg.Logging.MaxBytes);
        Assert.Equal(FileRotation.MinFiles, cfg.Logging.MaxFiles);
        Assert.Equal("127.0.0.1", cfg.Web.Host);
        Assert.Equal(65535, cfg.Web.Port);
        Assert.True(cfg.Web.ReadOnly);
    }

    [Fact]
    public void LoadWithStatus_InvalidJson_IsInvalidAndFallsBackToDefaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(NodeConfigFile.PathFor(_dir), "{not json");
        var (cfg, source) = NodeConfigFile.LoadWithStatus(_dir);
        Assert.Equal("invalid", source);
        Assert.Equal(5, cfg.Daemon.IntervalSeconds);

        File.WriteAllText(NodeConfigFile.PathFor(_dir), "null");
        Assert.Equal("invalid", NodeConfigFile.LoadWithStatus(_dir).Source);
    }

    [Fact]
    public void ToJsonlRotation_MapsRetentionFields()
    {
        var c = NodeConfigFile.Defaults();
        c.Retention.MaxJsonlBytes = 123456;
        c.Retention.MaxJsonlFiles = 7;
        var r = NodeConfigFile.ToJsonlRotation(c);
        Assert.Equal(123456, r.MaxBytes);
        Assert.Equal(7, r.MaxFiles);
    }

    [Fact]
    public void ResolveInterval_CliWinsOverNodeJson()
    {
        var cfg = NodeConfigFile.Defaults();
        cfg.Daemon.IntervalSeconds = 15;

        var withoutCli = DaemonCommand.Parse(Array.Empty<string>(), out var e1)!;
        Assert.Null(e1);
        Assert.False(withoutCli.IntervalSet);
        Assert.Equal(15, DaemonCommand.ResolveInterval(withoutCli, cfg));

        var withCli = DaemonCommand.Parse(new[] { "--interval-seconds", "7" }, out var e2)!;
        Assert.Null(e2);
        Assert.True(withCli.IntervalSet);
        Assert.Equal(7, DaemonCommand.ResolveInterval(withCli, cfg));
    }

    [Fact]
    public void WebParse_TracksExplicitHostAndPort()
    {
        var defaults = WebCommand.Parse(Array.Empty<string>(), out _)!;
        Assert.False(defaults.HostSet);
        Assert.False(defaults.PortSet);

        var explicitArgs = WebCommand.Parse(new[] { "--host", "0.0.0.0", "--port", "6000" }, out var err)!;
        Assert.Null(err);
        Assert.True(explicitArgs.HostSet);
        Assert.True(explicitArgs.PortSet);
        Assert.Equal("0.0.0.0", explicitArgs.Host);
        Assert.Equal(6000, explicitArgs.Port);
    }

    [Fact]
    public void NodeConfigWatcher_BadEditKeepsLastValid_ThenRecovers()
    {
        Directory.CreateDirectory(_dir);
        var path = NodeConfigFile.PathFor(_dir);
        File.WriteAllText(path, """{"daemon":{"intervalSeconds":11}}""");
        var watcher = new NodeConfigWatcher(_dir);
        Assert.Equal(11, watcher.Config.Daemon.IntervalSeconds);
        Assert.Equal("file", watcher.Source);
        Assert.Null(watcher.Error);
        Assert.False(watcher.ReloadIfChanged());   // 文件未变

        File.WriteAllText(path, "{bad-json-here");
        Assert.False(watcher.ReloadIfChanged());
        Assert.Equal(11, watcher.Config.Daemon.IntervalSeconds);   // 保留上次有效配置
        Assert.Equal("node.json invalid", watcher.Error);
        Assert.Equal("invalid", watcher.Source);

        File.WriteAllText(path, """{"daemon":{"intervalSeconds":22},"web":{"port":6001}}""");
        Assert.True(watcher.ReloadIfChanged());
        Assert.Equal(22, watcher.Config.Daemon.IntervalSeconds);
        Assert.Equal(6001, watcher.Config.Web.Port);
        Assert.Null(watcher.Error);
        Assert.Equal("file", watcher.Source);

        File.Delete(path);
        Assert.True(watcher.ReloadIfChanged());
        Assert.Equal(5, watcher.Config.Daemon.IntervalSeconds);   // 删除 = 回到默认（有效）
        Assert.Equal("default", watcher.Source);
        Assert.Null(watcher.Error);
    }

    [Fact]
    public void PolicyConfigWatcher_BadEditKeepsLastValid_ThenRecovers()
    {
        Directory.CreateDirectory(_dir);
        var path = PolicyConfigFile.PathFor(_dir);
        File.WriteAllText(path, """{"autoFreeze":true,"minAvailableMb":1024,"groups":{"low":{"priority":2,"freezable":true}}}""");
        var watcher = new PolicyConfigWatcher(_dir);
        Assert.True(watcher.Config.AutoFreeze);
        Assert.Equal(1024, watcher.Config.MinAvailableMb);
        Assert.Equal("file", watcher.Source);

        File.WriteAllText(path, "{broken");
        Assert.False(watcher.ReloadIfChanged());
        Assert.True(watcher.Config.AutoFreeze);              // 不静默重置为默认 autoFreeze=false
        Assert.Equal(1024, watcher.Config.MinAvailableMb);
        Assert.Equal("policy.json invalid", watcher.Error);

        File.WriteAllText(path, """{"autoFreeze":false,"minAvailableMb":4096,"groups":{}}""");
        Assert.True(watcher.ReloadIfChanged());
        Assert.False(watcher.Config.AutoFreeze);
        Assert.Equal(4096, watcher.Config.MinAvailableMb);
        Assert.Null(watcher.Error);
    }

    [Fact]
    public void PolicyConfig_LoadWithStatus_DistinguishesDefaultFileInvalid()
    {
        Assert.Equal("default", PolicyConfigFile.LoadWithStatus(Path.Combine(_dir, "missing")).Source);
        Directory.CreateDirectory(_dir);
        var path = PolicyConfigFile.PathFor(_dir);
        File.WriteAllText(path, """{"minAvailableMb":777}""");
        var file = PolicyConfigFile.LoadWithStatus(_dir);
        Assert.Equal("file", file.Source);
        Assert.Equal(777, file.Config.MinAvailableMb);
        File.WriteAllText(path, "[1,2");
        var bad = PolicyConfigFile.LoadWithStatus(_dir);
        Assert.Equal("invalid", bad.Source);
        Assert.Equal(2048, bad.Config.MinAvailableMb);
    }
}
