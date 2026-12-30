# MemPilot 中文说明

<p align="center">
  <b>中文</b> ｜ <a href="../README.md">English</a>
</p>

> 界面为**中英双语**（设置 → 界面语言，运行时切换，无需重启）。日语/韩语/德语/俄语为部分翻译（仅核心导航与主要按钮，其余回退英文，不露中文）。
>
> 当前版本 **v0.106.0**（开发候选——共享契约 + 跨机自用深化）：新增 `MemPilot.Contracts`（net10.0 纯库：
> GPU DTO/准入、Bearer 鉴权、FileRotation/JsonlRotation），Core/Node 共享、Node 删除重复定义；
> D28–D36 修复：ExternalProjectLedger 补 IPv6 监听且缺 StartTime 的 unit 不归属、AutoOptimize 全屏/游戏/AI 守卫、
> `policies.json` 损坏保留 `.bak` 回退并暂停自动处置、planner 自有项目排除、Node 单组 `autoFreeze` 告警、
> rocm-smi 解析加固、服务租约身份 fail-closed、LeaseRun Ctrl+C 解绑、公开样例 4/5。
> 自用优先路线见 `docs/ROADMAP-v0.102-plus.md`；上一个已发布版本仍是 v0.101.0。其余行为保持不变。
> v0.95：Linux I——单机可靠。Linux 算力节点新增 `node.json` 运行配置（采样间隔、保留期、
> 日志轮转、web 默认值）并由 daemon 热重载——坏编辑保留上次有效配置，不静默回退默认。运行日志
> （`logs/mempilotd.log`、`logs/web.log`）与按日 JSONL 按大小轮转；新增 `mempilot config`、
> `mempilot health`（doctor 检查 + daemon 心跳，仅 ok 时退出 0）与 `mempilot logs`。daemon 每 tick
> 原子写 `health.json` 心跳，周期性重解析 systemd user manager cgroup，记录连续错误/上次异常退出；
> `/api/node/health` 新增 `nodeStatus`/`daemon`/`uptimeSeconds` 并保留旧字段。doctor 新增 node 配置、
> 数据目录可写、磁盘空间、守护心跳、systemd 用户单元、linger 六项非 critical 检查。新增
> `tools/install-linux-node.sh`、`upgrade-linux-node.sh`（失败自动回滚）、`uninstall-linux-node.sh`
> （默认保留数据，`--purge-data` 才删）；Windows「算力节点」页新增健康卡，Web 看板新增健康 pill 与
> 守护/心跳/运行时长/错误卡。其余 Windows 行为不变。
> v0.94：租约 III——Agent 接入与事件。租约现在有游标事件流：`GET /api/events`
>（游标 `evt-…`、`after`/`limit`/`types`/`waitSeconds` 长轮询、过期 `410 cursor_expired`）与
> `GET /api/events/stream`（SSE：`Last-Event-ID`、15 秒心跳、独立 8 个订阅槽）；13 类生命周期事件
>（排队/晋升/开始/续期/归还/过期/失败/恢复不完整/守护告警/排队终态/预算拒绝）落盘 `lease-events.jsonl`
>（2000 条 / 7 天）。可选 `taskId` 贯穿预演/申请/事件/证据/账本；`GET /api/schema` 给出统一
> task/lease/resource schema（schemaVersion 1，为跨机打底）。新增 CLI 子命令
> `mempilot lease status|plan|acquire|renew|release|queue|cancel|events|evidence|ledger`
>（`events --follow`）、MCP 工具 `mem_events` / `mem_queue` / `mem_evidence`、零依赖 Python SDK
> `tools/mempilot_sdk.py` 与示例。「租约」页新增只读事件时间线（最近 50 条 + 游标）与选中租约的
> 事件段；租约失败/恢复不完整改为托盘气泡提醒。
> v0.93：租约 II——硬保障与证据。每条租约是一条可验证链：`planId` 把预演 → 申请实测 → 归还 → 恢复
> 串起来，响应带结构化腾内存（清理/压缩/挂起/释放字节）、`plan`、`budget`、`restoreSummary` 与
> `verdict`；失败同步回滚已挂起进程；项目/应用预算在服务端生效（`409 lease_budget_exceeded`）；
> 终态证据落盘 `lease-ledger.jsonl`（30 天 / 1000 条）并支持 `mempilot lease export`。「租约」页升级为
> master-detail（活跃 / 排队 / 账本 + 详情与证据面板：预演 → 申请腾内存 → 归还 → 预算 → 恢复）。
> v0.92：租约 I——并发与排队。租约 API 服务端队列（`queued → reserving → active`）、`waitSeconds` 长轮询、
> 幂等键、`/api/queue` 与「租约」页初始只读版。
> v0.91：程序管理 III——「策略」页签（策略规则编辑 / 生效与命中说明 / 只读处置前预览）；
> 策略只在 `DisposalGuard` 偏好层生效，安全不变式不放宽；项目预算本地覆盖外部清单（项目页评级 /
> 告警 / 趋势 / `lease run` 同口径）；顺手修 `UnusedDetector` 未排除「保留」/ 策略白名单进程的缺口。
> v0.90：程序管理 II——「程序总览」页签：已安装软件清单（`programs.json` 成页、卸载只展示命令）、
> Windows 服务只读盘点、启动项增强（来源/影响/恢复账本、计划任务/自动服务全量枚举）、跨页归属统一。
> v0.89：程序管理 I——「可清理」页空状态遮挡修复（显式布尔属性）、「自有项目」第三种归属状态
> （按 exe 路径/目录登记、复核队列按路径聚合 + 四按钮）、项目页「本地项目 / 第三方应用」双分区。
>
> v0.87：止血（不新增功能面）——通用运行时（python / nodejs / git）的应用族
> 不再允许整族 L4（规划层拒绝，按 PID 逐个处理）；发布与 CI 影子守卫修复（签名口令与 signtool
> 退出码、CI 不再跳过文档/manifest 路径、`verify-release` 校验 `SHA256SUMS` 与资产 digest、
> 注毒 `-Changed` 加 `-RequireMatch`）；文档事实修正（ROADMAP v0.84–v0.87 行、I18N 4.1%、
> ARCHITECTURE 三项目、常驻内存口径、v0.85 测试数 +6）与 DocsGuard 扩展。
>
> v0.86：体感与噪声（不新增功能面）——自身开销报表脚本；界面状态如实化（项目总览未知
> 不写 0、告警开关语义、结束按钮按真实可结束预览、节点页只读禁用且隐藏时停轮询、网络历史读失败与无采样区分、
> 静默时段非法输入提示）；Linux 节点契约小修（跨午夜窗口、非法 query 400、token/账本 0600）；设置页可查看
> 数据目录占用并清理 30 天以前的历史采样（不动配置/租约/挂起账本/审计决策）；结束按钮文案统一。
>
> v0.85：工程与事实修复（不新增功能）——文档数值改为从源码推导（资源键数、可见页数、
> 近期 PLAN 状态、中英摘要对称）并修正常驻内存/体积等过期事实、重拍界面截图；审计与决策日志剩余自由文本
> 结构化（Args 不再塞中文，模板占位符中英一致且有守卫）；测试门禁加严（测试项目按警告即错误、网络监视器
> 测试注入时钟、全部项目锁文件还原、CI 增加 PR 触发、签名配置缺失时发布失败）；注毒锚点行尾归一化并新增
> 两条条目；CONTRIBUTING 补齐发布失败恢复清单。
>
> v0.84：安全收紧（不新增功能）——结束规划只信当前 live 快照（候选不再携带旧
> `ProcessInfo`），确认框展示全部目标（路径 + 命令行摘要）并在应用族行给出跨项目警示；已确认集合
> 即执行集合（确认后新增进程不会被执行），项目页与占用账本共用一把互斥；应用身份兜底只接受
> WinVerifyTrust 验证过的签名主体（不再用可伪造的 Company），微信/企业微信旧进程名补入多进程保护。
> Linux 节点：默认 observe-only 不再解冻非本工具拥有的 scope，重启后重建所有权与超时，web 写失败
> 返回 409 而不是 200，写请求校验 JSON/Origin/Host，token 常量时间比较；此线修完 P0 后冻结。
>
> v0.83：issue #9 收口——审计日志全部生产写入点挂上稳定 `Code`/`Args`，`Args` 支持
> `#Key` 二级模板（`Guard_*` 覆盖全部安全网关拒绝原因、`Resume_*` 覆盖恢复分类），`RedactedReport`
> 改为 Code 优先；中英模板同步并新增守卫。无处置行为变化。
>
> v0.82：复盘整改（不新增功能）——文档债清零（补齐 v0.79 发布回执、中英回执编号对齐、
> LINUX-NODE/README/ROADMAP/COMMUNITY-TASKS 事实同步）、守卫固化（回执齐全与编号一致、版本断言去硬编码、
> Dashboard 内嵌资源与 413、图表点集守卫、CI 跑版本一致性检查）、技术债清理（节点 API 的 scope 直接带
> group/priority、节点页行对象就地复用防按钮 Click 丢失、Node CLI 公共选项解析、.gitattributes/.editorconfig）。
>
> v0.81：Linux 算力机可视化与远程控制——`mempilot web` 在节点上提供内嵌
> Web 看板 + 本地 HTTP API（默认只听 `127.0.0.1`；非回环监听强制 Bearer token，token 落
> `~/.local/share/mempilot/node-token.txt`），展示主机/slice 内存、托管 scope、策略组与
> 冻结状态、最近会话/策略事件与趋势；Windows MemPilot 新增「算力节点」页，通过同一 API
> 远程查看并对策略组执行可逆的冻结/解冻（不提供远程强杀）。仍只做用户态托管，不做 root/系统进程。
>
> v0.78：本体收口——v0.77 遗留修复（网络页 24h 摘要跨日显示 `MM-dd HH:mm`、重传率
> delta 口径说明）；操作审计 / 反馈记录 / 模式三个高级页面默认隐藏，设置页新增「显示高级页面」开关
> （即时生效、页面能力保留）；审计日志双语第一切片（`AuditEntry.Code/Args` + `AuditText`：会话基线、
> 模式切换与 L1–L4 稳定结果按当前语言渲染，旧记录回退原文，决策日志页 / 审计页 / `audit export` 同步）；
> 外部项目清单导出器改为原子写，并新增 `tools/wharf-projects-export-task.ps1` 注册当前用户计划任务
> 每 4 小时自动刷新（可选、无需管理员）；补齐 `DailyJsonl` 与 `SelfCostRecorder` 测试；依赖升级
> （actions checkout v7 / setup-dotnet v6 / upload-artifact v7，NuGet 测试栈与 `EventLog` 11）。
>
> v0.77：网络可见性——「网络」页新增 **24h 网络趋势**（读既有 `history/net-*.jsonl`：
> 动态端口池 TCP/UDP 双折线 + TCP 重传率折线 + 摘要：采样点、端口峰值、重传峰值、网关 RTT 均值/超时，
> `-1` 哨兵不计入均值）、**结构化异常事件**（决策日志 `Kind=NetIncident`，时间 + 原因码 + 摘要）与
> **按对象连接归属（实时）**（IPv4 TCP 全部状态 + UDP 端点；复用统一占用账本：项目优先 → 应用族 →
> 未归属聚合；只读、不落盘、不做流量字节统计）；网络页可见时每 tick 自动刷新实时部分。
> 同时修复：启动首 tick 主页占用账本缺项目行（外部项目清单刷新前移到 UI 重建之前）、ROADMAP 事实基线
> 与 manifest 守卫。
>
> v0.76：统一占用账本——主页「谁在占内存」改为「项目与主流软件」：码头项目按证据归属优先，
> 其余进程按应用族聚合（复用多进程应用清单 + download-guard 只读身份目录，`tools/sync-dg-whitelist.py`
> 生成），行内展示进程数 / 工作集 / 显存 / CPU / 占整机内存进度条，可展开查看归属进程明细与依据；
> 每行「一键结束」复用 v0.75 的 L4 双确认 + DisposalGuard 安全网关 + 审计/可重启记录，写
> `OccupancyKill` 决策日志；未知不猜、不自动处置。
>
> v0.75：项目处置第一步——项目详情「归属进程」区新增「强制结束项目进程（L4，需确认）」：
> 仅作用归属进程，PID+启动时间身份复核，预览可结束/跳过项（含原因），两次确认后逐进程执行；复用
> DisposalGuard 硬不变式、审计与可重启记录，写 `ProjectKill` 决策日志；无自动/无按名字匹配。
> 并行完成 Linux 算力机 cgroup v2 只读 spike（`docs/spike-linux-cgroup-2026-12-21.md`）。
>
> v0.74：项目观测二期——跨项目 24h 总览（项目页顶部托管总工作集曲线 + 历史页「项目占用
> （24h）」曲线/明细表）；超预算告警收敛为**每次超预算只提醒一次**（恢复预算内后重新武装），并新增
> 静默时段（默认关，22:00–08:00，可跨午夜；静默期间延后到结束后首次观测补发）；`projects --json`
> 等契约不变。
>
> v0.73：项目占用历史 / 趋势 + 项目详情 + 超预算提示——每 5 分钟记录运行中项目样本
> （`history/projects-*.jsonl`，只含项目 id 与聚合数值）；「项目」页改为左列表 + 右详情：卡片带
> 24h 内存 sparkline，详情含 24h 趋势图（预算线）、评级变化与归属进程明细；项目持续超预算
> ≥60 秒时发托盘气泡（不占横幅，可在设置关闭）并写决策日志。
>
> v0.72：复盘加固 + 项目身份统一 + 项目感知租约——租约 `project` 命中外部清单 id
> 时规范化为规范 Id；`mempilot lease run --project <id>` 可省略 `--gb`（用项目 `memoryBudgetMb`）；
> 「项目」页显示活跃租约与清单过期提示；`projects --json` 增 `source.stale`；发布脚本接受
> 有无 `v` 两种版本形态并给 `git push` 加上限 3 次的重试。
>
> v0.71：码头项目只读观测与评级——外部项目清单（默认数据目录
> `external-projects.json`，`tools/wharf-projects-export.py` 可从码头状态生成）按证据归属进程，
> 聚合内存 / 显存 / CPU 并给出可解释评级；新增「项目」页签与 `MemPilot.exe projects --json`；
> 只读，不处置进程、不申请租约。v0.78.0 起可选用 `tools/wharf-projects-export-task.ps1`
> 注册当前用户计划任务，每 4 小时自动刷新清单（无需管理员）。
>
> v0.70：隐私/默认值口径与代码对齐（在线查询默认关闭、网络健康采样与网关 ICMP
> ping 披露并可关、`lookups.json` 改路径哈希键、`lease-token.txt` 仅启用或手动生成时写）；
> 修复 `/reset` 结果弹窗显示字面 key 与 `--minimized` 开机自启参数；A01–A06 恢复责任人、
> 临时动作边界、归属与保护、只读 `preflight`、首次使用与脱敏导出。
> 0.63–0.68 为复盘整改：租约保护并集、挂起记录跨中断、硬租约预演与执行同口径、更新告知与开关、兜底结果带符号、
> 语料红级口径、发布前版本核对、启动项原值保护。（当时的体积；当前体积见顶部下载表。）

