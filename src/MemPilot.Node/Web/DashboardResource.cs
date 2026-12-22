using System.Reflection;

namespace MemPilot.Node.Web;

/// <summary>内嵌的单文件看板（Web/Dashboard.html，LogicalName 固定）。</summary>
internal static class DashboardResource
{
    public const string ResourceName = "MemPilot.Node.Web.Dashboard.html";

    private const string Fallback =
        "<!doctype html><meta charset=\"utf-8\"><title>MemPilot node</title><p>dashboard resource missing</p>";

    public static string Load()
    {
        try
        {
            using var stream = typeof(DashboardResource).Assembly.GetManifestResourceStream(ResourceName);
            if (stream == null) return Fallback;
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch { return Fallback; }
    }
}
