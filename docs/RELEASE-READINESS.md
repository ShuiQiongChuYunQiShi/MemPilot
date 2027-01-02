# 交付与准入检查单（v0.107.0 / A06）

> English summary: [RELEASE-READINESS.en.md](RELEASE-READINESS.en.md)
>
> 本文件只记录**可核对的事实与未完成项**；发布仍需走码头审批链（当前提交证据 + 看板批准），
> 本文件不构成发布批准。标注说明：**本次实测** = 2026-12-16、2026-12-19、2026-12-20、2026-12-21、2026-12-22 与 2026-12-28 在本机/独立测试机实际执行得到；
> **代码核查** = 读源码/配置得出；**待试机** = 尚未在测试机/隔离网络完成。

## v0.106.0 候选（2026-12-30，本地开发中；未发布）

- 范围：共享契约 + 跨机自用深化（D28–D36）：新增 `src/MemPilot.Contracts`（net10.0 共享库：
  GPU DTO/准入、Bearer 鉴权、FileRotation/JsonlRotation；Core/Node 共享，Node 删除重复定义）；
  D28 ExternalProjectLedger 补 IPv6 监听表、缺 StartTimeUtc 的 unit 不再按 PID 盲信；
  D29 RunAutoOptimize 增加全屏/游戏/AI 会话守卫并记录跳过原因；D30 PolicyStore 保存前保留 `.bak`、
  损坏自动回退，主/备都坏时 `LoadDegraded` 暂停自动处置并记录告警；D31 planner 兑现自有项目默认排除；
  D32 保留"最高优先级组永不自动冻结"语义并新增 `policy-autofreeze` doctor 告警；
  D33 rocm-smi 文本解析拒绝数字/内存行、AMD 设备记录 card 编号；D34 ServiceLeaseCoordinator 无观测 PID
  不回退、身份不可验证 fail-closed；D35 LeaseRun 解绑 Ctrl+C handler 并记录 JobObject 绑定时序边界；
  D36 补 sample-04/05、样例敏感标记扫描与 Task B 文档口径守卫。
- 验证（本地，临时/只读）：全量 `dotnet test -c Release -v q -warnaserror` → 2545 passed / 3 skipped（显式环境跳过）/ 0 failed；
  Python 工具测试 39 OK；App/Node Release `-warnaserror` 0 警告；`check-version-identity.ps1 -Candidate 0.106.0` 通过；
  `check-release-consistency.ps1` 通过；新增 15 条注毒与 4 条迁移注毒逐条 killed；全量注毒 198/198 killed
  （4 个隔离 worktree 分片并行，实测 11.2 分钟；0 survived/tool error/compile error）；版本 0.106.0 候选（无 tag/未发布）。
- 发布状态：未发布；待自用观察与负责人决定后按码头审批链发布（`v0.101.0` 仍为最新 Release）。

## v0.105.0 候选（2026-12-30，本地开发中；未发布）

- 范围：质量门禁与发布一致性（D07–D10/D21/D27、S1–S7/S10/S12/S14）：CI Test 改 Release/`-warnaserror` +
  `MEMTEST_BASH` + Python 工具测试 + Linux 节点 job；覆盖率门槛 Core 60%/Node 60%/App 35%；
  `release.yml` 测试同口径；`publish-release.ps1` 审批字段 fail-closed（缺 commit/service 拒绝）、
  打 tag 前跑发布一致性/节奏/全量注毒；`docs/release-facts.json` + `check-release-consistency.ps1` +
  `check-release-rhythm.ps1`（同日 ≤2 tag）；D09 文档矛盾修复；环境依赖测试改 `[EnvironmentFact]`
  显式 Skip；`GUARD-GUIDE.md` 类别全量同步；`OnlineLookupService` 实例级缓存；`lease-run-redirect` 注毒。
  S2/S3 码头侧跨仓项记为跨仓待办。
- 验证（本地，临时/只读）：全量 `dotnet test -c Release -v q -warnaserror` → 2528 passed / 3 skipped（显式环境跳过）/ 0 failed；
  Python 工具测试 39 OK；App/Node Release `-warnaserror` 0 警告；`check-version-identity.ps1 -Candidate 0.105.0` 通过；
  `check-release-consistency.ps1` 修复前红 7 项、修复后绿；新增 4 条注毒
  （`lease-run-redirect`/`release-approval-commit-fail-closed`/`release-consistency-released-changelog`/`release-rhythm-limit`）全部 killed；
  全量注毒 183/183 killed（4 个隔离 worktree 分片并行，实测 11.3 分钟；0 survived/tool error/compile error）；版本 0.105.0 候选（无 tag/未发布）。
- 发布状态：未发布；待自用观察与负责人决定后按码头审批链发布（`v0.101.0` 仍为最新 Release）。

## v0.104.0 候选（2026-12-30，本地开发中；未发布）

- 范围：自用体验与安全一致性（D02/D04/D22–D26 见 `docs/REVIEW-2026-12-29.md`）：Node Web 所有 `/api`
  （含 GET）校验 Host 防 DNS rebinding；L4/远程写统一确认矩阵（批量按建议级别、垃圾驻守计划、腾内存计划含 L4
  二次确认列清单；策略删除/节点冻结解冻/远程取消作业确认）；`wharf.project.json` 纳入版本库；设置页即时项说明 +
  未保存脏状态 + 离开提醒；租约页 CLI 示例/API 设置入口；反馈页拆出默认隐藏组；节点页设置直达与只读 GPU 租约卡；
  策略表单提示置顶；修英文界面中文泄漏（画像/时段提醒/迷你条/更新气泡与下载错误/反馈计数/补 `Process_PathMissing`）；
  最小宽 1120 + 弹性列 + 趋势图自适应 + 模式芯片换行 + 租约列收紧/ToolTip；对比度 ≥4.5:1；图标按钮可访问名称与
  ToolTip 修正；页面标题统一；`ProjectHistoryTests` 跨午夜夹具修复。
- 验证（本地，临时/只读）：全量 `dotnet test -c Release -v q -warnaserror` → 2519 passed / 0 failed / 0 skipped；
  App/Node Release `-warnaserror` 0 警告；`check-version-identity.ps1 -Candidate 0.104.0` 通过；
  新增 7 条注毒 + 更新 1 条全部 killed（`node-web-get-host-check`/`confirm-batch-l4-second`/`settings-leave-prompt`/
  `feedback-page-visible`/`habit-describe-i18n`/`app-contrast-textmuted`/`node-gpu-leases-endpoint`/
  `node-write-guard-before-body`）；截图 `docs/screenshots/{zh,en}/{home,processes}.png` 由 0.104.0 Release 构建 +
  临时数据目录重拍（1600×975，版本 v0.104.0）；版本 0.104.0 候选（无 tag/未发布）。
- 发布状态：未发布；待自用观察与负责人决定后按码头审批链发布（`v0.101.0` 仍为最新 Release）。

## v0.103.0 候选（2026-12-29，本地开发中；未发布）

- 范围：运行时正确性（D05/D11–D20 见 `docs/REVIEW-2026-12-29.md`）：PolicyStore project id 与落盘回滚；
  ResidentEngine 阶段计数/RequestL3 冷却/AutoJunkSweep AiActive 与 L3 异步/AutoCleanup 有界并发；
  LeaseManager 锁外回调与返回快照；LeaseApiService 断连回收/SSE 槽位/常量时间 token；
  Node `jobs.lock` + 冻结账本失败回滚；GPU 租约 owner 失联 60s 收回/账本压缩；run/jobs 续期失败警告。
- 验证（本地，临时/只读）：全量 `dotnet test -c Release -v q -warnaserror` → 2500 passed / 0 failed / 0 skipped；
  App/Node Release `-warnaserror` 0 警告；`check-version-identity.ps1 -Candidate 0.103.0` 通过；
  版本 0.103.0 候选（无 tag/未发布）。
- 发布状态：未发布；待自用观察与负责人决定后按码头审批链发布（`v0.101.0` 仍为最新 Release）。

## v0.102.0 候选（2026-12-29，本地开发中；未发布）

- 范围：自用优先（`docs/ROADMAP-v0.102-plus.md`）；本候选新增只读
  `mempilot lease report [--days N] [--json] [--data-dir <dir>]`（账本+事件摘要：终态/短缺/等待续期/挂起恢复/影子/项目/发起方；
  不写文件）；20 项目 default 租约与 compute-160 升级到 0.101.x 的自用验证进行中（记录见 `docs/PLAN-v0.102.0.md`）。
- 验证（本地，临时/只读）：定向 `LeaseReportCommandTests` 3/3；全量 `dotnet test -c Release -v q -warnaserror` →
  2489 passed / 0 failed / 0 skipped；App/Node Release `-warnaserror` 0 警告；
  `check-version-identity.ps1 -Candidate 0.102.0` 通过；版本 0.102.0 候选（无 tag/未发布）。
- 发布状态：未发布；待自用观察（1–2 周）与负责人决定后按码头审批链发布（`v0.101.0` 仍为最新 Release）。

## v0.101.0 已发布（2026-12-28）

- 范围：Linux 节点 AMD GPU 观测（NVIDIA 不可用时回退 AMD sysfs，`tool=amd-sysfs`/`vendor=amd`，
  `rocm-smi --showpids` 可选并写 `processNote`）+ 节点本地 GPU 租约（`GpuLeaseStore`、
  `run`/`jobs` 新增 `--gpu-mode/--gpu-index`，shared 同项目 max、exclusive 跨项目互斥、512 MiB 预留、
  TTL/续期/释放/过期；`gpu leases` 与 `GET /api/node/gpu/leases`）+ videoai/model-hub 显式开关包装；
  新增 `docs/PLAN-v0.101.0.md`；版本 0.101.0。
- 真实验证（2026-12-28，均用临时数据目录/只读或 dummy，未加载任何模型/引擎）：
  - WSL2（root@192.168.3.240:2222）：0.101.0 二进制 `gpu --json` 明确 `available=false`（无 GPU）；
    dummy `run` 成功（exit 0，会话落盘）；GPU `run`/`jobs` 均 fail-closed（exit 1，未写租约/作业）；
    `Linger=no` 前后不变；临时目录已清理。
  - compute-160（duzejun@192.168.3.160）：AMD RX 7900 XTX `gpu --json` → `available=true`、
    `tool=amd-sysfs`、`vendor=amd`、总显存 25,753,026,560 B、`processNote="rocm-smi --showpids: no KFD processes"`；
    隔离 prefix 安装（fake systemctl）→ dummy `run` 成功 → exclusive 跨项目并发冲突被拒绝（exit 1）
    → 租约日志 active→released；真实 `upgrade-linux-node.sh` 升级到 0.101.0 后 `health.ok=true`、
    `doctor.gpu=1 device(s) via amd-sysfs`、Web API `meta` 含 `gpu-leases` / `gpu` AMD / `leases count 0`；
    真实 `uninstall-linux-node.sh` 停用并移除 unit/二进制（数据保留），随后用升级前备份恢复原 0.82.0
    二进制/unit 并使两个服务 active；清理升级过程新产生的元数据文件，临时目录已删除。
  - 未验证：真实 Linux NVIDIA 主机（本轮只做单测/夹具覆盖，按计划记为未验证）；GPU 硬显存配额仍不做。
- 计划 E 20 项目切换（2026-12-28，本地提交）：20 项目全部声明 `resources.lease.mode="default"`
  （service 60/attach true；job 50/attach false；videoai 显式 attach true 以承载引擎 GPU 租约），调整 8 个预算
  （lianghua 27904、zhishiku 2304、guiyi 1792、lookout 5632、videoai 21248 保留 GPU 13312/exclusive、
  disk-clean 3840、download-guard 1280、model-hub 12288）；专项文档同步（videoai 两路径、model-hub 双端口径、
  im-bot PLAN、navigator/taiwei 边界、zhishiku Ollama 仅观测）；19 个项目本地提交（memorytool 清单被
  `.gitignore` 忽略未强提）；exporter→`MemPilot projects --source` 21 项目核验；详见 `docs/PLAN-E-LEASE-ROLLOUT.md`。
- 笔记本 Windows 便携 L2 验证（2026-12-28，临时数据目录 + dummy，不安装/不加服务）：结果与清理证据见
  `docs/PLAN-E-LEASE-ROLLOUT.md` §6。
- 发布状态：2026-12-28 经码头审批链发布（审批 `AR-20261228-0002-43aa` / job `J-20261228-000211-950c` succeeded；
  证据 `EV-20261228-004`，2486 tests；GitHub Release `v0.101.0` 非 draft）；回执见 §37。
  v0.99.0 / v0.100.0 未单独发布，功能并入本版。

## v0.100.0 未单独发布（2026-12-28 并入 v0.101.0）

- 范围：三域资源治理与第三方监管——`ResourceGovernance` 三域汇总与 `GET /api/resources`；
  `AppIdentityCatalog`/`MultiProcessApps` 扩展 QQ 音乐/网易云/腾讯会议/抖音/剪映/Bilibili；
  `PolicyRule.PressureAction`（inherit/none/trim/suspend/close）与 `Source`；统一
  `ResourcePolicyReliefPlanner` 接入 `ResidentEngine.Pressure` 与 `LeaseHardPlanner`/`LeasePlanner`；
  只读预检 `ResourcePrecheck` + `mempilot resources precheck [--json] [--apply]` + 项目页预检卡片；
  新增 `mempilot policy set|list`、策略页压力动作/来源控件；`docs/RESOURCE-METHODOLOGY{,.en}.md`
  与 `docs/PLAN-v0.100.0.md`；en/zh 1608 键；版本 0.100.0。
- 验证（本地，临时数据目录）：全量 `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --nologo`
  通过（具体数量见 PLAN-v0.100.0 实施记录与提交信息）；App/Core Release `-warnaserror` 0 警告；
  新增 20 条注毒全部 killed；Python 工具测试通过；未触碰真实 `%APPDATA%`；
  未开 linger/未用 sudo；未改已发布 tag/Release；**未 push、未发布**。
- 发布状态：未单独发布；按负责人 2026-12-28 指示延后至全部计划完成，功能随最终版本 v0.101.0 统一发布
  （本版无独立 tag/Release；v0.101.0 审批 `AR-20261228-0002-43aa` / job `J-20261228-000211-950c` succeeded）。
- 未验证：真实 GPU 准入在无 GPU/多 GPU 主机上的端到端行为（单测用注入快照覆盖 fail-closed/多卡规则）；
  真实 `serviceAttach` 项目联调与码头默认租约（D 计划）；其余真实硬件项沿用历史标注。

## v0.99.0 未单独发布（2026-12-28 并入 v0.101.0）

- 范围：租约核心改革（三域地基）——`ResourceDomain`（system/third_party/project）、CPU/GPU 多维准入、
  `JobObject` 硬件内存/CPU 硬限、服务租约与 `lease check/attach`、影子租约（`/api/shadows` + `shadow.*` 事件）、
  策略/项目/应用优先级与排序、UI 优先级列与 P20/P50/P80 快捷调级；文档与版本 0.99.0。详见 `docs/PLAN-v0.99.0.md`。
- 验证（本地，临时数据目录）：全量 `dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --nologo`
  通过（具体数量见 PLAN-v0.99.0 实施记录与提交信息）；App/Core Release `-warnaserror` 0 警告；
  新增 15 条注毒全部 killed；Python 工具测试通过；未触碰真实 `%APPDATA%`；
  未开 linger/未用 sudo；未改已发布 tag/Release；**未 push、未发布**。
- 发布状态：未单独发布；按负责人 2026-12-28 指示延后至全部计划完成，功能随最终版本 v0.101.0 统一发布
  （早先 v0.99.0 预检失败 job 与活动版本已 `version abandon` 归档，无独立 tag/Release）。
- 未验证：真实 GPU 准入在无 GPU/多 GPU 主机上的端到端行为（单测用注入快照覆盖 fail-closed/多卡规则）；
  真实 `serviceAttach` 项目联调与码头默认租约（D 计划）；其余真实硬件项沿用历史标注。


## 1. 产物清单（v0.101.0，2026-12-28 发布；只读核对 GitHub Release + 本机安装文件）

