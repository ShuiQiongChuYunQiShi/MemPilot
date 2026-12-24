using System.Diagnostics;
using System.IO;

namespace MemPilot.Services;

public class ScheduledTaskInfo
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Status { get; set; } = "";
    public string LastRun { get; set; } = "";
    public string NextRun { get; set; } = "";
}

/// <summary>
/// 计划任务枚举（v0.40.2：**改为按列名/形态解析**）。
///
/// ## 已实测的缺陷（v0.40.1 及之前）
/// 旧实现用 <c>schtasks /query /fo CSV /nh</c>，然后按 <c>parts[0..4]</c> 位置取
/// TaskName/Path/Status/LastRun/NextRun。真机实测该命令**只输出 3 列**：
/// <code>
/// "\AliProctectUpdate","2026/12/6 14:46:17","就绪"
/// </code>
/// 于是 <c>Path</c> 被填成了「下次运行时间」，<c>Status</c> 被填成了「就绪」。
/// 后果：<see cref="IsScheduledTaskProcess"/> 的路径比较永远失败，
/// **`IsScheduledTask` 恒为 false**——UnusedDetector 里"计划任务不当作闲置"的排除规则
/// (v0.40.2 起见 UnusedDetector) 整条失效，长期不跑的更新器会被当成可清理候选。
///
/// ## 为什么不能只是"改成按 5 列解析"
/// 因为 <c>/v</c>（详细模式）才是带「要运行的任务」列的那个开关，而它是 **28 列**。
/// 位置索引在不同 Windows 版本/语言之间没有保证——这正是要永久戒掉的写法。
///
/// ## 三级解析策略
/// 1. **按列名**：内置中/英/繁列名别名表，找「任务名」与「要运行的任务」两列；
/// 2. **按内容形态**：列名不认识时（未知语言），用值的形态定位——
///    任务名以 <c>\</c> 开头且不是时间戳；任务路径含可执行扩展名；
/// 3. **拒绝猜测**：两条都失败则返回空并记 Diag，**绝不退回位置索引**。
///    宁可这个字段整体不可用，也不要把时间戳当路径——那才是这次的根因。
/// </summary>
public class ScheduledTaskService
{
    /// <summary>「任务名」列的表头别名（各语言 schtasks 输出）。</summary>
    private static readonly string[] TaskNameHeaders =
    {
        "任务名", "任務名", "TaskName", "Task Name", "タスク名", "작업 이름", "Aufgabenname", "Nom de la tâche",
    };

    /// <summary>「要运行的任务」列的表头别名。</summary>
    private static readonly string[] TaskToRunHeaders =
    {
        "要运行的任务", "要執行的任務", "Task To Run", "タスクの実行", "실행할 작업", "Auszuführende Aufgabe",
        "Tâche à exécuter",
    };

    /// <summary>最近一次解析的诊断（供测试与 diag 排查"为什么计划任务识别不到"）。</summary>
    public static volatile string LastDiag = "none";

    public List<ScheduledTaskInfo> Enumerate()
    {
        var list = new List<ScheduledTaskInfo>();
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                // v0.40.2：`/v` 才带「要运行的任务」。`/nh` 会去掉表头 → 无法按列名解析，
                // 所以这里**必须保留表头**。开销（实测约 3.6s / 392 行）由
                // ProcessService 的 10 分钟缓存 + 后台刷新吸收。
                Arguments = "/query /fo CSV /v",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi);
            if (proc == null) { LastDiag = "process_start_null"; return list; }
            var output = proc.StandardOutput.ReadToEnd();
            if (!proc.WaitForExit(30000)) { LastDiag = "timeout"; return list; }

