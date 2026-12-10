# v0.40.2 实施计划（方案 A：机制层 + 5 个具体 bug）

> 本文件是上下文压缩后的**恢复入口**。压缩后请先读本文件，再按「执行顺序」逐项做。

## 背景：为什么反复出现同类缺陷

### 四个已确认缺陷共有的结构

| 缺陷 | 输入（结论依据） | 输出（不可逆后果） | 缺的那一步 |
|---|---|---|---|
| 断网（v0.40.1 已修） | 「无窗口+空闲」 | 压缩工作集 | 没问「它干什么用」 |
| 冒充杀软 | 「Subject 含 Norton」 | 永久 Protected | 没验证签名可信 |
| 标记用途 | 「用户标了用途=工作」 | 覆盖成 Unknown | 没区分「标用途」≠「改分类」 |
| 主程序判垃圾（v0.40 已修） | 「家族名匹配更新器规则」 | 判红 | 没问「这是主程序吗」 |
| PurgeStandby 负收益（v0.37 已修） | 「提交告急」 | 先清备用列表 | 没问「这动作对这场景有用吗」 |

**共同结构：用一个弱信号（单一维度）导出强结论（不可逆后果），中间缺少反向检验。**

### 三个机制性缺陷（才是要修的）

1. **保护与处置的判定标准不一致**：分类器对 `SignatureSubject` 直接给 `IsProtected`，而发布者规则要求 `SignatureVerified`。同一字段，保护侧松、分类侧严。
2. **没有「保护是特权，必须有证据」的集中约定**：8 处 `IsProtected = true` 各写各的，无人校验依据够不够硬。
3. **不可逆动作没有统一的反向检验清单**：压缩/挂起/结束/豁免各走各的。

---

## 已实测确认的 5 个具体缺陷

| # | 缺陷 | 严重度 | 实测证据 | 代码位置 |
|---|---|---|---|---|
| 1 | 未验证签名即可冒充杀软 | **P0** | 临时目录 `evil.exe` + Subject="Norton" → `SecuritySoftware + Protected` | `ClassificationEngine.cs:424-429` |
| 2 | 标记用途 → 分类变 Unknown | **P1** | `fb.SetWorkload(mytool, Work)` 后 `Category=Unknown reason=user_feedback` | `FeedbackStore.cs:95-115` + `ClassificationEngine.cs:450-459` |
| 3 | 计划任务识别失效 | **P1** | `schtasks /query /fo CSV /nh` 实测只 3 列，代码按 5 列解析 | `ScheduledTaskService.cs:25,42-46,61` |
| 4 | 单进程退圈导致整轮失败 | **P1** | `p.ProcessName` 在 try 外（第 89 行） | `ProcessService.cs:89` |
| 5 | AI 识别加权路径不可达 | **P2** | Classify(815) 早于 GpuMemory.Sample(837)，分类时显存=0 | `MainViewModel.cs:815,837` + `ClassificationEngine.cs:318-344` |

### 补充发现（低优先级，一并修）

- `ThreadCount = -1` 哨兵污染 UI 与历史统计 → 改为沿用上一轮值
- `ChildPids.Count` 绑定失效（XAML 未改成 `ChildCount`）→ `MainWindow.xaml:804`
- `UpdateCheckEnabled` 假开关（`UpdateService.ShouldCheckNow` 无生产调用）
- `GpuSamplingEnabled` 只停记录不停采样
- `AiCommandLineFragments` / `AiWeightCommandLine` 未使用（死代码）

---

## 执行顺序

### 第 1 步：机制 1 —— 保护必须绑定可信证据

**新增** `src/MemPilot.Core/Services/ProtectionEvidence.cs`：

```csharp
public enum ProtectionBasis
{
    None,
    UserProtectedName,        // 用户保护名单（人工意图，最高优先）
    ServiceDriver,            // SCM 报告为驱动
    SystemCriticalName,       // 系统关键名
    SystemPathSignedByMicrosoft, // 系统目录 + 微软签名
    AntiCheat,                // 反作弊（名单/路径/模式）
    SecurityVendorVerified,   // 杀软厂商 —— 必须 SignatureVerified
}

public static class ProtectionEvidence
{
    /// 唯一允许设置 IsProtected 的入口。返回依据，None = 不该保护。
    public static ProtectionBasis Evaluate(ProcessInfo p, ...);

    /// 该依据是否足够硬（可用于日志解释与守卫）。
    public static bool IsSufficient(ProtectionBasis b);
}
```

**规则**：
- `SecuritySoftware` 分支**必须** `SignatureVerified == true` 才给 `IsProtected`
- 未验证签名时：仍可标 `SecuritySoftware`（供展示），但 **`IsProtected` 必须为 false**，并在 `CategoryReason` 写 `security_software_unverified`
- 其余分支保持不变（它们本来就是硬证据：SCM 驱动、系统关键名、反作弊名单）

**改造点**：
- `ClassificationEngine.cs:424-429` 加签名门控
- 8 处 `IsProtected = true` 统一走 `ProtectionEvidence.Evaluate`（至少在安全软件、抗嘲讽两处先做）

### 第 2 步：机制 3 —— 用户输入只追加，不覆盖

**改 `FeedbackEntry`**：`ReportedCategory` 改为 `ProcessCategory?`（可空），null = 未指定分类。