| 产物 | 大小 (字节) | SHA-256 | 来源 | 签名状态 | 适用安装方式 | 证据类别 |
|---|---|---|---|---|---|---|
| `MemPilot-0.101.0-setup.exe` | 60,566,777 | `74a8052a6a4f83ad45890c10d7e8ae69887085c912654f88bdf9aa0b63809784` | GitHub Release `v0.101.0`（release workflow run 52308392995 success；winget workflow 52309053982 success（未配 WINGET_TOKEN，按设计跳过提交）；CI 52307808585 success；审批 `AR-20261228-0002-43aa` / job `J-20261228-000211-950c` succeeded；证据 `EV-20261228-004`，2486 tests） | 未签名（`NotSigned`；`SIGN_ENABLED` 未启用） | 按用户安装（`PrivilegesRequired=lowest`，不弹 UAC）→ `%LOCALAPPDATA%\Programs\MemPilot`；运行时不需另装 .NET | 实测（Release API / 清单）+ 代码核查（iss） |
| `MemPilot-0.101.0-portable.zip` | 1,362,210 | `a966c7ac8bd8d1010305e2d982c76faf54f604b547762a371cf9f00354a0c723` | 同上 | zip 本身不可 Authenticode 签名；内部 exe 未签名 | 解压运行，需 .NET 10 Desktop Runtime | 实测 + 代码核查 |
| `MemPilot-0.101.0-win-x64.exe` | 65,643,083 | `93386d71db62c7437a8b0cd6e472b0cf9a0283c16ca3db02342ad36c82c6a50a` | 同上 | 未签名（`NotSigned`） | 自包含单文件，无需运行时 | 实测（Release API + 本机文件） |
| `MemPilot-0.101.0-linux-x64` | 39,412,997 | `22d09c9ccd8ffd3ad30156a78b4fa5103dfd71fc58d253c6c57ff5d37750616d` | 同上 | 未签名（Linux ELF） | 自包含单文件，无需 .NET 运行时；`chmod +x` 后作 `mempilot` 使用（CLI/JSON + web 看板 + 安装/升级/卸载脚本，见 `docs/LINUX-NODE.md`） | 实测（Release API / SHA256SUMS）；compute-160 已用 0.101.0 验证（隔离 prefix 升级→健康检查→卸载并恢复原 0.82.0） |
| `SHA256SUMS.txt` | 381 | `f65e9cf473f81692d50079b0e249b0b9ec6664b838af89d9c7c1f3260c494387` | 同上 | 纯文本，不签名 | 用于校验下载完整性；**哈希不等于签名/发布者身份** | 实测 |

本机安装副本（`%LOCALAPPDATA%\Programs\MemPilot\MemPilot.exe`）**本次实测（已替换为 0.101.0）**：
`FileVersion=0.101.0.0`、`ProductVersion=0.101.0+ce5e4653d7412c0692c2f4eb8e4d2b5e88fc7b34`、
SHA-256 与 Release 的 `win-x64.exe` 一致（`93386d71…c86a50a`）、签名状态 `NotSigned`；
旧版 0.98.0 已备份为 `MemPilot.exe.0.98.0.bak`（sha256 `0e8fdac1…d1a97d7c5`）；`--version` = `0.101.0`，
`--minimized` 运行中（pid 25216，lease API 127.0.0.1:52717 监听，crash.log 无新增）；安装版 `wharf run memorytool`
默认租约包装实测子进程输出透传（`lease-pass-0101` 进入 `keyLines`）。
Linux（compute-160）：验证期间升级到 0.101.0（AMD RX 7900 XTX 观测、GPU 租约、健康检查）后按计划卸载并恢复原 0.82.0，节点最终保持 0.82.0。
winget/scoop manifest 已更新到 0.101.0，`check-winget-manifest.ps1 -Version v0.101.0` 通过；
winget workflow 已由 release job 显式 dispatch（`52309053982` success；未配置 `WINGET_TOKEN` 按设计跳过提交 PR）。
v0.98.0 的实测产物清单/哈希与发布链编号见 §36 回执；v0.101.0 的完整发布回执见 §37。


## 2. SignPath 适用性与签名计划

- 代码核查（`docs/SIGNING.md`，2026-12-04 核实条款）：Apache-2.0 无商业双许可、公开仓库持续维护、
  已有 release、无专有组件、公开隐私政策与签名政策、定义了 Author/Reviewer/Approver 角色 →
  符合所记录的 SignPath 免费开源签名条件，**申请已备好材料但尚未提交/获批**（未验证审批结果）。
- 当前没有任何专有扩展或双授权计划；若未来引入，需**单独复核**签名渠道与成本，不能默认沿用开源免费签名。
- 现状：release workflow 的自签步骤默认关闭（`SIGN_ENABLED` 未配置），签名仅用于本机开发验证，
  不能解决"他人机器信任"。签名后的 `SHA256SUMS` 必须在签名之后计算（代码核查 workflow 顺序）。

## 3. 安装 / 卸载 / 重置 / 回滚说明与状态

| 项目 | 说明 | 状态 |
|---|---|---|
| 下载来源 | GitHub Releases（`ShuiQiongChuYunQiShi/MemPilot`）；winget 未上架 | 实测（Release API）；winget 未上架 — 文档标注 |
| 版本/哈希核对 | `(Get-FileHash ... -Algorithm SHA256).Hash.ToLower()` 对照 `SHA256SUMS.txt` | 实测（本机安装文件与 release 资产一致） |
| 签名核对 | `Get-AuthenticodeSignature` 期望 `NotSigned`（声明即未签名）；签名接入后应期望 `Valid` | 实测 |
| 权限 | 安装器按用户安装（`PrivilegesRequired=lowest`，不弹 UAC）；提权相关功能（清备用列表）需管理员权限 | 代码核查（iss / 源码）；普通账号安装 **本次实测**（2026-12-16 临时标准账号 / 2026-12-19 测试机按用户模式） |
| 网络行为 | 更新检查默认开（24h 最多一次，可关且立即生效）；在线查询默认关（无端点不发）；网络健康采样默认开（约 15s 采样 + 每帧对本机默认网关一次 ICMP ping，可关）；租约 API 仅 127.0.0.1 | 代码核查 + **本次实测**（2026-12-19 测试机：关闭更新检查后 45 秒内进程 0 个 TCP 连接；开启后仅 1 个到 `api.github.com:443` 的连接）。ICMP 网关 ping 已写入 PRIVACY/DATA-DICTIONARY 并可在设置页关闭；完整 ISOLATED 网络 + ICMP 抓包仍待外部 |
| 数据位置与重置 | 见 [DATA-DICTIONARY.md](DATA-DICTIONARY.md)：`/reset` 只删 `config.json`/`feedback.json`/`audit.json`；卸载不删数据；彻底清理前先核对 `suspended.json` 未结恢复义务 | `/reset` 无确认框、执行后弹逐项结果：**本次实测**（2026-12-19 测试机：只删 3 份文件，`decisions.json`/`suspended.json`/`behavior.json`/`programs.json`/`lease-token.txt`/`history/`/`archive/` 均保留，弹窗为本地化中文）；卸载数据保留：**本次实测**（见下） |
| 安装/重装/升级/回退/卸载 | 临时标准用户（`New-LocalUser` + `Start-Process -Credential`，非管理员）静默安装 v0.59.0 → 重装 v0.59.0 → 升级 v0.68.0 → 回退安装 v0.59.0 → 静默卸载：程序目录/版本按预期（`--version` 0.59.0 / 0.68.0 / 0.59.0），卸载后安装目录移除、`%APPDATA%\MemPilot` 下 `config.json`/`decisions.json`/`suspended.json` 保留；安装器 v0.69.0 由本机 ISCC 编译通过（卸载改为默认不勾选的数据删除复选框）。2026-12-19 测试机（管理员账号按用户模式）：v0.59.0 → v0.69.0 静默升级，新版卸载器自定义窗体、复选框默认未勾选、完成提示后安装目录移除且 `%APPDATA%\MemPilot` 全量保留 | **本次实测**（临时账号已于验证后删除；测试机验证目录/数据/安装目录已清理，未触碰本机真实安装/运行中进程/用户数据） |
| 升级失败回滚 | 自替换脚本 `move 当前 exe → .old → copy 新 exe → 失败 move 回`（`UpdateInstaller`）；无 `taskkill` | **本次实测**（2026-12-19 用产品真实生成的 `apply-update.cmd`：源缺失 → exit 2 且目标还原 OLD；目标被独占锁 → exit 2 且保持 OLD、源已删；成功路径 → exit 0 替换 NEW、`.old` 保留 OLD、源已删） |
| 旧挂起记录 | `suspended.json` 旧记录加载时迁移（intent→pending-verify；`restore-claimed` 无动作标记→suspended 接管、已开始动作→pending-verify），不静默丢弃 | **本次实测**（2026-12-19 测试机：v0.59.0 种子 4 条旧记录 → 升级 v0.69.0 → 启动；4 条按预期迁移，`diag.log` 含 `takeover` 与 `restore-unknown`） |
| 启动项重复操作与用户自改值 | 首次原值不覆盖；恢复冲突/待同步如实显示（`StartupActionLedger`，v0.68.0） | **本次实测**（2026-12-19 测试机真实 HKCU Run/StartupApproved 临时项：Disable→Disabled；重复 Disable→AlreadyDisabled 且首次原值保留；外部改值→Conflict 不覆盖；恢复→原值逐字节还原、账本清空；测试值已删除） |
| 启动最小化参数 `--minimized` | 安装器开机自启与此前文档声明的参数；修复后与 `StartMinimizedToTray` 取或 | **本次实测**（2026-12-19 测试机：`--minimized` 启动后进程存活且可见窗口 0；普通启动对照 1 个可见窗口；修复前该参数未解析） |
| 回滚版本 | 保留上一版本安装包/旧 exe；回退前先导出/备份 `config.json` 并确认无未结恢复义务 | **本次实测**（2026-12-16 临时标准账号：v0.68.0 升级后回退安装 v0.59.0 成功，`--version` 0.59.0） |
| 支持边界 | **单人维护**；仅支持**最新发布版**；通过 GitHub Issues 尽力响应；**不提供 7×24 或 SLA**；不承诺长期维护旧版 | 声明（本文档） |

### 测试机检查表（独立测试机已完成项）

1. 使用可回滚快照的 Windows 账号，记录初始 `%APPDATA%\MemPilot\` 与安装目录文件哈希。
2. 重复安装→升级→回退→卸载：逐项记录磁盘差异，与上表/DATA-DICTIONARY 对照一致。— **2026-12-16 / 2026-12-19 实测通过**
3. 存在旧 `suspended.json`（含 `intent`/`restore-claimed`/`pending-verify`）时升级：启动后记录谁接手、是否可见。— **2026-12-19 实测通过**
4. 禁止自动检查：关闭更新检查后确认无出站请求。— **2026-12-19 实测**：进程 TCP 连接 0；开启后仅到 `api.github.com:443`。ISOLATED 网络 + ICMP 全量抓包未做（默认网络采样的网关 ping 属下一批隐私口径修正）。
5. 启动项重复禁用/用户自改值：验证原值不被覆盖、恢复结果如实显示。— **2026-12-19 实测通过**
6. 重置（`/reset`）与彻底清理：确认只删三份文件且逐项报告；先确认未结义务有负责人。— **2026-12-19 实测通过**（结果弹窗为本地化中文；`/reset` 无确认框）
7. 任一项失败：**阻断发布**，记录证据与修复项。

> 仍待外部/下一批：签名与 SignPath；A05-C3 陌生人首次试用；A07–A10。
> （隐私与默认值口径已于 2026-12-19 对齐，记录见 §2/§5。）准入结论在这些项清零前仍为**暂停**。

## 4. 客户准入判断规则（A06-C3）

出现以下任一情况，准入结论必须为**暂停**并写出缺口，不得口头承诺绕过：

| 情形 | 结论 | 缺口 / 下一步 |
|---|---|---|
| 签名状态与声明不符（例如声明已签名但实测 `NotSigned`，或反之） | **暂停** | 停止共享产物；复核 `SIGNING.md` 与实际文件；必要时走正式签名流程 |
| 客户禁止未签名制品 | **暂停**，仅停在样例/源码评审 | 需 SignPath（或客户认可的签名方案）；不得要求客户绕过 IT 安全策略 |
| 客户禁止联网 | **暂停**，直到隔离网络实测完成 | 关闭更新检查、不配置在线查询；交付前在测试网验证并留存记录 |
| 客户不接受"仅支持最新版 / 单人维护 / 无 SLA" | **暂停**或明确拒绝 | 重新约定支持范围；未签约前不承诺响应时限与长期版本支持 |
| 发生未授权动作、数据外流、运行受扰或误传数据 | 立即停止共享/撤出 | 通知数据负责人、核查机器与遗留记录、验证清除后重新评估 |

每次候选版本都要**重新**核对签名、哈希与这份检查单；不得沿用上一个版本的结论。

## 5. 本次本地验证结果与待外部事项

- 本次已实测/代码核查/测试覆盖项见上表与 `tests/MemPilot.Tests/RedactedReportTests.cs`、
  `docs/DATA-DICTIONARY.md`、`ResetAndUpdateSwitchTests` 等。
- **本次新增实测（2026-12-16）**：临时普通账号中的重复安装/升级/回退/卸载（v0.59.0→v0.68.0→v0.59.0）
  已完成，程序目录与用户数据保留行为与文档一致；临时账号与临时目录已清理。卸载交互从
  歧义 Yes/No 弹窗改为默认不勾选的复选框（`installer/mempilot.iss`，ISCC 编译通过）。
- **本次新增实测（2026-12-19，独立测试机临时环境）**：
  - 旧 `suspended.json` 4 条 + 启动项账本经 v0.59.0→v0.69.0 真实升级：按状态迁移、`diag.log` 含
    `takeover` / `restore-unknown`；`startup-actions.json` 保持；账本真机 HKCU 测试通过
    （禁用→重复禁用保留首次原值→外部改值冲突不覆盖→恢复还原原值并清账）。
  - `/reset` 真机弹窗：只删 `config.json`/`feedback.json`/`audit.json`，其余保留；弹窗显示
    本地化中文（修复前为字面 key `App_ResetDone`）；设备退出码 0。
  - 隔离网络（更新开关）：`UpdateCheckEnabled=false` 45 秒内该进程 0 个 TCP 连接；`true` 时
    仅观察到 1 个到 `api.github.com:443` 的连接。
  - 失败注入式升级回滚（产品真实生成的 `apply-update.cmd`）：复制失败/目标被锁均 exit 2 且
    目标保持旧版、`.old` 清理；成功路径 exit 0 替换并保留 `.old`；无 `taskkill`。
  - 新版卸载器自定义窗体：复选框默认未勾选、Continue→完成→安装目录移除、`%APPDATA%\MemPilot`
    全量保留。
  - 启动最小化：`--minimized` 启动后进程存活、可见窗口 0；普通启动对照 1 个可见窗口；
    `--minimized` 在没有 `StartMinimizedToTray` 配置时此前未生效。
  - 上述临时安装目录/数据目录/测试脚本/临时账号均已清理，未触碰本机真实安装/运行中进程/用户数据。
- **仍待完成/待外部**：
  - 隐私与默认值口径已对齐（2026-12-19）：在线查询默认关闭；网络健康采样/网关 ICMP ping 已在
    `PRIVACY.md` / `DATA-DICTIONARY.md` 披露且可关闭；`lookups.json` 以路径 SHA-256 为键且不含
    路径原文/进程名；`lease-token.txt` 仅开启租约 API 或手动重新生成时写；
  - 客户禁止联网的完整隔离抓包（ISOLATED 网络 + ICMP 全量）；
  - 签名/SignPath（未提交/未获批）、A05-C3 陌生人首次试用、A07–A10。
  除上述外部项外，A06-C1/C2 与本地可验证项已覆盖；企业级分发条件仍不得宣称满足。

## 6. v0.69.0 发布回执（2026-12-16）

- 提交 `eb48c19`（`feat: v0.69.0 执行手册 A01–A06 落地… + 卸载复选框`），tag `v0.69.0`。
- 审批 `AR-20261216-0001-ae94`（看板「通过并执行」由负责人点击）→ job `J-20261216-000168-eede`
  **succeeded**（exit 0，约 8.4 分钟）；release workflow run `49734336644` **success**。
- 验证证据：`EV-20261216-001`（`wharf test memorytool`：default 链 pass，1607 tests，绑定 `eb48c19`，工作树干净）。
- 四项资产齐全（大小/哈希见 §1）；`verify-release.ps1 -Version v0.69.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.69.0, latest tag v0.69.0`。
- manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.69.0/` 与 `manifests/scoop/mempilot.json`
  已更新并通过 `check-winget-manifest.ps1 -Version v0.69.0`。
- 本机安装已替换为 0.69.0（备份 `MemPilot-0.68.0.0.exe.bak`，`--version` = 0.69.0，重启正常运行）。
- 本次发布包含卸载界面歧义修复：卸载提示由模糊的 Yes/No 弹窗改为默认不勾选的「同时删除用户数据」复选框；
  静默卸载/升级跳过窗体并保留数据（ISCC 编译通过）。

## 7. v0.70.0 发布回执（2026-12-19）