MemPilot 是 **Windows 10/11 (x64)** 上的常驻内存与进程领航员，面向「并行开发 + 游戏 + AI 生图/生视频」混合场景：
识别每个进程的真实身份，判定谁真正未使用，**按进程**腾内存/回收内存——让 ComfyUI 拿到它需要的
内存，而不把你的 IDE、浏览器、游戏当代价。

核心立场：**清缓存和降提交是两件事，我们两件都做，但界面分开、风险分级**。
standby list 本来就是"可用"内存，游戏纹理和文件缓存驻留其中——全量 purge 只会让游戏重新读盘，
**而且不降提交**。因此清缓存（清备用列表 / 刷文件缓存 / 压缩工作集）在「清缓存与工作集」页
显式提供：需管理员权限、逐项勾选、结果如实标注"仅物理占用，不降提交"。

<p align="center">
  <img src="screenshots/zh/home.png" width="760" alt="MemPilot 主界面（中文）" />
</p>

## 为什么不是又一个内存清理器

11 天 1,839 个采样实测：**这台机器真正紧张的指标是提交（commit），不是物理内存**——
提交峰值 73.3 GB vs 物理仅 31.7 GB，11.2% 的时间提交余量 <10%。清 standby list 不降提交，
这就是"清了 3 GB 却照样 OOM"的原因。所以 MemPilot 把提交当一等公民：
提交告急时唯一真正有效的动作（优雅关闭闲置后台）由你逐次确认；其余动作只针对物理内存，
并且**在结果里明确写出"不降提交"**——不拿"释放 2 GB"冒充"下次不会 OOM"。

