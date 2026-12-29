# MemPilot 中长期路线（v0.33 起）

> 依据：2026-12-04 对 GitHub 同类项目的高星 TOP5 深度对比（`docs/archive/COMPETITIVE-REVIEW-2026-12-04.md`）。
> 本文件是**执行计划**，不是愿望清单：每项都有验收标准，未达标不算完成。

## 一句话结论

产品能力已领先竞品一个范式（进程级判决 + 可归还租约 + commit 建模 + Agent 接口），
**接下来的瓶颈不是功能，是「用户能否信任并装上」**。所以 v0.33 起的主线是分发与可信化。

## 事实基线（2026-12-22 核查，勿凭印象）

| 项 | 真实状态 | 来源 |
|---|---|---|
| GitHub stars / 下载量 | 未核查（本次不联网取数） | - |
| winget | **从未提交过 PR**（无 `WINGET_TOKEN`，manifest 已备） | `manifests/s/...` |
| 本地 manifest 副本 | 有，最新 `0.101.0`，但从未进入 winget-pkgs | `manifests/s/...` |
| 代码签名 | 未签名（SignPath 待办） | `docs/SIGNING.md` |
| 商业证书 | **2026-10-31 已拍板：不购买** | `docs/SIGNING.md` 末尾 |
| 自动更新 | 有（v0.33 起；v0.68 更正为**默认检查、可关闭**，只提示不自动安装） | `UpdateService` |
| 安装器 | 有（v0.42 起产出 `setup.exe`，per-user 免 UAC） | `release.yml` |
| 体积 | portable zip ~1 MB（需 .NET 10 Runtime）/ 自包含单文件 ~65 MB / Linux ELF ~39 MB | `release.yml` 产物 |
| 多语言 | 6（en/zh 各 1654 键；ja/ko/de/ru 各 44 键，部分翻译） | `src/MemPilot.App/Resources/Strings.*.xaml` |
| 测试 | 见最新 CHANGELOG 或 CI 运行（本文件不写死数字） | `tests/` |
| 依赖 | portable 需 .NET 10 Desktop Runtime；自包含包无需 | `csproj` |



> 2026-12-22 复核开放问题：audit.json 消失原因、游戏断连归属、挂起账本口径仍缺现场数据（待验证/证据不足）；
> SignPath 仍待申请；`check-runtime.ps1` 编码已解决。
>
> 2026-12-28 专项窗口（负责人已批准，开发与本地提交已完成）：v0.99.0 租约核心改革（三域地基）→
> v0.100.0 三域资源治理/第三方监管/方法论 → v0.101.0 Linux 节点 AMD GPU/算力机共管/真实 Linux 验证；
> 码头 v0.154.0 默认租约标准与新项目接入自动化；20 项目逐项切换已完成。详见 `docs/PLAN-v0.99.0.md`、
> `docs/PLAN-v0.100.0.md`、`docs/PLAN-v0.101.0.md`、`docs/PLAN-E-LEASE-ROLLOUT.md`、`docs/RESOURCE-METHODOLOGY.md` 与 `HANDOFF.md`。
> 2026-12-28 专项窗口：A–E 已完成并随 **v0.101.0** 发布（审批 `AR-20261228-0002-43aa`）；后续按
> `docs/ROADMAP-v0.102-plus.md` 推进。
>
> 2026-12-29 方向修订（负责人）：自用优先 → 开源 → 自然外溢；后续按 `docs/ROADMAP-v0.102-plus.md`
> （v0.102.0–v0.107.0）执行，本文件作为 2026-12-04 以来的历史基线保留。

## 五条取舍判据（后续一切需求按此排序）

1. 阻断第一次安装的 → **P0**
2. 能被第三方外部验证的 → **P1**
3. 放大 lease / commit / agent 护城河的 → **P1**
4. 仅对齐竞品体感的 → **P2**，攒批做
5. 需要内核驱动或更换 UI 框架的 → **不做**，除非有 B 端客户付费明确要求