**改 `FeedbackStore.SetWorkload`**：不设置 `ReportedCategory`（保持 null）。

**改 `ClassificationEngine` 反馈分支**：

```csharp
if (fb != null)
{
    // v0.40.2：只在该条反馈明确指定了分类时才覆盖。
    // 「标记用途」不涉及分类，ReportedCategory 为 null → 不覆盖。
    if (fb.ReportedCategory is { } cat)
    {
        p.Category = cat;
        p.CategoryReason = "user_feedback";
    }
    // 用途/白名单/可清理等标签始终应用
    ApplyFeedbackLabels(p);
    if (fb.MarkSystem) { ... }
    if (fb.ReportedCategory is not null) return;   // 只有真正改了分类才提前返回
}
```

**注意**：`ReportedCategory` 改可空会影响 JSON 兼容。旧文件里 `"ReportedCategory": 0` 会被读成 `Unknown`（非 null）——需要迁移：读取时若值 == 0（Unknown）且 `ReportedWorkload != null`，视为「仅用途标记」，置 null。

### 第 3 步：机制 4 —— 外部命令输出按列名解析

**改 `ScheduledTaskService`**：`schtasks /query /fo CSV /v /nh` 带表头，按列名找 `TaskName` / `Task To Run`。

**加约定**：新建 `docs/EXTERNAL-OUTPUT-PARSING.md`，写清「永不按位置解析外部命令输出」。

**加守卫测试**：断言 `ScheduledTaskService` 不含 `parts[1]` 这类位置索引。

### 第 4 步：机制 2 —— 不可逆动作的反向检验

在 `DisposalGuard` 加第 5 问（前 4 问已有）：

```csharp
// ⑤ 用户今日是否用过它（v0.40.2）
// 数据来源：ProcessBehavior.LastActiveUtc / TodayActiveObs（行为账本已有）
// 判据：今天有可见活动 → 拒绝自动压缩/挂起
if (!ctx.ManualOverride && ctx.TodayActiveNames?.Contains(p.Name) == true)
    return DisposalVerdict.Reject(DisposalReject.RecentlyActive,
        $"{p.Name} 今天被使用过，压缩它会让切回时卡顿");
```

**需要在 `DisposalContext` 加 `TodayActiveNames`**，由调用方从行为账本填充。

### 第 5 步：修 5 个具体 bug

1. **P0 冒充杀软**：第 1 步已覆盖
2. **P1 标记用途**：第 2 步已覆盖
3. **P1 计划任务**：第 3 步已覆盖
4. **P1 单进程退圈**：`ProcessService.cs:89` 把 `p.ProcessName` 移入 try，或先 try 取名失败则 skip
5. **P2 AI 加权**：`Classify` 前移「填 Gpu/CPU」；或让分类器读原始计数器。**推荐：把 `ApplyGpuMemory` + CPU 计算提到 `Classify` 之前**（改动小、语义正确）

### 第 6 步：低优先级清理

- `ThreadCount = -1` → 改用 `_lastThreadCounts` 字典沿用上次值
- `MainWindow.xaml:804` `ChildPids.Count` → `ChildCount`
- `UpdateCheckEnabled`：接线到启动时的定时检查，或删掉该开关（二选一，不能保留假开关）
- `GpuSamplingEnabled`：接进 `GpuMemory.Sample()` 的调用条件
- 删 `AiCommandLineFragments` / `AiWeightCommandLine` 或接线

### 第 7 步：测试与验证

**新增测试**：
- `ProtectionEvidenceTests`：冒充杀软必须不 Protected；真杀软（签名可信）仍 Protected
- `FeedbackLayerSeparationTests`：标用途不覆盖分类；标分类仍生效
- `ExternalOutputParsingTests`：schtasks 3 列/5 列都能正确解析
- `DisposalGuardTodayActiveTests`：今日活跃的进程拒绝自动压缩，手动可越过
- `ProcessServiceRobustnessTests`：短命进程不导致整轮失败

**验证守卫真的会红**：每加一条守卫，手动打回旧代码确认变红（项目规矩）。

**全量**：预计 1109 → 1150+

### 第 8 步：文档 + 发布

- `CHANGELOG.md` 新增 0.40.2 章节（英文，与现风格一致）
- `docs/README-zh.md` 补「保护必须有可信证据」
- `docs/EXTERNAL-OUTPUT-PARSING.md` 新建
- 版本号 → 0.40.2
- 走码头审批链发布

---

## 关键约束（不要违反）

1. **不得用 git stash 做验证**（项目教训：曾丢改动）。用 `git worktree` 或 `git show HEAD:file`。
2. **`IsProtected` 的语义不能放松**：它意味着「任何路径都不碰」，是特权。宁可不保护，也不要错误保护。
3. **手动操作可以越过偏好性拒绝，不能越过安全不变式**。这是既有分层，新加的 `RecentlyActive` 属偏好层（手动可越过）。
4. **兼容旧数据**：`feedback.json`、`junk-rules.json` 可能已有旧格式，读取必须容错。
5. **发布走码头审批链**，AI 不能代点批准。

## 当前仓库状态（压缩前）

- HEAD: `84a54f4`（v0.40.1 已发布）
- 工作区：干净
- 测试：1109 全绿
- 本机运行：0.40.1
- 代理：FlClash 7890（发布时需在听）
