using MemPilot.Helpers;
using Xunit;

namespace MemPilot.Tests;

/// <summary>
/// 自替换脚本的守卫（v0.33.0）。这里断言的不是"能跑通"（那要真机），
/// 而是**几条不能违反的安全属性**——它们在任何一次脚本改动后都必须仍然成立。
/// </summary>
public class UpdateInstallerTests
{
    private const string Target = @"C:\Program Files\MemPilot\MemPilot.exe";
    private const string Downloaded = @"C:\Users\x\AppData\Local\Temp\MemPilot-update-abc\MemPilot.exe";

    private static string Script(int pid = 4242, bool restart = true)
        => UpdateInstaller.BuildScript(Target, Downloaded, pid, restart);

    [Fact]
    public void Script_NeverForceKillsTheProcessItWaitsFor()
    {
        // 最危险的写法：taskkill /f。它会连带用户的未保存状态。
        // 正确行为是"等不到就放弃更新"，不是"杀掉再说"。
        var s = Script();
        Assert.DoesNotContain("taskkill", s, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("/f /im", s, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Script_GivesUpInsteadOfKilling_WhenProcessDoesNotExit()
    {
        var s = Script();
        // 超时分支必须退出码非零，让调用方知道"没更新"，而不是假装成功
        Assert.Contains(":force", s);
        Assert.Contains("exit /b 3", s);
    }

    [Fact]
    public void Script_BacksUpBeforeOverwriting()
    {
        var s = Script();
        Assert.Contains(UpdateInstaller.BackupSuffix, s);
        // 顺序：先 move 成 .old，再 copy 新文件
        var backupIdx = s.IndexOf("move /y \"%TARGET%\" \"%BACKUP%\"", StringComparison.Ordinal);
        var copyIdx = s.IndexOf("copy /y \"%SOURCE%\" \"%TARGET%\"", StringComparison.Ordinal);
        Assert.True(backupIdx > 0, "脚本必须先把当前 exe 备份为 .old");
        Assert.True(copyIdx > backupIdx, "必须先备份再覆盖，否则失败时无回滚素材");
    }

    [Fact]
    public void Script_RestoresBackup_OnAnyFailure()
    {
        var s = Script();
        Assert.Contains(":rollback", s);
        Assert.Contains("move /y \"%BACKUP%\" \"%TARGET%\"", s);
        // 每个失败点都要跳到 :rollback
        Assert.Contains("if errorlevel 1 goto rollback", s);
        Assert.Contains("if not exist \"%TARGET%\" goto rollback", s);
    }

    [Fact]
    public void Script_DeletesTheDownloadAfterUse_OnBothSuccessAndFailure()
    {
        // 半成品留在临时目录会被下次误用；成功与回滚路径都必须删掉它
        var s = Script();
        var occurrences = s.Split("del /f /q \"%SOURCE%\"").Length - 1;
        Assert.True(occurrences >= 2, $"成功路径与回滚路径都应删除下载文件，实际出现 {occurrences} 次");
    }

    [Fact]
    public void Script_QuotesEveryPath()
    {
        // Program Files 含空格；未加引号会导致 move/copy 静默失败
        var s = Script();
        Assert.Contains("set \"TARGET=", s);
        Assert.Contains("set \"SOURCE=", s);
        Assert.Contains("set \"BACKUP=", s);
    }

    [Fact]
    public void Script_OnlyRestartsWhenAsked()
    {
        Assert.Contains(@"start """" ""%TARGET%""", Script(restart: true));
        Assert.Contains("rem restart disabled", Script(restart: false));
    }

    [Fact]
    public void Script_WaitsForTheGivenPid_NotAnyProcess()
    {
        var s = Script(pid: 98765);
        Assert.Contains("98765", s);
    }

    [Fact]
    public void Script_ContainsNoNonAscii()
    {
        // 脚本以 UTF-8 落盘，但 cmd 按 ANSI 读；非 ASCII 注释会变成乱码甚至语法错误
        var s = Script();
        Assert.All(s, ch => Assert.True(ch < 128, $"脚本含非 ASCII 字符 U+{(int)ch:X4}"));
    }

    [Fact]
    public void WriteScript_CreatesFile_WithCrLfLineEndings()
    {
        var path = UpdateInstaller.WriteScript(Target, Downloaded, 1234, restart: false);
        try
        {
            Assert.True(File.Exists(path));
            var bytes = File.ReadAllBytes(path);
            // cmd 对 LF-only 的 goto/label 解析不稳，必须有 CRLF（0D 0A）
            Assert.Contains((byte)0x0D, bytes);
            Assert.Equal(".cmd", Path.GetExtension(path));
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { }
        }
    }
}
