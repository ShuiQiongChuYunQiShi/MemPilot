using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using MemPilot.Helpers;
using MemPilot.Models;

namespace MemPilot.Services;

/// <summary>一次更新检查的结果。不可用的字段一律为 null，绝不用 0/空串冒充"已检查"。</summary>
public sealed class UpdateCheckResult
{
    public bool Checked { get; init; }
    public string? Error { get; init; }
    public string? LatestVersion { get; init; }
    public string? CurrentVersion { get; init; }
    public bool UpdateAvailable { get; init; }
    public string? ReleaseNotes { get; init; }
    public string? ReleaseUrl { get; init; }
    /// <summary>单文件 exe 资产的下载地址（framework-dependent 与 self-contained 取名不同）。</summary>
    public string? AssetUrl { get; init; }
    public string? AssetName { get; init; }
    public long AssetSizeBytes { get; init; }
    /// <summary>SHA256SUMS.txt 的下载地址。</summary>
    public string? ChecksumsUrl { get; init; }
}

/// <summary>下载/校验失败的原因（v0.55.0）。UI 据此给不同提示，而不是一句话概括全部。</summary>
public enum UpdateDownloadError
{
    None = 0,
    NotAvailable,
    NoChecksumList,
    ChecksumListFetchFailed,
    AssetMissingFromList,
    AssetFetchFailed,
    HashMismatch,
    Cancelled,
    IoError,
}

/// <summary>下载结果（v0.55.0）：成功给路径，失败给原因与可读说明。</summary>
public sealed record UpdateDownloadResult(string? Path, UpdateDownloadError Error, string? Detail)
{
    public bool Success => Path != null && Error == UpdateDownloadError.None;
    public static UpdateDownloadResult Fail(UpdateDownloadError error, string detail)
        => new(null, error, detail);
}

/// <summary>
/// 自动更新的检查与下载（v0.33.0）。
///
/// 安全边界（每一条都有对应测试或显式拒绝）：
/// 1. **只读**——检查只发一个 GET 到 api.github.com，不带任何本机标识、不带 token。
/// 2. **用户可关**——<see cref="AppConfig.UpdateCheckEnabled"/> 为 false 时直接返回未检查
///    （v0.55.0 起默认开启；这是唯一的常驻出站请求，且不带任何本机标识）。
/// 3. **24h 节流**——避免用户每次启动都被请求一次。
/// 4. **不自动安装**——本类只负责"发现 + 下载 + 校验"，替换由
///    <see cref="UpdateInstaller"/> 在用户显式确认后执行。
/// 5. **校验不过就不落地**——<see cref="ChecksumFile"/> 对不上时删除文件并返回错误。
/// 6. **降级防护**——候选版本必须严格新于当前版本（<see cref="VersionCompare.ShouldUpgrade"/>）。
///
/// 本类**不**知道 exe 在哪、也**不**替换任何文件，因此可以完整地离线测试。
/// </summary>
public sealed class UpdateService
{
    /// <summary>唯一出站目标。写成常量是为了让"会不会连别的域名"这个问题一眼可答。</summary>
    public const string LatestReleaseApi =
        "https://api.github.com/repos/ShuiQiongChuYunQiShi/MemPilot/releases/latest";

    private const string Owner = "ShuiQiongChuYunQiShi";
    private const string Repo = "MemPilot";

    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private readonly HttpClient _http;
    private readonly Func<DateTime> _utcNow;

