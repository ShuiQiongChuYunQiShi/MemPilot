using System.Globalization;

namespace MemPilot.Helpers;

/// <summary>
/// 版本比较与 SHA256SUMS 解析——自动更新的两条安全边界，均为纯函数。
///
/// 为什么单独抽出来（v0.33.0）：更新器最危险的两件事是"把旧版当新版装下去"
/// 和"装了一个校验不过的包"。它们都是可以离线穷举的逻辑，不该埋在 HTTP 代码里
/// 只靠手测。<see cref="UpdateLogicTests"/> 直接覆盖边界，不碰网络。
///
/// 版本形态约定：<c>0.33.0</c> / <c>v0.33.0</c> / <c>1.2.3.4</c>。
/// 非数字段一律比较失败（返回 null），**默认拒绝**——宁可漏一次更新，
/// 也不能把 "nightly-20261204" 判成比 "0.33.0" 新。
/// </summary>
public static class VersionCompare
{
    /// <summary>
    /// 解析成可比较的整数数组。失败返回 null（调用方必须按"不可比较"处理，不得猜测）。
    /// 允许 2–4 段；前导 'v'/'V' 忽略。
    /// </summary>
    public static int[]? TryParse(string? version)
    {
        if (string.IsNullOrWhiteSpace(version)) return null;
        var s = version.Trim();
        if (s.Length > 0 && (s[0] == 'v' || s[0] == 'V')) s = s[1..];
        if (s.Length == 0) return null;

        var parts = s.Split('.');
        if (parts.Length < 2 || parts.Length > 4) return null;

        var nums = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            // 只接受纯十进制数字段；"0-beta"、"12a" 一律拒绝
            if (parts[i].Length == 0) return null;
            if (!int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out nums[i]))
                return null;
            if (nums[i] < 0) return null;
        }
        return nums;
    }

    /// <summary>
    /// 比较两个版本。返回 &lt;0 表示 a 更旧，0 表示相等，&gt;0 表示 a 更新。
    /// 任一版本不可解析时返回 null —— 调用方**不得**把它当成 0 或当成"有更新"。
    /// 段数不同按缺位补 0（0.33 == 0.33.0）。
    /// </summary>
    public static int? Compare(string? a, string? b)
    {
        var pa = TryParse(a);
        var pb = TryParse(b);
        if (pa == null || pb == null) return null;

        int len = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < len; i++)
        {
            int va = i < pa.Length ? pa[i] : 0;
            int vb = i < pb.Length ? pb[i] : 0;
            if (va != vb) return va < vb ? -1 : 1;
        }
        return 0;
    }

    /// <summary>
    /// 是否应该升级到 <paramref name="candidate"/>。
    /// 只有「严格更新」才算——相同版本重复安装没有意义，更旧的版本是降级攻击面，两者都返回 false。
    /// 不可解析时返回 false（默认拒绝）。
    /// </summary>
    public static bool ShouldUpgrade(string? current, string? candidate)
        => Compare(current, candidate) is int c && c < 0;
}

/// <summary>
/// SHA256SUMS 的解析与查找（格式：<c>&lt;hex&gt;␠␠&lt;filename&gt;</c>，即 sha256sum 的输出）。
///
/// 校验是自动更新的最后一道闸：manifest 可以被改，资产可以被替换，但只要 SHA256
/// 对不上就绝不替换正在运行的 exe。
/// </summary>
public static class ChecksumFile
{
    /// <summary>
    /// 解析成 文件名 → 小写 hex 的字典。无法解析的行忽略（不抛）。
    /// 兼容 BSD 风格前缀 '*'（<c>hex *file</c>）与单个/多个空格分隔。
    /// </summary>
    public static Dictionary<string, string> Parse(string? content)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(content)) return map;

        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Trim('\r', ' ', '\t');
            if (line.Length == 0) continue;

            // 第一种分隔符是空白；文件名里允许有空格，所以只切第一段
            int sep = line.IndexOfAny(new[] { ' ', '\t' });
            if (sep <= 0) continue;

            var hex = line[..sep].Trim();
            var name = line[(sep + 1)..].Trim();
            if (name.StartsWith("*")) name = name[1..];   // BSD 风格二进制标记
            if (name.Length == 0) continue;

            // SHA256 = 64 个 hex 字符；短了或含非 hex 说明这行不是校验和
            if (hex.Length != 64) continue;
            if (!IsHex(hex)) continue;

            map[name] = hex.ToLowerInvariant();
        }
        return map;
    }

    /// <summary>在已解析的清单里按文件名（忽略目录）取期望的 hex；找不到返回 null。</summary>
    public static string? FindFor(Dictionary<string, string> sums, string fileName)
    {
        var leaf = Path.GetFileName(fileName);
        return sums.TryGetValue(leaf, out var hex) ? hex : null;
    }

    /// <summary>比较实测 hex 与期望 hex（大小写不敏感，双方都去空白）。</summary>
    public static bool Matches(string? actualHex, string? expectedHex)
    {
        if (string.IsNullOrWhiteSpace(actualHex) || string.IsNullOrWhiteSpace(expectedHex)) return false;
        return string.Equals(actualHex.Trim(), expectedHex.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHex(string s)
    {
        foreach (var ch in s)
        {
            bool ok = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
            if (!ok) return false;
        }
        return true;
    }
}
