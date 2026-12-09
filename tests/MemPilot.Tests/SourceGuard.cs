using System.Text.RegularExpressions;

namespace MemPilot.Tests;

/// <summary>
/// 源码守卫的公共基座（v0.45.0 从 DisposalCoverageTests 抽出）。
///
/// 已沉淀的纪律（见 DisposalCoverageTests 的类注释）：
/// - **文件级 Contains 在多调用点文件上必然假绿**：必须先定位调用点/方法体，再在片段内断言；
/// - 断言前先剥注释：这个仓库的注释经常引用旧代码。
///
/// 本类只提供只读工具，不改任何文件。
/// </summary>
internal static class SourceGuard
{
    public static string RepoRoot() => Directory.GetParent(TestTmp.Dir)!.FullName;

    public static string Src(params string[] parts)
        => Path.Combine(new[] { RepoRoot(), "src" }.Concat(parts).ToArray());

    public static string Read(params string[] parts) => File.ReadAllText(Src(parts));

    public static string[] EnumerateSources()
    {
        var root = Path.Combine(RepoRoot(), "src");
        return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Replace('\\', '/').Contains("/obj/") && !p.Replace('\\', '/').Contains("/bin/"))
            .ToArray();
    }

    /// <summary>
    /// 找出所有 <paramref name="methodName"/> 的调用，返回每个调用的完整实参文本。
    /// 通过括号配对切分，能处理跨行、嵌套括号、lambda 实参。
    /// </summary>
    public static List<(string File, string Args)> FindCalls(string methodName)
    {
        var sources = EnumerateSources();
        var results = new List<(string, string)>();
        // 匹配 `.Method(` 或 `Method(`，但排除方法声明（public/internal/private ... Method(）
        var callPattern = new Regex(@"(?<![.\w])" + Regex.Escape(methodName) + @"\s*\(|\.\s*" + Regex.Escape(methodName) + @"\s*\(");

        foreach (var file in sources)
        {
            var text = File.ReadAllText(file);
            foreach (Match m in callPattern.Matches(text))
            {
                // 排除声明：往回看 90 字符里是否有访问修饰符紧跟方法名
                int back = Math.Max(0, m.Index - 90);
                var prefix = text[back..m.Index];
                if (Regex.IsMatch(prefix, @"(public|private|internal|protected|static)\s+[\w<>?,\[\]\s]*$")
                    && !prefix.Contains("=>"))
                    continue;

                // 排除接口实现：ICommand.Execute(object) / RelayCommand 等，不是我们的处置原语。
                if (prefix.Contains("ICommand") || prefix.Contains("RelayCommand")
                    || Regex.IsMatch(text, @"ICommand[\w\s]*\bExecute\b"))
                    continue;

                int open = text.IndexOf('(', m.Index);
                if (open < 0) continue;
                int depth = 0, i = open;
                for (; i < text.Length; i++)
                {
                    if (text[i] == '(') depth++;
                    else if (text[i] == ')') { depth--; if (depth == 0) break; }
                }
                if (depth != 0) continue;
                var args = text[(open + 1)..i];
                // ICommand.Execute(object? parameter) 的实参形态
                if (Regex.IsMatch(args.Trim(), @"^object\??\s+parameter$")) continue;
                results.Add((Path.GetFileName(file), args));
            }
        }
        return results;
    }
}