## 明确不做（写死，避免反复讨论）

| 不做 | 理由 |
|---|---|
| 内核驱动 / 受保护进程深度可见 | 与「无驱动、安全优先」的既定取舍冲突；systeminformer 是不同赛道 |
| 追逐 tweaks 数量（对齐 winutil/optimizer） | 会把产品稀释成「又一个优化器」，放弃唯一护城河 |
| 更换 UI 框架（WinUI3 迁移） | 为观感付出全部 UI 重写成本；WPF 也不支持 Native AOT / trimming |
| 暗色模式 | 已拍板不做 |
| 购买商业代码签名证书 | 2026-10-31 既定决策 |

---

## 版本规划

同一时间只允许 **一条主线 + 一条副线**（单人 + AI 的并行上限）。

| 版本 | 主题 | 主线 | 副线 |
|---|---|---|---|
| **v0.33** | 分发可信化 | winget 首次提交 / 自动更新 / 安装器 / 体积与 runtime | 修 P2 缺陷 + 文档更正 |
| **v0.34** | 公信力资产 | 可复现 benchmark / `audit export` / SignPath 落地 | 真实用户试用 1–2 家 |
| **v0.35** | 体感补齐 | 热键 / 紧凑模式 / 托盘图标 | 国际化 6 种 + 日志文案模板化 |
| **v0.36+** | 生态与 B 端 | MCP registry / skill 分发 / 场景 demo | 团队功能（Open Core 边界） |
| **v0.45–v0.49** | 复盘落地（5 个阶段，统一发布 v0.49.0） | 发布链一致性 / 守卫可信性 / 判据单点 / 取证加固 / 文档收尾 | 见 `RETRO-2026-12-09.md` |
| **v0.50–v0.53** | 垃圾识别与处置优化（4 个版本，统一发布 v0.53.0） | 判定统一 / 启动项全景与可逆禁用 / 开机分级处置（影子先行）/ 语料闭环与遗留 daemon | 见 `archive/PLAN-v0.50.0.md`…`PLAN-v0.53.0.md` |
| **v0.55–v0.59** | 产品打磨（5 个阶段，统一发布 v0.59.0） | 更新体验 / 开机清理可用化 / 租约 API / 标定基础设施 / 通知收敛 | 见 `PLAN-v0.55-0.59.0.md` |
| **v0.60–v0.70** | 已发布（v0.68.0、v0.69.0、v0.70.0） | 项目资源账本与多租约 / 门禁与版本一致性 / 执行手册 A01–A06 / 隐私与默认值口径 | 见 `CHANGELOG.md` |
| **v0.71** | 码头项目观测与评级（只读） | 外部项目清单 + 归属/观测/评级 / `projects` CLI / 项目页可视化 | 见 `PLAN-v0.71.0.md` |
| **v0.72–v0.73** | 项目观测深化 | 项目身份统一 + 项目感知租约（v0.72.0） / 占用历史、趋势、详情与超预算提示（v0.73.0） | 见 `PLAN-v0.72.0.md`、`PLAN-v0.73.0.md` |
| **v0.74** | 项目观测二期 | 跨项目 24h 总览（项目页 + 历史页） / 超预算告警收敛（每次一次 + 静默时段） | 见 `PLAN-v0.74.0.md` |
| **v0.75** | 项目处置第一步 | 项目页显式强制结束归属进程（L4，双确认 + 安全网关） / 并行 Linux cgroup 只读 spike | 见 `PLAN-v0.75.0.md`、`spike-linux-cgroup-2026-12-21.md` |
| **v0.76** | 统一占用账本 | 码头项目 + 主流软件应用族（主页「谁在占内存」升级、download-guard 只读身份目录、可展开/一键结束） | 见 `PLAN-v0.76.0.md` |
| **v0.77** | 网络可见性 | 24h 趋势（既有 `history/net-*.jsonl`）/ 结构化异常事件 / 按对象连接归属（IPv4 实时，不落盘）；复盘前置小修（首 tick 顺序、ROADMAP 守卫、维护说明） | 见 `PLAN-v0.77.0.md` |
| **v0.78** | 本体收口 | v0.77 遗留修复 / 隐藏页开关（#11）/ 审计日志双语第一切片（#9）/ `DailyJsonl` 与 `SelfCostRecorder` 测试（#10）/ 清单自动刷新（B7）/ 依赖升级 | 见 `PLAN-v0.78.0.md` |
| **v0.79** | Linux 算力机 L1 | `mempilot` CLI（`run`/`status`/`sessions`/`doctor`/`daemon`，即 mempilotd）+ cgroup v2 会话 scope / 会话与峰值记录 / CLI + JSON；Linux 自包含二进制作为第 5 个 Release 资产（仅 CLI/JSON，无可视化） | 见 `PLAN-v0.79.0.md`、`LINUX-NODE.md` |
| **v0.80** | Linux 算力机 L2 | 策略组 / 优先级 / 冻结与自动恢复（CLI/JSON；可视化延后） | 见 `PLAN-v0.80.0.md`、`LINUX-NODE.md` |
| **v0.81** | Linux 算力机可视化与远程控制 | `mempilot web` 内嵌看板 + HTTP API（默认回环，可选远程 + token）+ Windows「算力节点」页（远程观测、策略组冻结/解冻） | 见 `PLAN-v0.81.0.md`、`LINUX-NODE.md` |
| **v0.82** | 复盘整改（v0.79–v0.81） | 文档债清零 / 守卫固化 / 技术债清理（不新增功能） | 见 `PLAN-v0.82.0.md` |
| **v0.83** | issue #9 收口 | 审计与引擎自由文本 i18n：全部审计写入点 Code/Args、`#Key` 二级模板、Guard/Resume 结构化、RedactedReport Code 优先 | 见 `PLAN-v0.83.0.md`、`I18N.md` |
| **v0.84** | 安全收紧 | 处置集合冻结（确认集合=执行集合）/ 归族只信验证签名 / Node 默认不碰非自有 scope / web 写失败 409 与请求防护；Linux 节点线修完 P0 后冻结 | 见 `PLAN-v0.84.0.md` |
| **v0.85** | 工程与事实修复 | 计算式文档守卫 / i18n 残留结构化 / 测试与 CI 门禁加严 / 注毒加固 / 发布失败恢复清单（无新功能） | 见 `PLAN-v0.85.0.md` |
| **v0.86** | 体感与噪声 | 自身开销报表 / 界面状态如实化（null、告警开关、只读禁用、停轮询、读失败区分、静默时段提示）/ Node 契约小修 / 数据目录占用与安全清理 | 见 `PLAN-v0.86.0.md` |
| **v0.87** | 止血（12-23 复盘 P0） | 通用运行时族整族 L4 收口 / 发布与 CI 影子守卫修复（签名口令与退出码、paths-ignore、verify-release 哈希、注毒 -RequireMatch）/ 文档事实修正 + DocsGuard 扩展 | 见 `PLAN-v0.87.0.md` |
| **v0.88** | 收尾 | 结束执行时刻 live 快照与逐项结果 / Node 写防护边界与策略失败路径 / 脱敏显式映射与决策 Args 守卫 / 数据目录按文件名日期清理 / winget 级联与 release locked-mode / 页面状态收敛与主页归因 / 术语外露修正 | 见 `PLAN-v0.88.0.md` |
| **v0.88.1** | 补丁 | 修复 v0.88.0 执行时刻重新枚举快照未分类导致项目/占用 L4 被安全网关以 Category 拒绝（同身份合并上一 tick 分类字段）+ 3 条单测 + 注毒 | 见 `PLAN-v0.88.1.md` |
| **v0.89.0** | 程序管理 I | 可清理空态遮挡修复 + `CollEmpty` 审计 / 自有项目（按 exe 路径·目录，独立归属，排除清理与自动处置）/ 项目页双分区「本地项目 / 第三方应用」 | 见 `PLAN-v0.89.0.md`、`REVIEW-2026-12-24.md` |
| **v0.90.0** | 程序管理 II | 程序总览：已安装软件清单（programs.json 成页）/ Windows 服务只读盘点 / 启动项增强（来源·影响·恢复账本）/ 分类与归属统一 | 见 `REVIEW-2026-12-24.md` |
| **v0.91.0** | 程序管理 III | 按应用/项目的保护·白名单·自动清理偏好·预算策略；策略命中说明；自动处置边界与手动复核统一 | 见 `PLAN-v0.91.0.md`、`REVIEW-2026-12-24.md` |
| **v0.92.0** | 租约 I：并发与排队 | 服务端队列（等待/超时/取消）、优先级/可让位、幂等键、状态机 queued→reserving→active、`/api/queue` | 见 `REVIEW-2026-12-24.md` |
| **v0.93.0** | 租约 II：硬保障与证据 | plan→申请→实测→归还→恢复 验证链；失败/回滚/过期语义与审计；结构化 relief；租约账本导出；项目/应用级预算 | 见 `REVIEW-2026-12-24.md` |
| **v0.94.0** | 租约 III：Agent 接入与事件 | SSE/游标事件流、生命周期通知、CLI/MCP/SDK 完整化、统一 Lease/Task/Resource schema（为跨机打底） | 见 `PLAN-v0.94.0.md`、`REVIEW-2026-12-24.md` |
| **v0.95.0** | Linux I：单机可靠 | daemon 自恢复/健康检查、日志轮转、配置化、安装/升级/卸载脚本、doctor 增强 | 见 `PLAN-v0.95.0.md`、`REVIEW-2026-12-24.md` |
| **v0.96.0** | Linux II：任务提交与限额 | 后台作业提交/查询/取消/历史、内存/CPU/pids 限额、会话回放、`mempilot jobs` | 见 `PLAN-v0.96.0.md`、`REVIEW-2026-12-24.md` |
| **v0.97.0** | Linux III：多机与远程管理 | 多节点注册/聚合、Windows 多节点看板、手动远程操作（不自动调度）、统一 node API、安全选项 | 见 `PLAN-v0.97.0.md`、`REVIEW-2026-12-24.md` |
| **v0.98.0** | Linux IV：GPU 与深度隔离 | GPU 观测/限额、cgroup 更深 controller/隔离、为控制面预留 | 见 `PLAN-v0.98.0.md`、`REVIEW-2026-12-24.md` |
| *v0.99+* | *跨机控制面（可选、后置）* | *轻量 Coordinator：节点注册/心跳/任务派发/租约排队（独立进程或交给码头编排）* | 见 `REVIEW-2026-12-24.md` |
| **并行 spike** | ETW 逐进程流量 | 只读元数据、默认关闭、游戏时自动停（需管理员；不阻塞主线） | 2026-12-22 spike 完成：技术可行，但逐进程归属在代理/VPN 下不可靠、loopback 不计入，暂不产品化；见 `spike-etw-traffic-2026-12-22.md` |