            var parsed = Parse(output, out var diag);
            LastDiag = diag;
            return parsed;
        }
        catch (Exception ex)
        {
            LastDiag = "exception:" + ex.GetType().Name;
            return list;
        }
    }

    /// <summary>
    /// 解析 schtasks CSV 输出。分离出来是为了可单测（不需要真的调 schtasks）。
    /// </summary>
    public static List<ScheduledTaskInfo> Parse(string output, out string diag)
    {
        var result = new List<ScheduledTaskInfo>();
        diag = "none";
        if (string.IsNullOrWhiteSpace(output)) { diag = "empty"; return result; }

        var lines = output.Split('\n');
        int headerIndex = -1;
        List<string>? header = null;
        for (int i = 0; i < lines.Length && i < 5; i++)
        {
            var cells = ParseCsv(lines[i].Trim('\r'));
            if (cells.All(c => c.Trim().Length == 0)) continue;    // 空行
            if (LooksLikeDataRow(cells)) break;                     // 数据行 → 没有表头
            header = cells;
            headerIndex = i;
            break;
        }
        if (header == null) { diag = "no_header"; return result; }

        int nameCol = FindColumn(header, TaskNameHeaders);
        int pathCol = FindColumn(header, TaskToRunHeaders);

        // 列名不认识（未知语言）→ 按内容形态定位。先跳过后面的数据行再判断。
        if (nameCol < 0 || pathCol < 0)
        {
            var sample = new List<List<string>>();
            for (int i = headerIndex + 1; i < lines.Length && sample.Count < 5; i++)
            {
                var c = ParseCsv(lines[i].Trim('\r'));
                if (c.Count == header.Count) sample.Add(c);
            }
            if (nameCol < 0) nameCol = GuessTaskNameColumn(sample, header.Count);
            if (pathCol < 0) pathCol = GuessTaskToRunColumn(sample, header.Count, nameCol);
            diag = nameCol >= 0 && pathCol >= 0 ? "shape_fallback" : "columns_unknown";
        }

        if (nameCol < 0 || pathCol < 0)
        {
            // 拒绝猜测：宁可不识别，也不把时间戳当路径（那正是这次缺陷的形态）
            return result;
        }

        // v0.90.0：schtasks CSV 长输出会周期性重复打印表头（实测 534 行里 134 行是「任务名」表头），
        // 且同一任务因多条计划/触发条件重复出现（实测 100+ 行重复任务）；
        // 旧解析把表头当数据、把重复行当独立任务 → 启动项出现大量「任务名」幽灵与重复条目。
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = headerIndex + 1; i < lines.Length; i++)
        {
            var line = lines[i].Trim('\r');
            if (line.Length == 0) continue;
            var cells = ParseCsv(line);
            if (cells.Count <= Math.Max(nameCol, pathCol)) continue;
            if (IsHeaderRepeat(cells, header)) continue;

            var name = cells[nameCol].Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (!seen.Add(name)) continue;

            result.Add(new ScheduledTaskInfo
            {
                // v0.40.2：Trim——真机 schtasks 输出里「要运行的任务」末尾带空格
                // （`...\AliProtectUpdate.exe `），不 Trim 会让下游路径比较/展示都带脏字符。
                Name = name,
                Path = cells[pathCol].Trim(),
                // 状态/时间仅用于展示；列名未知时留空，不猜位置
                Status = ColumnOrEmpty(cells, header, TaskStatusHeaders).Trim(),
                LastRun = ColumnOrEmpty(cells, header, TaskLastRunHeaders).Trim(),
                NextRun = ColumnOrEmpty(cells, header, TaskNextRunHeaders).Trim(),
            });
        }

        if (diag == "none") diag = "ok";
        return result;
    }

    private static bool IsHeaderRepeat(List<string> cells, List<string> header)
    {
        if (cells.Count != header.Count) return false;
        for (int i = 0; i < header.Count; i++)
            if (!string.Equals(cells[i].Trim(), header[i].Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static readonly string[] TaskStatusHeaders = { "模式", "狀態", "Status", "状態", "상태", "Status " };
    private static readonly string[] TaskLastRunHeaders = { "上次运行时间", "上次執行時間", "Last Run Time", "前回の実行時間" };
    private static readonly string[] TaskNextRunHeaders = { "下次运行时间", "下次執行時間", "Next Run Time", "次回の実行時間" };

    private static int FindColumn(List<string> header, string[] aliases)
    {
        for (int i = 0; i < header.Count; i++)
        {
            var h = header[i].Trim();
            foreach (var a in aliases)
                if (string.Equals(h, a, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return -1;
    }

    /// <summary>
    /// 这一行看起来像**数据**而不是表头吗？
    ///
    /// 为什么需要：`/nh`（无表头）的输出与表头一样是逗号分隔的多列文本，
    /// 单看"有几个非空单元格"无法区分。判据取数据行的**特有形态**。
    ///
    /// 注意不能用"含冒号就算时间"——真实中文表头里有
    /// 「重复: 截止: 时间」这样的列名，那样会把表头判成数据行、
    /// 于是明明有表头的输出被整体拒绝。必须用**日期/时刻的严格形态**。
    /// </summary>
    private static bool LooksLikeDataRow(List<string> cells)
    {
        foreach (var raw in cells)
        {
            var c = raw.Trim();
            if (c.Length == 0) continue;
            if (c.StartsWith('\\')) return true;                                 // 任务名
            if (c.Contains(".exe", StringComparison.OrdinalIgnoreCase)
                || c.Contains(".bat", StringComparison.OrdinalIgnoreCase)
                || c.Contains(".cmd", StringComparison.OrdinalIgnoreCase)
                || c.Contains(".ps1", StringComparison.OrdinalIgnoreCase)) return true;
            if (LooksLikeDateTime(c)) return true;
        }
        return false;
    }

    /// <summary>严格的时间形态：`2026/12/6 14:46:17`、`2026-12-06`、`14:46:17`。</summary>
    private static bool LooksLikeDateTime(string s)
    {
        // 纯数字 / 数字+分隔符，且至少含 2 个分隔符（日期或时刻）
        int digits = 0, seps = 0;
        foreach (char ch in s)
        {
            if (char.IsDigit(ch)) digits++;
            else if (ch is '/' or '-' or ':') seps++;
            else return false;   // 出现字母/中文/空格以外的任何字符就不是时间
        }
        return digits >= 4 && seps >= 2;
    }

    private static string ColumnOrEmpty(List<string> cells, List<string> header, string[] aliases)
    {
        int i = FindColumn(header, aliases);
        return i >= 0 && i < cells.Count ? cells[i] : "";
    }

    /// <summary>任务名形态：以 <c>\</c> 开头（nested path 如 `\Microsoft\Windows\Foo`）。</summary>
    private static int GuessTaskNameColumn(List<List<string>> sample, int columnCount)
    {
        if (sample.Count == 0) return -1;
        for (int col = 0; col < columnCount; col++)
        {
            int hits = 0, seen = 0;
            foreach (var row in sample)
            {
                if (col >= row.Count) continue;
                seen++;
                if (row[col].StartsWith('\\')) hits++;
            }
            if (seen > 0 && hits == seen) return col;
        }
        return -1;
    }

    /// <summary>可执行路径形态：含可执行扩展名或引号包裹的路径。</summary>
    private static int GuessTaskToRunColumn(List<List<string>> sample, int columnCount, int skipColumn)
    {
        if (sample.Count == 0) return -1;
        string[] exts = { ".exe", ".bat", ".cmd", ".ps1", ".vbs", ".com", ".msc" };
        for (int col = 0; col < columnCount; col++)
        {
            if (col == skipColumn) continue;
            int hits = 0, seen = 0;
            foreach (var row in sample)
            {
                if (col >= row.Count) continue;
                var v = row[col];
                if (string.IsNullOrWhiteSpace(v)) continue;
                seen++;
                var lower = v.ToLowerInvariant();
                if (exts.Any(e => lower.Contains(e))) { hits++; continue; }
                // `%windir%\system32\foo` 这类变量路径
                if (v.StartsWith('"') || v.Contains("%windir%", StringComparison.OrdinalIgnoreCase)
                    || v.Contains("%systemroot%", StringComparison.OrdinalIgnoreCase)) hits++;
            }
            if (seen > 0 && hits == seen) return col;
        }
        return -1;
    }

    public static bool IsScheduledTaskProcess(string exePath, List<ScheduledTaskInfo> tasks)
    {
        if (string.IsNullOrEmpty(exePath)) return false;
        var exeName = Path.GetFileName(exePath);
        if (string.IsNullOrEmpty(exeName)) return false;

        foreach (var t in tasks)
        {
            // ① 任务的启动路径里含有同一个 exe 名（最常见，也最可靠）
            if (t.Path.Length > 0 &&
                t.Path.Contains(exeName, StringComparison.OrdinalIgnoreCase))
                return true;

            // ② 任务名里含 exe 名（去掉 .exe）——兼容「任务名就是程序名」的惯例。
            //    路径为空时（解析失败）不做这一步，否则会把任何同名进程都误判成计划任务。
            if (t.Path.Length > 0 && t.Name.Length > 0)
            {
                // v0.50.0：旧写法 `exeName[..^4]` 在长度检查之前执行，短名/无扩展名会越界；
                // 而且它假定最后 4 个字符就是 ".exe"。用 GetFileNameWithoutExtension。
                var stem = Path.GetFileNameWithoutExtension(exeName);
                if (stem.Length >= 3 &&
                    t.Name.Contains(stem, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    /// <summary>CSV 解析：处理引号包裹与 `""` 转义，去掉外层引号。</summary>
    public static List<string> ParseCsv(string line)
    {
        var result = new List<string>();
        var current = new System.Text.StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;                      // 跳过转义的那个引号
                }
                else inQuotes = !inQuotes;
            }
            else if (c == ',' && !inQuotes)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else current.Append(c);
        }
        result.Add(current.ToString());
        return result;
    }
}