    /// <summary>
    /// <paramref name="http"/> 可注入（测试用假 handler）；<paramref name="utcNow"/> 可注入，
    /// 否则 24h 节流的测试就得真的等一天。
    /// </summary>
    public UpdateService(HttpClient? http = null, Func<DateTime>? utcNow = null)
    {
        _http = http ?? new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    /// <summary>
    /// 当前运行版本。
    ///
    /// ## v0.42.0（P0 修复）：必须读**产品程序集**，不是本程序集
    ///
    /// 缺陷现场：旧实现用 <c>Assembly.GetExecutingAssembly()</c>，而本类编译在
    /// <c>MemPilot.Core.dll</c> 里——那个项目没有声明 <c>&lt;Version&gt;</c>，
    /// 生成的 AssemblyInformationalVersion 是恒定的 <c>1.0.0</c>。
    ///
    /// 后果是**静默失效**：`Compare("1.0.0", "0.42.0")` 判定 1.0.0 更新，
    /// <c>ShouldUpgrade</c> 永远返回 false → 自动更新永远发现不了新版本。
    /// 而它不报错、不崩溃，只是"总是说已是最新"。
    ///
    /// 同一个仓库里 <c>Cli/Metrics.cs</c> 当时用的是 <c>GetEntryAssembly()</c>，
    /// 所以 <c>--metrics</c> 报 0.41.0 而更新器认为自己是 1.0.0——
    /// 两个接口对同一个进程给出两个版本号，这个矛盾本身就该被查出来。
    /// v0.54.0：Metrics / McpServer / MainViewModel / LeaseApiService 已全部委托到这里。
    ///
    /// ## 为什么最终选「按程序集名找产品程序集」而不是 GetEntryAssembly
    ///
    /// 我先改成 `GetEntryAssembly()`，结果测试立刻抓到它读到 **17.8.0**
    /// （xunit testhost 的版本）——在测试/第三方宿主里 EntryAssembly 根本不是产品。
    /// 生产环境碰巧对，但那是巧合，不是保证。
    ///
    /// 现在的判据是"**哪个程序集叫 MemPilot**"：先查已加载程序集里名称为
    /// MemPilot 的那个（即 App），它的 csproj 有正确的 &lt;Version&gt;。
    /// 找不到时按 GetEntryAssembly → GetExecutingAssembly 依次兜底，
    /// 保证任何宿主下都有一个确定的值。
    /// </summary>
    public static string CurrentVersion
    {
        get
        {
            var asm = ResolveProductAssembly();
            return asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                       ?.Split('+')[0]              // 去掉 source-revision 后缀
                   ?? asm.GetName().Version?.ToString(3)
                   ?? "0.0.0";
        }
    }

    /// <summary>产品程序集名（App 项目的 AssemblyName）。</summary>
    private const string ProductAssemblyName = "MemPilot";

    private static Assembly ResolveProductAssembly()
    {
        // ① 已加载程序集里按名字找产品程序集 —— 唯一不依赖"当前是谁在跑"的判据。
        //
        //    单文件发布（PublishSingleFile）下所有程序集都从 bundle 里加载，
        //    它们**一定**会出现在 GetAssemblies() 里（宿主启动时已加载），
        //    所以这一条在单文件和普通发布下都成立。
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (string.Equals(a.GetName().Name, ProductAssemblyName, StringComparison.OrdinalIgnoreCase))
                return a;
        }

        // ② 按名字从**应用目录**加载（测试/插件宿主里程序集是惰性的，
        //    引用存在但从未被触碰就不会出现在 GetAssemblies() 里）。
        //
        //    必须用 AppContext.BaseDirectory 而不是 Assembly.Location：
        //    后者在单文件应用里**永远返回空串**（编译器警告 IL3000），
        //    用它拼路径在发布形态下必然失败。
        try
        {
            var dir = AppContext.BaseDirectory;
            if (!string.IsNullOrEmpty(dir))
            {
                var candidate = Path.Combine(dir, ProductAssemblyName + ".dll");
                if (File.Exists(candidate))
                    return Assembly.LoadFrom(candidate);
            }
        }
        catch { /* 加载失败走兜底 */ }

        // ③ 兜底：入口程序集 → 本程序集（至少能给出一个值，不会抛）
        return Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
    }

    /// <summary>是否到了该检查的时间（默认 24h）。纯函数，便于测试。</summary>
    public static bool IsDue(DateTime lastCheckUtc, DateTime nowUtc)
        => lastCheckUtc == default || nowUtc - lastCheckUtc >= CheckInterval;

    /// <summary>
    /// 检查是否有新版本。任何失败都返回 <c>Checked=false</c> + Error，由调用方静默处理——
    /// 更新检查失败绝不能打断用户正在做的事。
    /// </summary>
    public async Task<UpdateCheckResult> CheckAsync(string currentVersion, CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, LatestReleaseApi);
            // GitHub API 要求 UA；只放产品名与版本，不放机器/用户名
            req.Headers.TryAddWithoutValidation("User-Agent", $"MemPilot/{currentVersion}");
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");

            using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
                return new UpdateCheckResult
                {
                    Checked = false, CurrentVersion = currentVersion,
                    Error = $"GitHub API 返回 HTTP {(int)resp.StatusCode}",
                };