- 提交 `aece27f`（`feat(v0.70.0): /reset 本地化与 --minimized 修复 + 隐私/默认值口径对齐`），tag `v0.70.0`。
- 验证证据：`EV-20261219-001`（`wharf test memorytool`：default 链 pass，1623 tests，绑定 `aece27f`，工作树干净）。
- 审批 `AR-20261219-0001-7cf1`（看板「通过并执行」由负责人点击）→ job `J-20261219-000169-ae18`
  **succeeded**（exit 0，490,455 ms）；CI `50454211566` success；release workflow `50454521673` success。
- 四项资产齐全（大小/哈希见 §1）；`verify-release.ps1 -Version v0.70.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.70.0, latest tag v0.70.0`。
- manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.70.0/` 与 `manifests/scoop/mempilot.json`
  已更新并通过 `check-winget-manifest.ps1 -Version v0.70.0`。
- 本机安装已替换为 0.70.0（备份 `MemPilot.exe.0.69.0.bak`，`--version` = 0.70.0，`--minimized` 启动正常）。
- 本次发布包含：`/reset` 弹窗本地化（此前显示字面 key `App_ResetDone`）、`--minimized` 启动参数、
  在线查询默认关闭、`lookups.json` 路径 SHA-256 键且不存进程名、`lease-token.txt` 仅启用/手动生成时写、
  隐私/数据字典/准入文档口径对齐（网络健康采样与网关 ICMP ping 披露）。

## 8. v0.71.0 发布回执（2026-12-20）

- 提交 `1a1f160`（`feat(v0.71.0): 外部项目（码头）只读观测、评级与「项目」页可视化`）；复盘/文档漂移修复 `e196805`。
- 验证证据：`EV-20261220-001`（`wharf test memorytool`：default 链 pass，1683 tests，绑定 `1a1f160`，工作树干净）。
- 审批 `AR-20261220-0003-b3cf`（看板「通过并执行」由负责人点击）→ job `J-20261220-000172-95d4`
  **succeeded**（exit 0，448,289 ms）；CI `50608870271` success；release workflow `50609165832` success。
- 两次失败留痕（均在前置阶段退出、无副作用；审批已消耗并由新审批重试）：
  `AR-20261220-0001-5973` 版本号缺 `v` 前缀（发布脚本要求 `vX.Y.Z`，0.86 s 退出，未打 tag/未推送）；
  `AR-20261220-0002-c932` 代理 7890 到 GitHub 瞬时 TLS 断连导致 `git push main` 失败（85.8 s，未打 tag/未推送）。
- 四项资产齐全（大小/哈希见 §1）；`verify-release.ps1 -Version v0.71.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.71.0, latest tag v0.71.0`。
- manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.71.0/` 与 `manifests/scoop/mempilot.json`
  已更新并通过 `check-winget-manifest.ps1 -Version v0.71.0`。
- 本机安装已替换为 0.71.0（备份 `MemPilot.exe.0.70.0.bak`，`--version` = 0.71.0，`--minimized` 启动正常）；
  已生成 `%APPDATA%\MemPilot\external-projects.json`（17 个项目），`projects --json` 实测 over 1 / ok 7 / idle 9。
- 本次发布包含：外部项目清单（schemaVersion 1）、归属（unit→path→cmdline→port→tree）、只读观测/评级、
  `MemPilot.exe projects` CLI、「项目」页签与设置项「项目观测」、`tools/wharf-projects-export.py`；
  另含复盘文档漂移修复（CHANGELOG 0.63–0.67 归位、0.70 测试数 1623、ROADMAP 基线 2026-12-20）。

## 9. v0.72.0 发布回执（2026-12-21）

- 提交 `a0d732b`（`feat(v0.72.0): 复盘加固 + 项目身份统一 + 项目感知租约 + 观测补强`）；复盘提交 `63df606`。
- 验证证据：`EV-20261221-001`（`wharf test memorytool`：default 链 pass，1701 tests，绑定 `a0d732b`，工作树干净）。
- 审批 `AR-20261221-0001-b146`（看板「通过并执行」由负责人点击）→ job `J-20261221-000173-0c0a`
  **succeeded**（exit 0，456,731 ms）；CI `50727944435` success；release workflow `50728335760` success；
  首次尝试即成功（新脚本归一化与推送重试未触发，v0.71 两次失败的根因已加固）。
- 四项资产齐全（大小/哈希见 §1）；`verify-release.ps1 -Version v0.72.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.72.0, latest tag v0.72.0`；
  `check-winget-manifest.ps1 -Version v0.72.0` 通过。
- manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.72.0/` 与 `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.72.0（备份 `MemPilot.exe.0.71.0.bak`，sha256 `5e615907…8d26ad` 与 release 一致，
  `--version` = 0.72.0，`--minimized` 重启）；已通过 UI 自动化在真机窗口目视确认「项目」页。
- 本次发布包含：发布脚本版本归一化（无 `v`/有 `v` 均可）+ `Push-WithRetry`（3 次退避）；发布后禁
  `[Unreleased]` 守卫；DocsGuard/ReleaseGate 新守卫；ARCHITECTURE 数据布局；CONTRIBUTING 发布清单；
  `ExternalProjectStore` 项目身份统一；租约 `project` 规范化 + capability `lease.project-canonical`；
  `lease run --project` 默认预算；项目页活跃租约与 `source.stale`。

## 10. v0.73.0 发布回执（2026-12-21）

- 提交 `3ba5597`（`feat(v0.73.0): 项目占用历史/趋势、项目详情与超预算提示`）。
- 验证证据：`EV-20261221-002`（`wharf test memorytool`：default 链 pass，1717 tests，绑定 `3ba5597`，工作树干净）。
- 审批 `AR-20261221-0002-ce3c`（看板「通过并执行」由负责人点击）→ job `J-20261221-000174-cc5e`
  **succeeded**（exit 0，553,965 ms）；CI `50737402435` success；release workflow `50737897700` success。
- 四项资产齐全（大小/哈希见 §1）；`verify-release.ps1 -Version v0.73.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.73.0, latest tag v0.73.0`；
  `check-winget-manifest.ps1 -Version v0.73.0` 通过。
- manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.73.0/` 与 `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.73.0（备份 `MemPilot.exe.0.72.0.bak`，sha256 `7a800617…b1de89` 与 release 一致，
  `--version` = 0.73.0，`--minimized` 重启）；真机目视确认「项目」页 master-detail 与 24h 历史/详情；
  真实数据首条项目历史样本写入 `history/projects-20261221.jsonl`。
- 本次发布包含：项目占用历史采样（`history/projects-*.jsonl`，5 分钟、30 天、只记运行中项目 id/评级/聚合数值）；
  项目页 master-detail（卡片 24h sparkline、详情趋势图 + 预算线、评级变化、归属进程明细）；
  `ProjectAlertPolicy` 持续超预算提示（≥60 秒确认、30 分钟冷却、仅托盘气泡 + 决策日志）；设置页两个开关；
  `projects --json` 契约不变；DocsGuard 覆盖 `projects-*.jsonl`；1717 tests（+16）。

## 11. v0.74.0 发布回执（2026-12-21）

- 提交 `da302f0`（`feat(v0.74.0): 跨项目 24h 总览 + 超预算告警收敛（静默时段）`）。
- 验证证据：`EV-20261221-003`（`wharf test memorytool`：default 链 pass，1742 tests，绑定 `da302f0`，工作树干净）。
- 审批 `AR-20261221-0003-1a4e`（看板「通过并执行」由负责人点击）→ job `J-20261221-000175-28eb`
  **succeeded**（exit 0，约 470 s）；CI `50744890290` success；release workflow `50745374066` success。
- 四项资产齐全（大小/哈希见 §1）；`verify-release.ps1 -Version v0.74.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.74.0, latest tag v0.74.0`；
  `check-winget-manifest.ps1 -Version v0.74.0` 通过。
- manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.74.0/` 与 `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.74.0（备份 `MemPilot.exe.0.73.0.bak`，sha256 `b8136b75…0a3888` 与 release 一致，
  `--version` = 0.74.0，`--minimized` 重启）；真机目视确认项目页顶部 24h 总览、历史页「项目占用（24h）」
  卡片/表格与设置页静默时段控件；真实环境超预算告警每段只记录 1 次。
- 本次发布包含：`ProjectOverview` 跨项目聚合与项目页 24h 总览曲线；历史页「项目占用（24h）」卡片；
  `ProjectAlertPolicy` 每次超预算只提醒一次（恢复后重新武装）；`ProjectQuietHours` 静默时段（默认关、
  22:00–08:00、跨午夜、静默后补发）与设置页控件；新 en/zh 键；契约不变；1742 tests（+25）。

## 12. v0.75.0 发布回执（2026-12-21）

- 提交 `2d2cb60`（`feat(v0.75.0): 项目页显式强制结束归属进程（L4）+ Linux cgroup 只读 spike`）。
- 验证证据：`EV-20261221-004`（`wharf test memorytool`：default 链 pass，1751 tests，绑定 `2d2cb60`，工作树干净）。
- 审批 `AR-20261221-0004-6965`（看板「通过并执行」由负责人点击）→ job `J-20261221-000176-236b`
  **succeeded**（exit 0，约 424 s）；CI `50781970897` success；release workflow `50782426935` success。
- 四项资产齐全（大小/哈希见 §1）；`verify-release.ps1 -Version v0.75.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.75.0, latest tag v0.75.0`；
  `check-winget-manifest.ps1 -Version v0.75.0` 通过。
- manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.75.0/` 与 `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.75.0（备份 `MemPilot.exe.0.74.0.bak`，sha256 `1678c734…7895` 与 release 一致，
  `--version` = 0.75.0，`--minimized` 重启）；真机安装版端到端目视：项目详情按钮 → 「确认 L4」→「最终确认」
  → dummy 进程被结束、受保护 conhost 被跳过、状态刷新与决策/审计/`killed.json` 记录正确。
- 本次发布包含：`ProjectKillPlan`（PID + 启动时间 ±2s 匹配 + `DisposalGuard.Check` 硬不变式，跨进程变化/缺失归入跳过）；
  `ExternalProjectProcess.StartTimeUtc`；项目页显式 L4 强制结束入口（两次确认、审计/Windows 事件日志、
  `ProjectKill` 决策日志、可重启）；`projects --json` 契约不变（不新增字段）；Linux cgroup 只读 spike 文档
  `docs/spike-linux-cgroup-2026-12-21.md`；新 en/zh 键；1751 tests（+9）。

## 13. v0.76.0 发布回执（2026-12-21）

- 提交 `d46eef4`（`feat(v0.76.0): 统一占用账本——主页「谁在占内存」升级（项目 + 主流软件应用族，可展开/一键结束 L4）`）。
- 验证证据：`EV-20261221-005`（`wharf test memorytool`：default 链 pass，1777 tests，绑定 `d46eef4`，工作树干净）。
- 审批 `AR-20261221-0007-ae0e`（看板「通过并执行」由负责人点击）→ job `J-20261221-000179-af0d`
  **succeeded**（exit 0，约 497 s）；CI `50799433586` success；release workflow `50799941858` success。
- 四项资产齐全（大小/哈希见 §1）；`verify-release.ps1 -Version v0.76.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.76.0, latest tag v0.76.0`；
  `check-winget-manifest.ps1 -Version v0.76.0` 通过。
- manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.76.0/` 与 `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.76.0（备份 `MemPilot.exe.0.75.0.bak`，sha256 `b2bc30fe…3426f0` 与 release 一致，
  `FileVersion=0.76.0.0`、`ProductVersion=0.76.0+d46eef4…`，`--version` = 0.76.0）。
  真机目视：主页「谁在占内存（项目与主流软件）」17 个占用对象（合计 23.5 GB）；项目行（zhishiku 20 进程）
  与应用行（微信 / WeChat 14 进程、NodeJS 12 进程等）同屏；无假 VSCode 行、无微信拆行。
- 本次发布包含：`AppIdentityCatalog`（MultiProcessApps + download-guard 只读身份目录，`tools/sync-dg-whitelist.py`
  生成；规范族键 weixin/wxwork；通用厂商签名不做兜底）+ `OccupancyLedger`（项目优先 → 应用族 → 不猜）+
  `KillPlan`（泛化 `ProjectKillPlan`）；主页「谁在占内存」升级（展开/一键结束 L4，双确认 + 安全网关 +
  审计/可重启，`OccupancyKill` 决策日志）；行对象就地更新修复按钮点击与展开保持；新 en/zh 键；
  `projects --json` 契约不变；1777 tests（+26）。

## 14. v0.77.0 发布回执（2026-12-22）

- 提交 `bd758f4`（`feat(v0.77.0): 网络可见性——24h 趋势/结构化异常事件/按对象连接归属 + 复盘前置小修`）；tag `v0.77.0`（与 main 同 commit）。
- 验证证据：`EV-20261221-007`（`wharf test memorytool`：default 链 pass，1794 tests，绑定 `bd758f4`，工作树干净）。
- 审批 `AR-20261222-0001-5d61`（看板「通过并执行」由负责人点击）→ job `J-20261222-000180-b5aa` **failed**
  （exit 1，511,687 ms）：tag/main 已推、CI `50854572934` success、release workflow `50855297832` success；
  失败在最后的等待/校验：发布脚本以「`gh release view --json assets` 能查到」为循环完成条件，资产刚上传、
  release 仍为 draft 的那一秒通过等待 → `verify-release.ps1` 读到 `isDraft=true` 报
  `FAIL: no published release for v0.77.0`。**实际无发布副作用**：随后复跑
  `verify-release.ps1 -Version v0.77.0` → `RELEASE VERIFIED (version)`、
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.77.0, latest tag v0.77.0`。
  未重跑 job（会重复 dispatch release workflow 并多打红一条 run）；生命周期 `release` 阶段因此停在 `failed`，
  `wharf version complete` 拒绝（`E_STAGE_FAILED`），0.77.0 归档未完成（如实记录，已带原因 abandon）。
  修复：`tools/publish-release.ps1` 等待条件改为 `isDraft == false`（已发布）再进入 verify；
  `ReleaseGateTests.PublishScript_WaitsForPublishedReleaseNotJustAssets` 守卫；随本回执提交。
- 四项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.77.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.77.0` 通过。
- 本机安装已替换为 0.77.0（备份 `MemPilot.exe.0.76.0.bak`，sha256 `d1ff4022…27ccd0` 与 release 一致，
  `FileVersion=0.77.0.0`、`ProductVersion=0.77.0+bd758f4…`，`--version` = 0.77.0，`--minimized` 运行中）。
- 本次发布包含：`NetworkConnections`（IPv4 TCP 全状态 + UDP 端点快照，采样器复用）、`ConnectionAttribution`
  （纯函数，按占用账本归属到项目/应用族/未归属聚合）、`NetworkHistory`（既有 `net-*.jsonl` 24h 读取 + 摘要，
  `-1` 哨兵不计均值）；「网络」页 24h 趋势 / 按对象连接归属 / 结构化异常事件 / 网络页可见时每 tick 自动刷新；
  复盘前置：`RefreshExternalProjects` 前移修复首 tick 缺项目行 + 顺序守卫、ROADMAP 基线刷新 + DocsGuard 守卫、
  CONTRIBUTING 维护说明与安装版 L4 冒烟项、README/PROJECT-SOURCE 同步说明；`projects --json` / `/api/*` /
  `--metrics` / 历史文件格式不变；新 en/zh 键；1794 tests（+17）。

## 15. v0.78.0 发布回执（2026-12-22）

- 提交：tag `v0.78.0` 指向 `0e62583`（`fix(v0.78.0): 设置页语言提示口径对齐决策/审计模板化`；版本含 `fb4a228`
  本体收口、`86fe95a` 依赖维护批次、`0e62583` 语言提示修正）；main 与 tag 同步。
- 验证证据：`EV-20261222-001`（`wharf test memorytool`：default 链 pass，1818 tests，绑定 `0e62583`，工作树干净）。
- 审批 `AR-20261222-0002-9363`（看板「通过并执行」由负责人点击）→ job `J-20261222-000181-3099`
  **succeeded**（exit 0，约 306 s）；CI `50975651666` success；release workflow `50976645760` success；
  `verify-release.ps1 -Version v0.78.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.78.0, latest tag v0.78.0`；
  `check-winget-manifest.ps1 -Version v0.78.0` 通过。
- 四项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.78.0/` 与
  `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.78.0（备份 `MemPilot.exe.0.77.0.bak`，sha256 `6794ee86…5593c4fa` 与 release 一致，
  `FileVersion=0.78.0.0`、`ProductVersion=0.78.0+0e62583…`，`--version` = 0.78.0，`--minimized` 运行中）。
