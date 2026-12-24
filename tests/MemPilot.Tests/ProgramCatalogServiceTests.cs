using MemPilot.Models;
using MemPilot.Services;
using Xunit;

namespace MemPilot.Tests;

/// <summary>程序清单（v0.3.0）：注册表解析、路径索引、持久化。</summary>
public class ProgramCatalogServiceTests : IDisposable
{
    private readonly string _dir;

    public ProgramCatalogServiceTests()
    {
        _dir = Path.Combine(TestTmp.Dir, "mt-tests-catalog-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void ProgramFromValues_FiltersSystemComponents_AndStripsIconIndex()
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["DisplayName"] = "Example App",
            ["Publisher"] = "Example Inc",
            ["DisplayVersion"] = "1.2.3",
            ["DisplayIcon"] = @"%ProgramFiles%\Example\example.exe,0",
            ["InstallLocation"] = @"""C:\Program Files\Example""",
        };
        var p = ProgramCatalogService.ProgramFromValues(values, "registry");
        Assert.NotNull(p);
        Assert.Equal("Example App", p!.DisplayName);
        Assert.Equal("Example Inc", p.Publisher);
        Assert.Equal("1.2.3", p.Version);
        Assert.EndsWith(@"\Example\example.exe", p.ExecutablePath.Replace("/", @"\"));
        Assert.DoesNotContain(",0", p.ExecutablePath);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Example"), p.InstallLocation);

        var sys = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        { ["DisplayName"] = "KB123", ["SystemComponent"] = 1 };
        Assert.Null(ProgramCatalogService.ProgramFromValues(sys, "registry"));

        var noName = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["Publisher"] = "X" };
        Assert.Null(ProgramCatalogService.ProgramFromValues(noName, "registry"));
    }

    [Fact]
    public void ProgramFromValues_ExtractsQuotedUninstallPath()
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["DisplayName"] = "Tool",
            ["UninstallString"] = @"""C:\Program Files\Tool\uninst.exe"" /S",
        };
        var p = ProgramCatalogService.ProgramFromValues(values, "registry");
        Assert.NotNull(p);
        Assert.Equal(@"C:\Program Files\Tool\uninst.exe", p!.ExecutablePath);
    }

    [Fact]
    public void FindByPath_ExactThenLongestPrefix_WithBoundaryCheck()
    {
        var catalog = new ProgramCatalogService();
        catalog.Index(new InstalledProgram { DisplayName = "Docker", InstallLocation = @"C:\Program Files\Docker", ExecutablePath = @"C:\Program Files\Docker\Docker\Docker Desktop.exe" });
        catalog.Index(new InstalledProgram { DisplayName = "Docker Engine", InstallLocation = @"C:\Program Files\Docker\Docker", ExecutablePath = @"C:\Program Files\Docker\Docker\dockerd.exe" });
        catalog.Index(new InstalledProgram { DisplayName = "Abc", InstallLocation = @"C:\Program Files\Abc", ExecutablePath = @"C:\Program Files\Abc\abc.exe" });

        Assert.Equal("Docker Engine", catalog.FindByPath(@"C:\Program Files\Docker\Docker\resources\com.docker.backend.exe")!.DisplayName);
        Assert.Equal("Docker", catalog.FindByPath(@"C:\Program Files\Docker\other\tool.exe")!.DisplayName);
        Assert.Equal("Docker Engine", catalog.FindByPath(@"C:\Program Files\Docker\Docker\dockerd.exe")!.DisplayName); // 精确路径优先
        Assert.Null(catalog.FindByPath(@"C:\Program Files\Abcd\evil.exe")); // 目录边界：Abc 不能匹配 Abcd
        Assert.Null(catalog.FindByPath(@"D:\unrelated\app.exe"));
    }

    [Fact]
    public void Index_DedupeFirstWins()
    {
        var catalog = new ProgramCatalogService();
        catalog.Index(new InstalledProgram { DisplayName = "FromRegistry", ExecutablePath = @"D:\apps\x\tool.exe" });
        catalog.Index(new InstalledProgram { DisplayName = "FromScan", ExecutablePath = @"D:\apps\x\tool.exe" });
        Assert.Equal(1, catalog.Count);
        Assert.Equal("FromRegistry", catalog.FindByPath(@"D:\apps\x\tool.exe")!.DisplayName);
    }

    [Fact]
    public void SaveAndLoad_RoundTrips()
    {
        var catalog = new ProgramCatalogService { BuiltUtc = DateTime.UtcNow };
        catalog.Index(new InstalledProgram { DisplayName = "App A", ExecutablePath = @"D:\a\a.exe", InstallLocation = @"D:\a", Publisher = "Pa" });
        catalog.Index(new InstalledProgram { DisplayName = "App B", ExecutablePath = @"D:\b\b.exe", InstallLocation = @"D:\b", Publisher = "Pb" });
        catalog.Save(_dir);

        var loaded = ProgramCatalogService.TryLoad(Path.Combine(_dir, "programs.json"));
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded!.Count);
        Assert.Equal("Pa", loaded.FindByPath(@"D:\a\a.exe")!.Publisher);
        Assert.Equal("App B", loaded.FindByPath(@"D:\b\sub\helper.exe")!.DisplayName);
    }

    // ================= v0.90.0：程序总览（已安装软件清单） =================

    [Fact]
    public void ProgramFromValues_ReadsSizeDateAndUninstallFields()
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["DisplayName"] = "Tool",
            ["Publisher"] = "Tool Inc",
            ["DisplayVersion"] = "2.0",
            ["EstimatedSize"] = 2048,
            ["InstallDate"] = "20240102",
            ["UninstallString"] = @"""C:\Program Files\Tool\uninst.exe"" /S",
            ["QuietUninstallString"] = @"""C:\Program Files\Tool\quiet.exe"" /Q",
        };
        var p = ProgramCatalogService.ProgramFromValues(values, "registry");
        Assert.NotNull(p);
        Assert.Equal(2048L * 1024L, p!.EstimatedSizeBytes);
        Assert.Equal("20240102", p.InstallDate);
        Assert.Equal(@"""C:\Program Files\Tool\uninst.exe"" /S", p.UninstallString);
        Assert.Equal(@"""C:\Program Files\Tool\quiet.exe"" /Q", p.QuietUninstallString);
        Assert.Equal(@"C:\Program Files\Tool\uninst.exe", p.ExecutablePath);
    }

    [Fact]
    public void Index_KeepsRegistryEntriesWithoutExecutablePath()
    {
        var catalog = new ProgramCatalogService();
        catalog.Index(new InstalledProgram { DisplayName = "MSI Tool", Source = "registry" });
        catalog.Index(new InstalledProgram
        {
            DisplayName = "Loc Tool", InstallLocation = @"C:\Program Files\Loc", Source = "registry",
        });
        catalog.Index(new InstalledProgram
        {
            DisplayName = "Exe Tool", ExecutablePath = @"C:\Program Files\Exe\exe.exe",
            InstallLocation = @"C:\Program Files\Exe", Source = "registry",
        });

        Assert.Equal(3, catalog.Count);
        Assert.Equal(3, catalog.All().Count);
        Assert.Contains(catalog.All(), p => p.DisplayName == "MSI Tool");
        // 无 exe 但有安装位置的条目仍可参与目录前缀证据
        Assert.Equal("Loc Tool", catalog.FindByPath(@"C:\Program Files\Loc\sub\helper.exe")!.DisplayName);
        Assert.Equal(1, catalog.ExeIndexCount);
    }

    [Fact]
    public void SaveAndLoad_PreservesRegistryOnlyEntriesAndNewFields()
    {
        var catalog = new ProgramCatalogService { BuiltUtc = DateTime.UtcNow };
        catalog.Index(new InstalledProgram
        {
            DisplayName = "MSI Tool", Source = "registry", RegistryKey = @"HKLM64\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{1}",
            EstimatedSizeBytes = 1024 * 1024, InstallDate = "20231231", UninstallString = "msiexec /x {1}",
            QuietUninstallString = "msiexec /x {1} /qn",
        });
        catalog.Save(_dir);

        var loaded = ProgramCatalogService.TryLoad(Path.Combine(_dir, "programs.json"));
        Assert.NotNull(loaded);
        Assert.Equal(1, loaded!.Count);
        var p = Assert.Single(loaded.All());
        Assert.Equal("MSI Tool", p.DisplayName);
        Assert.Equal(1024 * 1024, p.EstimatedSizeBytes);
        Assert.Equal("20231231", p.InstallDate);
        Assert.Equal("msiexec /x {1}", p.UninstallString);
        Assert.Equal("msiexec /x {1} /qn", p.QuietUninstallString);
        Assert.Contains("Uninstall", p.RegistryKey);
    }

    [Fact]
    public void TryLoad_RejectsSchemaVersion1Cache_SoNewFieldsAreRebuilt()
    {
        // SchemaVersion 1 的旧缓存没有大小/安装日期/卸载命令；必须失效重建（返回 null → 触发 Build）。
        File.WriteAllText(Path.Combine(_dir, "programs.json"),
            "{\"SchemaVersion\":1,\"BuiltUtc\":\"" + DateTime.UtcNow.ToString("O") +
            "\",\"Programs\":[{\"DisplayName\":\"Old\",\"ExecutablePath\":\"C:\\\\old\\\\old.exe\"}]}");
        Assert.Null(ProgramCatalogService.TryLoad(Path.Combine(_dir, "programs.json")));
    }

    [Fact]
    public void FindOwningProgram_UsesExactOrSpecificDir_ButNeverSharedSystemDirs()
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var system32 = Path.Combine(win, "System32");
        var catalog = new ProgramCatalogService();
        catalog.Index(new InstalledProgram
        {
            DisplayName = "LiveCaptions", InstallLocation = system32,
            ExecutablePath = Path.Combine(system32, "LiveCaptions.exe"), Source = "startmenu",
        });
        catalog.Index(new InstalledProgram
        {
            DisplayName = "Alibaba", InstallLocation = @"C:\Program Files (x86)\AlibabaProtect",
            ExecutablePath = @"C:\Program Files (x86)\AlibabaProtect\uninst.exe", Source = "registry",
        });

        // 共享目录（System32）不参与前缀匹配：svchost 不能认成 LiveCaptions
        Assert.Null(catalog.FindByPath(Path.Combine(system32, "svchost.exe")));
        Assert.Null(catalog.FindOwningProgram(Path.Combine(system32, "svchost.exe")));
        // 精确 exe 命中仍然有效
        Assert.Equal("LiveCaptions", catalog.FindOwningProgram(Path.Combine(system32, "LiveCaptions.exe"))!.DisplayName);
        // 具体程序目录前缀仍可用于服务/启动项的所属程序关联
        Assert.Equal("Alibaba", catalog.FindOwningProgram(@"C:\Program Files (x86)\AlibabaProtect\helper.exe")!.DisplayName);
    }

    [Fact]
    public void IsCoveredByExisting_DedupesStartMenuAgainstRegistry_ButKeepsSharedFolderStartMenuItems()
    {
        var catalog = new ProgramCatalogService();
        catalog.Index(new InstalledProgram
        {
            DisplayName = "Git", InstallLocation = @"C:\Program Files\Git",
            ExecutablePath = @"C:\Program Files\Git\unins001.exe", Source = "registry",
        });
        var gitBash = new InstalledProgram
        {
            DisplayName = "Git Bash", InstallLocation = @"C:\Program Files\Git",
            ExecutablePath = @"C:\Program Files\Git\git-bash.exe", Source = "startmenu",
        };
        Assert.True(catalog.IsCoveredByExisting(gitBash, allowStartMenuCoverage: false));
        Assert.True(catalog.IsCoveredByExisting(gitBash, allowStartMenuCoverage: true));
        var other = new InstalledProgram
        {
            DisplayName = "Other", InstallLocation = @"C:\Program Files\Other",
            ExecutablePath = @"C:\Other\other.exe", Source = "startmenu",
        };
        Assert.False(catalog.IsCoveredByExisting(other, allowStartMenuCoverage: true));

        var systemTools = new ProgramCatalogService();
        systemTools.Index(new InstalledProgram
        {
            DisplayName = "Command Prompt", InstallLocation = @"C:\Windows\System32",
            ExecutablePath = @"C:\Windows\System32\cmd.exe", Source = "startmenu",
        });
        var narrator = new InstalledProgram
        {
            DisplayName = "Narrator", InstallLocation = @"C:\Windows\System32",
            ExecutablePath = @"C:\Windows\System32\narrator.exe", Source = "startmenu",
        };
        // 开始菜单条目只与注册表目录去重：共享 System32 目录下的其它开始菜单工具不被吞掉
        Assert.False(systemTools.IsCoveredByExisting(narrator, allowStartMenuCoverage: false));
        Assert.True(systemTools.IsCoveredByExisting(narrator, allowStartMenuCoverage: true));
    }
}