---

## 开放问题（2026-12-09 复盘）

这些需要真机现场或你的决定，代码侧只做了机制加固：

| 问题 | 需谁决定 | 现状 |
|---|---|---|
| audit.json 消失的真正原因 | 用户/维护者 | 已加侧车大小/hash 校验；旧文件无法恢复。2026-12-11：代码中唯一删除路径是 `/reset`（`App.xaml.cs:177-181`），USN 记录已滚掉 → **待验证** |
| 游戏断连是否由 MemPilot 造成 | 用户/维护者 | `network export` 可打包现场；3ccbb3f 只证明了"自己切断网络"这一条。2026-12-11：仓库内无现场数据 → **待验证** |
| 挂起账本口径（3 个 vs 8 个） | 维护者 | `tools/suspend-pairing.ps1` 可对真实 audit 重跑。2026-12-11：修了它在 PS 5.1 下的 `List + List` 崩溃；本机 audit 无挂起记录，`paired=0 unpaired=0` → **证据不足** |
| 签名 / SignPath | 用户 | 本轮不碰；需要证书材料。2026-12-11：维持不购商业证书，现状为 `SIGN_ENABLED` + PFX，SignPath 待申请 |
| `check-runtime.ps1` 的编码 | 维护者 | 已改回纯 ASCII。2026-12-11 实测 0 行非 ASCII → **已解决** |