- 本次发布包含：`NetworkHistory.FormatRangeLabels` 跨日时间与重传率 delta 口径说明；`ShowHiddenPages`
  隐藏页开关（默认隐藏三个高级页面、设置即时生效、能力保留）；`DailyJsonlTests` 与 `SelfCostRecorderTests`
  扩展；`AuditText`/`AuditResultConverter`/`AuditEntry.Code/Args` 审计双语第一切片与 `Audit_*` 模板；
  exporter 原子写 + `wharf-projects-export-task.ps1` 计划任务脚本；Actions 三个依赖 PR 合并（checkout v7 /
  setup-dotnet v6 / upload-artifact v7）与 NuGet 测试栈 + `EventLog` 11.0.1 升级（#7/#13/#14/#15/#16 关闭）；
  `projects --json` / `/api/*` / `--metrics` / 历史文件格式不变（审计条目新增可选 `code`/`args`）；1818 tests（+24）。
- 依赖 PR 处理说明：#1/#2/#3 已通过 `gh pr merge --squash` 合并（main CI `50975651666` 绿）；
  #7/#13/#14/#15/#16 由维护提交 `86fe95a` 一并处理并关闭；`wharf version complete` 随后执行归档。

## 16. v0.79.0 发布回执（2026-12-22）

- 提交：tag `v0.79.0` 指向 `84ff392e104bfb41516037d9fb487356399f3f18`
  （`feat(v0.79.0): Linux 算力机 L1——mempilot CLI/cgroup v2 会话记录/CLI+JSON + linux-x64 自包含 Release 资产`）；
  main 与 tag 同步。
- 验证证据：`EV-20261222-003`（`wharf test memorytool`：default 链 pass，1846 tests，绑定 `84ff392`，工作树干净）。
- 审批 `AR-20261222-0003-0554`（看板「通过并执行」由负责人点击）→ job `J-20261222-000182-c923`
  **succeeded**（exit 0，约 305 s）；CI `50984128405` success；release workflow `50985057010` success；
  `verify-release.ps1 -Version v0.79.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.79.0, latest tag v0.79.0`；
  `check-winget-manifest.ps1 -Version v0.79.0` 通过。
- 五项资产齐全：setup 60,300,622 `08af9182…7841a718` / portable 1,013,746 `480682d5…4d74a2277` /
  win-x64 65,375,919 `db77b5ee…4f3f50f9` / linux-x64 39,319,150 `b3353212…408745a35` /
  SHA256SUMS 377 `c4090fd8…db380749a`；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.79.0/` 与
  `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.79.0（备份 `MemPilot.exe.0.78.0.bak`，`FileVersion=0.79.0.0`、
  `ProductVersion=0.79.0+84ff392…`，`--minimized` 运行中）。
- 本次发布包含：新 `src/MemPilot.Node`（`mempilot run/status/sessions/doctor/daemon`，cgroup v2 scope 托管、
  会话/峰值 JSONL 记录、CLI/JSON 契约）；Linux 自包含单文件作为第 5 个 Release 资产；27 个新 Node 测试
  （总 1846）；Windows 行为不变。
- 范围说明：v0.79 L1 仅 CLI/JSON（无可视化）；compute-160 仅临时目录验证，未持久化安装/未开启 linger。

## 17. v0.80.0 发布回执（2026-12-22）

- 提交：特性 `4a42a1a`（`feat(v0.80.0): Linux 算力机 L2——策略组/优先级/cgroup 冻结与自动恢复 + policy/freeze 命令`），
  随后 `2dfcd1e` 重新生成 Node 锁文件（普通 `net10.0` restore）；tag `v0.80.0` 指向
  `2dfcd1e22d6d26b84afa236688c9ecd49d326ac7`；main 与 tag 同步。
- 验证证据：`EV-20261222-006`（`wharf test memorytool`：default 链 pass，1869 tests，绑定 `2dfcd1e`，工作树干净）。
- 审批 `AR-20261222-0004-1fd5`（看板「通过并执行」由负责人点击）→ job `J-20261222-000183-ce83`
  **succeeded**（exit 0；首次等待超过 480 s，总计约 9 分钟）；CI `50999827760` success；
  release workflow `51000336713` success；`verify-release.ps1 -Version v0.80.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.80.0, latest tag v0.80.0`；
  `check-winget-manifest.ps1 -Version v0.80.0` 通过。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.80.0/` 与
  `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.80.0（备份 `MemPilot.exe.0.79.0.bak`，sha256 `3832db0a…e84599` 与 release 一致，
  `FileVersion=0.80.0.0`、`ProductVersion=0.80.0+2dfcd1e…`，`--minimized` 运行中，pid 32568；
  `--metrics --json` 返回 `version=0.80.0`、exit 0）。
- 本次发布包含：L2 策略组/优先级/冻结与自动恢复（`policy.json`、纯 `PolicyEngine`、`PolicyRunner` 写
  `cgroup.freeze` 与账本、`policy`/`freeze`/`unfreeze` 命令、daemon 自动冻结默认关闭 + 启动恢复 + 退出解冻 +
  单实例锁）；cgroup 写原语与 `memory.high`/`cgroup.events`/`memory.events`/`cpu.weight` 读取；
  23 个新测试（总 1869）；Windows 行为不变（仅版本号/文档）。
- 范围说明：v0.80 L2 仍仅 CLI/JSON，无可视化（2026-12-22 指示，可视化延后）；compute-160 仅临时目录验证，
  未持久化安装/未开启 linger。

## 18. v0.81.0 发布回执（2026-12-22）

- 提交：`96082273917f67960ea372df72662943a38ed41a`（`feat(v0.81.0): Linux 算力机可视化与远程控制——mempilot web 看板/HTTP API + Windows 算力节点页`）；tag `v0.81.0` 指向该提交；回执提交随后。
- 验证证据：`EV-20261222-007`（`wharf test memorytool`：default 链 pass，1893 tests，绑定 `9608227`，工作树干净）。
- 审批 `AR-20261222-0005-3577`（看板「通过并执行」由负责人点击）→ job `J-20261222-000184-f2e8`
  **succeeded**（exit 0，约 8.5 分钟）；CI `51035539475` success；release workflow `51036190444` success；
  `verify-release.ps1 -Version v0.81.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.81.0, latest tag v0.81.0`；
  `check-winget-manifest.ps1 -Version v0.81.0` 通过。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.81.0/` 与
  `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.81.0（备份 `MemPilot.exe.0.80.0.bak`，sha256 `4dea961c…c1ec09` 与 release 一致，
  `FileVersion=0.81.0.0`、`ProductVersion=0.81.0+9608227…`，`--minimized` 运行中 pid 9876，
  `--metrics --json` version=0.81.0 exit 0）。
- 本次发布包含：`mempilot web`（内嵌单文件看板 + `/api/node/*`；默认回环，非回环强制 Bearer token，
  token 文件 0600；`--read-only` 禁写）；`PolicyActions` 让 CLI 与 Web 共用查询/冻结/解冻；
  Windows「算力节点」页 + 设置卡片 + DPAPI token + `INodeApi`/`NodeApiClient`（明文 http 仅回环/内网）；
  24 个新测试（总 1893）；Windows 既有行为不变（仅新增页面/配置/字符串与版本号）。
- 范围说明：可视化形态为节点内嵌 Web 看板 + Windows 远程页；未做 Linux 桌面原生 GUI、多节点、
  HTTPS/用户体系；ETW 逐进程流量不产品化（spike 结论：代理下归属不可靠）。

## 19. v0.82.0 发布回执（2026-12-22）

- 提交：`b7c7825`（`chore(v0.82.0): 复盘整改——文档债清零、守卫固化、节点技术债清理（无新功能）`）
  与 `3ef0809`（`fix(v0.82.0): 注毒锚点行尾归一化`）；tag `v0.82.0` 指向 `3ef0809`。
- 验证证据：`EV-20261222-009`（`wharf test memorytool`：default 链 pass，1901 tests，绑定 `3ef0809`，工作树干净）。
- 首次发布尝试失败并修复：CI `51058176529`（`b7c7825`）因 `MutationRegistryTests` 失败
  （`recovery-takeover` 锚点含 `\r\n`，而 `.gitattributes` 统一 LF 后 CI 检出为 LF）；修复为锚点 LF
  并让测试对行尾归一化。
- 审批 `AR-20261222-0007-5673`（看板「通过并执行」由负责人点击）→ job `J-20261222-000186-ef15`
  **succeeded**（exit 0，约 7.3 分钟）；CI `51073884114` success；release workflow `51074610981` success；
  `verify-release.ps1 -Version v0.82.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.82.0, latest tag v0.82.0`；
  `check-winget-manifest.ps1 -Version v0.82.0` 通过。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.82.0/` 与
  `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.82.0（备份 `MemPilot.exe.0.81.0.bak`，sha256 `c3971837…34567` 与 release 一致，
  `FileVersion=0.82.0.0`、`ProductVersion=0.82.0+3ef0809…`，`--minimized` 运行中 pid 31608，
  `--metrics --json` version=0.82.0 exit 0）。
- compute-160：用 Release 的 `linux-x64` 资产覆盖安装（哈希与清单一致），重启 `mempilotd`/`mempilot-web`
  均 active；`/api/node/status` 的 scope 直接返回 `group`/`priority`（临时 `policy.json` 验证后删除）。
- 本次发布包含：文档债清零（回执补节与编号对齐、LINUX-NODE、README、ROADMAP 基线、COMMUNITY-TASKS、
  CHANGELOG）；守卫固化（回执齐全、版本断言读 csproj、Dashboard 资源、413、图表点集、CI 版本核对）；
  技术债清理（scope 带组/优先级、节点页行复用、CLI 公共解析、`.gitattributes`/`.editorconfig`）。
  8 个新测试（总 1901）。无新功能；Windows 既有行为不变。
- 范围说明：多节点、HTTPS/用户体系、Linux 原生 GUI 仍不做；ETW 逐进程流量不产品化。

## 20. v0.83.0 发布回执（2026-12-23）

- 提交：`094bfe9`（`feat(v0.83.0): issue #9 收口`) 与 `e8e7bad`（`fix(v0.83.0): 消除两处时间/全局状态依赖的测试脆弱性`）；
  tag `v0.83.0` 指向 `e8e7bad`。
- 验证证据：`EV-20261222-011`（`wharf test memorytool`：default 链 pass，1906 tests，绑定 `e8e7bad`，工作树干净）。
- 首次发布尝试失败：CI `51090518323`（`094bfe9`）仅在 `LeaseApiTests.Conflict_WhileReliefInProgress_ReportsHolderAndRetryAfter`
  失败（3 秒 `SpinWait` 等线程池调度超时）；发布 job `J-20261222-000187-70d9` 因而被 CI 门禁拒绝（无 tag/Release），
  0.83.0 生命周期记 failed 并已 `wharf version abandon` 归档。
- 修复（`e8e7bad`）：`LeaseTests` 改用 `_reliefEntered` 事件；`PolicyActions.Apply` 注入 `localNow`（`NodeWebRoutes` 传
  `ctx.LocalNow()`），修掉跨本地午夜读写不同 `policy-yyyyMMdd.jsonl` 的确定性失败；补 `node-cli-env` 的
  `CollectionDefinition(DisableParallelization = true)`，消除 `Console.SetOut`/`MEMPILOT_DATA_DIR` 并行串台。
  全量 1906 在跨午夜时段连续 3 次通过；两个测试类各连续 10 次通过；无产品行为变化（生产默认仍 `DateTime.Now`）。
- 审批 `AR-20261223-0001-b464`（看板「通过并执行」由负责人点击）→ job `J-20261223-000188-f339`
  **succeeded**（exit 0，约 6.8 分钟）；CI `51114886763` success；release workflow `51117181866` success；
  `verify-release.ps1 -Version v0.83.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.83.0, latest tag v0.83.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.83.0/` 与
  `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.83.0（备份 `MemPilot.exe.0.82.0.bak`，sha256 与 release 一致，
  `FileVersion=0.83.0.0`、`ProductVersion=0.83.0+e8e7bad…`，`--minimized` 运行中）。
- 本次发布内容：issue #9 收口（全部 18 个生产 `new AuditEntry` 挂 `Code/Args`、`#Key` 二级模板、
  Guard/Resume 结构化、`RedactedReport` Code 优先）+ 上述测试稳定性修复（总 1906 tests）。
- 范围说明：Args 内层自由文本、部分决策日志仍中文（`docs/I18N.md` 记录）；winget PR、签名、真实用户验证仍未推进。

## 21. v0.84.0 发布回执（2026-12-23）

- 提交：`c20eb82`（`feat(v0.84.0): 安全收紧`）；tag `v0.84.0`。
- 验证证据：`EV-20261223-001`（`wharf test memorytool`：default 链 pass，1922 tests，绑定 `c20eb82`，工作树干净）。
- 审批 `AR-20261223-0002-c9c4`（看板「通过并执行」由负责人点击）→ job `J-20261223-000189-12ba`
  **succeeded**（exit 0，约 4.4 分钟）；CI `51248312415` success；release workflow `51249353317` success；
  `verify-release.ps1 -Version v0.84.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.84.0, latest tag v0.84.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.84.0/` 与
  `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.84.0（备份 `MemPilot.exe.0.83.0.bak`，sha256 与 release 一致，
  `FileVersion=0.84.0.0`、`ProductVersion=0.84.0+c20eb82…`，`--minimized` 运行中）。
- 本次发布内容（无新功能，全部为收紧）：
  - Windows：`KillPlan` 只信 live 快照（`KillCandidate` 不再携带 `ProcessInfo`）；
    `AppIdentityCatalog` 发布者兜底只接受已验证签名主体；微信/企业微信旧进程名补入多进程保护；
    `KillExecution` 冻结确认集合、项目页与占用账本共用互斥；确认框列出全部目标与跨项目警示。
  - Linux 节点（修完 P0 后冻结）：observe-only 不再解冻非自有 scope；重启重建所有权与超时；
    web 写失败 409；写请求 JSON/Origin/Host 校验；token 常量时间比较；客户端禁重定向、限响应体、
    拒绝链路本地地址。
- 未验证 / 遗留：真实 Linux/cgroup 行为仍未在 CI 或真机验证（本次只在 Windows 伪树单测）；
  compute-160 未更新；L4 端到端未在安装版重放（开发版临时数据目录冒烟只确认界面渲染，未点击 L4）。

## 22. v0.85.0 发布回执（2026-12-23）

- 提交：`512c01f`（`feat(v0.85.0): 工程与事实修复`）；tag `v0.85.0`。
- 验证证据：`EV-20261223-002`（`wharf test memorytool`：default 链 pass，1928 tests，绑定 `512c01f`，工作树干净）。
- 审批 `AR-20261223-0003-3851`（看板「通过并执行」由负责人点击）→ job `J-20261223-000190-ccf9`
  **succeeded**（exit 0，约 4.8 分钟）；CI `51258661804` success；release workflow `51259661933` success；
  `verify-release.ps1 -Version v0.85.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.85.0, latest tag v0.85.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.85.0/` 与
  `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.85.0（备份 `MemPilot.exe.0.84.0.bak`，sha256 与 release 一致，
  `FileVersion=0.85.0.0`、`ProductVersion=0.85.0+512c01f…`，`--minimized` 运行中）。
- 本次发布内容（无新功能）：计算式 DocsGuard 与文档事实修正（含截图重拍）、i18n 残留结构化与两条新守卫、
  测试/CI 门禁加严（测试项目 -warnaserror、NetworkMonitor 时钟注入、全项目 locked-mode、PR 触发、
  签名缺配置硬失败）、注毒锚点行尾归一化 + 2 条新注毒、CONTRIBUTING 发布失败恢复清单。总 1928 tests（+6）。
- 未验证 / 遗留：真实 Linux/cgroup 行为；compute-160 未更新；安装版 L4 端到端未重放；
  `Acquire` 并发下的 `LeaseApiTests` 时序（已改为事件等待，但 CI 稳定性需后续几轮观察）。

## 23. v0.86.0 发布回执（2026-12-23）

- 提交：`1ff0f41`（`feat(v0.86.0): 体感与噪声`）；tag `v0.86.0`。
- 验证证据：`EV-20261223-003`（`wharf test memorytool`：default 链 pass，1936 tests，绑定 `1ff0f41`，工作树干净）。
- 审批 `AR-20261223-0004-2f6b`（看板「通过并执行」由负责人点击）→ job `J-20261223-000191-5f27`
  **succeeded**（exit 0，约 254 s）；CI `51277632232` success；release workflow `51278590784` success；
  `verify-release.ps1 -Version v0.86.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.86.0, latest tag v0.86.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.86.0/` 与
  `manifests/scoop/mempilot.json` 已更新。
- 本机安装已替换为 0.86.0（备份 `MemPilot.exe.0.85.0.bak`，sha256 与 release 一致，
  `FileVersion=0.86.0.0`、`ProductVersion=0.86.0+1ff0f41…`，`--minimized` 运行中）。
