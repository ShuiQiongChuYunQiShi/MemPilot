using System.IO;
using System.Threading;
using System.Windows;
using MemPilot.Services;

namespace MemPilot.App;

public partial class App : Application
{
    private static Mutex? _singleInstance;
    private static EventWaitHandle? _showSignal;
    private const string ShowSignalName = @"Local\MemPilot.ShowSignal";

    /// <summary>The running instance wires this to its safe WPF show path.</summary>
    public static event Action? ShowRequested;

    protected override void OnStartup(StartupEventArgs e)
    {
        // global exception safety net: log, tell the user, keep running if possible
        DispatcherUnhandledException += (s, args) =>
        {
            TryLogCrash(args.Exception);
            MessageBox.Show(MemPilot.Localization.UiStrings.Get("App_UnhandledException") + args.Exception.Message,
                "MemPilot", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (s, args) => TryLogCrash(args.ExceptionObject as Exception);

        // v0.23.0：MCP server 必须在单实例检查**之前**拦截。
        // 它是被 agent spawn 的独立进程、只做 HTTP 客户端；若走单实例路径，它会去唤起
        // 已有窗口然后退出，MCP 直接失效。同步阻塞到 stdin EOF——MCP 模式没有 UI、
        // 也不需要 Dispatcher，所以 Environment.Exit 是正确退出方式（不走 WPF 清理）。
        bool isMcp = false;
        foreach (var arg in e.Args)
            if (arg is "--mcp" or "/mcp") { isMcp = true; break; }
        if (isMcp)
        {
            int exitCode = Mcp.McpServer.Run();
            // 用 Shutdown 而不是 Environment.Exit：后者在 WPF OnStartup 期间会卡在
            // Dispatcher/终结器等待上（实测：进程活着但不退出）。Shutdown 让消息循环正常收尾。
            Shutdown(exitCode);
            return;
        }

        // v0.25.0：`mempilot lease run ...` 同样必须在单实例检查之前拦截。
        // 它只做 HTTP 客户端 + 子进程托管，不启动 GUI；走单实例路径会被当成"第二个实例"
        // 去唤起已有窗口然后退出。Task.Run 是为了脱离 OnStartup 的 SynchronizationContext
        // ——里面用 GetAwaiter().GetResult() 等 HTTP，同步等待会死锁。
        if (e.Args.Length >= 2 &&
            (e.Args[0] is "lease" or "/lease") &&
            string.Equals(e.Args[1], "run", StringComparison.OrdinalIgnoreCase))
        {
            int exitCode = Task.Run(() => Cli.LeaseRun.Run(e.Args[2..])).GetAwaiter().GetResult();
            Shutdown(exitCode);
            return;
        }

        // v0.94.0 / v0.99.0：`mempilot lease <status|plan|check|acquire|attach|renew|release|queue|cancel|events|evidence|ledger>`
        // 同样在单实例检查之前拦截（只做 HTTP 客户端，不启动 GUI、不建数据目录）。
        if (e.Args.Length >= 2 &&
            (e.Args[0] is "lease" or "/lease") &&
            e.Args[1].ToLowerInvariant() is "status" or "plan" or "check" or "acquire" or "attach" or "renew" or "release"
                or "queue" or "cancel" or "events" or "evidence" or "ledger" or "help"
                or "--help" or "-h" or "/?")
        {
            var sub = e.Args[1];
            var rest = e.Args[2..];
            int exitCode = Task.Run(() => Cli.LeaseClient.Run(sub, rest)).GetAwaiter().GetResult();
            Shutdown(exitCode);
            return;
        }

        // v0.99.0：`mempilot priority set|list ...` 只读写 policies.json（原子写），不启动 GUI。
        if (e.Args.Length >= 1 && (e.Args[0] is "priority" or "/priority"))
        {
            int exitCode = Cli.PriorityCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        // v0.93.0：`mempilot lease export ...` 只读租约账本文件，同样在单实例检查之前拦截。
        if (e.Args.Length >= 2 &&
            (e.Args[0] is "lease" or "/lease") &&
            string.Equals(e.Args[1], "export", StringComparison.OrdinalIgnoreCase))
        {
            int exitCode = Task.Run(() => Cli.LeaseExport.Run(e.Args[2..])).GetAwaiter().GetResult();
            Shutdown(exitCode);
            return;
        }

        // v0.102.0：`mempilot lease report ...` 只读账本+事件流自用周报，同样在单实例检查之前拦截。
        if (e.Args.Length >= 2 &&
            (e.Args[0] is "lease" or "/lease") &&
            string.Equals(e.Args[1], "report", StringComparison.OrdinalIgnoreCase))
        {
            int exitCode = Task.Run(() => Cli.LeaseReport.Run(e.Args[2..])).GetAwaiter().GetResult();
            Shutdown(exitCode);
            return;
        }

        // v0.69.0（A06）：`mempilot report export ...` 主动脱敏导出（先预览，确认才落盘），
        // 必须在单实例/GUI/任何写入之前拦截；`audit export` 仍是本地完整报告，不受影响。
        if (e.Args.Length >= 1 && (e.Args[0] is "report" or "/report"))
        {
            int exitCode = Cli.RedactedReportExport.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        // v0.69.0（A04）：`mempilot preflight ...` 只读任务前判断，必须在单实例/GUI/任何写入之前拦截。
        // 只看第一个参数是否为 preflight，不会截获 `lease run -- preflight ...` 里的同名子命令。
        if (e.Args.Length >= 1 && (e.Args[0] is "preflight" or "/preflight"))
        {
            int exitCode = Cli.Preflight.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        // v0.71.0：`mempilot projects [--source <file>] [--json]` 外部项目清单只读观测与评级。
        // 必须在单实例/任何写入之前拦截：GUI 已运行时也要能并发执行，且不创建数据目录。
        if (e.Args.Length >= 1 && (e.Args[0] is "projects" or "/projects"))
        {
            int exitCode = Cli.Projects.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        // v0.100.0：`mempilot policy set|list ...` 管理策略规则（写 policies.json 原子落盘；不启动 GUI）。
        if (e.Args.Length >= 1 && (e.Args[0] is "policy" or "/policy"))
        {
            int exitCode = Cli.PolicyCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        // v0.100.0：`mempilot resources precheck [--json] [--apply]` 三域资源预检（默认只读建议；--apply 才落盘）。
        if (e.Args.Length >= 1 && (e.Args[0] is "resources" or "/resources"))
        {
            int exitCode = Cli.ResourcesCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        // v0.31.0：`--metrics --json` 同样必须在单实例检查之前拦截。
        // 码头（wharf）按需调用它取机器状态快照；它必须能在 GUI 已运行时并发执行，
        // 走单实例路径会被当成"第二个实例"去唤起已有窗口然后退出。
        // Task.Run 与上面两个分支同理：脱离 OnStartup 的 Dispatcher 同步上下文，
        // 否则同步等待会死锁。
        bool isMetrics = false;
        foreach (var arg in e.Args)
            if (arg is "--metrics" or "/metrics") { isMetrics = true; break; }
        if (isMetrics)
        {
            int exitCode = Task.Run(() => Cli.Metrics.Run(e.Args)).GetAwaiter().GetResult();
            Shutdown(exitCode);
            return;
        }

        // v0.42.0：`--version` 打印更新器眼中的当前版本。
        //
        // 为什么单独一个入口：这个值和 `--metrics` 的 Version **必须一致**。
        // 曾经它们不一致（更新器读 Core 程序集得到 1.0.0，metrics 读入口程序集得到 0.41.0），
        // 而自动更新因此永远检测不到新版本。有一个能直接打印它的入口，
        // 才能一眼看出两者是否漂移——不用去读源码推断。
        //
        // 同样必须在单实例检查之前拦截（只读，不碰任何状态）。
        if (e.Args.Length >= 1 && (e.Args[0] is "--version" or "/version"))
        {
            Console.WriteLine(UpdateService.CurrentVersion);
            Shutdown(0);
            return;
        }

        // v0.34.0：`mempilot audit export` 只读 decisions.json / audit.json，不启动 GUI、
        // 不写任何文件（除非显式给 --out），因此同样必须在单实例检查之前拦截。
        // 理由同上面几个分支：它必须能在 GUI 已运行时并发执行。
        if (e.Args.Length >= 1 && (e.Args[0] is "audit" or "/audit"))
        {
            int exitCode = Cli.AuditExport.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        // v0.38.0：`mempilot corpus stats` 查证据语料规模与可宣称程度。
        // 只读 junk-corpus.jsonl，同样在单实例检查之前拦截。
        if (e.Args.Length >= 1 && (e.Args[0] is "corpus" or "/corpus"))
        {
            int exitCode = Cli.CorpusStatsCommand.Run(e.Args);
            Shutdown(exitCode);
            return;
        }

        // v0.48.0：`mempilot network export` 打包断连现场。
        // 只读 history/，写到 --out（默认 exports/ 下），同样在单实例检查之前拦截。
        if (e.Args.Length >= 2 && (e.Args[0] is "network" or "/network")
            && string.Equals(e.Args[1], "export", StringComparison.OrdinalIgnoreCase))
        {
            int exitCode = Cli.NetworkExport.Run(e.Args[2..]);
            Shutdown(exitCode);
            return;
        }

        // single instance: two copies would fight over standby purges and suspend registries
        _singleInstance = new Mutex(true, @"Local\MemPilot.SingleInstance", out var isNew);
        if (!isNew)
        {
            // v0.9.0 修：旧代码在这里调 `_showSignal?.Set()`，但该字段只在下面（第一实例分支）
            // 才赋值 → 恒为 null，第二实例什么也没做就退出了（用户看到"双击没反应"）。
            // 正确做法是打开已存在的那颗命名事件再 Set。
            try
            {
                using var signal = EventWaitHandle.OpenExisting(ShowSignalName);
                signal.Set();
            }
            catch (Exception ex) { TryLogCrash(ex); }
            Shutdown();
            return;
        }

        // first instance: listen for "show yourself" signals from future launches
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSignalName);
        ThreadPool.RegisterWaitForSingleObject(_showSignal,
            (s, timedOut) => Dispatcher.InvokeAsync(() => ShowRequested?.Invoke()),
            null, -1, executeOnlyOnce: false);

        // v0.69.1：语言字典必须在控制台模式之前加载。
        // 真机缺陷（2026-12-19）：`/reset` 走 RunConsoleMode 再弹结果框，而此前
        // WpfStrings.Apply 排在控制台分支之后 → UiStrings.Resolver 还没注入，
        // 弹窗显示字面资源 key `App_ResetDone` 而不是本地化文案。
        // 这里用只读解析 + readOnly 的 ConfigStore：不创建目录、不写盘。
        ApplyConfiguredLanguage();

        var args2 = e.Args;
        if (args2.Length > 0 && args2[0].StartsWith("/"))
        {
            RunConsoleMode(args2);
            return;
        }
        base.OnStartup(e);

        // v0.43.0：**在这里显式创建主窗口**（App.xaml 的 StartupUri 已移除）。
        //
        // 缺陷现场（2026-12-07）：StartupUri 在 OnStartup 返回后**无条件**实例化窗口。
        // 所有 CLI 分支（--version / --metrics / --mcp / lease run / audit / corpus）
        // 虽然都 `Shutdown(n); return;`，但 Shutdown 只把关闭排进 Dispatcher 队列，
        // 窗口创建先于它执行 → MainWindow → MainViewModel → JunkRuleSet.LoadOrCreate(生产目录)。
        // 结果：一个号称"只读、不碰任何状态"的 `--version` 改写了用户的 junk-rules.json。
        //
        // v0.43.0 给 LoadOrCreate 加了规则迁移后这个副作用才可见（从"写默认文件"变成
        // "改用户规则"），但它从一开始就存在。现在 CLI 分支 return 之后不再有任何窗口。
        var window = new MainWindow(startMinimized: HasStartMinimizedFlag(args2));
        MainWindow = window;
        window.Show();
    }

    /// <summary>加载配置语言字典（只读；不创建数据目录、不写 config）。</summary>
    internal static void ApplyConfiguredLanguage()
    {
        try
        {
            var dir = MemPilotPaths.ResolveDataDirReadOnly();
            var cfg = new ConfigStore(dir, readOnly: true).Config;
            Localization.WpfStrings.Apply(cfg.Language);
        }
        catch (Exception i18n) { MemPilot.Helpers.Diag.Record("i18n:apply", i18n); }
    }

    /// <summary>`/reset` 的结果弹窗文案（沿用资源化模板，不拼裸 key）。</summary>
    internal static string BuildResetMessage(ResetOutcome outcome)
        => outcome.AllRemoved
            ? UiStrings.Get("App_ResetDone")
            : UiStrings.F("App_ResetPartial", outcome.Removed.Count, outcome.Failed.Count,
                string.Join(", ", outcome.Failed.Select(f => f.File)));

    /// <summary>开机自启/安装器使用的最小化参数：`MemPilot.exe --minimized`。</summary>
    internal static bool HasStartMinimizedFlag(IReadOnlyList<string> args)
    {
        for (int i = 0; i < args.Count; i++)
            if (string.Equals(args[i], "--minimized", StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>命令行参数与配置任一要求最小化即最小化到托盘。</summary>
    internal static bool ShouldStartMinimized(bool argFlag, bool configFlag) => argFlag || configFlag;

    private static void RunConsoleMode(string[] args)
    {
        var cleaner = new NativeMemoryCleanerService();
        var areas = new List<MemoryArea>();
        foreach (var arg in args)
        {
            // 内存区域统一走 MemoryAreaCli（单一映射表）；/reset 等非区域开关单独处理。
            if (MemoryAreaCli.TryParse(arg, out var area)) { areas.Add(area); continue; }

            switch (arg.ToLowerInvariant())
            {
                case "/reset":
                    // v0.68.0（Q05）：逐项结果 + 如实报告。旧实现吞掉全部删除异常后
                    // 无条件弹"已重置"——被占用/权限不足的文件会静默留下。
                    var dir = ResolveDataDir();
                    var outcome = ResetService.Run(dir, ResetService.DefaultFiles);
                    var message = BuildResetMessage(outcome);
                    MessageBox.Show(message, "MemPilot", MessageBoxButton.OK,
                        outcome.AllRemoved ? MessageBoxImage.Information : MessageBoxImage.Warning);
                    Application.Current.Shutdown();
                    return;
            }
        }
        if (areas.Count > 0)
        {
            if (!cleaner.IsAdmin())
            {
                MessageBox.Show(UiStrings.Get("App_ConsoleNeedsAdmin"), "MemPilot", MessageBoxButton.OK, MessageBoxImage.Error);
                Application.Current.Shutdown();
                return;
            }
            var results = cleaner.CleanAreas(areas);
            foreach (var kv in results)
                Console.WriteLine($"{kv.Key}: {(kv.Value.success ? "OK" : "FAIL")} {kv.Value.message}");
        }
        Application.Current.Shutdown();
    }

    private static void TryLogCrash(Exception? ex)
    {
        if (ex == null) return;
        try
        {
            File.AppendAllText(
                Path.Combine(ResolveDataDir(), "crash.log"),
                $"{DateTime.UtcNow:O}  {ex}\n\n");
        }
        catch { }
    }

    internal static string ResolveDataDir() => MemPilotPaths.ResolveDataDir();
}
