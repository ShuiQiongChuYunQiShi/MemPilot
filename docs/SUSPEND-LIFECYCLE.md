# 挂起的生命周期契约

> 本文定义 L2 挂起从生到死的完整责任链。任何"挂起了某个进程"的代码路径都必须满足这里的约束。

## 一句话

**挂起是借内存，不是没收。借出去的那一刻起，就必须有一个明确的归还者。**

## 为什么需要这份文档

2026-11-18 的实证：

```
13:43:24  L2Suspend  wetype_update(12924) / wps(12516)
          审计原文：「定时挂起 8 小时（垃圾进程建议：整天未使用，挂起 8 小时），到期自动恢复」
14:53:34  ModeSwitch —— 最后一条审计记录
14:57:32  决策日志中断（crash.log 最后写入是 11-15 → 正常退出，不是崩溃）
21:43:24  本该恢复的时刻 —— 一行记录都没有
```

**两个进程永久挂起。** 承诺写下的是「到期自动恢复」，但那个承诺的兑现者
是「一直在跑的程序」——程序退出了，承诺就没人执行。

这不是某一行代码的 bug，而是**责任链缺了一环**：记录挂起的人、到期检查的人、
程序退出时兜底的人，是三个不同的角色，而第三个角色一直是空的。

## 责任链

| 环节 | 由谁负责 | 代码位置 |
|---|---|---|
| ① 判定能不能挂 | `DisposalGuard.Check` | `DisposalGuard.cs` |
| ② 真正挂起 | `CleanupEngine.SuspendTimed` / `Execute` | `CleanupEngine.cs` |
| ③ 记账（谁挂了、什么时候到期） | `SuspendRegistry.Add` | `SuspendRegistry.cs` |
| ④ 到期恢复 | `ResidentEngine.ResumeExpiredSuspends` | `ResidentEngine.AutoActions.cs` |
| ⑤ **程序退出时兜底恢复** | `MainViewModel.Shutdown` → `RestoreAllSuspendedOnExit` | `MainViewModel.cs` |
| ⑥ 下次启动时捡孤儿 | `SuspendRegistry.LoadAndValidate` + `ResumeOrphans` | `SuspendRegistry.cs` / `MainViewModel.Lease.cs` |
| ⑦ 失败留证据 | audit `L2ResumeRetry` / `L2ResumeCancelled` / diag `suspend-ghost` | `ResidentEngine.AutoActions.cs` / `SuspendRegistry.cs` |

**⑤ 是 v0.41.0 补上的。** 在它之前，责任链在 ④ 之后就断了——
只要程序没有活到「到期时刻」，那个进程就永远醒不过来。

## 硬约束

### 1. 任何挂起都必须先记账

不允许"先挂起再记账"。挂起成功但记账失败的进程 = 无人知晓的僵尸。

### 2. 恢复必须用 (pid, startTime) 复检，不能裸 PID

`ResumeRecord` 会调 `OpenVerified(pid, PROCESS_SUSPEND_RESUME, startTime)`，
句柄拿到才动手。原因：记录可能存活数小时，期间原进程退出、PID 被复用——
按裸 PID 恢复会**恢复错进程**，比不恢复更糟。

唯一的例外是 UI 上用户明确点「恢复」某一行（那是人工指定，`Resume(pid, name)`）。

### 3. 程序退出必须归还所有挂起

`MainViewModel.Shutdown()` 是唯一收口：

```csharp
public void Shutdown()
{
    try { RestoreAllSuspendedOnExit(); } catch { }   // ← 必须在 Engine.Stop() 之前
    ...
    try { Engine.Stop(); } catch { }
}
```

**为什么在 `Shutdown()` 而不是 `MainWindow_Closing`**：退出有两条路径，

| 路径 | 是否经过 Closing |
|---|---|
| 关闭窗口（`MainWindow_Closing`） | 是 |
| **托盘右键 → 退出**（`MainWindow.xaml.cs:92`） | **否**，直接 `Shutdown()` + `Application.Shutdown()` |

只修 `Closing` 会漏掉托盘退出——而那正是最常见的退出方式。

**两条例外的路径（故意不归还）**：