- 本次发布内容（无新功能面）：`tools/self-cost-report.py`；界面状态如实化（项目总览未知值 null、
  告警开关语义、结束按钮按真实预览、节点页只读禁用与隐藏停轮询、网络历史读失败区分、静默时段非法输入提示）；
  Node 契约小修（跨午夜窗口、非法 query 400、token/账本 0600）；数据目录占用显示与安全清理；
  结束按钮术语统一。总 1936 tests（+8）。
- 未验证 / 遗留：设置页「数据目录」卡片在页面底部，滚动截图未取得（UIA 不暴露 ScrollViewer、滚轮注入未生效），
  仅确认页面渲染正常、逻辑有单测；真实 Linux/cgroup 行为；compute-160 未更新；安装版 L4 未重放。

## 24. v0.87.0 发布回执（2026-12-23）

- 提交：`f7ba15a`（feat：止血——通用运行时族整族 L4 收口 / 发布与 CI 影子守卫 / 文档事实与 DocsGuard 扩展）、
  `f1a4842`（fix：移除 Theory 未使用的 `basisFamily` 参数，CI xUnit1026）、`9029bce`（fix：`-RequireMatch`
  只对 `src/` 变更强制匹配）；tag `v0.87.0` 指向 `9029bce`。
- 失败与恢复：`AR-20261223-0005-789c`（`f7ba15a`）被 CI 的 xUnit1026（`-warnaserror`）挡住；
  `AR-20261223-0006-dcef`（`f1a4842`）被 CI 的 `-Changed -RequireMatch` 误挡（纯测试提交无注毒项，
  已在 `9029bce` 把规则收窄为「仅 src/ 变更强制」）。两次均在 push main 后等 CI 时拒绝打 tag，**无副作用**；
  lifecycle 已 `wharf version abandon` 后重新 `version start`。
- 验证证据：`EV-20261223-006`（`wharf test memorytool`：default 链 pass，1948 tests，绑定 `9029bce`，工作树干净）。
- 审批 `AR-20261223-0007-160e`（看板「通过并执行」由负责人点击）→ job `J-20261223-000194-b419`
  **succeeded**（exit 0，约 279 s）；CI `51336152503` success；release workflow `51337226694` success；
  `verify-release.ps1 -Version v0.87.0` → `RELEASE VERIFIED (version)`（含 SHA256SUMS 与资产 digest 核对）；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.87.0, latest tag v0.87.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.87.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.87.0` 通过。
- 本机安装已替换为 0.87.0（备份 `MemPilot.exe.0.86.0.bak`，sha256 与 release 一致，
  `FileVersion=0.87.0.0`、`ProductVersion=0.87.0+9029bce…`，`--minimized` 运行中）。
- 本次发布内容（无新功能面）：
  - R23-01（P0）：`python`/`nodejs`/`git` 的应用族 `family:*` 候选在 `KillPlan` 规划层拒绝
    （`DisposalReject.Category`，即使 `ManualOverride=true`）；硬不变式仍先判定；普通应用族与进程页单 PID 不受影响。
  - R23-02（P0）：签名校验 `PFX_PASSWORD` 与每条 `signtool` 退出码；CI 不再 `paths-ignore` 文档/manifest
    路径；`mutation-check -Changed -RequireMatch`（仅 src/ 变更强制）；`verify-release.ps1` 校验 SHA256SUMS 与 digest。
  - R23-07（P0）：ROADMAP v0.84–v0.87 行、I18N 4.1%、ARCHITECTURE/README 三项目与五资产、
    `MEMORY-FOOTPRINT` 43,380ms 口径、`PLAN-v0.86` 非 Linux 退出码、EN `LINUX-NODE` 同步、v0.85 测试数 +6、
    README-zh 常驻内存、COMMUNITY #9 已关闭；DocsGuard 扩展（ROADMAP 最近三版、I18N 百分比、三项目、去静默 return）。
  - 总 1948 tests（+7）。
- 未验证 / 遗留：真实 Linux/cgroup 行为；compute-160 未更新；安装版 L4 未重放；CHANGELOG/README 的
  历史发布数字未回填（不追溯）。

## 25. v0.88.0 发布回执（2026-12-24）

- 提交：`da5b04a`（feat：收尾——T04–T09 / T13–T15）+ `46db682`（chore：注毒锚点修正
  `node-write-guard-before-body`）；tag `v0.88.0` 指向 `46db682`。
- 失败与恢复：`AR-20261224-0001-5606` → job `J-20261224-000195-6792` failed（exit 1，14s）：
  仓库内开发构建 `src\MemPilot.App\bin\Release\net10.0-windows\MemPilot.exe`（PID 22432）仍在运行，
  锁住 `bin\Release\...\MemPilot.dll`，`dotnet build` 重试 10 次失败（`MSB3027`）；失败发生在打 tag 之前，
  **无副作用**。已停进程 → `wharf version abandon` → 重新 `version start` → `wharf test` → 新审批。
- 验证证据：`EV-20261224-001`（`wharf test memorytool`：default 链 pass，1976 tests，绑定 `46db682`，工作树干净）。
- 审批 `AR-20261224-0002-0674`（看板「通过并执行」由负责人点击）→ job `J-20261224-000196-c7e2`
  **succeeded**（exit 0，约 256 s）；CI `51378403942` success；release workflow `51499062978` success；
  winget workflow `51499520907` success（显式 dispatch 级联生效；`WINGET_TOKEN` 未配置，按设计跳过提交 PR）；
  `verify-release.ps1 -Version v0.88.0` → `RELEASE VERIFIED (version)`（含 SHA256SUMS 与资产 digest 核对）；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.88.0, latest tag v0.88.0`。
- 五项资产齐全（实测值，见下表）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.88.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.88.0` 通过。

| 0.88.0 资产 | 大小 (字节) | SHA-256 |
|---|---|---|
| `MemPilot-0.88.0-setup.exe` | 60,337,984 | `bea3563aa6cf4a086268b6810f14eeb9b09f529885e312b6b40d33dfd02f8af6` |
| `MemPilot-0.88.0-portable.zip` | 1,055,911 | `de3126664d8ac5f26f66ebedceb0c923a3163f5d69360410a5915a65c3965853` |
| `MemPilot-0.88.0-win-x64.exe` | 65,412,862 | `0e6318cb538063e99948541c4e26c946f8b24692d33498bcdf0c2126ed89cfa7` |
| `MemPilot-0.88.0-linux-x64` | 39,352,723 | `147b42dbc71aba8ace6d60fed1bc570d32245c359665f7d12acfa3d9d557a411` |
| `SHA256SUMS.txt` | 377 | `c8f91bc617bc039cdc482f4a4160ea3410fb36100537ecb5a0ebe38f0a16af66` |
- 本机安装已替换为 0.88.0（备份 `MemPilot.exe.0.87.0.bak`，sha256 与 release 一致，
  `FileVersion=0.88.0.0`、`ProductVersion=0.88.0+46db682…`，`--minimized` 运行中）。
- 本次发布内容（无新功能面）：见 `CHANGELOG.md` [0.88.0] 段与 `docs/PLAN-v0.88.0.md`；1976 tests（+28）。
- 安装版 L4 重放（T08）：`MEMPILOT_DATA_DIR` 临时数据目录 + `DummyL4` dummy 项目 + `mpdummy.exe`（ping 副本）
  走 UI 双确认；**发现回归**：执行时刻重新枚举的 `ProcessInfo` 未分类（`Category=Unknown`），
  `DisposalGuard` 以 `Category` 拒绝（审计 `guard.rejected_manual` / `#Guard_category`，决策 请求1/成功0/跳过1/失败1）。
  已在 v0.88.1 修复（同身份合并上一 tick 分类字段，见 §26）。
- 未验证 / 遗留：真实 Linux/cgroup 行为；compute-160 未更新；`PriorityAdvisor` 死路径评估（记录未删代码）；
  CHANGELOG/README 的历史发布数字未回填（不追溯）。

## 26. v0.88.1 发布回执（2026-12-24）

- 提交：`fc9f86f`（fix：执行时刻重新枚举快照补齐分类字段 + 3 条单测与注毒；含 v0.88.1 版本号与文档）；
  tag `v0.88.1` 指向 `fc9f86f`。
- 验证证据：`EV-20261224-002`（`wharf test memorytool`：default 链 pass，1979 tests，绑定 `fc9f86f`，工作树干净）。
- 审批 `AR-20261224-0003-81ab`（看板「通过并执行」由负责人点击）→ job `J-20261224-000197-4c97`
  **succeeded**（exit 0，约 293 s）；CI `51504870404` success；release workflow `51515088192` success；
  winget workflow `51515634602` success（显式 dispatch 级联；`WINGET_TOKEN` 未配置按设计跳过提交）；
  `verify-release.ps1 -Version v0.88.1` → `RELEASE VERIFIED (version)`（含 SHA256SUMS 与资产 digest 核对）；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.88.1, latest tag v0.88.1`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.88.1/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.88.1` 通过。
- 本机安装已替换为 0.88.1（备份 `MemPilot.exe.0.88.0.bak`，sha256 与 release 一致，
  `FileVersion=0.88.1.0`、`ProductVersion=0.88.1+fc9f86f…`，`--minimized` 运行中）。
- 本次发布内容：`MainViewModel.WithClassification` 按 PID + 启动时间 ±2s 从上一 tick 已分类快照补齐分类/保护字段；
  `KillSnapshotTests` 3 条 + 注毒 `kill-snapshot-classification`；1979 tests（+3）。
- 安装版 L4 重放（T08 复测）：`MEMPILOT_DATA_DIR` 临时数据目录 + `DummyL4`/`mpdummy.exe`，UI 双确认 →
  审计 `cleanup.l4_kill`「已强制结束」，决策 请求1/成功1/跳过1/失败0，dummy 退出；回归确认修复。
- 未验证 / 遗留：真实 Linux/cgroup 行为；compute-160 未更新；`PriorityAdvisor` 死路径评估（记录未删代码）。

## 27. v0.89.0 发布回执（2026-12-24）

- 提交：`8229990`（feat：程序管理 I——T01 空态修复 / T02 自有项目 / T03 项目页双分区；含 0.89.0 版本号与文档）；
  tag `v0.89.0` 指向 `8229990`；回执/manifest/截图提交随后 push main。
- 验证证据：`EV-20261224-003`（`wharf test memorytool`：default 链 pass，2004 tests，绑定 `8229990`，工作树干净）。
- 审批 `AR-20261224-0004-78d1`（看板「通过并执行」由负责人点击）→ job `J-20261224-000198-1d26`
  **succeeded**（exit 0）；CI `51572250168` success；release workflow `51573360602` success；
  winget workflow `51573815382` success（显式 dispatch 级联；`WINGET_TOKEN` 未配置按设计跳过提交）；
  `verify-release.ps1 -Version v0.89.0` → `RELEASE VERIFIED (version)`（含 SHA256SUMS 与资产 digest 核对）。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.89.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.89.0` 通过。
- 本机安装已替换为 0.89.0（备份 `MemPilot.exe.0.88.1.bak`，sha256 与 release 一致，
  `FileVersion=0.89.0.0`、`ProductVersion=0.89.0+8229990…`，`--minimized` 运行中）。
- 本次发布内容：T01 空状态 6 处改显式布尔属性（移除 `CollEmpty`）；T02 自有项目（`MarkOwnProject` 按 exe 路径/目录，
  `DisposalGuard` 偏好层 `OwnProject` + `UnusedDetector`/复核队列排除，手动确认框标注，复核队列按路径聚合 + 四按钮，
  进程页徽章/筛选/右键，设置页登记列表）；T03 项目页双分区（第三方应用复用占用账本 app 行，复用确认与网关）；
  新增 23 个 i18n 键（en/zh 1119）；2004 tests（1979 → 2004）；新增 4 条注毒（`own-project-guard` /
  `own-project-unused-detector` / `own-project-review-queue` / `empty-state-unused-notify`）均验证变红。
- 真机冒烟（安装版 0.89.0 + 临时 `MEMPILOT_DATA_DIR`，未碰 `%APPDATA%` 真实数据）：可清理页有候选无空态遮挡；
  复核队列 `guiyi ×5` 聚合 + 四按钮，标记自有项目后 `guiyi` 行消失；进程页「自有项目」筛选 + 徽章；
  设置页登记列表可移除并恢复；项目页双分区/第三方应用详情（zh/en）；截图见 §1。
- 未验证 / 遗留：真实 Linux/cgroup 行为；compute-160 未更新；`Tabs.cs` 的 `node` 页签自动轮询映射疑似失效
  （既有问题，本版未修，已记 HANDOFF）。

## 28. v0.90.0 发布回执（2026-12-24）

- 提交：`9737863`（含 `ee7a836` feat：程序管理 II——程序总览 + `396467f` 列宽/描述修正；含 0.90.0 版本号与文档）；
  tag `v0.90.0` 指向 `9737863`；回执/manifest/截图提交随后 push main。
- 验证证据：`EV-20261224-004`（`wharf test memorytool`：default 链 pass，2024 tests，绑定 `9737863`，工作树干净）。
- 审批 `AR-20261224-0005-fb74`（看板「通过并执行」由负责人点击）→ job `J-20261224-000199-9184`
  **succeeded**（exit 0，约 262 s）；CI `51590707535` success；release workflow `51594932877` success；
  winget workflow `51595477611` success（显式 dispatch 级联；`WINGET_TOKEN` 未配置按设计跳过提交）；
  `verify-release.ps1 -Version v0.90.0` → `RELEASE VERIFIED (version)`（含 SHA256SUMS 与资产 digest 核对）。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.90.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.90.0` 通过。
- 本机安装已替换为 0.90.0（备份 `MemPilot.exe.0.89.0.bak`，sha256 与 release 一致，
  `FileVersion=0.90.0.0`、`ProductVersion=0.90.0+9737863…`，`--minimized` 运行中）。
- 本次发布内容：新页签「程序总览」（核心组、`Tag=programs`，页内三分区：已安装软件 / 服务（只读） / 启动项）：
  T01 `ProgramCatalogService` 扩展（SchemaVersion 1→2；保留无 exe 注册表条目；EstimatedSize/InstallDate/UninstallString/
  QuietUninstallString/RegistryKey 解析；全量 301 行；共享根目录不参与 `FindByPath` 前缀），程序总览行/搜索/筛选/详情
  （复制卸载命令 + 打开系统卸载入口，不执行卸载）+ 标记/取消自有项目；T02 服务只读盘点（状态/启动类型/进程/PID/驱动/
  所属程序/归属/路径 + 6 个筛选芯片，无启停/禁用按钮）；T03 启动项增强（来源/影响/恢复账本；补传计划任务与自动服务；
  账本列表 + 逐条恢复 + 恢复全部；从「可清理」页迁入）；T04 `ProgramInventory.ResolveOwnership` 三列表统一归属；
  T05 5 条新注毒（`programs-catalog-keeps-no-exe` / `programs-ownership-priority` / `programs-startup-impact-service` /
  `programs-startup-enum-tasks-services` / `services-scm-flags`）+ 1 条 XAML 守卫注毒（`programs-xaml-ledger-binding`）。
- 修既有缺陷：`ServiceService.EnumerateServices` 的 `EnumServicesStatusEx` 参数原传 `0xFFFFFFFF`（非法类型/状态掩码 →
  服务枚举恒空、分类 `svcByPid` 恒空）改为 `SERVICE_TYPE_ALL=0x3F` / `SERVICE_STATE_ALL=0x03` + `ERROR_MORE_DATA` 重试；
  `ScheduledTaskService.Parse` 跳过周期性重复表头与重复任务行并过滤 `\Microsoft\Windows\*` 内置任务与启动文件夹隐藏文件；
  `MainWindow.Tabs.cs` `node` 映射为 `node`，节点页自动轮询生效；`ProgramInventory.IsSharedDirectory` 防止 System32 /
  Program Files 根等共享目录被用作进程匹配或所属程序前缀（修 svchost→LiveCaptions 误关联与 166 进程误计）。
- 真机冒烟（安装版 0.90.0 + 临时 `MEMPILOT_DATA_DIR`，未碰 `%APPDATA%` 真实数据）：程序总览显示已安装软件 301
  （运行中 41）/ 服务 840（运行中 321 · 自动 127）/ 启动项 195（启用 191 · 已禁用 4 · 恢复账本 1）；自有项目筛选命中
  `WinMemoryCleaner` 且详情显示归属与「取消自有项目」；服务只读列表/筛选/所属程序正常；启动项按可逆→只读排序，
  账本区显示记录与「恢复选中」；中英文界面均正常；截图见 §1。
- 未验证 / 遗留：真实 Linux/cgroup 行为；compute-160 未更新；服务禁用/启动等可逆写操作未纳入本版（仍只读）；
  程序清单不执行卸载命令（只展示入口）；真实外部用户试用 / winget PR / SignPath 仍暂缓。

## 29. v0.91.0 发布回执（2026-12-25）

