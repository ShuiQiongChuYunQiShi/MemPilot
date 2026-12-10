namespace MemPilot.Helpers;

/// <summary>
/// 当前进程是否以管理员身份运行（v0.54.0：唯一实现）。
///
/// 此前 App 的 <c>Elevation.IsAdmin</c> 与 Core 的 <c>NativeMemoryCleanerService.IsAdmin</c>
/// 各写一份相同的 WindowsPrincipal 判断。收敛到 Core 一份，App 侧委托。
/// </summary>
public static class ElevationInfo
{
    public static bool IsAdmin()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }
}