## 下载

| 渠道 | 文件 | 体积 | 需要 |
|---|---|---|---|
| **安装器（推荐）** | `MemPilot-<ver>-setup.exe` | ~60 MB | 无——运行时已内置 |
| 便携版 | `MemPilot-<ver>-portable.zip` | **~1 MB zip** | [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0) |
| 自包含 | `MemPilot-<ver>-win-x64.exe` | ~65 MB | 无需额外运行时 |
| Linux 算力机节点 | `MemPilot-<ver>-linux-x64` | ~39 MB | 无需运行时（自包含 ELF）；CLI/JSON + `mempilot web` 看板（[docs/LINUX-NODE.md](LINUX-NODE.md)） |

四个都在 [Releases](https://github.com/ShuiQiongChuYunQiShi/MemPilot/releases/latest)。
每个 release 附 `SHA256SUMS.txt`，运行前先校验：

```powershell
(Get-FileHash .\MemPilot-<ver>-win-x64.exe -Algorithm SHA256).Hash.ToLower()
Get-Content .\SHA256SUMS.txt
# 两个值必须一致
```

Release 文件**未签名**——SmartScreen 或杀软首次运行会提示，这是新项目的常态，不代表文件损坏。

**发布审批与完整性**：发布走维护者本机的码头审批链（`tools/publish-release.ps1 -ApprovalFile`）——
审批文件必须由看板确认、绑定精确 commit 与 service，并在 30 分钟窗口内；打 tag 前还要依次通过
CI 绿灯、发布一致性、版本节奏、全量测试与全量注毒门禁。GitHub 的 `release.yml` 只复核 CI 与
产物内嵌版本——直接 `gh workflow run release.yml` **不是**审批路径，也读不到本机审批文件。
这是防误操作的 workflow 门禁，不是对抗有写权限维护者的防线；审批文件只是本机明文 JSON。

## 60 秒试一下（只读，不申请令牌、不需要 Python、不改系统）

一条命令即可：不启用租约 API、不需要管理员、不清理/不压缩/不挂起任何进程。
先从 [Releases](https://github.com/ShuiQiongChuYunQiShi/MemPilot/releases/latest) 下载自包含单文件
`MemPilot-<ver>-win-x64.exe`（或便携版 zip）。

脱敏样例输出（合成数值，你的机器会不同）：

```json
{
  "schemaVersion": 1,
  "assessment": "insufficient",
  "unit": "GiB",
  "ram": { "observed": 2, "required": 16, "shortfall": 14, "state": "insufficient", "source": "system-memory" },
  "commitHeadroom": { "observed": 10, "required": 6, "shortfall": 0, "state": "meets", "source": "commit-limit-minus-committed" },
  "targetGpu": { "observed": null, "required": 8, "shortfall": null, "state": "unknown", "source": "single-gpu-adapter" },
  "reasons": ["ram_below_target", "target_gpu_unavailable"],
  "actionsTaken": []
}
```

可复制命令（声明输入与样例一致）：

```powershell
.\MemPilot.exe preflight --ram-gib 16 --commit-gib 6 --vram-gib 8 --json
```

怎么读：当前可用物理内存 2 GiB，距声明目标 16 GiB **差 14 GiB**；提交余量满足已填的 6 GiB；
目标显存**未知**（既不是 0，也不是"没有显卡"）。退出码 `0` 只表示检查完成，**不代表任务会成功**——
结论看 `assessment`（`insufficient` / `unknown` / `meets_declared_requirements`）。未知值保持 `null`，
不会被当成安全。该命令不压缩、不挂起、不申请租约、不写文件、不联网。去掉 `--json` 得到中文可读摘要；
不传需求参数时只报告现状（`assessment: "unknown"`）。

签名状态：当前发布文件**未签名**，首次运行 SmartScreen 或杀软可能提示；`SHA256SUMS.txt` 只能校验下载
是否完整，**不等同于发布者签名**。详见 [SECURITY.md](../SECURITY.md)、[SIGNING.md](SIGNING.md)。

## 进阶：租约 API 自检（可选，会真实执行腾内存）

租约 API 是其他内存工具没有的能力：任务在加载模型前先申请内存，拿到的是**实测腾出量**，结束后归还。
它**默认关闭**（设置 →「租约 API」；启用时会写本地令牌）。

自检脚本需要 Python 3（只用标准库），会真实执行腾内存：

```powershell
python tools/lease-demo.py --gb 4
```

预期形态（合成数值）：

```
租约 c31c54f71963（soft）· 实测 3.91 GB / 目标 4.0 GB · 缺口 0.09 GB
  ✓ 调用方自身（pid=34152）不在处置范围 · 挂起 0 个
  ✓ 归还状态 released · 恢复 0/0 个挂起进程
```

- `实测 … 缺口 …` — 报告的是实际腾出量，不是你要的数值。
- `调用方自身…不在处置范围` — 调用方及其进程树永不被挂起（`requesterPid`），agent 不会冻住自己的 worker。
- `恢复 3/3` — 每个被挂起的进程都恢复了，数字来自接口响应而不是需要你相信的日志。

> **进阶参数：** `--policy hard` 可能**挂起**空闲后台进程（归还时恢复）；`--stress` 真的分配内存
> （最多 2 GB；内存紧张时可能触发 `MemoryError`）。仅在理解这些影响时使用。分配失败、归还失败或
> 恢复不完整时，脚本都会返回非零退出码。

## 给外部程序取数（`--metrics --json`，v0.32.0）

码头（wharf）等外部工具需要一个**标准、只读**的机器状态快照。一条命令拿全：

```
MemPilot.exe --metrics --json [--pretty] [--top N]
```

- 一次性输出后退出；**无 GUI、无管理员、可在 GUI 已运行时并发执行**
- stdout **只有 JSON**，日志/横幅一律不进；错误只写 stderr
- 退出码：`0` 成功 / `1` 采集失败 / `2` 参数错误
- `--top N`：进程条数，默认 20，`0` = 全部，上限 500

```json
{
  "schemaVersion": 1,
  "ts": "2026-12-03T04:50:29.4958886Z",
  "version": "<current>",
  "memory": {
    "totalBytes": 34028793856, "availableBytes": 5253791744,
    "commitBytes": 38017716224, "commitLimitBytes": 67314790400,
    "availableGb": 4.89, "commitFreePct": 43.5
  },
  "gpu": {
    "available": true, "usedBytes": 2250489856,
    "totalBytes": 17103323136, "freeBytes": 14852833280,
    "source": "pdh-adapter",
    "processes": [{ "pid": 2160, "name": "dwm", "dedicatedBytes": 454406144,
                    "sharedBytes": 16187392, "percent": 2.7 }]
  },
  "processes": [{
    "pid": 9836, "name": "ZCode", "path": "C:\\Program Files\\ZCode\\ZCode.exe",
    "rssMb": 928.9, "privateRssMb": 823.0,
    "category": "ThirdPartyApp", "workload": "Unknown",
    "isProtected": false, "accessDenied": false
  }],
  "truncated": { "processes": true, "gpuProcesses": true }
}
```

契约要点：

- **不可用一律 `null`，绝不写 0 冒充**——写 0 会让下游把"读不到显存"当成"显存全空"
- `category` 是 `ProcessCategory` 的**枚举名字符串**，不是数字
- `schemaVersion` 是独立常量（当前 `1`），与应用版本演进节奏无关
- 只读保证：不构造 `UsageRecorder`/`GpuRecorder`/`GpuMonitor`（它们会写 JSONL），
  程序清单用只读加载，不写任何文件

## 让 agent 直接用（MCP）

MemPilot 内置一个极简 MCP server（stdio 传输），agent 不写任何 HTTP 就能查内存、申请租约。
在你的 MCP 客户端里加：

```json
{
  "mcpServers": {
    "mempilot": {
      "command": "C:\\Program Files\\MemPilot\\MemPilot.exe",
      "args": ["--mcp"]
    }
  }
}
```

路径换成你自己的 `MemPilot.exe` 位置。等 winget 包被收录后（**目前尚未提交**），
portable 安装会把 `mempilot` 放进 PATH，那里写 `"command": "mempilot"` 也可以。

只有三个 tool——每多一个，模型选错的概率就多一分：

| Tool | 作用 |
|---|---|
| `mem_status` | 内存状态、`capabilities`（`lease` / `lease.plan`）、`limits` |
| `mem_plan` | **零动作**预演：实时可用、上界预估、**将会**被挂起的进程、以及被安全边界挡掉多少（附原因） |
| `mem_lease` | acquire（返回**实测**腾出量）/ release / renew |

这个 server 只当**客户端**：它把请求转发给 127.0.0.1 的租约 API。租约账本必须留在
唯一那个长驻进程里——第二个进程自带账本，就是"进程被挂起、没人负责恢复"的老路。
MemPilot 没在跑或租约 API 没开时，tool 会返回一条说清"该去哪里打开"的错误。

`mem_lease` 支持 `waitSeconds`（0–120）：若另一个腾内存操作正在进行，按服务端建议的退避
（`retryAfterSeconds`，封顶 10 秒）重试，直到空出或等待超时，两种情况都会报出当前持有者。
重试放在 MCP 客户端而不是服务端——服务端长轮询会留下"授予了但客户端已断开"的僵尸租约。

`mem_plan` 不做任何动作：读上一次进程快照、返回预估。`projectionBasis` 说明这个数字怎么来的——
`hard-upper-bound`（当前 + 将会挂起进程的私有提交）或 `current-only`（下界，soft 的回收量不可预测）。
`samplingWarm=false` 时说明 CPU/IO 还没有基线（刚启动），此时"看起来都忙"是假象，约 30 秒后重试。

可选的 skill 文件——让 agent 知道**什么时候该用**，而不只是"有这个东西"：

```powershell
# [CC]：安装 skill
Copy-Item -Recurse skills\mempilot $env:USERPROFILE\.claude\skills\mempilot
# Codex / ZCode：把片段粘进项目的 AGENTS.md
Get-Content docs\agents\mempilot-agents-snippet.md
```

### 或者直接把命令包起来

如果任务就是一条命令行（agent 起任务时最常见的样子），把它包起来：

```powershell
mempilot lease run --gb 16 -- python gen.py
```

它会 plan → 申请 → 跑子进程 → 子进程退出时归还（失败与 Ctrl+C 同样归还）。
`--policy hard` 同时挂起闲置后台，`--dry-run` 只打印计划不申请，`--wait 60` 在别人占用时排队。
退出码：子进程码透传 / `2` 用法错误 / `3` 不可用 / `4` 冲突 / `130` Ctrl+C。

（等 winget 包被收录后 `mempilot` 才会在 PATH 里；在那之前直接用 `MemPilot.exe`。）

## 核心能力

### 1. 先分类，再动手
精确名规则 + 路径片段 + **WinVerifyTrust 签名验证后的发布者规则**（自签证书冒充
"Microsoft" 骗不过）+ Steam 库解析 + 程序清单证据。未识别（Unknown）**永不自动处置**。

v0.31.0 修掉了一个从签名验证上线起就存在的 bug：验证用的是**驱动**验证策略而不是文件策略，
对所有用户态 exe 返回 `CERT_E_UNTRUSTEDROOT`（连 `svchost.exe` 都如此），导致签名永远读不到。
修复后本机实测 289/389 个进程能读到签名。

### 2. 诚实的"未使用"判定
最小存活期（默认 120 秒）+ 连续 N 轮空闲观察 + 无窗口 + 低 CPU/IO + **无音频活动**
（WASAPI 峰值检测——后台放歌的进程不算未使用）。空闲状态按 `(pid, startTime)` 累计，
PID 复用不会污染。

### 3. 动作阶梯，永不跳级
L1 回收工作集 → L2 挂起（原子、可恢复）→ L3 优雅关闭（需确认）→ L4 强制结束
（**唯一例外**是默认关闭、影子先行的开机清理策略，且仍过安全网关；其余情形人工双确认）。
自动路径通常只到 L1/L2。

v0.30.0 起所有处置入口收敛到**单一安全网关**（`DisposalGuard`）。此前每个入口各写一份排除
列表，修一份漏三份——2026-11-30 打游戏时压缩了 91 个进程导致断网，就是这么来的。

### 4. 决策可解释、可导出
每个自动决定——切了什么模式、执行/跳过了谁、**哪条守卫拦下的**——写入 `decisions.json`
（5,000 条，按 Kind 分桶保护重要记录）。没有管理员权限时日志写「跳过：需要管理员」，
而不是假装成功。决策日志页支持**按 Kind 筛选**与 **CSV/JSON 导出**；原因带稳定 code，
界面与导出按当前语言渲染（旧记录回退原文）。

### 5. 租约 API——像申请锁一样申请内存
AI 任务开跑前申请、结束后归还；返回**实测达成量**而非承诺量。详见
[LEASE-API.md](LEASE-API.md)。默认关闭，设置页打开。

`409` 冲突会带当前持有者与建议退避时间；长任务可 `renew` 延长（不重置"内存被侵蚀"的告警）。
挂起代理/VPN 内核（`FlClashCore`、`tailscaled`、`mihomo`、`sing-box` 等）会切断**全部**网络
（包括调用方自己的 LLM API 连接），所以有一份默认排除名单。

- **项目观测（v0.71.0，只读）**：`MemPilot.exe projects --json` 按项目聚合工作集 / 显存 / CPU 并给出
  预算评级（外部项目清单见 [PROJECT-SOURCE.md](PROJECT-SOURCE.md)；`tools/wharf-projects-export.py`
  可从码头生成）。GUI 的**项目**页展示同样的行与活跃租约（v0.72.0），v0.73.0 起加 24h 趋势、
  项目详情（趋势图/预算线/评级变化/归属进程）与持续超预算托盘提示；v0.74.0 起项目页顶部加跨项目
  24h 总览、历史页加「项目占用（24h）」卡片，超预算告警每次只提示一次并支持静默时段；v0.75.0 起
  项目详情可显式确认后强制结束该项目的归属进程（L4，安全网关 + 审计 + 可重启记录）；v0.76.0 起主页
  「谁在占内存」升级为统一占用账本（项目 + 主流软件应用族，可展开、可一键结束 L4）。`mempilot lease run --project <id> -- <cmd>`
  可省略 `--gb`，用项目的 `memoryBudgetMb`（v0.72.0）；租约 API 会把命中清单 id 的 `project` 规范化为规范 Id。

### 6. 垃圾进程识别（v0.28 起四轴证据，v0.31 接入决策）
不是"名字在黑名单里就算垃圾"。四个独立证据轴——**身份 / 行为 / 关系 / 生命周期**：

- **身份**：签名主体命中已知捆绑推广厂商、文件自述为更新器、安装路径特征
- **行为**：行为账本里的无窗口占比、空闲占比、是否真的在干活（CPU/IO/网络）
- **关系**：父进程是否已退出、是否登记为开机自启**且今天从未使用**
- **生命周期**：驻留时长、CPU 时间占比、内存是否持续增长

判定纪律（借鉴 download-guard）：

- **数据不足记 Unknown，不记 Pass**——"没观测过"不等于"没问题"
- **同一轴的信号取最大值，不同轴求和**——同一件事记三遍不会变成三件事
- **判红必须有 Tier A/B 的结构性证据**——"名字含 helper"这类推断只能加分，不能是支柱
- **已验证正常后台硬判绿**——系统组件与驱动配套直接 Pass，不再反复评估
- **数据不完备时必须 Unknown**（v0.38.0：一致性矩阵发现身份轴曾在数据不完备时仍判
  Fail，已修——这正是"轴说它有罪，但这个轴的数据是缺的"那类矛盾）
- **每条判据 ID 都有契约测试**（v0.38.0，15 条信号 ID 各一个用例 + 源码交叉自检）

关于"准不准"，本项目采用 download-guard 的统计纪律——**样本不够就不许宣称误报率**：

| 目标误报率 | 观测 0 误报时所需最小已标注样本 |
|---|---|
| ≤5%（黄级） | 60（精确约 73） |
| **≤1%（红级）** | **400** |

当前阈值（红 60 / 黄 25）是**先验值、未经语料标定**；已标注样本远未达标，
所以正确的说法是「样本内未发现误报，样本量不足以估计误报率」。
每次判红都会落进 `junk-corpus.jsonl` 供将来标定，`mempilot corpus stats` 可查当前够不够。
详见 [JUNK-CALIBRATION.md](JUNK-CALIBRATION.md)。

本机实测（v0.31.0）：在 389 个进程里判红 6 个（WPS / 微信输入法 ×3 / 阿里保护 / 罗技更新器），
人工复核后**这 6 个都是对的**；判绿 30 个。

> **v0.38.0 更正：此前这里写"零误报"，那是统计幻觉。**
> 样本量 n=6、观测 0 误报时，按 Wilson 95% 置信上界，真实误报率**最高可能到约 39%**——
> "这 6 个都对"是事实，"零误报"不是。
>
> 按 download-guard 的标定纪律：要宣称红级误报率 ≤1% 需要 **n≥400** 个已标注样本；
> 要宣称黄级 ≤5% 需要 **n≥60**。我们当前远未达到，所以这里的正确说法是
> 「**样本内未发现误报，样本量不足以估计误报率**」。
> 阈值 60/25 也因此标注为**先验值、未经语料标定**（见 [JUNK-CALIBRATION.md](JUNK-CALIBRATION.md)）。

每天最多一次：主页给一张卡——挂起 2 小时 / 挂起 8 小时（到期自动恢复）/ 结束（走确认流程）/ 忽略。
你的选择会被学习：反复忽略同一个进程，下次提示间隔从 7 天升到 30 天再到 90 天；
**永不自动加白名单**。

### 7. 长驻未用建议（v0.21.0，默认关闭）
跑满 8 小时、今天零活动、私有提交 ≥512MB 的非垃圾进程（如厂商服务）——**只建议挂起**，
不提供结束。与垃圾建议共用学习冷却，每天最多一张卡。

### 8. WSL 常驻提示（v0.22.0，默认开启）
`vmmemWSL` 占用 ≥2GB 且今天没有 WSL 活动时，主页提示可 `wsl --shutdown`
（只提供复制命令，**绝不自动执行**）。`vmmem` 一族永久排除在压缩/挂起/make-room 之外。

### 9. 显存观测与 AI 会话识别
逐进程专用/共享显存（PDH）+ 30 秒采样（高位期自动降到 15 秒）+ AI 会话识别（N-of-M 滞回，
单点回落不劈断会话）。谁吃了 15 GB 显存、吃了多久，事后可查。

v0.31.0 修了两处：阈值按显存总量归一（`max(8GB, 总量×50%)`，17 GB 显卡 → 8.5 GB），
且**主导进程是游戏/反作弊时不算 AI 会话**。此前 DeltaForce 稳定占 8.0–8.6 GB 正好撞上
8 GB 阈值，129 次「AI 会话开始」里 9 次是游戏。

**v0.37.0（核心修复）：通过 `python.exe` 启动的 AI 任务终于能被认出来了。**

此前 `python`/`pythonw` 在开发工具名单里，而开发工具判定**先于** AI 判定——于是所有用
python 启动的 ComfyUI / SD WebUI / InvokeAI 都被标成"开发工具"。代码里甚至有注释承认
这个妥协：*"python 跑扩散模型不会被分类识别，但会触发显存会话"*——显存信号是补丁，
身份识别才是正解。

现在分类器读**命令行**（本来就采集了，只是只用于显示）：

- 命令行点名了已知框架（comfyui / stable-diffusion / sd-webui / automatic1111 / invokeai /
  fooocus / koboldcpp / llama-server …）→ **强证据，单独定案**
- 否则对通用解释器（python/node/java）加权：模型目录 +30、显存 ≥2GB +30、真在干活 +20，
  阈值 60，且必须有一条结构性证据——"忙"不能单独定案
- 非 AI 脚本特征（`-m pip`、`pytest`、`manage.py`、`jupyter`、`flask` …）直接否决 AI 路径

真机验证：41 个解释器进程（node/java/python/pythonw）全部保持 `DevTool`，没有任何一个
在无证据的情况下被提升为 AI。

连带修好的：场景打分的 AI 信号此前永远为 0；AI 会话日志只记 `python` 看不出在跑什么
（现在记 `ComfyUI (python)`）；Trim 保护此前靠"工作用途"意外兜底，现在靠 AI 身份。

同时补齐**AI 生成态的处置收紧**（与游戏态对称）：跑扩散模型时 CPU 常常很低（在等 GPU），
恰好落进"看起来没在干活"的区间，压它的工作集会让模型/张量从页面文件重新读回。
现在 AI 活跃时同样只允许最保守的 L1，且要求无窗口 + CPU<1% + IO<256KB/s。

顺带说明：`ffmpeg` 已从 AI 名单移除——它是通用转码工具，OBS 录制、格式转换都在用，
按名字判成 AI 会污染会话与场景打分。

### 10. 提交兜底（v0.13 起三级）
提交告急时：清备用列表 → （失败或不达标）**立即**安全子集压缩 → 低可用兜底
（可用 <3GB 或提交余量 <10% 直接触发，10 分钟去重）→ 可选 L3（非模态确认卡）。

低可用兜底分三档：`<1.5 GB` 全量压缩（OOM 比短时读回更糟）；`1.5–3 GB` 只压最大的 20 个
再问是否继续；压完只换来几百 MB 且仍紧张时，直接提示"该减负了"而不是继续问。
**游戏运行中另有收紧档**：只压无窗口、CPU<1%、IO<256KB/s 的纯后台，上限 5 个。

**v0.37.0：清备用列表不再当提交兜底的第一动作。**

`PurgeStandby` 只搬动物理页，**不降提交**——提交告急时先做它纯属浪费。近两周实测：

| 动作 | 次数 | 中位收益 |
|---|---|---|
| 清备用列表 | 13 | **−102 MB**（负数） |
| 安全子集压缩 | 113 | **+522 MB** |

现在按触发原因分流：提交压力直接走压缩；物理内存低而提交健康时才用清备用列表。
并且记住上次收益——零/负收益下次直接跳过，执行成功但一点没释放也立即升级压缩，不再
白白占用 2 分钟复查窗口。清备用列表在它唯一有价值的场景（物理内存低、提交健康）保持原样。

### 11. 定时内存整理（v0.31.0 起真正生效）
设置页可开「定时系统内存整理」：按周期或低内存触发，动作只有一件——清**低优先级备用列表**。
这是唯一零副作用的整理动作（不 trim 任何进程工作集，不产生软缺页），与提交兜底分工明确。

> 历史说明：这个开关（`AutoOptimize*`）在 v0.10.0 就被摘掉了实现但字段留在配置里，
> 结果是"复选框点了没反应"。v0.31.0 补齐了实现。

## 我们自己也吃内存——这是实话

一个"帮你省内存"的工具自己占 **约 205–280 MB 私有内存**（2026-12-23 按 v0.68 口径断点后的 15 天实测中位；
v0.39 时为 ~140 MB），这事得说清楚。详细数据与口径见 `docs/MEMORY-FOOTPRINT.md`。

| 指标 | 值（2026-12 复核 / v0.39 历史） |
|---|---|
| 工作集（任务管理器看到的） | 按天中位 15–61 MB（托盘 trim 后）/ v0.39 ~213 MB |
| **私有**（真正独占） | **按天中位 205–280 MB，峰值 398 MB** / v0.39 ~140 MB |
| 其中托管堆（我们自己的对象） | v0.39 27–37 MB |
| 其余非托管 | v0.39 ~110 MB（.NET 运行时 + WPF 的 D3D 表面 + DLL 私有页） |

v0.39.0 做了能做的优化（删死字段、去重复查询、显式释放句柄），同条件对照降了 8MB，
枚举耗时从 ~260ms 降到 **129–137ms**（当时）。当前枚举耗时中位约 198 ms、P95 约 410 ms。

**降不到 80MB，因为托管堆只有 30MB。** 其余是 .NET 与 WPF 的固有开销——除非卸载主窗口
或换 UI 技术栈（重写级别），否则砍不动。三次实验（GC 省内存旋钮反而增加 11MB、
软件渲染无差别、最小化不降私有）的完整数据见 [MEMORY-FOOTPRINT.md](MEMORY-FOOTPRINT.md)。

作为参照：`msedgewebview2` 45MB（功能简单得多）、`explorer` 237MB、`dwm` 420MB。

## 代理 / VPN 内核永不自动压缩（0.40.1 P0 修复）

**教训**：曾经有一段时间，MemPilot 会压缩你的代理内核（FlClash / Clash / mihomo /
tailscaled 等），导致**网络卡顿甚至断连**——尤其实时对战游戏会直接掉线。

自己的审计日志留下了 6 次记录：

```
2026-12-02 04:07  L1TrimAll  压缩: ..., FlClashCore×2, FlClash, ..., tailscaled, ...
2026-12-02 12:16  L1TrimAll  压缩: ..., FlClashCore×2, tailscaled×2, ...
2026-12-03 01:44 / 02:01 / 02:28 / 04:30  同上
```

**机理**：压缩把代理内核的工作集换出到页面文件 → 它处理网络包时要读回 →
请求堆积 → 表现为"网络卡了一下"。浏览器有重试能掩盖，游戏丢几个包就掉线。

**根因**：排除名单只存在于硬租约路径，而所有处置入口都走 `DisposalGuard`——
那里没有网络基础设施判断，于是代理内核（无窗口 + 空闲 + 第三方应用）
完美符合"可以压缩"的画像，每次都被选中。

**现在**：33 个代理/VPN/隧道/虚拟网卡进程名在 `DisposalGuard` 里被硬拦，
**任何自动路径都不能压缩它们**。手动点「结束」仍可越过（那是明确的人工意图）。

## 网络健康采样与断连取证（v0.44.0）

**教训**：连续两轮排查"玩游戏偶尔断连"，两次推断都错了——第一次说是网卡节能，关掉后第二天仍断连；
第二次说是内存耗尽，被采样数据直接推翻（游戏时提交余量 50% 以上、可用 10 GB）。
错的不是推理，是**断连那一刻没有任何现场记录**。

**现在**：默认每 15 秒采样一次，记录这些指标：

| 指标 | 来源 |
|---|---|
| 动态端口池占用（TCP / UDP 分开） | 系统连接表 |
| 连接状态（已建立 / TIME_WAIT / 总数） | 同一张表 |
| TCP 重传率、失败连接、重置连接 | 系统 TCP 统计（增量） |
| 网卡错误 / 丢弃包 | 网卡统计（增量） |
| 网关延迟 | ICMP |

命中异常（端口池 ≥ 95%、网关连续 3 次超时、重传率 ≥ 2%、网卡错误、链路切换）时：

1. 采样自动加密到 **1 秒**
2. 把**异常前 60 帧 + 之后 30 帧**写进 `history/netinc-*.jsonl`
3. 决策日志记一条「网络异常」

平时数据在 `history/net-*.jsonl`，在「网络」页签可以看实时指标和异常列表。

**v0.77.0 起**「网络」页升级为可见性视图：24h 趋势（端口池 TCP/UDP 双折线、TCP 重传率、摘要，读既有
`history/net-*.jsonl`）；结构化异常事件（决策日志 `Kind=NetIncident` 的时间/原因码/摘要，保留现场文件
列表）；「按对象连接归属（实时）」把当前 IPv4 TCP/UDP 连接按统一占用账本归到项目 / 应用族 / 未归属
（只读、不落盘、**不做逐进程流量字节**——那需要 ETW，留后续 spike）。该页可见时实时部分每 tick 自动刷新。

**两个刻意的边界**：
- **不承诺定位到游戏服务器**：UDP 游戏流量不进连接表，拿不到稳定的服务器地址。第一版测网关和系统级指标。
- **ICMP 超时不等于丢包**：ping 失败但系统仍报告网络可用时，记为"未知"（可能是防火墙拦截），
  不当作丢包——否则每天都会误报一次。

## 输入法永不自动压缩（v0.43.0 P1 修复）

**教训**：输入法引擎的画像看起来"完全可以清理"——第三方应用、没有窗口、CPU 极低、
不在多进程应用清单里。但它和代理内核是同一种风险：**压缩会把热路径的页面换出去**，
区别只是热路径从"收发包"变成"敲键盘"。

真机实测（2026-12-07）：

```
wetype_server    Private 632 MB / WorkingSet 183 MB   ← 449 MB 被换出到页面文件
wetype_service   内存优先级 NORMAL(5)
wetype_renderer  内存优先级 NORMAL(5)
wetype_server    内存优先级 LOW(2)                    ← 只有引擎被降级
```

**机理**：输入法引擎的工作集一旦被换出，**每一次击键**都要从页面文件把候选词模型
读回来。压一次就是一次"打字卡"。

**根因有两处**：

1. 输入法从 v0.40.1 起就**不在** `DisposalGuard` 的名单里。此前唯一的防护是
   `LongResidentAdvisor.IsSuspendUnsafe`——它挡的是**挂起**，不挡**压缩**。
2. `CleanupEngine.IsEcoQosSafe` 只看"有没有可见窗口"。输入法后台服务天然没有窗口，
   会被打上 EcoQoS + `MEMORY_PRIORITY_VERY_LOW`——那是**持久状态改变**，进程重启才复位。

**现在**：微信输入法的引擎/候选窗渲染器/管理服务/主程序，加上搜狗、QQ 拼音、
百度、讯飞、微软拼音的引擎进程，全部在 `DisposalGuard` 里被拦（`DisposalReject.InputMethod`）。
`IsEcoQosSafe` 里还有第二道防线——即使将来有调用点绕过 guard 直接塞进候选集，
也不会给它们降优先级。

**边界**：更新器**不在**保护范围内。`wetype_update` 是"为了自己活着而活着"的组件
（实测空转 4.2 小时烧 105.8s CPU、70 线程），清理它不影响打字。

## 保护必须有可信证据（0.40.2 P0 修复）

**教训**：曾经，只要进程的签名主体里出现 "Norton"，MemPilot 就把它当成杀软并永久保护。
这等于允许任意 exe 伪造签名自称杀软，从而**永久免疫全部处置路径**。
（已实测复现：临时目录里的 `evil.exe` + `Subject="CN=Norton"` → `SecuritySoftware + Protected`。）

**根因**：同一个 `SignatureSubject` 字段，两侧标准不一致——
处置侧的发布者规则要求 `SignatureVerified`（严），保护侧只做字符串包含（松）。
而签名验证在**链验证失败时也会填 Subject**（为了让垃圾证据的身份轴能工作），
所以"Subject 里有 Norton"只证明"文件带签名"，不证明"签名可信"。

**现在**：

1. **保护**统一走 `ProtectionEvidence.Grant`，未验证签名一律不授予保护；
2. **分类同时降级**——`DisposalGuard` 对 `SecuritySoftware` 是硬拒绝，
   只去掉保护标记而保留分类，冒充者照样免疫。未验证的落到 `Unknown`
   （原因 `security_software_unverified`），不再显示为受保护软件；
3. 每处保护都记录**依据**（`ProtectionBasis`），日志与 UI 可以区分
   「系统强制」「用户名单」「反作弊」「签名验证的杀软」；
4. 源码守卫断言 `ClassificationEngine` 里不存在裸 `IsProtected = true`，
   第九处不可能悄悄再挖一个洞。

同一版本还修了两个同源问题：

- **标记用途不再覆盖分类**。旧模型里 `ReportedCategory` 是非空枚举、默认 `Unknown`，
  于是「标记用途=工作」会顺带把进程判成未识别。现在可空，`null` = 不改分类。
- **计划任务识别从上线起就是失效的**。`schtasks /fo CSV /nh` 只有 3 列，
  旧代码按 5 列解析，把「下次运行时间」当成了可执行路径。
  现改为按列名解析，见 [EXTERNAL-OUTPUT-PARSING.md](EXTERNAL-OUTPUT-PARSING.md)。

## 今天用过的应用不会被自动压缩（0.40.2）

微信、ZCode、Chrome 关掉主窗口后仍然常驻：无窗口、CPU 近 0、IO 近 0——
在判定链眼里是完美的压缩候选。压完之后你切回窗口，页面要从页面文件读回，表现为卡一下。

**现在**多了一问：「你**今天**还打算用它吗？」
数据来自行为账本的真实使用记录（弹窗不算），按本地日界。
这条属**偏好性**拒绝：你手动点「压缩」仍然可以越过，但任何自动路径都不能碰。

## 挂起是借，退出必还（0.41.0）

**教训**：MemPilot 的「挂起」会把进程的所有线程停住，内存立刻释放，但对用户来说
那个窗口还在、图标还在、点它没反应——比「结束进程」更隐蔽。

2026-11-18 的真实记录：

```
13:43:24  挂起 wetype_update / wps，审计写明「定时挂起 8 小时，到期自动恢复」
14:53:34  最后一条审计记录（用户关掉了 MemPilot）
14:57:32  决策日志中断 —— 正常退出，不是崩溃
21:43:24  本该恢复的时刻，一行记录都没有
```

**两个进程永久挂起。** 承诺写下了，但兑现承诺的人是「一直在跑的程序」——程序退出了，
承诺就悬空了。

**根因**：`Shutdown()` 只做了 flush 日志、dispose 组件、停引擎，**从不恢复自己挂起的进程**。
而且退出有两条路径，托盘右键退出**绕过** `MainWindow_Closing`，所以修在窗口关闭事件里
会漏掉最常见的退出方式。

**现在**：`Shutdown()` 在停引擎之前遍历 `LiveRecords()` 逐个恢复。恢复走
`(pid, startTime)` 句柄级复检——用户可能几小时后才关程序，PID 早被复用了，
按裸 PID 恢复会恢复错进程，那比不恢复更糟。

两条例外是有意的：**提权重启**和**更新替换**不调 `Shutdown()`，它们把挂起状态交给
新进程接续。

## 多进程应用不再被整族挂起（0.41.0）

审计里 `msedge` 同一秒被挂起 8 个、`QQ` 同一秒 4 个。逐个进程看每个都「无窗口、低 CPU、空闲」——
但浏览器是主进程 + 渲染进程 + GPU 进程的架构：

- 挂**主进程** → 整个应用无响应
- 挂**渲染进程** → 那个标签页白屏
- 挂**GPU 进程** → 所有页面掉帧

**现在**：`MultiProcessApps` 收录了已知的多进程应用（浏览器 / 聊天软件 / Electron 客户端），
`DisposalGuard` 对它们拒绝 **L2 挂起 / L3 关闭 / L4 结束**，但**仍然允许 L1 压缩**——
压缩不动线程状态，进程还是响应的，这是主要的省内存手段。

完整契约见 [SUSPEND-LIFECYCLE.md](SUSPEND-LIFECYCLE.md)。

## 自己验证，别信我们

内存工具这个品类被"RAM booster"污染得很严重。所以这里提供**任何人都能跑**的验证手段，
测量全部走 Windows 自己的计数器，MemPilot 只作被测对象，不给自己打分。

### 跑 benchmark

```powershell
dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release
pwsh tools/benchmark.ps1 -Action trim -Repeat 3 -IntervalSec 10
```

逐次打印物理可用与 commit 的变化量并给出结论。**数据撑不起结论时它输出「无结论」，
不会凑一个好看的数**——判定规则与已知限制见 [BENCHMARK.md](BENCHMARK.md)。

> 这个脚本抓到过一个真问题：用 `Win32_OperatingSystem.FreeVirtualMemory` 推 commit，
> 会让"清缓存"看起来**降低了 commit**——因为释放物理页同时也会释放虚拟地址空间。
> 权威口径是 `\Memory\Committed Bytes`。同一操作，错口径读作 `−0.76 GB`，对口径读作 `+0.38 GB`。

### 导出可审计报告

```powershell
mempilot audit export --out report.md      # 或 --format json
```

按原因聚合、进程排行、实际处置与内存变化、完整未过滤时间线。
**拒绝类原因在数量上多于实际动作是设计使然**——那是安全边界在生效。
只读：除 `--out` 指定的文件外不写任何东西，不联网。

## 安全模型

| 防线 | 行为 |
|---|---|
| 分类保护 | 系统关键/安全软件/反作弊/驱动/服务/启动项 永不候选 |
| Unknown 豁免 | 未识别进程永不自动处置 |
| 前台/音频豁免 | 前台、全屏、正在发声的进程永不触碰 |
| 网络基础设施豁免 | 代理/VPN/隧道/虚拟网卡内核永不自动压缩（压了会断网） |
| 输入法豁免 | 输入法引擎/渲染器/服务永不自动压缩（压了打字会卡） |
| 多进程应用豁免 | 浏览器/聊天软件禁 L2+ 挂起（整族挂起 = 应用无响应），L1 压缩仍允许 |
| 游戏态收紧 | 游戏运行时只压无窗口/CPU<1%/IO<256KB/s 的纯后台 |
| 租约调用方豁免 | 申请方及其子树永不处置（硬不变式） |
| 生长迟滞 | 上次压完没涨回 8 MB 就不再重复压 |
| PID 复用复检 | 每次状态变更前按 `(pid, startTime)` 复核 |
| L4 双确认 | 强制结束只能人工、两次确认 |
| 诚实日志 | 权限缺失记「跳过」，失败记「失败 + 原因」 |

这些规则全部在 `DisposalGuard` 一个纯函数里实现，所有处置入口都必须经过它。
源码守卫测试逐调用点断言"每个 `Execute` 都传了网关上下文"，漏传是编译错误。

## 工程

- **测试**：见最新 CHANGELOG 或 CI 运行（本文件不再写死数字）。含行为测试与源码守卫两类——后者断言"导致事故的写法不能回来"。
- **决策日志**：`decisions.json` 按 Kind 分桶，重要记录（租约/AI 会话/提交兜底）永不因噪声被挤掉。
- **审计日志**：每次处置记录目标进程名，可追溯"压了谁"。
- **构建可复现**：`packages.lock.json` 入库，CI 用 locked-mode。

## 构建

```bash
git clone https://github.com/ShuiQiongChuYunQiShi/MemPilot.git
cd MemPilot
dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release
dotnet test  tests/MemPilot.Tests/MemPilot.Tests.csproj
```

无 `.sln`（有意为之），命令显式指定 csproj。需要 .NET 10 SDK + Windows 10/11。
**构建前先退出正在运行的 MemPilot**——托盘会锁住 `MemPilot.Core.dll`。

## 已知边界

- 提权进程的内存/命令行读取受限（已标记，不影响分类）
- 混合显卡笔记本：适配器用量按 LUID 匹配，匹配不上显示"不可用"而非猜测
- `EmptyWorkingSet` 没有反向 API：压完的页面只能等进程再次访问才回来（软缺页约 175 μs/MB）
- 关闭显存采样时"AI 会话结束"的收尾逻辑只在关闭那一刻走一次，正常使用走不到该路径
- 无内核驱动，看不到被保护进程的真实占用

## 许可

[Apache-2.0](../LICENSE)。第三方组件见 [NOTICE](../NOTICE)。
