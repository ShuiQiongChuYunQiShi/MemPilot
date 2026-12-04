using System.Diagnostics;

namespace MemPilot.Helpers;

/// <summary>
/// 运行中替换自身的计划（v0.33.0）。
///
/// 为什么需要单独一层：Windows 不允许覆盖正在运行的 exe。常见做法是"退出时启动一个
/// 小脚本等几秒再 copy"，但那条路有三个已知失败模式：
///
/// 1. **主程序没关干净**——copy 时文件仍被锁，替换失败，用户得到一个半更新的目录；
/// 2. **新 exe 起不来**——旧 exe 已被覆盖，回滚素材也没了；
/// 3. **杀进程**——用 taskkill /f 会连带用户的未保存状态。
///
/// 本类的做法：只生成**一个批处理文件**（不用 PowerShell，避免执行策略/编码问题），
/// 它做四件事：等旧进程真正退出 → 备份旧 exe 为 .old → 覆盖 → 启动新 exe；
/// 任何一步失败就把 .old 还原回去。因为脚本本身在执行前已经写好，主程序只需
/// 启动它然后退出。
///
/// 注意：这里**不**决定"要不要更新"，只负责"给定两个路径，怎么安全地换"。
/// 是否更新由 <see cref="MemPilot.Services.UpdateService"/> 与用户的确认共同决定。
/// </summary>
public static class UpdateInstaller
{
    /// <summary>备份后缀。留在同目录，便于失败回滚，也便于用户手动恢复。</summary>
    public const string BackupSuffix = ".old";

    /// <summary>
    /// 生成替换脚本的内容（纯字符串，不落盘，便于测试）。
    /// </summary>
    /// <param name="targetExe">要被替换的 exe（当前正在运行的那个）。</param>
    /// <param name="downloadedExe">已校验通过的新 exe。</param>
    /// <param name="processId">当前进程 PID，脚本会等它退出。</param>
    /// <param name="restart">替换成功后是否重启。</param>
    public static string BuildScript(string targetExe, string downloadedExe, int processId, bool restart)
    {
        var backup = targetExe + BackupSuffix;
        var restartLine = restart ? @"start """" ""%TARGET%""" : "rem restart disabled";

        // 用 goto 而不是 errorlevel 级联，读起来是一条直线；每条失败路径都回到 :rollback。
        // 注释全为 ASCII：脚本以 UTF-8 落盘、cmd 按 ANSI 读，非 ASCII 会乱码。
        var script = $"""
            @echo off
            setlocal
            rem MemPilot update script - generated, do not edit
            set "TARGET={targetExe}"
            set "SOURCE={downloadedExe}"
            set "BACKUP={backup}"

            rem 1) wait for the old process to exit (max ~30s)
            set /a tries=0
            :waitloop
            tasklist /FI "PID eq {processId}" 2>nul | find "{processId}" >nul
            if errorlevel 1 goto ready
            set /a tries+=1
            if %tries% GEQ 30 goto force
            ping -n 2 127.0.0.1 >nul
            goto waitloop

            :force
            rem still alive after 30s: give up rather than kill the user's session
            exit /b 3

            :ready
            rem 2) back up the current exe
            if exist "%BACKUP%" del /f /q "%BACKUP%" >nul 2>&1
            if not exist "%TARGET%" goto rollback
            move /y "%TARGET%" "%BACKUP%" >nul 2>&1
            if errorlevel 1 goto rollback

            rem 3) install the verified download
            copy /y "%SOURCE%" "%TARGET%" >nul 2>&1
            if errorlevel 1 goto rollback

            rem 4) done - clean up and optionally restart
            del /f /q "%SOURCE%" >nul 2>&1
            {restartLine}
            del /f /q "%~f0" >nul 2>&1
            exit /b 0

            :rollback
            rem put the old exe back; never leave the user without a working binary
            if exist "%BACKUP%" move /y "%BACKUP%" "%TARGET%" >nul 2>&1
            del /f /q "%SOURCE%" >nul 2>&1
            exit /b 2
            """;

        // cmd 对 LF-only 的 goto/label 解析不稳：显式统一成 CRLF，不依赖源码文件换行符。
        return script.Replace("\r\n", "\n").Replace("\n", "\r\n");
    }

    /// <summary>
    /// 把脚本写到临时目录并返回路径。调用方负责启动它并立即退出。
    /// </summary>
    public static string WriteScript(string targetExe, string downloadedExe, int processId, bool restart)
    {
        var dir = Path.Combine(Path.GetTempPath(), "MemPilot-update-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "apply-update.cmd");
        File.WriteAllText(path, BuildScript(targetExe, downloadedExe, processId, restart));
        return path;
    }

    /// <summary>启动替换脚本。它会在本进程退出后继续执行。</summary>
    public static bool StartScript(string scriptPath)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{scriptPath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            return Process.Start(psi) != null;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>更新成功后清理遗留的 .old（启动时调用）。失败无关紧要，静默。</summary>
    public static void CleanupBackup(string currentExePath)
    {
        try
        {
            var backup = currentExePath + BackupSuffix;
            if (File.Exists(backup)) File.Delete(backup);
        }
        catch { }
    }
}
