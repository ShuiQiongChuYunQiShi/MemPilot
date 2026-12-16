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
| ③ 意图与记账（谁挂了、什么时候到期） | `SuspendRegistry.AddIntent` → `MarkSuspended` | `SuspendRegistry.cs` |
| ④ 到期恢复 | `ResidentEngine.ResumeExpiredSuspends`：`ClaimExpired` → 恢复 → `Complete` | `ResidentEngine.AutoActions.cs` |
| ⑤ **程序退出时兜底恢复** | `MainViewModel.Shutdown` → `RestoreAllSuspendedOnExit` | `MainViewModel.cs` |
| ⑥ 下次启动时捡孤儿 | `SuspendRegistry.LoadAndValidate` + `ResumeOrphansOnStartup` | `SuspendRegistry.cs` / `MainViewModel.Lease.cs` |
| ⑦ 失败留证据 | audit `L2ResumeRetry` / `L2ResumeCancelled` / diag `suspend-ghost` | `ResidentEngine.AutoActions.cs` / `SuspendRegistry.cs` |

**⑤ 是 v0.41.0 补上的。** 在它之前，责任链在 ④ 之后就断了——
只要程序没有活到「到期时刻」，那个进程就永远醒不过来。

## 记录状态机（v0.69.0）

`suspended.json` 的每条记录都有 `State`（旧记录没有该字段，按 `suspended` 处理）：

| 状态 | 含义 | 谁处理 |
|---|---|---|
| `intent` | 动作前已落盘，动作是否生效未确认 | 重载时转 `pending-verify`（原因 `intent-unconfirmed`）；不自动领取 |
| `suspended` | 确认已挂起（或安排了下一次重试） | 到期检查 / 退出恢复 / 租约孤儿恢复 |
| `restore-claimed` | 到期已领取、**恢复动作尚未开始**（`RestoreStartedUtc == null`） | 新实例加载时显式迁移回 `suspended`，由到期检查接管；同实例不重复领取 |
| `restore-claimed` + `RestoreStartedUtc != null` | 恢复动作已开始但终态未确认 | 重载时转 `pending-verify`（原因 `restore-outcome-unknown`），不盲目重放 |
| `pending-verify` | 身份不可读重试耗尽 / 恢复失败重试耗尽 / 动作结果未知 / 身份无效 | 保留为人工待办（带 `PendingReason` 与 `OriginalResumeAtUtc`），不再自动领取 |

领取与动作开始**分两次落盘**（`ClaimExpired` → `MarkRestoreStarted`）：
两次写入之间中断 = 可确认动作未发生（接管重试）；`MarkRestoreStarted` 之后中断 =
结果不确定（人工核对）。这避免 `ClaimExpired` 一次写盘无法区分两种情况。

关键不变式（每一条都对应 2026-12-14 复盘与 2026-12-15 执行手册 A01 的一个真实窗口）：

1. **意图落盘失败 → 放弃动作**（`AddIntent` 返回 false 时 `SuspendTimed`/`Execute` 不动进程）。
2. **领取到期不删除记录**；只有成功、进程明确退出/PID 复用才 `Complete` 结清。
3. **"暂时不可读"不当作死亡**（安全软件瞬时锁/权限不足），记录保留并重试；
   协调器按分类结果处置，不再用 `IsAliveSame` 把异常折叠为 false 后清账。
4. **重试耗尽转 `pending-verify`**，在「已挂起」页可见、可手动恢复，不静默清除；
   安排重试（`MarkRestoreFailed`）仍由到期检查负责，状态回到 `suspended`，不是人工待办。
5. 重试不再用 `Add` 重建记录——`SuspendedAtUtc`、`OriginalResumeAtUtc` 与 `RetryCount` 原值保留。
6. **落盘失败保留旧记录并阻止新动作**：领取/动作开始/终态/转待核对的保存失败都会回退内存
   或保留原记录，写诊断；不因结清失败重复执行恢复动作。
7. **待人工核对的记录不自动恢复**：即使 `Owner = lease`，`ResumeOrphansOnStartup` 也不领取；
   它只留在「已挂起」页供用户手动恢复。

## 硬约束

### 1. 任何挂起都必须先记账

不允许"先挂起再记账"。挂起成功但记账失败的进程 = 无人知晓的僵尸。

### 2. 恢复必须用 (pid, startTime) 复检，不能裸 PID

`ResumeRecord` 会调 `OpenVerified(pid, PROCESS_SUSPEND_RESUME, startTime)`，
句柄拿到才动手。原因：记录可能存活数小时，期间原进程退出、PID 被复用——
按裸 PID 恢复会**恢复错进程**，比不恢复更糟。

唯一的例外是 UI 上用户明确点「恢复」某一行（那是人工指定，`Resume(pid, name)`）。

### 2.5 恢复资格按「有没有义务」判，不按「谁挂的」判（v0.42.0）