---

## v0.33 分发可信化

**目标**：一个陌生人在干净 Windows 上 3 步装好；老用户能收到更新并成功升级。
**不夹带任何新功能。**

> **状态（2026-12-04）：代码已完成，待发布审批。**
> 提交 `7419709`（D5 修复，EV-20261204-001）、`0ed3b6a`（D1–D4 + D6，EV-20261204-002），
> 893 测试全绿（原 835）。剩余动作：走码头审批链发版 → 重新生成 0.33.0 manifest 的真实
> hash → 向 microsoft/winget-pkgs 提首个 PR → 配置 `WINGET_TOKEN` 让后续自动跟进。

### D1 — winget 首次提交（P0）

事实修正：不是「追平版本」，是**从零提交**。本地 `manifests/` 最新只到 `0.26.0`。

步骤：

1. 补齐 `0.33.0` 的三件套 manifest（version / installer / locale.en-US + locale.zh-CN），
   schema 升到 1.10.0（winget-pkgs 现行要求），hash 用发布后的真实资产算。
2. 向 `microsoft/winget-pkgs` fork + 提 PR（`wingetcreate` 或有序列化工具均可）。
3. 加 `.github/workflows/winget.yml`：新 release 发布后自动用 `wingetcreate update` 向
   winget-pkgs 提 PR（对标 WinMemoryCleaner 的 `winget.yml`）。需要 `WINGET_TOKEN`（PAT）。

