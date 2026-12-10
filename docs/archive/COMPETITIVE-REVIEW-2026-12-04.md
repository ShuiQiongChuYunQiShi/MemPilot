# MemPilot 竞品对比：GitHub 同类高星 TOP5

> 调研日期：2026-12-04。所有硬指标取自 GitHub API 实时数据，非记忆。
> 复现方式见文末「数据来源」。

## 一、选谁，为什么

「同类」按**内存 / 系统资源管理**界定，再按 star 取 TOP5。

| # | 项目 | Stars | Forks | 语言 | 许可 | 创建 | 最新版单版下载 | 规模 | 测试 |
|---|---|---|---|---|---|---|---|---|---|
| 1 | ChrisTitusTech/winutil | 67,105 | 3,944 | PowerShell | MIT | 2022-04-28 | 脚本分发 | 19.8 MB | 无 |
| 2 | hellzerg/optimizer | 18,429 | 1,237 | C# | GPL-3.0 | 2017-09-13 | 12,638 | 360 文件 | 无 |
| 3 | winsiderss/systeminformer | 16,652 | 1,843 | C | MIT | 2016-02-01 | 183,598 | 2,430 文件 | 有 CI |
| 4 | henrypp/memreduct | 11,453 | 649 | C | GPL-3.0 | 2014-12-15 | **1,920,145** | 62 文件 / main.c 2,591 行 | **零** |
| 5 | IgorMundstein/WinMemoryCleaner | 5,463 | 335 | C# | GPL-3.0 | 2019-07-03 | **4,596,628** | 168 文件 | 339 |
| — | **MemPilot** | **0** | 0 | C# | Apache-2.0 | 2026-11-15 | **3–5** | 253 文件 / src 22.3k 行 + tests 11.8k 行 | **698** |

**未入选但高度重叠**（避免口径重复）：
- `memstechtips/Winhance` 15,366 star — WinUI3，去臃肿 + 应用安装 + autounattend，无内存清理
- `rayenghanmi/RyTuneX` 5,670 star — WinUI3 + Native AOT，含 RAM cleaner 但主体是 tweaks/hardware tuning

## 二、五个事实性发现

### 1. 星数完全不奖励工程复杂度

memreduct 是 **2,591 行单体 C 文件、零测试、零 CI**，换到 11.5k star 和 192 万次下载。
MemPilot 是 698 个测试、CI 覆盖门槛、单一安全网关，0 star。
star 奖励的是「**被需要的简单**」：一键、托盘、385 KB、30 种语言。

memreduct 与 WinMemoryCleaner 的全部"智能"只有一条全局阈值（`AutoreductValue`
百分比）加一份进程排除名单。

### 2. 所有竞品停在同一个范式：全局 flush + 用户手动

- **memreduct / WinMemoryCleaner**：内存百分比越阈值 → 对**全机**执行
  `NtSetSystemInformation` 系列（WMC 8 个区域，我们 9 个，基本同源）。
- **systeminformer**：不替用户做决策，把进程解剖给专家（内核驱动、ETW、堆栈、HANDLE 枚举）。
- **winutil / optimizer**：一次性 tweaks，无常驻引擎。

**没有一家在做「谁该被处置」的持续判定。**

### 3. 竞品里没有「commit」这个概念

两个纯内存工具的 README 通篇只谈 physical / standby / working set，**没有一个字提
committed bytes**。而实测（1,392 样本 / 9 天）：物理 <4 GB 只占 3.2%，commit ≥90%
占 11.2%——**真正的 OOM 瓶颈竞品根本没在解决**。

这是技术上最有含量、也最容易被外部验证的一条。

### 4. 分发的鸿沟比代码的鸿沟大一个数量级

| | 签名 | 体积 | 自动更新 | 语言 | 安装器 | 下载量 |
|---|---|---|---|---|---|---|
| memreduct | GPG 签名 | 385 KB | 有 | **30** | 有 | 192 万 |
| WinMemoryCleaner | SignPath（免费 OSS 证书） | 471 KB 单 exe | 有（24h） | **29** | 有 | 460 万 |
| optimizer | 有 | 2.9 MB | 有 | **24** | 有 | 1.26 万/版 |
| Winhance | 有 | 85 MB | 有 | 多 | 有 | 90 万（峰值版） |
| **MemPilot** | **无** | 173 KB + 需 runtime / 62 MB 自包含 | **无** | **2** | **无** | **3–5** |

我们的 0 star / 5 下载；winget **从未提交**（不是"审核中"）。
这一栏的差距不是产品能力，是**用户敢不敢装**。

### 5. 我们的工程纪律在同类里断层第一，但用户看不见

698 用例 vs memreduct 0 / optimizer 0 / WMC 339。
WMC 是唯一工程可观的竞品，且它把力气花在**分发链路**（SignPath、winget 自动化、
release.yml）而不是决策正确性上。