`ResumeOrphans(reason)` 的 `x.Reason == reason` 精确匹配，让 2026-11-26 那批
`Reason = "手动挂起"` 的 8 个进程永远进不了自动恢复——同一天同一秒的另一批
`Reason = "租约挂起"` 却被全部唤醒。**两批外观完全相同，只因为一个字符串字段被区别对待。**

现在的判据：

| 记录特征 | 有义务？ | 处理 |
|---|---|---|
| `ResumeAtUtc != null` | 有（到期恢复） | `ResumeExpiredSuspends` |
| `Reason` **以**「租约挂起」开头 | 有（租约结束归还） | 恢复 |
| 其余（手动挂起、无到期） | 无 | **不擅自恢复**，写 `L2OrphanNoOwner` 审计，留在「已挂起」页等用户 |

两个细节：

- 用 `StartsWith` 不用 `==`。历史上重试分支会把 Reason 改写成
  `"租约挂起（恢复失败，5 分钟后重试）"`，精确相等会把它变成孤儿。
  v0.42.0 起重试次数改记在 `RetryCount` 字段，不再改写 Reason，但历史数据要兼容。
- **无义务 ≠ 静默丢弃**。旧实现的错误是让这些记录完全消失；现在至少留审计。

> v0.60.0 起 `SuspendRecord` 另有可空的 `LeaseId`（来源租约，旧记录为 null）；
> v0.62.0 起"优先级让出"记 `Owner = "priority"` 且带到期时间（默认 2 小时），
> 由第 1 行的 `ResumeExpiredSuspends` 到期自动恢复。旧记录没有这些字段，仍按上表分流。

### 2.6 重试必须记在独立字段，不能改写 Reason（v0.42.0）

`SuspendRecord.RetryCount` 取代了「把说明追加进 Reason」的旧做法。上限 3 次
（`MaxResumeRetry`），超限写 `L2ResumeGaveUp` 并保留记录转 `pending-verify`（v0.69.0 起
不再清除；安排重试时状态回到 `suspended` 并设置下次重试时间）。

为什么：旧写法让字符串无界增长，更要命的是**改写后的 Reason 会让孤儿恢复认不出来**
——v0.17.0 为了修「恢复失败无重试」加的逻辑，反而制造了 v0.24.0 识别不了的孤儿。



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

### 6. 输入法连 L1 压缩也不得做（v0.43.0）

见 `DisposalGuard.InputMethodNames`。输入法引擎（`wetype_server` /
`sogouimebs` / `BaiduPinyinIME` 等）与多进程应用有一个关键区别：

| | 多进程应用 | 输入法 |
|---|---|---|
| 压缩（L1）后果 | 切回窗口时卡一下 | **每次击键**都卡（热路径就是键盘） |
| 是否允许 L1 | ✅ 允许 | ❌ **拒绝** |
| 是否允许 L2+ | ❌ 拒绝 | ❌ 拒绝 |

为什么连 L1 也要拒：输入法的工作集里有候选词模型，击键路径要访问它。
压一次 → 下一次击键从页面文件读回 → 用户体感就是"打字卡"。
真机实测 `wetype_server` 的 Private/WorkingSet 缺口达 449 MB。

还有第二道防线：`CleanupEngine.IsEcoQosSafe` 里也排除了输入法。
EcoQoS + `MEMORY_PRIORITY_VERY_LOW` 是**持久状态改变**（进程重启才复位），
比压缩本身后果更重——即使有调用点绕过 guard 把输入法塞进候选集，也不会给它降优先级。

**更新器不在保护范围内**（`wetype_update`）。它是"为了自己活着而活着"的组件，
清理它不影响打字。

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

## 临时压缩的持久设置边界（v0.69.0 / A02）

- 批量压缩（一键腾内存 / CommitRelief / FloorTrim / 租约腾内存 / 设置页批量）**不再隐式写**
  EcoQoS 与 `MEMORY_PRIORITY_VERY_LOW`；这些是改进程持久调度状态的设置，不是"临时腾内存"的一部分。
  压缩只做 `EmptyWorkingSet`，复用 (pid, startTime) 已验证句柄，身份无法核实则跳过、系统返回
  false 计失败，审计分别记录尝试/成功/失败/跳过与带符号净变化。
- 用户明确的手动入口（进程页右键「内存优先级 / 效率模式」）保留，由用户逐次触发。
- **历史数据**：旧版本曾在批量路径上给部分空闲进程写过上述设置；这些对象的原始设置值**未知**，
  不能推断，更严禁统一"恢复成默认值"。新旧数据分开看待；如确有需要请由用户针对具体进程用
  手动入口调整，不提供自动还原器。

## 相关

- `docs/EXTERNAL-OUTPUT-PARSING.md` — 另一条硬约定（永不按位置解析外部输出）
- `src/MemPilot.Core/Services/MultiProcessApps.cs` — 多进程应用清单
- `tests/MemPilot.Tests/SuspendLifecycleTests.cs` — 本契约的可执行版本