验收：
- `winget install ShuiQiongChuYunQiShi.MemPilot` 在干净机器上装到当前版本。
- 下一次发版后，winget PR 由 CI 自动创建。

风险：**winget-pkgs 审核不强制要求签名**（见 `SIGNING.md`），所以不必等签名。
但未签名包首次安装仍会撞 SmartScreen，这不是 winget 能解决的，属 D4 范畴。

### D2 — 自动更新（P0）

状态机边界（先设计，再实现）：

| 场景 | 行为 |
|---|---|
| 检查频率 | 启动后 + 每 24 h 一次；离线静默失败，不弹窗 |
| 发现新版本 | 托盘一次性提示（复用 `NotificationPolicy` 的去重），不自动下载 |
| 用户同意 | 下载到 `%LOCALAPPDATA%\MemPilot\update\` |
| 校验 | **必须**校验 `SHA256SUMS.txt`，不匹配即删除并报错 |
| 替换 | 正在运行的 exe 不能自替换 → 写 pending 标记，退出时由独立小进程替换后重启 |
| 失败 | 保留旧版本可运行；错误写 `decisions.json`，不静默 |
| 降级 | 拒绝安装比当前版本低的包（防降级攻击） |

验收：从 0.32 → 0.33 全程无手动下载，校验失败时旧版本仍可用。
**不做** delta 更新、不做后台常驻更新进程。

### D3 — 安装器 + runtime 检测（P0）

1. Inno Setup：per-user 安装（不需要 UAC）、写 PATH、可选开机启动、卸载时可选保留
   `%APPDATA%\MemPilot`。
2. 安装/启动时检测 .NET 10 Desktop Runtime：缺失时给**明确引导**（下载链接 + 说明），
   而不是崩溃或异常框。
3. 主推 framework-dependent（173 KB）；self-contained 保留为「不想装 runtime」的备选。

验收：干净机器上安装 → 首次启动 → 卸载，注册表/PATH/启动项无残留。

### D4 — 体积与签名现状说明（P1）

- 主推包保持 framework-dependent；self-contained 已开 `EnableCompressionInSingleFile`。
- **签名不在本版解决**：SignPath 免费开源证书要求项目有可观使用量，0 star 项目大概率不合格。
  正确的顺序是「先有下载量，再申请」。本版只做：
  - 改正 README / SIGNING.md 里与事实不符的表述；
  - 把「如何自行校验 SHA256」做成首屏可见（已有，强化）。

### D5 — 修 P2 缺陷：CombinedPageList 语义重复（P0，顺手）

`NativeMemoryCleanerService.CleanCombinedPageList()` 实现为
`SetMemoryListCommand(MemoryPurgeStandbyList)`，与 `StandbyList` 项完全重复；
真正的页合并列表清理在 `CleanCombinedMemory()`（`SystemCombinePhysicalMemoryInformation=130`）。

处置：删除 `MemoryArea.CombinedPageList` 枚举项及其 UI 勾选框（保留 `CombinedMemory`），
并把 `App.xaml.cs` 的 `/combinedpagelist` 命令行参数映射到 `CombinedMemory` 或直接移除。

验收：清缓存页不再出现两个语义重复的勾选项；测试全绿。

### D6 — 文档更正（P1）

- README（中/英）修正 winget 表述；补「未签名」的准确说明。
- 新增本文件与竞品对比文档，中英双版（按既定偏好：中文为主，英文同构补充）。

---

## v0.34 公信力资产

**目标**：把「我们不是 snake oil」从自述变成别人能复现的事实。

| 交付物 | 要点 | 验收 |
|---|---|---|
| 可复现 benchmark | `benchmark/` 脚本 + 方法学文档；三组对照（memreduct / WMC / MemPilot）；测 available / committed / standby / 后续任务成败。**公开脚本、声明限制、允许反驳** | 陌生人 30 分钟内复现方向性结论 |
| `mempilot audit export` | decisions/audit JSON → 人类可读 MD/CSV（按时间/进程/拒绝原因聚合） | 非技术人能读懂「为什么动了/没动某进程」 |
| SignPath | 攒够下载量后申请；接入形态见 `docs/SIGNING.md`（已写好） | 首次运行不再显示「未知发布者」 |
| 真实用户 | 1–2 家（AI 工作站 / 游戏+开发混合） | 至少一条来自非本人的使用反馈 |

**为什么真实用户是 P1**：目前所有决策都基于自测，0 star + 5 下载 = **零外部认知**，
这是当前最大的认知风险。

## v0.35 体感补齐

1. 全局热键 + 紧凑模式 + 托盘占用率图标（颜色 / 中键触发）。
2. 国际化扩到 6 种（英→日→韩→德→法→俄），先验证转化，不一次铺 30 种。
3. `decisions.json` / `audit.json` 的**中文硬编码文案模板化**——这是国际化的硬阻塞。

## v0.36+ 生态与 B 端

- MCP registry 收录、Claude Code / Codex / ZCode skill 分发、`mem_plan` 零动作预演演示。
- agent 真实用例：ComfyUI 生成前申请内存、训练脚本、视频渲染。
- B 端：审计导出增强、多机/团队视图（**Open Core 边界只划在团队功能**，个人版永久完整）。

---

## 竞品对比要点（详细见 COMPETITIVE-REVIEW）

| 维度 | 我们 | 竞品最好水平 |
|---|---|---|
| 决策粒度 | 进程级 + 证据四轴 | 全局阈值 + 名字排除名单 |
| commit 建模 | 有（区分物理/commit） | **无一家有** |
| 可归还 | lease 挂起后全部恢复 | 无 |
| Agent 接口 | MCP + HTTP + metrics 契约 | memreduct-mcp（2 star，只有热键） |
| 可审计 | decisions/audit + 源码守卫 | 无 |
| 测试 | 698 | 339（WMC），memreduct/optimizer 为 0 |
| 分发 | 无签名/无安装器/无自动更新/2 语言 | 385 KB/有签名/30 语言/自动更新 |