- 提交：`d48ccf8`（含 `572ef84` feat：程序管理 III——策略中心 + `d48ccf8` 列宽/截断/守卫原因文案与键数修正；含 0.91.0 版本号与文档）；
  tag `v0.91.0` 指向 `d48ccf8`；回执/manifest 提交随后 push main。
- 验证证据：`EV-20261225-001`（`wharf test memorytool`：default 链 pass，2063 tests，绑定 `d48ccf8`，工作树干净）。
- 审批 `AR-20261225-0001-c8d3`（看板「通过并执行」由负责人点击）→ job `J-20261225-000200-7b91`
  **succeeded**（exit 0，约 256 s）；CI `51731228885` success；release workflow `51731908117` success；
  winget workflow `51732413428` success（显式 dispatch 级联；`WINGET_TOKEN` 未配置按设计跳过提交）；
  `verify-release.ps1 -Version v0.91.0` → `RELEASE VERIFIED (version)`（含 SHA256SUMS 与资产 digest 核对）；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.91.0, latest tag v0.91.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.91.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.91.0` 通过。
- 本机安装已替换为 0.91.0（备份 `MemPilot.exe.0.90.0.bak`，sha256 与 release 一致 `04ee96b8…b0389`，
  `FileVersion=0.91.0.0`、`ProductVersion=0.91.0+d48ccf8…`，`--minimized` 运行中）。
- 本次发布内容：新页签「策略」（核心组、`Tag=policies`，页内三分区：策略规则 / 生效与命中 / 处置前预览）：
  T01 `PolicyStore`（`policies.json` SchemaVersion=1，copy-on-write；5 档模式、4 类目标、预算 MB、同目标去重）+
  `PolicyEvaluator`（命中来源分类/应用聚合/预算状态）+ `PolicyPreview`（四来源只读预览）+ `DisposalGuard` 偏好层
  `DisposalReject.Policy` / `PolicyOptIn`；T02 策略页（规则表 + 表单校验/回填/删除、生效与命中表 + 搜索 + 5 个筛选 +
  详情命中/边界说明 + 预填、处置前预览表 + 四路径开关状态 + 刷新）；T03 自动/手动边界统一（手动边界沿用
  `manualOverride=true`，自有项目/策略保护在确认框标注；复核队列不变；未新增绕过网关路径、未自动 L4）；
  T04 5 个新测试文件 + `UiStructureTests` 守卫 + 6 条注毒（`policy-whitelist-guard`、`policy-trimonly-l3`、
  `policy-allow-workload-optin`、`policy-unused-whitelist`、`policy-project-budget-override`、
  `policies-xaml-preview-binding`）全部 killed；T05 i18n 1214 → 1349 键（ja/ko/de/ru 3.3%）；ARCHITECTURE 14 可见页；
  DATA-DICTIONARY 增 `policies.json`。
- 修既有缺陷：`UnusedDetector` 未排除 `p.IsWhitelisted`（反馈保留/配置白名单）与策略白名单/保护进程
  （候选列表会出现但执行时被网关拦）→ 现为硬排除。
- 真机冒烟（0.91.0 构建 `d48ccf8` + 临时 `MEMPILOT_DATA_DIR`，未碰 `%APPDATA%` 真实数据）：策略页三分区切换正常；
  规则保存/同目标更新/删除/表单校验；生效与命中按 exe 聚合（规则命中、白名单拦截、超预算徽章、分类拒绝、模式保留、
  反馈保留、未识别复核队列）、详情命中/自动边界 L1–L4/手动边界；处置前预览显示 3 行（策略允许但分类拒绝 → 拦截；
  两个策略允许的 dummy 进程 → 将执行）；中英文均正常；截图见 §1。
- 未验证 / 遗留：真实 Linux/cgroup 行为；compute-160 未更新；真实外部用户试用 / winget PR / SignPath 仍暂缓；
  自动路径（AutoCleanup/JunkSweep/StartupJunk）仅在 dummy 目标与临时数据目录验证，未对真实用户进程执行策略放宽。

## 30. v0.92.0 发布回执（2026-12-25）

- 提交：`0c95a65`（含 `56a3a1f` feat：租约 I——服务端队列/超时取消/优先级与可让位/幂等键 + 租约页；
  `0c95a65` 租约页列宽/空态/holder 语义修正与截图、文案同步；含 0.92.0 版本号与文档）；
  tag `v0.92.0` 指向 `0c95a65`；回执/manifest 提交随后 push main。
- 验证证据：`EV-20261225-002`（`wharf test memorytool`：default 链 pass，2112 tests，绑定 `0c95a65`，工作树干净）。
- 审批 `AR-20261225-0003-710f`（看板「通过并执行」由负责人点击）→ job `J-20261225-000201-3a7f`
  **succeeded**（exit 0，约 339 s）；CI `51779655759` success；release workflow `51780201713` success；
  winget workflow `51780515354` success（显式 dispatch 级联；`WINGET_TOKEN` 未配置按设计跳过提交）；
  `verify-release.ps1 -Version v0.92.0` → `RELEASE VERIFIED (version)`（含 SHA256SUMS 与资产 digest 核对）；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.92.0, latest tag v0.92.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.92.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.92.0` 通过。
- 本机安装已替换为 0.92.0（备份 `MemPilot.exe.0.91.0.bak`，sha256 与 release 一致 `ffe6e8b7…afdf16a`，
  `FileVersion=0.92.0.0`、`ProductVersion=0.92.0+0c95a65…`，`--minimized` 运行中）。
- 本次发布内容：新页签「租约」（核心组末尾、`Tag=leases`，三表：活跃租约 / 服务端队列 / 最近排队记录 + 摘要卡 +
  当前腾挪 holder + 只读让位建议 + 取消选中排队 + 显式空态；只读观测）：
  T01 `LeaseQueuePolicy`（wait 0–600 钳制、priority→non-preemptible→FIFO 排序、请求指纹排除 `waitSeconds`、
  上限 32/最近 20/幂等 1024·24h）+ `LeaseManager` 状态机 `queued→reserving→active`（终态 `cancelled/timed_out/failed`）+
  内存幂等表（同 key 同指纹重放当前/终态快照 + `idempotentReplay`、不同指纹冲突、超时/取消/失败释放 key）+
  `RecentQueue` + `YieldSuggestions`（低优先级可让位活跃租约，只读，不自动释放）+ `TryReserve` 队列公平性；
  `AutoLeaseCoordinator` 有排队时 Skipped；`LeaseHttp` 每调用超时 + 新错误文案；
  T02 `LeaseApiService` 长轮询（`POST /api/lease` + `waitSeconds`；0 = 旧 409 契约）、后台队列泵、
  `GET /api/queue`、`DELETE /api/queue/{id}`、`Idempotency-Key` 头/body、断连自动取消、`/api/status` 增
  `lease.queue` / `lease.idempotency` / `queueLength` / limits、429 `queue_full`、连接上限 64；
  T03 租约页 VM/XAML/路由/刷新/取消排队 + MCP `mem_lease`（waitSeconds/idempotencyKey 进 body、新错误、长超时）+
  `lease run --idempotency-key`/body wait + `skills/mempilot/SKILL.md`；
  T04 新增 `LeaseQueueTests` / `LeaseApiQueueTests` / `LeasesPageTests` + 扩展 `AutoLeaseCoordinatorTests` /
  `McpServerTests` / `LeaseRunOptionTests` / `UiStructureTests`；6 条注毒（`lease-queue-priority-order`、
  `lease-queue-timeout`、`lease-queue-cancel`、`lease-idempotency-replay`、`lease-mcp-wait-forward`、
  `leases-xaml-queue-binding`）全部 killed；T05 i18n 1349 → 1407 键（ja/ko/de/ru 3.1%）；LEASE-API/ARCHITECTURE/
  I18N/ROADMAP/CHANGELOG/README/README-zh/SKILL/HANDOFF/PLAN 同步；ARCHITECTURE 15 可见页。
- 偏差/发现：`Preemptible` 此前只存不消费（与 CHANGELOG 0.62「用于建议」不符）→ 本版接入队列排序与只读让位建议，
  未放宽「不自动释放活跃租约 / 不自动处置进程」边界；`LeaseManager.BeginIdempotent` 先 `CheckExpirations` 避免重放读到
  「过期仍 active」快照；`/api/queue` 与租约页 handler 仅报告 `state=reserving`（新增 `LeaseManager.CurrentReserving`），
  不把活跃租约当 holder；租约页三表列宽与空态遮罩按 zh/en 实拍重调（空态下移到表头下），英文 `Common_ListSeparator`
  改 `, ` 并给让位建议补分隔空格、缺额格式改 `(-x)`。
- 真机冒烟（0.92.0 构建 `0c95a65` + 临时 `MEMPILOT_DATA_DIR`，未碰 `%APPDATA%` 真实数据）：临时租约 API
  （端口 52718/52719）上：4 个 ObserveOnly 种子租约（`requesterPid=999999`，未执行任何处置）形成活跃租约表；
  12 并发软租约请求（`waitSeconds=25`）形成 11 项排队并写入最近记录（该 soft 腾挪对本机安全子集执行 L1
  工作集压缩，无 L2/L3/L4）；页面显示摘要/活跃/排队/最近/让位建议、空态、取消排队；中英文均正常；截图见 §1。
- 未验证 / 遗留：真实 Linux/cgroup 行为；compute-160 未更新；真实外部用户试用 / winget PR / SignPath 仍暂缓；
  队列/断连取消仅在临时数据目录 + 本机回环用真实 TCP 验证；未对真实第三方客户端做兼容性验证（旧 wait=0 409
  契约由既有测试覆盖）；未对真实业务进程执行策略放宽。

## 31. v0.93.0 发布回执（2026-12-25）

- 提交：`d9efabe`（含 `beca085` feat：租约 II——验证链/结构化 relief/预算门槛/账本与证据视图；
  `d9efabe` 强化详情绑定守卫与账本保留期注毒锚点）；tag `v0.93.0` 指向 `d9efabe`；回执/manifest 提交随后 push main。
- 验证证据：`EV-20261225-003`（`wharf test memorytool`：default 链 pass，2162 tests，绑定 `d9efabe`，工作树干净）。
- 审批 `AR-20261225-0004-e41c`（看板「通过并执行」由负责人点击）→ job `J-20261225-000202-72bd`
  **succeeded**（exit 0，约 264 s）；CI `51795677134` success；release workflow `51796340246` success；
  winget workflow `51796715519` success（显式 dispatch；未配置 `WINGET_TOKEN` 按设计跳过提交）；
  `verify-release.ps1 -Version v0.93.0` → `RELEASE VERIFIED (version)`；`check-version-identity.ps1 -RequireRelease` →
  `version identity ok: csproj 0.93.0, latest tag v0.93.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.93.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.93.0` 通过。
- 本机安装已替换为 0.93.0（备份 `MemPilot.exe.0.92.0.bak`，sha256 与 release 一致 `eab2a74e…1f227a`，
  `FileVersion=0.93.0.0`、`ProductVersion=0.93.0+d9efabe…`，`--minimized` 运行中，crash.log 无增量）。
- 本次发布内容：
  - 验证链：`/api/plan` 返回 `planId`/`generatedUtc`/`budget`；`POST /api/lease` 可选 `planId`
    （未知/过期 400 `plan_not_found`、指纹不匹配 400 `plan_mismatch`，均释放幂等键），匹配后租约与响应带
    `plan`、`budget`、`restoreSummary`、`verdict`（`failed > restore_incomplete > observed_only > shortfall > verified`）；
    挂起进程恢复 `outcome`（`pending/restored/exited/failed`，exited 中性）。
  - 结构化 relief + 失败/回滚：`LeaseReliefResult` 增 action/observeReason/error/rollback/trim 尝试与释放字节/
    suspend 候选与字节；执行器异常回滚已挂起进程并返回 500 `relief_failed` + `leaseId` + `rolledBack`；
    占位丢失恢复孤儿 + `reservation_lost`；`FinishLease` 先恢复再刷新幂等终态快照再写账本再发事件；
    决策日志增 `lease.failed`/`lease.restore_incomplete`。
  - 预算：`LeaseBudgetPolicy` 纯函数（项目预算 = 项目策略规则 > 外部清单；应用预算 = requester 进程映像命中
    path/directory/name 策略规则；同作用域 live/queued target 合计）；`TryReserve`/`TryEnqueue` 锁内原子拒绝，
    超限 409 `lease_budget_exceeded`（带逐作用域 committed/available/remaining，不占位/不入队/不锁幂等键）。
  - 账本与导出：`lease-ledger.jsonl`（按需创建、30 天/1000 条、坏行容忍、写失败 fail-soft）记录终态 lease 与
    queue 条目；`GET /api/leases/ledger?limit=N`、`GET /api/lease/{id}/evidence`；`mempilot lease export
    [--out] [--format json|csv] [--limit N]`；`/api/status` 增 `lease.budget/evidence/ledger/plan-link` 能力与账本 limits。
  - CLI/MCP：`lease run` 先预演并传 `planId`、结果行追加 `verdict`、exited 中性、预算冲突退出 4；MCP `mem_lease`
    透传 `planId`、识别预算错误不重试、归还摘要含 exited/verdict；`LeaseHttp.Explain` 新错误文案。
  - 租约页 master-detail：左侧活跃租约/服务端队列/租约账本三表（选中保持，活跃转终态自动选账本同 Id 行）+
    右侧「租约详情与证据」五段验证链（预演/申请实测+结构化腾挪/归还/预算/恢复+挂起进程行）+ 导出租约账本按钮；
    只读边界不变（无释放/续期/处置入口）。
  - 测试/守卫：新增 `LeaseEvidenceTests`/`LeaseLedgerTests`/`LeaseBudgetTests`/`LeaseApiEvidenceTests`/
    `LeaseManagerEvidenceTests`/`LeaseExportCommandTests`，扩展 `LeasesPageTests`/`UiStructureTests`/`McpServerTests`/
    `OpenSourceReadinessTests`；10 条新注毒全部 killed（复测修正了账本保留期锚点与详情绑定精确断言）。
- 偏差/发现：`lease-ledger` 保留期初版注毒锚点命中冗余的 Append 早退（TrimLocked 仍会裁剪）导致 survived →
  改锚到 TrimLocked 的 cutoff 判定并复测 killed；`UiStructureTests` 原 `{Binding LeaseDetailRestoreText` 前缀
  断言可被 `...TextX` 绕过 → 改为带闭合引号的精确绑定断言；租约页刷新时若选中活跃租约终止并进入账本会自动
  保持同 Id 选中（修复选中在按下/抬起间跨行丢失）；本机测试遵循负责人新要求：收到反馈后所有截图/接口验证改用
  ObserveOnly（`requesterPid=999999`），不再在本机触发真实腾内存/挂起；真实 L1/L2 完整模拟留待笔记本
  （`jishi-laptop`）。
- 临时数据验证（`MEMPILOT_DATA_DIR`，未触碰真实 `%APPDATA%`）：临时租约 API 上验证 observe-only 证据链
  （planId→lease→release→ledger→evidence/ledger 端点、预算 409、32 并发 observe-only 形成 20+ 排队项）；
  `mempilot lease export --format json/csv` 对临时账本导出成功；中英文租约页三表 + 详情面板 + 导出按钮实拍无截断；
  预算拒绝/失败回滚/挂起恢复 outcome/队列账本由 2162 条单测与 `LeaseApiEvidenceTests` 覆盖。
- 未验证 / 遗留：真实 L2 硬租约挂起/归还恢复未在本机执行（按负责人要求留待笔记本完整模拟）；真实 Linux/cgroup
  行为；compute-160 未更新；真实外部用户试用 / winget PR / SignPath 仍暂缓；`lease run` 真实端到端仅由单测
  + mock/临时路径覆盖（未在本机触发真实 soft relief）；未做真实第三方客户端兼容验证；账本 30 天/1000 条裁剪仅单测覆盖。

## 32. v0.94.0 发布回执（2026-12-26）

- 提交：`0e96fa8`（含 `25255e6` feat：租约 III——事件流/SSE/统一 schema/CLI·MCP·Python SDK/事件时间线；
  `0e96fa8` 截图与实施记录）；tag `v0.94.0` 指向 `0e96fa8`；回执/manifest 提交随后 push main。
- 验证证据：`EV-20261226-001`（`wharf test memorytool`：default 链 pass，2210 tests，绑定 `0e96fa8`，工作树干净）。
- 审批 `AR-20261226-0001-2f31`（看板「通过并执行」由负责人点击）→ job `J-20261226-000203-0188`
  **succeeded**（exit 0，约 281 s）；CI `51804041391` success；release workflow `51877289694` success；
  winget workflow `51877662594` success（显式 dispatch；未配置 `WINGET_TOKEN` 按设计跳过提交）；
  `verify-release.ps1 -Version v0.94.0` → `RELEASE VERIFIED (version)`；`check-version-identity.ps1 -RequireRelease`
  → `version identity ok: csproj 0.94.0, latest tag v0.94.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.94.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.94.0` 通过。