| 路径 | 为什么例外 |
|---|---|
| 提权重启（`SettingsPage.cs:286`） | 新进程要接过挂起状态继续管 |
| 更新替换（`SettingsPage.cs:396`） | 同上，替换脚本启动新版本后由它接续 |

这两条都**不调 `Shutdown()`**，所以天然不受约束 3 影响。这是有意的设计，
不是遗漏——改动它们之前先想清楚"谁来接续"。

### 4. 恢复失败必须留证据

三种结局都要能在日志里查到：

| 结局 | 写哪里 | 标记 |
|---|---|---|
| 恢复成功 | audit（`Resume` 内部写） | `Action="Resume"` |
| 恢复失败、安排重试 | audit + decision | `L2ResumeRetry` / `junk_advice.resume_retry` |
| 恢复失败、清除记录 | audit + decision | `L2ResumeCancelled` / `junk_advice.resume_cancel` |
| 加载时发现进程已不在（有到期承诺） | diag | `suspend-ghost` |

为什么成功不用额外写：`CleanupEngine.Resume` 内部已经记 audit。
为什么失败要额外写：decision log 有配额/去重，而"这个进程到底恢复了没有"
是排查永久挂起的关键事实，不能因为日志策略丢失。

### 5. 多进程应用不得整族挂起

见 `MultiProcessApps`。浏览器（msedge/chrome/firefox）、聊天软件（QQ/Weixin/
DingTalk）、Electron 客户端（ZCode/Code）都是主进程+渲染+GPU 的多进程架构：

- 挂**主进程** → 整个应用无响应
- 挂**渲染进程** → 对应标签页白屏
- 挂**GPU 进程** → 所有页面掉帧

逐进程判定看不出问题——每个单独看都是「无窗口、低 CPU、空闲」。
所以 `DisposalGuard` 对这类进程拒绝 **L2/L3/L4**，但**允许 L1 压缩**
（压缩不动线程状态，进程仍响应，是可恢复的）。

判据方向：**只用于保护侧**。漏收一个应用只是少一条保护；误收一个应用只是
「少挂起它」。两个方向都安全。

## 常见误解

### 「反正下次启动会恢复」

**错。** 下次启动的 `ResumeExpiredSuspends` 只处理**已到期**的记录。
如果程序在到期前退出、又很久没启动，那个进程就一直挂着——
11-18 那两个就是这么挂住的。

而且 `LoadAndValidate` 会把「PID 已不存在」的记录丢弃，
进程如果还活着但 StartTime 精度对不上，就再也没有记录指向它了。

### 「挂起比结束温和，所以可以随便挂」

**错。** 结束至少是明确的（用户知道进程没了）；挂起是**静默的**——
用户看到窗口还在、图标还在，点它没反应，会以为是系统卡了。
不可见的状态比可见的消失更需要严格的生命周期管理。

### 「多进程应用挂一部分还能用」

**不一定。** 浏览器挂一个渲染进程，那个标签页白屏、其他标签页可能连带崩溃；
挂主进程则整个应用无响应。这就是为什么判据是「整族禁」而不是「逐个判断」。

## 新增挂起路径的检查清单

写任何新的挂起代码时，逐条确认：

- [ ] 过了 `DisposalGuard.Check(p, DisposalKind.L2Suspend, ctx)`
- [ ] 挂起前调了 `Suspended.Add(pid, startTime, name, reason, resumeAtUtc)`
- [ ] `resumeAtUtc` 有明确值（除非是用户手动挂起且 UI 上有恢复入口）
- [ ] 恢复走 `ResumeRecord`（带 startTime 复检）
- [ ] 失败会重新挂回或留下 audit 记录
- [ ] 如果它是长期存在的挂起，确认 `Shutdown()` 的兜底会覆盖它
- [ ] 加了测试，并且**打回旧代码确认测试会红**

## 相关

- `docs/EXTERNAL-OUTPUT-PARSING.md` — 另一条硬约定（永不按位置解析外部输出）
- `src/MemPilot.Core/Services/MultiProcessApps.cs` — 多进程应用清单
- `tests/MemPilot.Tests/SuspendLifecycleTests.cs` — 本契约的可执行版本
