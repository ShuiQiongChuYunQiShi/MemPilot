using System.Security.Cryptography;
using System.Text;

namespace MemPilot.Contracts;

/// <summary>
/// 共享 Bearer 鉴权原语（v0.106.0）：Node Web 与 Core Lease API 共用同一份常量时间比较实现，
/// 避免两边各自维护后出现时序侧信道或校验口径漂移。
/// </summary>
public static class BearerAuth
{
    /// <summary>
    /// 校验 <c>Authorization: Bearer &lt;token&gt;</c>（常量时间比较）。
    /// <paramref name="expectedToken"/> 为空时按 <paramref name="requireToken"/> 决定：
    /// 回环默认不鉴权（requireToken=false → 放行），强制鉴权时拒绝。
    /// </summary>
    public static bool IsAuthorized(string? expectedToken, string? authorization, bool requireToken = false)
    {
        if (string.IsNullOrEmpty(expectedToken)) return !requireToken;
        var expected = Encoding.UTF8.GetBytes("Bearer " + expectedToken);
        var actual = Encoding.UTF8.GetBytes(authorization ?? "");
        return actual.Length == expected.Length
            && CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