- 本机安装已替换为 0.94.0（备份 `MemPilot.exe.0.93.0.bak`，sha256 与 release 一致 `ffbdb7e3…e7a942`，
  `FileVersion=0.94.0.0`、`ProductVersion=0.94.0+0e96fa8…`，`--version`=0.94.0，`--minimized` 运行中，crash.log 无增量）。
- 本次发布内容：
  - 事件模型与存储：`LeaseEvents`（13 类事件：`lease.queued/promoted/started/renewed/released/expired/failed/
    restore_incomplete/guard_alert/queued_timeout/queued_cancelled/queued_failed/budget_rejected`；
    `LeaseEventEntry` schemaVersion 1、单调 `seq` + 游标 `evt-NNNNNNNNNNNN`、entity/taskId/leaseId/state/verdict/
    amounts/planId/restore/node）；`LeaseEventStore`（`lease-events.jsonl`：构造只读、Append 才建文件、seq 重启
    接续、2000 条/7 天、坏行容忍、写失败 fail-soft）；`LeaseManager` 在入队/晋升/开始/续期/归还/过期/失败/恢复
    不完整/守护告警/排队终态记录事件；API 预算拒绝写 `lease.budget_rejected`（task 实体，不建租约）。
  - 统一 schema 与 taskId：`UnifiedSchema`（schemaVersion 1；`task`/`lease`/`resource` 投影 + `Describe`）；
    可选 `taskId`（trim、≤64）经 `/api/plan`、`/api/lease` 全链路进入租约快照、事件、证据与账本。
  - 事件 API 与 SSE：`GET /api/events?after=<cursor>&limit=&types=&waitSeconds=`（缺省返回最近一批；游标长轮询
    最长 30 s；过期游标 410 `cursor_expired`、非法游标 400 `bad_cursor`）；`GET /api/events/stream`（SSE：
    `id`/`event`/`data`、15 s 心跳、`Last-Event-ID` 优先于 `after`、单连接最长 10 分钟、独立 8 槽并发
    → `503 sse_busy`）；`GET /api/schema`；`/api/status` 增 `schemaVersion`/`nodeId`/`eventsLatestCursor`/
    `sseConnections`、caps `lease.events/lease.sse/lease.schema/lease.task-schema` 与 limits
    `eventsMaxEntries=2000/eventsRetentionDays=7/maxEventWaitSeconds=30/maxEventLimit=500/maxSseConnections=8/maxEventWaiters=16`。
  - CLI/MCP/SDK：新增 `mempilot lease <status|plan|acquire|renew|release|queue|cancel|events|evidence|ledger>`
    （`--json`、`--port/--data-dir/--token`；`events --follow` 长轮询、`--json-lines`）、`lease run --task-id`；
    MCP 新增 `mem_events`/`mem_queue`/`mem_evidence`，`mem_plan`/`mem_lease` 透传 `taskId`；零依赖 Python SDK
    `tools/mempilot_sdk.py`（`MempilotClient` + `with client.lease(...)` + `iter_events`/`iter_sse` + 类型化异常）；
    `tools/lease-example.py` 改用 SDK、新增 `tools/lease-events-demo.py` 与 `tools/tests/test_mempilot_sdk.py`。
  - 应用内事件时间线与通知：租约页新增只读「事件时间线」（最近 50 条、新→旧、游标摘要、显式空态）与详情第 6 段
    事件；失败/恢复不完整改为托盘气泡（不抢主页横幅），排队类仅决策日志/事件流；无新增页面（15 可见页不变）。
  - 文档/测试：新增 `docs/PLAN-v0.94.0.md`/`docs/EVENTS.md`/`docs/UNIFIED-SCHEMA.md`；更新 `LEASE-API`/
    `ARCHITECTURE`/`DATA-DICTIONARY{,.en}`/`I18N`（en/zh 1506 键，ja/ko/de/ru 44 键 2.9%）/`ROADMAP{,.en}`/
    `CHANGELOG`/`README{,-zh}`/`RELEASE-READINESS{,.en}`/`skills/mempilot/SKILL.md`；2210 tests 全绿（新增
    `LeaseEventStoreTests`/`LeaseSchemaTests`/`LeaseManagerEventsTests`/`LeaseApiEventsTests`/`LeaseClientCommandTests`
    等）；12 条新注毒全部 killed；Python 38 tests（SDK 7 例）。
- 偏差/发现：`LeaseEventStore.Load` 的 `_needsRewrite` 改用 `nonEmpty != valid.Count || _entries.Count != before`；
  CLI/MCP 的 `types` 查询参数经 `Uri.EscapeDataString` 编码为 `%2C`（测试按实际编码断言）；SSE 使用独立连接槽
  避免长连接占用 64 个普通槽；实时证据字段名是 `outcome`（`LeaseEvidenceEntry`）。
- 临时数据验证（`MEMPILOT_DATA_DIR`，未触碰真实 `%APPDATA%`，全部 ObserveOnly `requesterPid=999999`）：0.94.0
  Release 构建 + 临时 API（52720/52721）上 SDK `status/plan/lease/evidence/events/schema`、CLI
  `status/events/acquire/evidence/release/ledger`、`curl -N /api/events/stream?after=...` 回放全部通过；zh/en
  租约页时间线 + 详情第 6 段实拍无截断。
- 未验证 / 遗留：真实 L2 硬租约挂起/恢复未在本机执行（按负责人要求留待笔记本完整模拟）；真实 Linux/cgroup
  行为；compute-160 未更新；真实外部用户试用 / winget PR / SignPath 暂缓；SSE 真实浏览器/代理兼容仅原始 TCP
  测试覆盖；事件 2000 条/7 天裁剪仅单测覆盖。

## 33. v0.95.0 发布回执（2026-12-26）

- 提交：`856d6ab`（feat：Linux I——node.json 配置化、日志/JSONL 轮转、daemon 心跳与自恢复、health/doctor 增强、
  安装/升级/卸载脚本、节点页健康卡与 Web 看板健康信息；含 Run.Text OneWay 修复）、`6cbf5d9`（docs/截图/实施记录）、
  `a5e1082`（fix：发布 job 精简 PATH 下优先 Git Bash）、`23aa5f3`（fix：NetworkHardeningTests 串行化）；
  tag `v0.95.0` 指向 `23aa5f3`；回执/manifest 提交随后 push main。
- 验证证据：`EV-20261226-004`（`wharf test memorytool`：default 链 pass，2260 tests，绑定 `23aa5f3`，工作树干净）。
- 审批 `AR-20261226-0004-8019`（看板「通过并执行」由负责人点击）→ job `J-20261226-000206-3969` **succeeded**
  （exit 0，约 297 s）；CI `51896744733` success；release workflow `51897273988` success；winget workflow
  `51897713774` success（显式 dispatch；未配置 `WINGET_TOKEN` 按设计跳过提交）；`verify-release.ps1 -Version v0.95.0`
  → `RELEASE VERIFIED (version)`；`check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.95.0, latest tag v0.95.0`。