            var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var t) ? t.GetString() : null;
            var latest = tag?.TrimStart('v', 'V');

            var notes = root.TryGetProperty("body", out var b) ? b.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var h) ? h.GetString() : null;

            // 资产：单文件 exe + SHA256SUMS.txt
            string? assetUrl = null, assetName = null, sumsUrl = null;
            long assetSize = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var url = a.TryGetProperty("browser_download_url", out var d) ? d.GetString() : null;
                    if (name == null || url == null) continue;

                    if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        sumsUrl = url;
                    }
                    else if (name.EndsWith("-win-x64.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        assetUrl = url;
                        assetName = name;
                        if (a.TryGetProperty("size", out var s) && s.TryGetInt64(out var size)) assetSize = size;
                    }
                }
            }

            // 严格新于当前版本才算更新；不可解析一律不算（默认拒绝）
            bool available = VersionCompare.ShouldUpgrade(currentVersion, latest);

            // 有更新但缺资产/缺清单 = 无法安全安装。算"检查成功但不可更新"，并说明原因。
            string? blocked = null;
            if (available && assetUrl == null) blocked = "该 release 没有 -win-x64.exe 资产";
            else if (available && sumsUrl == null) blocked = "该 release 没有 SHA256SUMS.txt，拒绝安装";

            return new UpdateCheckResult
            {
                Checked = true,
                CurrentVersion = currentVersion,
                LatestVersion = latest,
                UpdateAvailable = available && blocked == null,
                ReleaseNotes = notes,
                ReleaseUrl = htmlUrl,
                AssetUrl = assetUrl,
                AssetName = assetName,
                AssetSizeBytes = assetSize,
                ChecksumsUrl = sumsUrl,
                Error = blocked,
            };
        }
        catch (Exception ex)
        {
            // 离线/超时/DNS 失败都在这里——静默失败是设计，不是疏漏
            return new UpdateCheckResult
            {
                Checked = false, CurrentVersion = currentVersion, Error = ex.Message,
            };
        }
    }

    /// <summary>
    /// 下载资产到 <paramref name="destDir"/>，用 release 附带的 SHA256SUMS.txt 校验。
    ///
    /// v0.55.0：返回结构化结果并支持进度/取消。旧实现把所有失败折叠成 null、
    /// catch 吞掉异常、且异常时**不删半成品**（注释却声称会删）。
    /// 任何失败路径都不留下半成品。
    /// </summary>
    /// <param name="progress">已接收字节与总字节（总字节未知时为 null）。</param>
    public async Task<UpdateDownloadResult> DownloadVerifiedAsync(
        UpdateCheckResult check, string destDir,
        IProgress<(long Received, long? Total)>? progress = null,
        CancellationToken ct = default)
    {
        if (!check.UpdateAvailable || check.AssetUrl == null || check.AssetName == null)
            return UpdateDownloadResult.Fail(UpdateDownloadError.NotAvailable, "没有可下载的更新");
        if (check.ChecksumsUrl == null)
            return UpdateDownloadResult.Fail(UpdateDownloadError.NoChecksumList, "release 没有 SHA256SUMS.txt");

        var dest = "";
        try
        {
            Directory.CreateDirectory(destDir);

            using var sumsReq = new HttpRequestMessage(HttpMethod.Get, check.ChecksumsUrl);
            sumsReq.Headers.TryAddWithoutValidation("User-Agent", $"MemPilot/{check.CurrentVersion}");
            using var sumsResp = await _http.SendAsync(sumsReq, ct).ConfigureAwait(false);
            if (!sumsResp.IsSuccessStatusCode)
                return UpdateDownloadResult.Fail(UpdateDownloadError.ChecksumListFetchFailed,
                    $"SHA256SUMS 下载失败：HTTP {(int)sumsResp.StatusCode}");
            var sumsText = await sumsResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            var sums = ChecksumFile.Parse(sumsText);
            var expected = ChecksumFile.FindFor(sums, check.AssetName);
            if (expected == null)
                return UpdateDownloadResult.Fail(UpdateDownloadError.AssetMissingFromList,
                    $"SHA256SUMS 里没有 {check.AssetName}");

            dest = Path.Combine(destDir, Path.GetFileName(check.AssetName));

            using var exeReq = new HttpRequestMessage(HttpMethod.Get, check.AssetUrl);
            exeReq.Headers.TryAddWithoutValidation("User-Agent", $"MemPilot/{check.CurrentVersion}");
            using var exeResp = await _http.SendAsync(exeReq, HttpCompletionOption.ResponseHeadersRead, ct)
                                             .ConfigureAwait(false);
            if (!exeResp.IsSuccessStatusCode)
                return UpdateDownloadResult.Fail(UpdateDownloadError.AssetFetchFailed,
                    $"下载失败：HTTP {(int)exeResp.StatusCode}");

            long? total = exeResp.Content.Headers.ContentLength
                          ?? (check.AssetSizeBytes > 0 ? check.AssetSizeBytes : null);
            long received = 0;

            await using (var fs = new FileStream(dest, FileMode.Create, FileAccess.Write, FileShare.None))
            await using (var src = await exeResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            {
                var buf = new byte[81920];
                int n;
                while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                    received += n;
                    progress?.Report((received, total));
                }
            }

            var actual = ComputeSha256(dest);
            if (!ChecksumFile.Matches(actual, expected))
            {
                TryDelete(dest);
                return UpdateDownloadResult.Fail(UpdateDownloadError.HashMismatch,
                    "SHA256 校验不匹配（文件已删除）");
            }
            return new UpdateDownloadResult(dest, UpdateDownloadError.None, null);
        }
        catch (OperationCanceledException)
        {
            if (dest.Length > 0) TryDelete(dest);
            return UpdateDownloadResult.Fail(UpdateDownloadError.Cancelled, "已取消");
        }
        catch (Exception ex)
        {
            if (dest.Length > 0) TryDelete(dest);
            Diag.Record("update:download", ex);
            return UpdateDownloadResult.Fail(UpdateDownloadError.IoError, ex.Message);
        }
    }

    public static string ComputeSha256(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    /// <summary>对字符串内容算 SHA256（小写 hex）。测试用它构造"正确的清单"。</summary>
    public static string ComputeSha256OfText(string content)
        => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)))
                  .ToLowerInvariant();

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    /// <summary>记录检查时间，供 24h 节流使用。</summary>
    public void MarkChecked(AppConfig config) => config.UpdateLastCheckUtc = _utcNow();

    /// <summary>是否该为这份配置执行检查（开关 + 节流）。</summary>
    public bool ShouldCheckNow(AppConfig config)
        => config.UpdateCheckEnabled && IsDue(config.UpdateLastCheckUtc, _utcNow());
}