## 三、我们的优势

### 结构性优势（竞品因范式不同不会做）

1. **处置决策 + 可归还闭环**。`lease`：提前要内存、返回实际释放量、事后全部复原。
   竞品最近似的是 WMC 的进程排除名单——**名字匹配**，不是语义。
2. **物理 vs commit 双通道建模**，并坚持在 UI 与文案里不混淆。
   唯一能正面反驳「又一个 snake oil」的技术立场。
3. **面向 Agent 的一等公民接口**：`--mcp`（3 工具）、lease HTTP API、
   `--metrics --json`（schemaVersion 契约、不可用写 null）。
   GitHub 上唯一相关的 memreduct-mcp 只有 2 star 且只是"按热键清一下"。
4. **事故换来的安全治理**：`DisposalGuard` 单一网关、13 种拒绝原因、游戏态收紧
   （窗口 0 / CPU<1% / IO<256KB/s，上限 5）、WASAPI 音频豁免、前台豁免、
   `(pid,startTime)` 复检、fail-safe 枚举。竞品的安全模型只有"排除名单"。

### 工程优势

5. **可审计性**：`decisions.json` 5,000 条 + 受保护配额、`audit.json`、源码级守卫。
   竞品没有一个能回答"你刚才为什么动了我的进程"。
6. **识别深度**：WinVerifyTrust 真实签名校验、Steam 库解析、注册表卸载证据、
   服务/启动项/计划任务成员关系；未知进程**永不自作主张**。
7. **垃圾证据引擎**四轴 + Tier A/B 结构证据 + 数据不足记 Unknown。竞品无「垃圾」概念。

## 四、我们的劣势（按杀伤力排序）

### 致命级

1. **无代码签名 → 无信任起点**。竞品全员有签名；WMC 明确记录了拿 SignPath 免费证书的过程。
2. **分发渠道为零**：winget 从未提交、无自动更新、无安装器 → **没有任何留存机制**。
3. **体积/运行时门槛**：385 KB vs 173 KB+Runtime 或 62 MB。托盘常驻类工具对此极度敏感。
   注意：**WPF 不支持 Native AOT / trimming**，所以不能照搬 RyTuneX 的 AOT 方案。

### 重要级

4. **国际化 2 种 vs 24–30 种**。而我们的叙事（AI/游戏/开发三栖）恰恰在英日韩德市场最成立。
5. **基础体感项缺失**：自动更新、全局热键、紧凑模式、托盘图标自定义、安装器、开机启动。
6. **从未对外发布可验证数据**：README 的 1,392 样本是自测自述；竞品有社区、Discord、
   issue 区、视频评测。技术公信力需要第三方复现。

### 次要级

7. **无内核/驱动 → 受保护进程不可见**（刻意取舍，**不建议追**）。
8. **UI 观感**：WPF 自绘 vs WinUI3 + Mica。功能密度我们更高，第一眼质感我们更低。
9. **实现错配**：`CleanCombinedPageList()` 实调 `MemoryPurgeStandbyList`，与 StandbyList 重复
   （真正的页合并列表在 `CleanCombinedMemory()`，class 130）。已在 v0.33 D5 修复。

## 五、结论

竞品的高星证明**这个人群存在且巨大**，也证明**星数奖励简单**。

结合既定商业判断（C 端不可行、B 端 3–10 家是唯一路径）：

> **不要为了 star 去和 memreduct 比「简单」，而要把「可审计的内存调度」做成
> 专业/B 端市场的信任资产。** 分发层必须补（B 端采购也会看能否正规安装、能否自动更新）；
> benchmark + Agent 生态才是真正拉开学距的地方。

## 数据来源（可复现）

```bash
gh api "repos/<owner>/<repo>" --jq '{stars:.stargazers_count,forks:.forks_count,lang:.language,license:.license.spdx_id,created:.created_at}'
gh api "repos/<owner>/<repo>/releases?per_page=3" --jq '[.[]|{tag:.tag_name,dl:([.assets[].download_count]|add//0)}]'
gh api "repos/<owner>/<repo>/contributors?per_page=1&anon=1" -i | grep -i '^link:'   # 贡献者数
gh api "search/issues?q=repo:microsoft/winget-pkgs+MemPilot+is:pr" --jq '.total_count'
```

本仓库规模：

```bash
find src -name "*.cs" -o -name "*.xaml" | xargs wc -l | tail -1     # 31,148 (src 总计)
find tests -name "*.cs" | xargs wc -l | tail -1                     # 11,826
grep -rho "\[Fact\]\|\[Theory\]" tests --include=*.cs | sort | uniq -c   # 662 / 36
```

注：`src` 总数含 `bin/obj` 生成文件，纯手写约 22.3k 行 + 3.4k XAML。