- 两次失败与处理（均与功能无关，按 SOP abandon 后重走）：`J-20261226-000204-7195` 因发布 job 精简 PATH 选到
  `C:\Windows\System32\bash.exe`（WSL 占位）致 `NodeInstallScriptTests` 9 例失败 → `a5e1082` 优先 Git 安装路径并跳过
  WSL 占位；`J-20261226-000205-8299` 因既有并行竞态 `NetworkHardeningTests` 与 `MainViewModel` 构造的
  `OnlineLookupService.LoadCache` 静态缓存路径交错 → `23aa5f3` 给该测试类独立 `DisableParallelization` 集合。
  两次 failed lifecycle 已归档 `abandoned-0.95.0-*.json`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.95.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.95.0` 通过。
- 本机安装已替换为 0.95.0（备份 `MemPilot.exe.0.94.0.bak`，sha256 与 release 一致 `179b0838…ef6e1`，
  `FileVersion=0.95.0.0`、`ProductVersion=0.95.0+23aa5f3…`，`--version`=0.95.0，`--minimized` 运行中 pid 22248，crash.log 无新增）。
- 本次发布内容：
  - 配置化：新增 `node.json`（schemaVersion 1：daemon.intervalSeconds、retention.sessionsDays/historyDays/maxJsonlBytes/maxJsonlFiles、
    logging.maxBytes/maxFiles、web.host/port/readOnly），坏文件/缺字段回退默认并钳制；`mempilot config [--json]` 展示生效配置与来源；
    CLI 显式参数 > node.json > 默认；daemon 每 tick 监听 `node.json`/`policy.json` 变化热重载，坏文件保留上次有效配置并记录
    `configError`；`policy.json` 仍管策略。
  - 日志轮转：新增 `logs/mempilotd.log` / `logs/web.log`（按大小轮转，默认 1 MB × 3 份，0600，fail-soft）；按日 JSONL
    （sessions/scopes/policy）加单文件上限（默认 16 MB × 3，`.1`..`.3`，读取合并、清理兼容轮转文件）；
    `mempilot logs [--tail N] [--json]` 查看运行日志尾部。
  - 心跳/自恢复/健康：daemon 每 tick 原子写 `<data>/health.json`（pid/version/startedUtc/lastTickUtc/running/ticks/
    intervalSeconds/lastTickDurationMs/consecutiveErrors/lastError/configError/managerCgroup/policyMode/uncleanRestarts），
    退出写 running=false，启动检测上次非正常退出计数；周期重解析 systemd user manager cgroup 变化即更新；
    tick/策略异常累计连续错误、成功归零，≥3 标 degraded；新增 `mempilot health [--json]`（doctor critical + 心跳新鲜度
    `max(3×interval,30s)` + PID 存在性，输出 ok|degraded|down，仅 ok 退出 0）；doctor 新增 node-config、data-dir-writable、
    disk-space、daemon-heartbeat、systemd-units（unit 文件 + systemctl is-active）、linger 检查（非 Linux 跳过/非 critical）。
  - Web 健康：`/api/node/health` 增 `schemaVersion`/`nodeStatus`（ok|degraded|down）/`nowUtc`/`uptimeSeconds`/`daemon` 摘要
    （保留 ok/version/readOnly 旧字段）；内嵌看板新增健康 pill 与 Daemon/最后心跳/运行时长/连续错误卡片。
  - 安装/升级/卸载脚本：`tools/install-linux-node.sh`（复制二进制+`mempilotd` 链接、生成 `mempilotd.service`/`mempilot-web.service`
    （Restart=always/RestartSec=3/TimeoutStopSec=15、可选 `MEMPILOT_DATA_DIR`）、enable/restart/is-active 校验、`--dry-run`、
    幂等）、`tools/upgrade-linux-node.sh`（备份 `mempilot.prev`→替换→重启→is-active，失败自动回滚重启）、
    `tools/uninstall-linux-node.sh`（停用禁用/删 unit/删二进制；默认保留数据，`--purge-data` 才删）；均无需 root。
  - 节点页可视化：算力节点页新增「节点健康」卡（健康/降级/守护未运行或心跳过期/旧节点不可用 + 守护 PID/最近心跳/
    运行时长/采样间隔/连续错误/上次异常退出），旧节点缺失字段兼容；无新增页面（15 可见页不变）；修复基线 XAML 缺陷：
    scope 行 6 处 `<Run Text="{Binding ...}"/>` 绑定只读属性（Run.Text 默认 TwoWay）改 `Mode=OneWay`。
  - 文档/测试：新增 `docs/PLAN-v0.95.0.md`；更新 `LINUX-NODE{,.en}`、`ARCHITECTURE`、`DATA-DICTIONARY{,.en}`、
    `I18N`（en/zh 1515 键，ja/ko/de/ru 44 键 2.9%）、`ROADMAP{,.en}`、`CHANGELOG`、`README{,-zh}`、`RELEASE-READINESS{,.en}`、
    `skills/mempilot/SKILL.md`；2260 tests 全绿（新增 `NodeConfigTests`/`NodeLogRotationTests`/`NodeHealthTests`/
    `NodeInstallScriptTests` 等）；13 条新注毒全部 killed；Python 38 tests。
- 偏差/发现：`FileRotation.EnumerateWithRotations` 初版 Windows 通配符 `name.*` 匹配基文件致后缀切片越界被 catch 吞掉
  （会话读取返回空）→ 改为遍历目录前缀精确判断；真机截图暴露节点页 Run.Text 只读属性 TwoWay 崩溃（此前无节点页截图/
  真机覆盖）→ OneWay 修复并加 `UiStructureTests` 闭合断言；安装脚本测试在 wharf 发布 job 精简 PATH 下选到 WSL
  `bash.exe` 占位 → 优先 Git 安装路径；`NetworkHardeningTests` 静态缓存并行竞态 → 独立串行集合。
- 临时数据验证（`MEMPILOT_DATA_DIR`，未触碰真实 `%APPDATA%`）：0.95.0 Release 构建 + 本地回环假节点 API
  （`127.0.0.1:52795`）实拍 zh/en 节点页健康卡；脚本测试在 Git Bash + 临时 HOME + fake systemctl 下真实执行
  install/upgrade/uninstall 与回滚；复现并验证发布 job 精简 PATH 下 9 例脚本测试通过。
- 未验证 / 遗留：真实 Linux 主机（compute-160 未更新、未连接）上的 systemd/linger/cgroup 安装/升级/卸载、心跳与
  doctor 检查未验证；真实 GPU/多节点/任务队列属 v0.96+；其余遗留同 v0.94.0（真实 L2 硬租约留笔记本、外部试用/winget PR/SignPath 暂缓）。

## 34. v0.96.0 发布回执（2026-12-26）

- 提交：`b118d58`（feat：Linux II——后台作业、限额、时间线与节点页任务列表）、`b851892`（docs：实施记录与注毒验证结果）；
  tag `v0.96.0` 指向 `b851892`；回执/manifest 提交随后 push main。
- 验证证据：`EV-20261226-005`（`wharf test memorytool`：default 链 pass，2300 tests，绑定 `b851892`，工作树干净）。
- 审批 `AR-20261226-0005-c639`（看板「通过并执行」由负责人点击）→ job `J-20261226-000207-5ac5` **succeeded**
  （exit 0，约 498 s）；CI `51933128551` success；release workflow `51933494717` success；winget workflow
  `51933899571` success（显式 dispatch；未配置 `WINGET_TOKEN` 按设计跳过提交）；`verify-release.ps1 -Version v0.96.0`
  → `RELEASE VERIFIED (version)`；`check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.96.0, latest tag v0.96.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.96.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.96.0` 通过。
- 本机安装已替换为 0.96.0（备份 `MemPilot.exe.0.95.0.bak`，sha256 与 release 一致 `2fb4a2ff…d16a856`，
  `FileVersion=0.96.0.0`、`ProductVersion=0.96.0+b851892…`，`--version`=0.96.0，`--minimized` 运行中 pid 46988，crash.log 无新增）。
- 本次发布内容：
  - 后台作业：transient service（`systemd-run --user --quiet --collect --unit=... --slice=mempilot.slice`）+
    `mempilot jobs exec` worker；`mempilot jobs submit/list/show/logs/cancel/replay`；状态
    `queued→running→succeeded|failed|canceled|timed_out|lost` 追加写入 `<data>/jobs-yyyyMMdd.jsonl`，同一 id 取最后一行，
    **终态不可覆盖**；`--timeout-seconds`（到点杀进程树 → `timed_out`/124）、取消（`systemctl --user stop` → `canceled`/143）；
    `logs/jobs/<id>.log` 合并 stdout/stderr 按 `node.json.jobs.logMaxBytes/logMaxFiles` 轮转；`timelines-yyyyMMdd.jsonl`
    记录每个采样点，`jobs replay <id>`（也支持 run 的 session id）回放。
  - 限额与配置：单元泛化 `.scope|.service`（`CgroupV2.ListUnits`、unit 名校验/组解析/MakeServiceUnitName）；
    `run`/`jobs` 支持 `--cpu-percent`（`CPUQuota=<N>%`）与 `--pids-max`（`TasksMax`），`policy.json` 组新增默认
    `cpuQuotaPercent`（1..100000）/`pidsMax`（1..4194304），CLI > 组 > 内置默认；`node.json` 新增 `jobs` 段
    （retentionDays/defaultTimeoutSeconds/maxTimeoutSeconds/sampleIntervalMs/logMaxBytes/logMaxFiles/reconcileGraceSeconds）；
    `config` 输出体现。
  - daemon：每 tick 把非终态、超过宽限期且 unit 已不在 slice 的作业标 `lost`（warn 日志）；启动/跨日清理 jobs/timelines/job 日志。
  - 可视化与 API：只读 `GET /api/node/jobs`（days/limit/status 校验，非法参数 400）；内嵌 Web 看板新增后台任务表；
    Windows「算力节点」页新增「后台任务」列表（旧节点无该 API 时为空表、失败/未配置时清空）；新增 zh/en 键 3 个（共 1518，ja/ko/de/ru 44 / 2.9%）。
  - 文档/测试：新增 `docs/PLAN-v0.96.0.md`；更新 `LINUX-NODE{,.en}`、`ARCHITECTURE`、`DATA-DICTIONARY{,.en}`、
    `I18N`、`ROADMAP{,.en}`、`CHANGELOG`、`README{,-zh}`、`RELEASE-READINESS{,.en}`、`HANDOFF`；2300 tests 全绿（新增
    `NodeJobsTests` 等）；10 条新注毒全部 killed；App/Node Release `-warnaserror` 0 警告；Python 工具测试 OK。
- 临时数据验证（`MEMPILOT_DATA_DIR`，未触碰真实 `%APPDATA%`）：0.96.0 Release 构建 + 本地回环假节点 API
  （`127.0.0.1:52796`）实拍 zh/en 节点页后台任务列表；worker 在 Windows 上以 `cmd.exe` 真实子进程覆盖成功/失败/启动失败/
  超时杀进程树；`jobs submit/cancel` 用注入 runner 覆盖参数与状态流；staging 数据目录用真实 0.96.0 CLI
  验证 `jobs list/show/replay --json`、`config --json` jobs 字段、`node.json` 钳制。
- 未验证 / 遗留：真实 Linux 主机（compute-160 未更新、未连接）上的 systemd transient service / `mempilot jobs exec` /
  `CPUQuota` / `TasksMax` / 超时杀进程树 / 取消（SIGTERM）/ `--collect` 卸载行为，以及真实 cgroup 采样时间线；
  真实 GPU/多节点属 v0.97/v0.98；其余遗留同 v0.95.0（真实 L2 硬租约留笔记本、外部试用/winget PR/SignPath 暂缓）。

## 35. v0.97.0 发布回执（2026-12-27）

- 提交：`c657629`（feat：Linux III——多节点看板、统一 node API 与安全选项）、`4296d92`（feat：节点总览短健康标签 + 11 条注毒注册）、
  `2966b39`（docs：实施计划与记录、版本 0.97.0、多节点截图与文档同步）；tag `v0.97.0` 指向 `2966b39`；回执/manifest 提交随后 push main。
- 验证证据：`EV-20261227-001`（`wharf test memorytool`：default 链 pass，2337 tests，绑定 `2966b39`，工作树干净）。
- 审批 `AR-20261227-0001-808a`（看板「通过并执行」由负责人点击）→ job `J-20261227-000208-08db` **succeeded**
  （exit 0，约 505 s）；CI `52099870846` success；release workflow `52100232524` success；winget workflow
  `52100704290` success（显式 dispatch；未配置 `WINGET_TOKEN` 按设计跳过提交）；`verify-release.ps1 -Version v0.97.0`
  → `RELEASE VERIFIED (version)`；`check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.97.0, latest tag v0.97.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.97.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.97.0` 通过。
- 本机安装已替换为 0.97.0（备份 `MemPilot.exe.0.96.0.bak`，sha256 与 release 一致 `8e67779c…4dd879a5b`，
  `FileVersion=0.97.0.0`、`ProductVersion=0.97.0+2966b39…`，`--version`=0.97.0，`--minimized` 运行中 pid 40200，crash.log 无新增）。
- 本次发布内容：
  - 统一 node API：`GET /api/node/meta`（protocolVersion 2：稳定 `nodeId`/`name`/`version`/`readOnly`/`capabilities[]`/
    `writeCapabilities[]`/`startedUtc`/`nowUtc`）；`node-id.txt`（`n-` + 16 hex，0600）；`node.json.node.name`（空回退主机名→`"node"`）；
    只读 `GET /api/node/jobs/logs?id=&tail=`（id 白名单、tail 1..2000、400/404 语义）；默认关闭的
    `POST /api/node/jobs/cancel`（需非只读 + `web.allowRemoteCancel=true`；只 `systemctl --user stop` 该作业记录的 unit；
    403 `read_only`/`remote_cancel_disabled`，409 `already_terminal`/`cancel_failed`）；`mempilot token [--rotate]`
    （只报路径/存在/长度，不打印 token 值）与 `config` 输出新字段。
  - Windows 多节点：`AppConfig.NodeApiNodes`（id/name/endpoint/token/enabled/allowWrites/expectedNodeId；逐节点 DPAPI token；
    旧单节点幂等迁移为 `default` 节点）；每节点写开关；首次刷新绑定 nodeId、不一致禁写并警告、设置页重新保存清零重新信任；
    多节点总览表（名称/状态/版本/主机内存/Slice/Scope/健康短标签/写权限/地址/查看）+ 选中节点详情（健康/摘要/策略/scope/趋势/
    会话/任务/事件）；所有启用节点并行 meta+status+health、单节点失败只影响该行、选中节点失败清空详情并标「数据已过期」；
    总览/scope/任务行按 Id 就地合并保持按钮稳定；后台任务「取消」按钮（需写开关+能力+作业非终态）；设置页节点清单
    （添加/更新/编辑/删除 + 写开关/启用 + nodeId 重新信任）；旧节点无 meta 时按旧能力降级（冻结/解冻仍按 readOnly，不显示取消按钮）。
  - 文档/测试：新增 `docs/PLAN-v0.97.0.md`；更新 `LINUX-NODE{,.en}`、`ARCHITECTURE`、`DATA-DICTIONARY{,.en}`、
    `I18N`（en/zh 1565 键；ja/ko/de/ru 44 / 2.8%）、`ROADMAP{,.en}`、`CHANGELOG`、`README{,-zh}`、
    `RELEASE-READINESS{,.en}`、`HANDOFF`；2337 tests 全绿（新增 `NodeMultiNodeTests` 与 2 条 `UiStructureTests`）；
    11 条新注毒全部 killed；App/Node Release `-warnaserror` 0 警告；Python 工具测试 OK。
- 临时数据验证（`MEMPILOT_DATA_DIR`，未触碰真实 `%APPDATA%`）：0.97.0 Release 构建 + 双回环假节点 API
  （`127.0.0.1:52796`/`52797`）实拍 zh/en 多节点看板；staging 目录用真实 0.97.0 CLI 验证 `config`
  （node.name/allowRemoteCancel）、`token --rotate`（64 hex、输出不含 token）、`jobs list/logs --json`。
- 未验证 / 遗留：真实 Linux 主机（compute-160 未更新、未连接）上的 `/api/node/meta`、`node-id.txt`、`token --rotate`、
  远程取消（`systemctl --user stop`）/作业日志，以及 v0.96 遗留的 transient service / `CPUQuota` / `TasksMax` / 超时 /
  取消 / `--collect` 行为与真实多节点网络；真实 GPU 属 v0.98；其余遗留同 v0.96.0（真实 L2 硬租约留笔记本、外部试用/winget PR/SignPath 暂缓）。

## 36. v0.98.0 发布回执（2026-12-27）

- 提交：`f173a5d`（feat：Linux IV——GPU 观测/准入、深层隔离与 GPU 卡片）、`1fe8a2d`（feat：13 条注毒注册）、
  `38dd09a`（docs：实施计划与记录、版本 0.98.0、GPU 截图与文档同步）；tag `v0.98.0` 指向 `38dd09a`；回执/manifest 提交随后 push main。
- 验证证据：`EV-20261227-002`（`wharf test memorytool`：default 链 pass，2366 tests，绑定 `38dd09a`，工作树干净）。
- 审批 `AR-20261227-0002-14bf`（看板「通过并执行」由负责人点击）→ job `J-20261227-000209-b0f4` **succeeded**
  （exit 0，约 488 s）；CI `52107249140` success；release workflow `52107621956` success；winget workflow
  `52108072373` success（显式 dispatch；未配置 `WINGET_TOKEN` 按设计跳过提交）；`verify-release.ps1 -Version v0.98.0`
  → `RELEASE VERIFIED (version)`；`check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.98.0, latest tag v0.98.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.98.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.98.0` 通过。
- 本机安装已替换为 0.98.0（备份 `MemPilot.exe.0.97.0.bak`，sha256 与 release 一致 `0e8fdac1…d1a97d7c5`，
  `FileVersion=0.98.0.0`、`ProductVersion=0.98.0+38dd09a…`，`--version`=0.98.0，`--minimized` 运行中 pid 18724，crash.log 无新增）。
- 本次发布内容：
  - 节点侧 GPU 观测/准入：`GpuProbe`（`nvidia-smi` CSV 解析、`[N/A]`→null、MiB→bytes、按 `cgroup.procs` 归属托管 unit、
    不可用诚实返回 `available=false`+`error`）；`GET /api/node/gpu`、`mempilot gpu`、doctor `gpu` 非 critical；
    `/api/node/meta` 增只读能力 `"gpu"` 与 `controllers[]`（protocolVersion 仍 2）；`--gpu-devices`（`CUDA_VISIBLE_DEVICES`
    软隔离，子进程同样注入）、`--gpu-memory-mb`（提交前准入：设备不存在/free 未知/显存不足/探测不可用均 fail-closed；
    `run` exit 1、`jobs submit` 不写 job 不调 systemd-run；无硬 VRAM 配额）；policy.json 组默认 `gpuDevices`/`gpuMemoryMb`。
  - 深层 cgroup 隔离与观测：`--cpus`（`AllowedCPUs`）、`--memory-min-mb`（`MemoryMin`）、`--io-weight`（`IOWeight`）+
    组默认 `cpus`/`memoryMinMb`/`ioWeight`（CLI > 组 > 默认）；`ScopeStats` 增 `memoryMinBytes`/`cpus`/`ioWeight`/
    `cpuThrottledUsec`/`cpuThrottledCount`/`memoryMaxEvents`；`SessionAggregator`/`SessionRecord`/`JobRecord` 增
    `memoryMinBytes`/`cpus`/`ioWeight`/`gpuDevices`/`gpuMemoryMb`/`cpuThrottledUsec`/`oomKills`/`memoryMaxEvents`。
  - Windows 节点页：只读 GPU 卡片（summary/设备行/进程归属/不可用/请求失败/旧节点 legacy/失败清空；仅 meta 声明 gpu
    才请求 `/api/node/gpu`）；`NodeMetaResponse.Controllers`/`NodeGpuResponse` 等 DTO；11 个 zh/en 键（共 1576）。
  - 文档/测试：新增 `docs/PLAN-v0.98.0.md`；更新 `LINUX-NODE{,.en}`、`ARCHITECTURE`、`DATA-DICTIONARY{,.en}`、
    `I18N`（en/zh 1576 键；ja/ko/de/ru 44 / 2.8%）、`ROADMAP{,.en}`、`CHANGELOG`、`README{,-zh}`、
    `RELEASE-READINESS{,.en}`、`HANDOFF`；2366 tests 全绿（新增 `NodeGpuAndIsolationTests`、`NodeGpuPageTests`、
    `UiStructureTests.NodePage_HasGpuCardBindings`）；13 条注毒全部 killed；App/Node Release `-warnaserror` 0 警告；Python 工具测试 OK。
- 临时数据验证（`MEMPILOT_DATA_DIR`，未触碰真实 `%APPDATA%`）：0.98.0 Release 构建 + 双回环假节点 API
  （`127.0.0.1:52796`/`52797`，含 `/api/node/gpu`）实拍 zh/en GPU 卡片；staging 目录用真实 0.98.0 CLI 验证
  `config`（组 cpus/memoryMin/ioWeight/gpuDevices/gpuMemoryMb）、`gpu --json`（本机 Windows nvidia-smi 实测
  available=true、1 设备）、`run`/`jobs submit --help` 新参数、非法参数 exit 2。
- 未验证 / 遗留：真实 Linux + NVIDIA 驱动上的 `nvidia-smi` 探测/进程归属、`AllowedCPUs`/`MemoryMin`/`IOWeight`
  生效与 cpuset/io 控制器委托、GPU 显存准入真实行为，以及 v0.96/v0.97 遗留的 transient service / `CPUQuota` /
  `TasksMax` / meta / cancel 等真实主机行为（compute-160 未连接，留待真实 Linux 专项窗口）；其余遗留同 v0.97.0
  （真实 L2 硬租约留笔记本、外部试用/winget PR/SignPath 暂缓）。

## 37. v0.101.0 发布回执（2026-12-28）

- 提交：`7ab5862`（A：租约核心改革）、`31159c6`（A：文档回填）、`d9ee37e`（B：三域资源治理）、
  `020c583`（C：Linux AMD GPU/算力机共管）、`3a1305c`（D：exporter lease/self/extra）、`46a0d18`（E：20 项目规划与 L2 文档）、
  `ce5e465`（`lease run` 管道调用输出透传修复）；tag `v0.101.0` 指向 `ce5e465`；回执/manifest 提交随后 push main。
  码头仓库对应 D 提交 `c27b26b`（v0.154.0 内部版本）；19 个项目租约切换提交见 `docs/PLAN-E-LEASE-ROLLOUT.md`。
  v0.99.0 / v0.100.0 未单独发布，功能并入 v0.101.0。
- 验证证据：`EV-20261228-004`（`wharf test memorytool`：default 链 pass，2486 tests，绑定 `ce5e465`，工作树干净；
  因当时本机安装仍是 0.98.0，使用 `WHARF_MEMPILOT_EXE` 指向含输出透传修复的 0.101 候选构建运行）。
  本机替换 0.101.0 后实测 `wharf run memorytool --confirm --json -- node -e ...` 默认租约输出透传
  （`lease-pass-0101` 进入 `keyLines`，`leaseRelease=ok/restore=ok`）。
- 审批 `AR-20261228-0002-43aa`（负责人在码头看板点击「通过并执行」，`decidedBy=杜泽军`，
  `2026-12-28T13:41:45Z`）→ 首次执行由旧 `wharf-ui` 桌面壳（`dist/shell/wharf.exe` 旧校验器）在提交 job 前报
  `E_MANIFEST`（不识别 `resources.lease.mode/priority/serviceAttach`），未消费审批；随后以当前码头核心补跑同一审批文件
  成功：job `J-20261228-000211-950c` **succeeded**（exit 0，约 519 s；`last-release` 记录 `ok=true`）。
  CI `52307808585` success；release workflow `52308392995` success；winget workflow `52309053982` success
  （未配置 `WINGET_TOKEN` 按设计跳过提交 PR）；`verify-release.ps1 -Version v0.101.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.101.0, latest tag v0.101.0`。
- 五项资产齐全（大小/哈希见 §1）；manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.101.0/` 与
  `manifests/scoop/mempilot.json` 已更新；`check-winget-manifest.ps1 -Version v0.101.0` 通过。
- 本机安装已替换为 0.101.0（备份 `MemPilot.exe.0.98.0.bak`，sha256 与 release 一致 `93386d71…c86a50a`，
  `FileVersion=0.101.0.0`、`ProductVersion=0.101.0+ce5e465…`，`--version`=0.101.0，`--minimized` 运行中 pid 25216，
  lease API 127.0.0.1:52717 监听，crash.log 无新增）。
- 本次发布内容：A/B/C/E 全部功能随 v0.101.0 发布（租约核心/三域资源治理与预检/Linux AMD GPU 与节点本地 GPU 租约/
  20 项目默认租约切换）；详见 `docs/PLAN-v0.99.0.md`、`docs/PLAN-v0.100.0.md`、`docs/PLAN-v0.101.0.md`、
  `docs/PLAN-E-LEASE-ROLLOUT.md`；D 落地于码头 `c27b26b`（默认租约三态、新项目接入自动化、wharf 自身纳管与文档修正）。
- 笔记本 Windows 便携 L2 验证（临时数据目录 + dummy，不安装/不加服务）：0.101 便携实例 `/api/plan` 仅选
  `mpdummy:1565MB`，hard 租约挂起后心跳 3 秒未更新（`hbAgeSec≈3.4`）且进程存活，释放 `outcome=restored`，
  3+2 秒后心跳恢复；临时目录/进程清理干净，真实 `%APPDATA%` 存在性前后一致（未触碰）；详见
  `docs/PLAN-E-LEASE-ROLLOUT.md` §6。
- 未验证 / 遗留：真实 Linux NVIDIA 主机（`nvidia-smi` 路径仅单测/夹具覆盖）；GPU 硬显存配额不做；
  运行中的 `wharf-ui` 桌面壳仍加载旧 `dist/shell/wharf.exe`（v0.154.0 改动需 `scripts/build-gui.ps1` +
  `scripts/build-sea.ps1` 重建后看板审批才能用新校验器；本次已用当前码头核心补跑完成）；其余真实硬件项沿用历史标注。
