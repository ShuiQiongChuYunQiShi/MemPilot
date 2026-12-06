using System.IO;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>
/// Rule-based classifier. Design rules learned from review:
///  - exact process-name matching first; substring matching only for path fragments
///    (bare "ea"/"be"/"vac" substrings matched Teams/Weather/etc. and were removed);
///  - trusted-signature publisher matching is the robust primitive (WinVerifyTrust-backed);
///  - anything unmatched stays Unknown — and Unknown is never auto-acted upon elsewhere.
/// </summary>
public class ClassificationEngine
{
    private readonly FeedbackStore _feedback;
    /// <summary>程序清单（可选）：只作证据补充，不构成处置依据；构建完成后可由外部替换引用。</summary>
    public ProgramCatalogService? Catalog { get; set; }

    public ClassificationEngine(FeedbackStore feedback, ProgramCatalogService? catalog = null)
    {
        _feedback = feedback;
        Catalog = catalog;
    }

    private static readonly HashSet<string> SystemCriticalNames = new(StringComparer.OrdinalIgnoreCase)
    { "system", "registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "svchost", "dwm", "winlogon", "memcompression" };

    private static readonly HashSet<string> SystemShellNames = new(StringComparer.OrdinalIgnoreCase)
    { "explorer", "taskmgr", "sihost", "fontdrvhost", "ctfmon", "conhost", "runtimebroker", "searchhost", "startmenuexperiencehost", "shellexperiencehost", "applicationframehost", "textinputhost", "securityhealthservice", "msmpeng", "mpcmdrun", "sgrmbroker", "spoolsv", "audiodg", "searchindexer" };

    private static readonly HashSet<string> SecurityNames = new(StringComparer.OrdinalIgnoreCase)
    { "msmpeng", "nissrv", "securityhealthservice", "securityhealthsystray", "avastsvc", "avgsvc", "avgui", "avastui", "bdagent", "kavfs", "ekrn", "egui", "nortonsecurity", "mcafeemtp", "sophoshealth", "hipsdaemon", "wsctrlsvc", "360safe", "360tray", "usysdiag", "wsctrl", "hipstray", "hrraobr", "huorong", "zhudongfangyu" };

    private static readonly string[] SecurityVendors = { "avast", "avg technologies", "kaspersky", "bitdefender", "nortonlifelock", "norton", "mcafee", "eset", "sophos", "trend micro", "huorong", "qihoo 360" };

    private static readonly HashSet<string> AntiCheatNames = new(StringComparer.OrdinalIgnoreCase)
    { "vgc", "vgtray", "easyanticheat", "easyanticheat_eos", "beservice", "battleyesvc", "battleye", "xigncode", "xigncode3", "nprotect", "gameguard", "punkbuster", "pbsvc", "faceitclient", "riotclientservices", "anticheatexpert", "aceantiego", "ace-helper", "sguard64", "sguardtoc", "sguardupdate64" };

    private static readonly string[] AntiCheatPathFragments = { "\\anticheat\\", "\\anticheatexpert\\", "\\easyanticheat\\", "\\battleye\\", "\\valveanticheat\\" };

    /// <summary>
    /// 反作弊/游戏保护的**通用命名模式**（v0.29.0，P0 修复）。
    ///
    /// 为什么需要：硬编码名单永远追不上新反作弊。2026-11-30 的断网事故里，
    /// `SGuard64`/`SGuardSvc64`（三角洲 ACE）在名单里，但同族的 `SGuardSvc`、
    /// 以及未来任何 `*Guard*` 命名都不在——名单式防护对反作弊是不够的。
    ///
    /// 误伤评估：这些模式只用于**保护**（判为 AntiCheat + IsProtected），
    /// 最坏结果是某个名字含 guard 的普通进程被保护（不处置），这是安全方向。
    /// 反例已排除：`guardian`（杀软常见）也在保护侧，无害。
    /// </summary>
    private static readonly string[] AntiCheatNamePatterns =
    {
        "anticheat", "anti-cheat", "sguard", "xigncode", "nprotect", "gameguard",
        "battleye", "easyanticheat", "vanguard", "vgc", "faceit", "equ8", "mhyprot",
        "aceantiego", "ace-helper", "tenprotect", "tp3helper", "cheat", "guard64", "guard32"
    };

    /// <summary>
    /// 游戏客户端的通用命名模式（v0.29.0）。
    ///
    /// 数据依据：`DeltaForceClient-Win64-Shipping` 的签名主体是腾讯，会被
    /// `PublisherRules` 的 "tencent" → GameLauncher 抢先命中，永远拿不到 Game 分类。
    /// 这些名字模式在 publisher 规则**之前**判定，专治这类"签名归属 ≠ 它是启动器"。
    ///
    /// `-Win64-Shipping` 是 UE4/UE5 打包产物的标准后缀，覆盖面很广。
    /// </summary>
    private static readonly string[] GameNamePatterns =
    {
        "-win64-shipping", "-win32-shipping", "-win64-test", "-win32-test",
        "deltaforce", "wegame", "rail.exe", "tcls", "df_helper",
        "shipping.exe", "ue4game", "ue5game", "unityplayer"
    };

    private static readonly HashSet<string> GameLauncherNames = new(StringComparer.OrdinalIgnoreCase)
    { "steam", "steamwebhelper", "steamservice", "epicgameslauncher", "battlenet", "battle.net", "agent", "agent.exe", "origin", "eadesktop", "ealauncher", "eabackgroundservice", "ubisoftconnect", "uplay", "goggalaxy", "riotclient", "riotclientservices", "wegame", "wegamelauncher", "xboxapp", "xblgamesave", "gdkservices", "launcher" };

    private static readonly string[] GamePathFragments = { "\\steamapps\\", "\\epic games\\", "\\riot games\\", "\\games\\", "\\battle.net\\", "\\world of warcraft\\", "\\tencent games\\", "\\游戏\\", "\\wegameapps\\" };

    private static readonly HashSet<string> DevToolNames = new(StringComparer.OrdinalIgnoreCase)
    { "devenv", "code", "code - insiders", "rider", "rider64", "idea", "idea64", "clion", "clion64", "pycharm", "pycharm64", "webstorm", "webstorm64", "goland", "goland64", "phpstorm", "phpstorm64", "rubymine", "datagrip", "vscode", "node", "deno", "bun", "dotnet", "java", "javaw", "python", "pythonw", "gcc", "clang", "clang-cl", "msbuild", "cmake", "ninja", "git", "ssh", "sshd", "bash", "wsl", "wslhost", "wslrelay", "postgres", "mysql", "mysqld", "mongod", "redis-server", "sqlservr", "ssms", "windbg", "x64dbg", "nodejs", "pnpm", "npm", "yarn" };

    private static readonly string[] DevPathFragments = { "\\visual studio", "\\jetbrains\\", "\\vagrant.d\\", "\\sdk\\" };

    // 容器/虚拟机安装路径：必须在 DevTool 之前判定（2026-10-31 实测 Docker 全家被 \docker\ 路径误标成开发工具）
    private static readonly string[] ContainerVmPathFragments = { "\\docker\\", "\\wsl\\", "\\windowsapps\\docker" };

    // v0.37.0：ffmpeg 从 AI 名单移除——它是通用转码工具，OBS 录制/格式转换都在用，
    // 按名字判成 AI 会污染 AI 会话与场景打分。真正的 AI 视频任务会由命令行/显存证据识别。
    private static readonly HashSet<string> AiToolNames = new(StringComparer.OrdinalIgnoreCase)
    { "comfyui", "invokeai", "ollama", "ollama app", "llama-server", "llama-server.exe", "lmstudio", "lm-studio", "jan", "jan.exe", "textgen", "koboldcpp", "fooocus", "vram", "sd-webui", "swarmui", "whisper" };

    private static readonly string[] AiPathFragments = { "\\stable-diffusion\\", "\\comfyui\\", "\\automatic1111\\", "\\invokeai\\", "\\comfy\\", "\\models\\stable" };

    // ---- v0.37.0：AI 身份识别（命令行 + 多信号）----
    //
    // 背景缺陷：python.exe 跑 ComfyUI 时进程名是 `python`、exe 路径是 Python 安装目录，
    // 于是 AiToolNames / AiPathFragments 都命中不了；而 python 又在 DevToolNames 里，
    // DevTool 判定先于 AI 判定 → 所有通过 python 启动的生成任务被标成"开发工具"。
    // 后果：场景打分拿不到 AI 信号、AI 会话日志只记 `python`、Trim 保护靠 Workload=Work
    // 意外兜底（不是 Ai）。SceneDetector 的注释曾明确承认这个妥协。
    //
    // 命令行证据已采集（ProcessService.CommandLine），这里把它接进判定。

    /// <summary>命令行里出现这些词＝明确的 AI 生成框架（强证据，直接判 AI）。</summary>
    private static readonly string[] AiCommandLineFragments =
    {
        "comfyui", "comfy", "stable-diffusion", "stable_diffusion", "sd-webui", "automatic1111",
        "invokeai", "fooocus", "koboldcpp", "llama-server", "llama_server",
        "text-generation-webui", "text_generation_webui", "swarmui", "vladmandic",
        "diffusers", "diffusion", "sdnext", "forge",
    };

    /// <summary>命令行/路径里出现这些＝模型目录特征（中等证据）。</summary>
    private static readonly string[] AiModelDirFragments =
    {
        "\\models\\checkpoints", "\\models\\loras", "\\models\\stable-diffusion", "\\checkpoints\\",
        "/models/checkpoints", "/models/loras", "\\controlnet\\", "\\embeddings\\",
    };

    /// <summary>通用解释器：不因名字直接判 AI，必须多信号加权。</summary>
    private static readonly HashSet<string> GenericInterpreterNames = new(StringComparer.OrdinalIgnoreCase)
    { "python", "pythonw", "python3", "node", "java", "javaw", "dotnet", "conda", "uv" };

    /// <summary>纯 Python 脚本常见入口——出现它们不等于 AI（避免把普通脚本判成生成任务）。</summary>
    private static readonly string[] NonAiScriptFragments =
    { "-m pip", "-m pytest", "manage.py", "setup.py", "pip.exe", "pytest", "conda", "jupyter", "flask", "django", "uvicorn" };

    /// <summary>AI 判定的加权阈值（复用 JunkEvidenceEngine 的多信号范式）。</summary>
    public const int AiWeightThreshold = 60;
    public const int AiWeightCommandLine = 40;
    public const int AiWeightModelDir = 30;
    public const int AiWeightHighVram = 30;
    public const int AiWeightBusy = 20;
    public const long AiHighVramBytes = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// 命令行里出现的框架名 → 展示用的身份名。
    ///
    /// 这些是**强证据**：命令行明说在跑 ComfyUI/SD WebUI/InvokeAI，不需要其它信号佐证。
    /// （最初按加权 40 分处理，结果单个命令行证据打不到 60 的阈值，ComfyUI 仍被判 DevTool——
    ///  这正是"加权阈值把强证据也摊平了"的典型错误。）
    /// </summary>
    private static readonly (string Fragment, string Identity)[] AiFrameworkIdentities =
    {
        ("comfyui", "ComfyUI"),
        ("comfy", "ComfyUI"),
        ("stable-diffusion", "Stable Diffusion"),
        ("stable_diffusion", "Stable Diffusion"),
        ("sd-webui", "SD WebUI"),
        ("automatic1111", "Automatic1111"),
        ("invokeai", "InvokeAI"),
        ("fooocus", "Fooocus"),
        ("sdnext", "SD.Next"),
        ("swarmui", "SwarmUI"),
        ("vladmandic", "SD.Next"),
        ("koboldcpp", "KoboldCpp"),
        ("llama-server", "llama.cpp"),
        ("llama_server", "llama.cpp"),
        ("text-generation-webui", "Text Generation WebUI"),
        ("text_generation_webui", "Text Generation WebUI"),
    };

    private static readonly HashSet<string> ContainerVmNames = new(StringComparer.OrdinalIgnoreCase)
    { "docker", "dockerd", "containerd", "docker-desktop", "docker desktop", "com.docker.service",
      "com.docker.backend", "com.docker.build", "com.docker.dev-envs", "com.docker.proxy", "docker-index", "cagent",
      "wslservice", "wslhost", "wslrelay", "vmmem", "vmmemwsl",
      "vmware-vmx", "vmware", "virtualbox", "vboxsvc", "vmcompute", "hcsdiag", "qemu-system-x86_64", "qemu", "parallels" };

    private static readonly HashSet<string> BrowserNames = new(StringComparer.OrdinalIgnoreCase)
    { "chrome", "msedge", "msedgewebview2", "firefox", "brave", "opera", "vivaldi", "browser_broker", "openconsole" };

    private static readonly (string keyword, ProcessCategory category)[] PublisherRules =
    {
        ("valve", ProcessCategory.GameLauncher),
        ("riot games", ProcessCategory.GameLauncher),
        ("blizzard entertainment", ProcessCategory.GameLauncher),
        ("epic games", ProcessCategory.GameLauncher),
        ("ubisoft", ProcessCategory.GameLauncher),
        ("tencent", ProcessCategory.GameLauncher),
        ("jetbrains", ProcessCategory.DevTool),
        ("unity technologies", ProcessCategory.DevTool),
        ("adobe", ProcessCategory.ThirdPartyApp),
        ("nvidia", ProcessCategory.ThirdPartyApp),
        ("advanced micro devices", ProcessCategory.ThirdPartyApp),
        ("amd", ProcessCategory.ThirdPartyApp),
        ("intel", ProcessCategory.SystemService),
        ("kingsoft office", ProcessCategory.Bloatware),
        ("vivo mobile", ProcessCategory.BackgroundService),
        ("asustek", ProcessCategory.BackgroundService),
        ("array networks", ProcessCategory.BackgroundService),
        ("openai", ProcessCategory.DevTool),
        ("docker", ProcessCategory.ContainerVm),
    };

    // 垃圾常驻：推广位/云助手/常驻更新器等无即时用户价值的后台进程。
    // 结束≠卸载：宿主程序下次启动会按需拉起，分类只影响"优先清理候选"的排序。
    private static readonly HashSet<string> JunkNames = new(StringComparer.OrdinalIgnoreCase)
    { "wpscenter", "wpscloudsvr", "wpscloudlaunch", "wpsupdate", "wpsnotify", "wpsdeskmatting", "promecefpluginhost",
      "alibabaprotect", "alipaladin", "alipaladin64", "wetype_update", "lghub_updater" };

    /// <summary>垃圾名规则清单（只读，供规则卫生审计 P3.4 使用）。</summary>
    public static IReadOnlyCollection<string> JunkRuleNames => JunkNames;

    private static readonly string[] JunkVendors = { "kingsoft office" };

    // 按需后台：OEM/厂商配套服务，用户偶发使用（vivo 办公套件、Armoury Crate 等）。
    // 归后台服务而非垃圾：清理只结束当前进程，宿主程序/服务重启即恢复，可用性不受损。
    private static readonly HashSet<string> OnDemandServiceNames = new(StringComparer.OrdinalIgnoreCase)
    { "vivoesservice_x64", "vivosyncservice", "asus_framework", "armourycrate.service", "armourycrate",
      "armourycrate.usersessionhelper", "armourysocketserver", "asusfancontrolservice", "asuscertservice",
      "rogliveservice", "acpowernotification", "atkexcomsvc" };

    private static readonly string[] OnDemandPathFragments = { "\\pcsuite\\", "\\armourydevice\\" };

    // 精确名覆盖：必须先于发布者规则，否则腾讯签名（tencent→游戏平台）会把
    // 微信输入法引擎、QQ、微信、WorkBuddy 等 Tencent 系非游戏应用全部误判成游戏启动器。
    private static readonly HashSet<string> ImeNames = new(StringComparer.OrdinalIgnoreCase)
    { "wetype_server", "wetype_renderer", "wetype_service" };

    private static readonly HashSet<string> TencentAppNames = new(StringComparer.OrdinalIgnoreCase)
    { "weixin", "wechat", "wechatappex", "qq", "qqlive", "qqliveservice", "qmbrowser" };

    private static readonly HashSet<string> KnownDevToolNames = new(StringComparer.OrdinalIgnoreCase)
    { "opencode", "opencode-cli", "token monitor", "tokscale", "open design", "codex-windows-sandbox-service", "everything", "vbcscompiler",
      "workbuddy", "promptoptimizer", "winmemorycleaner" };

    /// <summary>
    /// 把用户的保留/清理标记写进进程，但**不动** Category / IsProtected / IsSystemProcess。
    /// v0.10.0：硬安全判定命中后调用它——让"我标记过这个服务"仍然可见（反馈页能显示），
    /// 但标记本身不构成处置依据。这正是"安全不变式不可被覆盖"的落点。
    /// </summary>
    private void ApplyFeedbackLabels(ProcessInfo p)
    {
        var fb = _feedback.Find(p.Name, p.ExecutablePath, p.SignatureSubject);
        if (fb == null) return;
        p.IsWhitelisted = fb.MarkKeep;
        p.IsBlacklisted = fb.MarkCleanable;
        // 注意：MarkCleanable 只写 IsBlacklisted（供 UI 显示"用户标记过可清理"），
        // 但 Category 仍是 Driver/AntiCheat/SecuritySoftware...，且 IsProtected=true，
        // 所以 UnusedDetector / JunkSweeper / TrimSelection 都不会选中它。
    }

    /// <summary>
    /// 用户保护名单匹配（v0.30.0）。容忍三种常见写法：
    /// 1. 精确进程名（`deltaforceclient-win64-shipping`）
    /// 2. 带扩展名（`DeltaForceClient-Win64-Shipping.exe`）—— 去掉 `.exe` 再比
    /// 3. 路径片段（`\DeltaForce\`）—— 与可执行路径做包含匹配
    ///
    /// 为什么放宽：名单是给用户填的，用户不知道内部用的是无扩展名的 `ProcessName`。
    /// 严格匹配会让"我已经加保护了"变成虚假安全感——这正是 2026-11-30 事故的成因之一。
    /// </summary>
    private static bool IsUserProtected(string name, string path, HashSet<string> protectedNames)
    {
        if (protectedNames == null || protectedNames.Count == 0) return false;
        foreach (var raw in protectedNames)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var entry = raw.Trim();

            // ① 精确名 / ② 带 .exe 的写法
            var entryName = entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? entry[..^4]
                : entry;
            if (string.Equals(name, entryName, StringComparison.OrdinalIgnoreCase)) return true;

            // ③ 路径片段（含分隔符才当路径处理，避免把普通名字误当路径）
            if ((entry.Contains('\\') || entry.Contains('/'))
                && !string.IsNullOrEmpty(path)
                && path.Contains(entry, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// v0.37.0：用命令行/模型目录/显存/行为证据识别"通过通用解释器启动的 AI 任务"。
    ///
    /// 只对通用解释器（python/node/java/...）生效——别的进程走原有的名字/路径判定。
    /// 返回 true 表示已判定（调用方应 return）。
    ///
    /// 纪律（沿用 JunkEvidenceEngine 的多信号范式）：
    /// - **不因解释器名字直接判 AI**：python 跑普通脚本时必须仍是开发工具；
    /// - 强证据（命令行含 comfyui/webui/...）单独即可定案；
    /// - 弱证据必须加权到阈值，且至少有一条中/强证据；
    /// - 命中非 AI 脚本特征（pytest/pip/jupyter/...）直接放弃，避免误判。
    /// </summary>
    private bool TryClassifyInterpreterAsAi(ProcessInfo p, string name)
    {
        if (!GenericInterpreterNames.Contains(name)) return false;

        var cmd = p.CommandLine ?? "";
        var path = p.ExecutablePath ?? "";

        // 明确的非 AI 脚本：不参与 AI 判定（它们是最常见的 python 用法）
        foreach (var f in NonAiScriptFragments)
            if (cmd.Contains(f, StringComparison.OrdinalIgnoreCase)) return false;

        // ---- 强证据：命令行明说在跑哪个 AI 框架 → 直接定案 ----
        // （加权阈值不能把强证据摊平：python 的 ComfyUI 命令行只有这一条证据，
        //   若按 40 分算永远到不了 60，结果仍被判 DevTool。）
        foreach (var (fragment, identity) in AiFrameworkIdentities)
        {
            if (cmd.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                p.Category = ProcessCategory.AiImageVideo;
                p.CategoryReason = $"ai_interpreter[cmd:{fragment}]";
                p.AiIdentityName = identity;
                return true;
            }
        }

        int weight = 0;
        var reasons = new List<string>();

        // 中证据：模型目录特征（命令行或可执行文件路径）
        foreach (var f in AiModelDirFragments)
        {
            if (cmd.Contains(f, StringComparison.OrdinalIgnoreCase)
                || path.Contains(f, StringComparison.OrdinalIgnoreCase))
            {
                weight += AiWeightModelDir;
                reasons.Add("models");
                break;
            }
        }

        // 中证据：已占用大额专用显存（真正的生成任务才会有）
        if (p.GpuDedicatedMemoryBytes >= AiHighVramBytes)
        {
            weight += AiWeightHighVram;
            reasons.Add($"vram {p.GpuDedicatedMemoryBytes / 1048576}MB");
        }

        // 弱证据：确实在干活（避免把睡着的解释器误判）
        if (p.Memory.CpuPercent >= 1.0)
        {
            weight += AiWeightBusy;
            reasons.Add("busy");
        }

        if (weight < AiWeightThreshold) return false;

        // 至少要有"模型目录"或"大额显存"其中一条结构性证据——纯 busy 不能定案
        bool hasStructural = reasons.Any(r => r == "models" || r.StartsWith("vram", StringComparison.Ordinal));
        if (!hasStructural) return false;

        p.Category = ProcessCategory.AiImageVideo;
        p.CategoryReason = $"ai_interpreter[{string.Join(",", reasons)}]";
        p.AiIdentityName = name;   // 没认出具体框架，退化为进程名
        return true;
    }

    public void Classify(ProcessInfo p, Dictionary<int, List<ServiceInfo>> servicesByPid, HashSet<string> protectedNames)
    {
        if (p.AccessDenied && string.IsNullOrEmpty(p.ExecutablePath))
        {
            p.Category = ProcessCategory.Unknown;
            p.CategoryReason = "access_denied_no_path";
            p.OnlineLookupStatus = "not_queried";
            return;
        }

        // ---- 硬安全判定（v0.10.0：**提到用户反馈之前**）----
        // 旧顺序是先查反馈、命中就 return，于是"把某个 Windows 服务标记为可清理"会跳过下面的
        // 服务/驱动检测 → IsService=false → UnusedDetector/JunkSweeper 的 IsService 排除失效。
        // 安全不变式（服务/驱动/反作弊/系统关键/安全软件）**不允许被用户标记覆盖**，
        // 反馈只能覆盖"分类"这一层，不能覆盖"能不能被处置"。
        string name0 = p.Name;
        string path0 = p.ExecutablePath.ToLowerInvariant();
        bool isSystemPath = path0.StartsWith(@"c:\windows\system32")
                            || path0.StartsWith(@"c:\windows\syswow64")
                            || path0.StartsWith(@"c:\windows");
        bool isMsSigned = p.SignatureVerified &&
            (p.SignatureSubject.Contains("Microsoft", StringComparison.OrdinalIgnoreCase));

        // ---- v0.29.0（P0 修复）：用户保护名单是**全局硬保护**，不再受分类分支限制 ----
        //
        // 旧实现只在 `if (SystemShellNames.Contains(name))` 分支里检查 protectedNames，
        // 也就是只有 explorer/conhost 那 23 个系统外壳进程能受益。用户把
        // `deltaforceclient-win64-shipping`、`wegame` 加进名单**完全无效**——
        // 2026-11-30 的游戏断网事故里，这条失效让"我已经加保护了"变成了虚假安全感。
        //
        // 现在放在所有分类之前：名单命中的进程一律 IsProtected=true，
        // 无论它后面会被归成 ThirdPartyApp 还是 Unknown。TrimSelection 的第一条
        // 排除规则就是 IsProtected，所以这一条能真正阻断压缩。
        //
        // 注意：不 return、也不写 CategoryReason——后续分类仍要跑（UI 需要显示它是什么），
        // 而 CategoryReason 会被后面覆盖。用一个独立标记表达"这是用户保护的"，
        // 分类依据保持"它实际是什么"，两者不互相污染。
        //
        // v0.30.0（P1 修复）：匹配语义放宽。旧实现只做 `protectedNames.Contains(name0)`
        // 精确匹配，而 name0 是**无扩展名**的进程名——用户在设置页写
        // `DeltaForceClient-Win64-Shipping.exe` 或写完整路径都匹配不上，
        // 与 2026-11-30 事故的"以为加了保护其实没加"是同一类预期落差。
        bool userProtected = IsUserProtected(name0, p.ExecutablePath, protectedNames);
        if (userProtected)
        {
            p.IsProtected = true;
            p.UserProtected = true;
        }

        string? serviceName = null;
        if (servicesByPid.TryGetValue(p.Pid, out var svcs) && svcs.Count > 0)
        {
            if (svcs.Any(s => s.IsDriver))
            {
                p.Category = ProcessCategory.Driver; p.IsProtected = true; p.CategoryReason = "service_driver";
                ApplyFeedbackLabels(p); // 仍记录用户的笨标记，但不改 Category/IsProtected
                return;
            }
            p.IsService = true;
            p.ServiceName = svcs.First().Name;
            serviceName = p.ServiceName;
            _ = serviceName; // 供调试时观察；分类本身不需要这个值
        }

        if (SystemCriticalNames.Contains(name0))
        {
            p.Category = ProcessCategory.SystemCritical; p.IsSystemProcess = true; p.IsProtected = true; p.CategoryReason = "system_critical_name";
            ApplyFeedbackLabels(p);
            return;
        }

        if (SecurityNames.Contains(name0) || SecurityVendors.Any(v => p.SignatureSubject.Contains(v, StringComparison.OrdinalIgnoreCase)))
        {
            p.Category = ProcessCategory.SecuritySoftware; p.IsProtected = true; p.CategoryReason = "security_software";
            ApplyFeedbackLabels(p);
            return;
        }

        if (AntiCheatNames.Contains(name0) || AntiCheatPathFragments.Any(f => path0.Contains(f))
            // v0.29.0：通用命名模式兜底——名单永远追不上新反作弊，模式匹配只用于保护侧。
            // 注意用 name0.ToLowerInvariant()：name0 保留原始大小写（UI 显示用），
            // 模式数组是小写，不转就会漏掉 `SGuard64` 这类首字母大写的进程。
            || AntiCheatNamePatterns.Any(f => name0.Contains(f, StringComparison.OrdinalIgnoreCase)))
        {
            p.Category = ProcessCategory.AntiCheat; p.IsProtected = true; p.CategoryReason = "anticheat";
            ApplyFeedbackLabels(p);
            return;
        }

        if (path0.Contains("\\drivers\\") || path0.EndsWith(".sys"))
        {
            p.Category = ProcessCategory.Driver; p.IsProtected = true; p.CategoryReason = "driver_path";
            ApplyFeedbackLabels(p);
            return;
        }

        // ---- 用户反馈/程序清单 ----
        var fb = _feedback.Find(p.Name, p.ExecutablePath, p.SignatureSubject);
        if (fb != null)
        {
            p.Category = fb.ReportedCategory;
            p.CategoryReason = "user_feedback";
            p.IsWhitelisted = fb.MarkKeep;
            p.IsBlacklisted = fb.MarkCleanable;
            if (fb.MarkSystem) { p.IsSystemProcess = true; p.IsProtected = true; }
            return;
        }

        var catalogHit = Catalog?.FindByPath(p.ExecutablePath);
        if (catalogHit != null)
        {
            p.ProgramDisplayName = catalogHit.DisplayName;
            p.ProgramPublisher = catalogHit.Publisher;
        }

        string name = name0;
        string path = path0;

        if (SystemShellNames.Contains(name))
        {
            if (isSystemPath && isMsSigned)
            {
                p.Category = ProcessCategory.SystemService; p.IsSystemProcess = true; p.CategoryReason = "system_shell_signed";
                if (protectedNames.Contains(p.Name)) p.IsProtected = true;
                return;
            }
        }

        if (isSystemPath && isMsSigned)
        {
            p.Category = ProcessCategory.SystemService; p.IsSystemProcess = true; p.CategoryReason = "system_path_signed"; return;
        }

        // exact-name / path overrides that must beat broad publisher rules (see set comments above)
        if (ImeNames.Contains(name))
        { p.Category = ProcessCategory.ThirdPartyApp; p.CategoryReason = "ime_name"; return; }
        if (TencentAppNames.Contains(name))
        { p.Category = ProcessCategory.ThirdPartyApp; p.CategoryReason = "tencent_app_name"; return; }
        if (KnownDevToolNames.Contains(name))
        { p.Category = ProcessCategory.DevTool; p.CategoryReason = "known_dev_name"; return; }
        if (OnDemandServiceNames.Contains(name) || OnDemandPathFragments.Any(f => path.Contains(f)))
        { p.Category = ProcessCategory.BackgroundService; p.CategoryReason = "on_demand_service"; return; }
        if (JunkNames.Contains(name))
        { p.Category = ProcessCategory.Bloatware; p.CategoryReason = "junk_name"; return; }
        if (p.SignatureVerified && JunkVendors.Any(v => p.SignatureSubject.Contains(v, StringComparison.OrdinalIgnoreCase)))
        { p.Category = ProcessCategory.Bloatware; p.CategoryReason = "junk_vendor"; return; }

        // v0.29.0（P0 修复）：**只把「名字模式」提前**到 publisher 规则之前。
        //
        // 事故依据：`DeltaForceClient-Win64-Shipping` 的签名主体是腾讯，
        // `PublisherRules` 里 "tencent" → GameLauncher 会先命中，游戏本体永远
        // 拿不到 Game 分类，后续基于 Category==Game 的游戏态检测全部失准。
        //
        // 为什么不把路径判定一起提前：`C:\Games\Foo\foo.exe` 这类路径
        // 在原有语义里由 publisher 规则优先（Valve 签名的启动器仍应归 GameLauncher），
        // 以及中文目录 `F:\游戏\...` 依赖后面的 GamePathFragments。
        // 提前路径判定会改变这两条既有行为（已被测试钉住）。
        // 名字证据（UE 打包后缀 -Win64-Shipping 等）是新增的最强信号，只加它。
        if (GameNamePatterns.Any(f => name.Contains(f, StringComparison.OrdinalIgnoreCase)))
        {
            p.Category = ProcessCategory.Game;
            p.CategoryReason = "game_name_pattern";
            return;
        }

        if (p.SignatureVerified)
        {
            foreach (var (keyword, category) in PublisherRules)
            {
                if (p.SignatureSubject.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    p.Category = category; p.CategoryReason = $"publisher:{keyword}"; return;
                }
            }
        }

        // 程序清单的发布者证据：签名不可用/未验证时的补充（如 Docker Inc 的未签名辅助组件）
        if (catalogHit != null && !string.IsNullOrWhiteSpace(catalogHit.Publisher))
        {
            foreach (var (keyword, category) in PublisherRules)
            {
                if (catalogHit.Publisher.Contains(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    p.Category = category; p.CategoryReason = $"program_catalog:{keyword}"; return;
                }
            }
        }

        if (GameLauncherNames.Contains(name))
        {
            p.Category = ProcessCategory.GameLauncher; p.CategoryReason = "launcher_name"; return;
        }

        // v0.29.0：名字模式（-Win64-Shipping 等）已提前到 publisher 之前判定；
        // 路径判定仍留在这里——它必须晚于 publisher 规则（Valve 签名的启动器
        // 应归 GameLauncher，而不是按 `\games\` 路径判成 Game）。
        if (GamePathFragments.Any(f => path.Contains(f))
            || GameLibraryService.IsUnderGameLibrary(p.ExecutablePath))
        {
            p.Category = ProcessCategory.Game; p.CategoryReason = "game_path"; return;
        }

        // 容器/虚拟机先于开发工具：Docker/WSL 安装路径含 \docker\、\wsl\，
        // 若 DevTool 先判，整族会被误标"开发工具"且 ContainerVm 分支永远不可达（2026-10-31 实测）
        if (ContainerVmNames.Contains(name) || name.StartsWith("vmmem", StringComparison.OrdinalIgnoreCase) ||
            ContainerVmPathFragments.Any(f => path.Contains(f)) || path.Contains("\\vmware\\"))
        {
            p.Category = ProcessCategory.ContainerVm; p.CategoryReason = "container_vm"; return;
        }

        // v0.37.0：**AI 判定必须在 DevTool 之前**。
        //
        // 缺陷现场：python 同时在 DevToolNames 与（本应命中的）AI 名单里，而 DevTool 分支
        // 在前，于是所有通过 python 启动的 ComfyUI / SD WebUI 都被标成"开发工具"。
        // 现在先用命令行+多信号识别真正的生成任务；识别不出来的 python 才落到 DevTool。
        if (TryClassifyInterpreterAsAi(p, name)) return;

        if (DevToolNames.Contains(name) || DevPathFragments.Any(f => path.Contains(f)))
        {
            p.Category = ProcessCategory.DevTool; p.CategoryReason = "dev_tool"; return;
        }

        if (AiToolNames.Contains(name) || AiPathFragments.Any(f => path.Contains(f)))
        {
            p.Category = ProcessCategory.AiImageVideo; p.CategoryReason = "ai_tool"; return;
        }

        if (BrowserNames.Contains(name))
        {
            p.Category = ProcessCategory.ThirdPartyApp; p.CategoryReason = "browser"; return;
        }

        if (path.Contains("\\program files\\") || path.Contains("\\program files (x86)\\") || path.Contains("\\users\\"))
        {
            p.Category = ProcessCategory.ThirdPartyApp; p.CategoryReason = "third_party_path"; return;
        }

        if (isSystemPath)
        {
            p.Category = ProcessCategory.SystemService; p.IsSystemProcess = true; p.CategoryReason = "system_path"; return;
        }

        if (catalogHit != null)
        {
            // 属于某个已安装程序但规则未覆盖：至少不再标"未识别"（证据仅说明"它是个装过的程序"）
            p.Category = ProcessCategory.ThirdPartyApp;
            p.CategoryReason = "program_catalog:" + catalogHit.DisplayName;
            return;
        }

        p.Category = ProcessCategory.Unknown;
        p.CategoryReason = "unclassified";
    }

    public void ApplyOnlineResult(ProcessInfo p, OnlineLookupResult r)
    {
        p.OnlineLookupStatus = r.Status;
        p.OnlineLookupSummary = r.Summary;
        if (r.SuggestedCategory.HasValue && p.Category == ProcessCategory.Unknown)
        {
            p.Category = r.SuggestedCategory.Value;
            p.CategoryReason = "online_lookup";
        }
    }
}
