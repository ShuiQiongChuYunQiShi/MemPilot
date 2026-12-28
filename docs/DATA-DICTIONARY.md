# 数据字典与清理边界（v0.70.0 / A06）

> English summary: [DATA-DICTIONARY.en.md](DATA-DICTIONARY.en.md)
>
> 依据：`ResetService.DefaultFiles`、各 Store/Recorder 源码、`docs/PRIVACY.md`。位置均在本机
> `%APPDATA%\MemPilot\`（可用 `MEMPILOT_DATA_DIR` 覆盖；解析顺序见 `MemPilotPaths`）。
> **在清理任何数据前，先核对是否存在未结的进程恢复义务**（见文末）。

## 1. 默认重置（`/reset`）到底删什么

`ResetService.DefaultFiles` 只有三项：`config.json`、`feedback.json`、`audit.json`。
`/reset` 逐项尝试删除并如实报告成功/失败（不存在的文件不算失败）；**其余文件一个都不删**。

## 2. 逐项数据字典

| 文件/目录 | 内容与生成条件 | 位置 | 保留时间 | `/reset` 结果 | 彻底清理前置条件 / 备注 |
|---|---|---|---|---|---|
| `config.json` | 设置首次保存/修改时生成：阈值、白名单、模式档案、`UpdateCheckEnabled`、`LeaseApiEnabled` 等；可选 API 密钥经 DPAPI 加密；算力节点清单 `NodeApiNodes`（v0.97.0，每节点 token 独立 DPAPI 加密） | `%APPDATA%\MemPilot\config.json` | 跟随配置，直到被修改或被重置 | **删除**（逐项报告） | 删除后回默认值（更新检查默认开、租约 API 默认关）；记录当前是否需要保留配置 |
| `feedback.json` | 用户右键标记「保留/可清理/用途」时生成 | 同上 | 跟随使用，直到重置或手删 | **删除** | 已标记过的进程分类会回到自动判定 |
| `policies.json` | 策略规则（v0.91.0）：按应用/项目的保护/白名单/自动仅压缩/允许自动 + 内存预算（策略页编辑）；v0.99.0 增 `Priority`；v0.100.0 增 `PressureAction`（inherit/none/trim/suspend/close）与 `Source`（manual/precheck/priority/import） | 同上 | 跟随使用 | **不删除** | 含本机 exe 路径/目录/项目 id 与预算设置；v0.100.0 资源预检只在显式 `--apply` 或项目页确认后**新增缺失规则**（不覆盖已有规则）；删除后回到默认全局名单，不影响 `config.json` 的全局名单 |
| `audit.json` | 首次写审计（处置/恢复/拒绝）时生成；环形 2,000 条 | 同上 | 热文件 2,000 条；淘汰条目进 `archive/audit-YYYYMM.jsonl`，归档保留 **12 个月** | **删除**（`archive/audit-*.jsonl` **不删**） | 归档不会随 `/reset` 消失；彻底清除需删整个目录 |
| `decisions.json` | 首次写决策日志时生成；环形 5,000 条 | 同上 | 热文件 5,000 条；淘汰条目进 `archive/decisions-YYYYMM.jsonl`，保留 **12 个月** | **不删除** | 解释"上次做了什么"的证据；需要外带请用 `report export`（脱敏）或本地 `audit export` |
| `behavior.json` | 行为画像首次观察到进程在场/空闲/音频时生成 | 同上 | 跟随配置/使用 | **不删除** | `PRIVACY.md` 旧文案曾误写"随 reset 清空"，已更正；彻底清除需删整个目录 |
| `programs.json` | 程序清单缓存首次构建时生成（注册表卸载项/开始菜单/安装目录索引） | 同上 | 随扫描刷新 | **不删除** | 含本机已安装程序的路径索引——外带前不要直接拷贝 |
| `projects.json` | 用户修改项目偏好/手动分组/忽略或租约声明出现时生成 | 同上 | 跟随使用 | **不删除** | 项目偏好与请求优先级分开保存（v0.69.0） |
| `external-projects.json`（可选，外部生成） | 外部项目清单（v0.71.0）：项目 id/名称/root/预算/本机端口/单元 pid；v0.99.0 可选 `priority`（0–100）与 `serviceAttach`（bool，按本机导出端口自动附着服务租约）；由 `tools/wharf-projects-export.py` 等外部工具写出，MemPilot **只读**（配置路径或数据目录默认位置） | 默认 `%APPDATA%\MemPilot\external-projects.json` | 由外部工具更新；MemPilot 不修改 | **不删除**（匿名外部文件） | 含项目路径与端口；改变归属只在内存内，不写入任何文件；`projects` CLI 输出不含命令行/路径 |
| `suspended.json` | 挂起动作前写 `intent`，确认后 `suspended`；到期/恢复过程写 `restore-claimed` / `pending-verify` | 同上 | 直到记录被结清或人工处理 | **不删除** | **含未结恢复义务时不能直接删**（见文末）；记录含进程名/PID/启动时间 |
| `lease-token.txt` | 开启租约 API 或手动重新生成令牌时写（v0.70.0 起默认关闭的启动不创建） | 同上 | 直到重新生成或删除目录 | **不删除** | bearer 令牌；不要外发/提交；关闭租约 API 不等于删除令牌 |
| `lease-ledger.jsonl` | 租约终态证据账本（v0.93.0）：归还/过期/失败的租约与取消/超时/失败的排队请求；含 plan/budget/结构化 relief/恢复结果/verdict；v0.99.0 增 domain/CPU/GPU/硬限/自动续期/服务字段；首次终态事件才创建 | 同上 | 最多 **1000 条**、保留 **30 天**（追加时裁剪） | **不删除** | 含 requester/project、挂起进程名/PID/启动时间与恢复说明、失败详情；`mempilot lease export` 只读导出 JSON/CSV；`/reset` 不删，彻底清除需删整个目录 |
| `lease-events.jsonl` | 租约生命周期事件流（v0.94.0 / v0.99.0）：**16 类**事件（排队/晋升/开始/续期/归还/过期/失败/恢复不完整/守护告警/排队终态/预算拒绝 + 影子 `shadow.registered/exceeded/cleared`），含单调 seq、游标 `evt-NNNNNNNNNNNN`、taskId/leaseId/状态/verdict/预算/归属/domain/资源字段；首次事件才创建 | 同上 | 最多 **2000 条**、保留 **7 天**（追加时裁剪） | **不删除** | 含 requester/project/taskId、租约 id、挂起进程恢复摘要与失败详情；影子事件的 `entity.kind="shadow"`；供 `/api/events`、SSE 事件流与租约页事件时间线只读使用；`/reset` 不删，彻底清除需删整个目录 |
| `history/` | `UsageRecorder` / `GpuRecorder` / `SelfCostRecorder` / `NetworkHealthRecorder` / `ProjectHistoryRecorder` 运行时生成：`samples-YYYYMMDD.jsonl`、`gpu-YYYYMMDD.jsonl`、`self-YYYYMMDD.jsonl`、`net-YYYYMMDD.jsonl`、`projects-YYYYMMDD.jsonl`（v0.73.0，每 5 分钟一条，只在设置开启「记录项目占用历史」时写） | `%APPDATA%\MemPilot\history\` | 默认 **30 天**（`UsageRetentionDays` 可调；自建保留期同源） | **不删除** | 含进程名/内存/显存/网络采样；`projects-*.jsonl` 只含项目 id / 评级 / 聚合数值（不含进程名、路径、命令行）；彻底清除需删整个目录 |
| `archive/` | 决策/审计日志淘汰条目写入 `decisions-YYYYMM.jsonl` / `audit-YYYYMM.jsonl` | `%APPDATA%\MemPilot\archive\` | 默认 **12 个月**（`archiveRetentionMonths`） | **不删除** | 同上 |
| `junk-advice.json` / `junk-rules.json` / `workload-rules.json` / `junk-corpus.jsonl` | 建议已读/忽略状态、垃圾规则与语料（证据统计）时生成 | `%APPDATA%\MemPilot\` | 跟随使用 | **不删除** | 规则文件含本机确认的规则与语料；`junk-rules.json` 会被 CLI 只读加载，不得由只读入口迁移 |
| `killed.json` / `startup-actions.json` | 强制结束/优雅关闭尝试记录；启动项禁用/恢复原值账本 | 同上 | 跟随使用 | **不删除** | `startup-actions.json` 保存启动项原值，删除后无法从账本恢复用户自行改过的启动项 |
| `ai-session.json` / `lookups.json` / `trim-feedback.json` | AI 会话识别状态、联网查询缓存（7 天）、压缩释放率观察 | 同上 | 按各自策略 | **不删除** | `lookups.json` 键为进程路径 SHA-256（不存路径原文/进程名）；缓存远程返回的状态/摘要；旧明文路径键加载时丢弃 |
| `diag.log` / `crash.log` | 诊断/崩溃日志（存储失败、异常等） | 同上 | 追加，直到手动清理 | **不删除** | 可能含路径/进程名，不要直接贴到公开 Issue |
| `exports/` | 用户主动 `audit export --out` / `network export` / `lease export --out` 等输出 | 用户指定路径 | 用户管理 | **不删除** | 本地完整导出仅供本地受权人员；对外分享请用 `report export`（脱敏预览后写入） |

> 表中"跟随使用"表示没有自动过期删除器；只有手动删文件或删除整个数据目录才会消失。
> 各文件的实际存在取决于是否触发过对应功能：没有使用过某项能力时文件可能不存在。
> v0.100.0 的三域治理快照（`GET /api/resources`）与 `resources precheck` 报告只在内存/标准输出中生成，
> **不落盘**；只有显式 `--apply` 或项目页确认按钮才把缺失建议写入 `policies.json`。

### Linux 节点数据目录（v0.96.0，独立于 `%APPDATA%`）

Linux 算力节点使用自己的数据目录：`$MEMPILOT_DATA_DIR` → `$XDG_DATA_HOME/mempilot` →
`~/.local/share/mempilot`（见 `docs/LINUX-NODE.md`）。**不触碰** Windows 的 `%APPDATA%\MemPilot`。

| 文件/目录 | 内容与生成条件 | 保留时间 | 备注 |
|---|---|---|---|
| `sessions-yyyyMMdd.jsonl` | `mempilot run` 每次一行 `SessionRecord`（含 argv/cwd；v0.98.0 起含深层限额与 GPU/throttled/oom 观测字段） | 默认 30 天（`node.json.retention.sessionsDays`） | 超过 `maxJsonlBytes`（默认 16 MB）轮转 `.1`..`.N`（默认 3 份）；0600 |
| `history/scopes-yyyyMMdd.jsonl` | daemon 每 tick 一行 `SliceSnapshot` | 默认 14 天（`historyDays`） | 同上轮转 |
| `history/policy-yyyyMMdd.jsonl` | 策略动作账本 `PolicyEvent`（freeze/unfreeze/restore） | 默认 14 天 | 启动恢复全量读取（含轮转文件与旧日期） |
| `policy.json`（可选） | 策略组/阈值/autoFreeze（v0.98.0 起组可设 `memoryMinMb`/`cpus`/`ioWeight`/`gpuDevices`/`gpuMemoryMb`） | 跟随使用 | v0.95.0 起热重载；坏文件保留上次有效配置 |
| `node.json`（可选，v0.95.0） | 运行配置：采样间隔、保留期、日志轮转、web 默认 host/port/readOnly/`allowRemoteCancel`、`node.name`（v0.97.0）；v0.96.0 增 `jobs`（保留期/超时/采样/日志轮转/reconcile 宽限） | 跟随使用 | 热重载；坏文件保留上次有效配置 |
| `jobs-yyyyMMdd.jsonl`（v0.96.0） | 后台作业 `JobRecord`（状态追加行，同 id 取最后一行；终态不可覆盖；v0.98.0 起含深层限额与 GPU/throttled/oom 观测字段） | 默认 14 天（`node.json.jobs.retentionDays`） | JSONL 大小轮转（同 `retention`）；`mempilot jobs list/show`、`/api/node/jobs` 读取 |
| `timelines-yyyyMMdd.jsonl`（v0.96.0） | run/jobs 采样时间线 `TimelineSample`（id/kind/t/memoryBytes/pids/cpuUsageUsec） | 默认 14 天（`jobs.retentionDays`） | JSONL 大小轮转；`jobs replay <id>` 读取 |
| `logs/jobs/<id>.log`（v0.96.0） | 后台作业合并 stdout/stderr | 随 jobs 清理（按 mtime）；轮转按 `jobs.logMaxBytes`（默认 4 MB）× `logMaxFiles`（默认 3） | `mempilot jobs logs <id>` 查看尾部 |
| `health.json`（v0.95.0） | daemon 心跳快照（pid/version/ticks/errors/configError/uncleanRestarts 等） | 每次 tick 覆盖（原子写，0600） | 正常退出写 `running=false`；供 `/api/node/health`、`mempilot health`、doctor 使用 |
| `logs/mempilotd.log` / `logs/web.log`（v0.95.0） | 运行日志（启动/停止/配置重载/恢复/错误/降级） | 按 `logging.maxBytes`（默认 1 MB）× `maxFiles`（默认 3）轮转 | 0600；`mempilot logs` 查看尾部 |
| `node-token.txt` | 非回环 Web 监听自动生成的 Bearer token | 直到轮换（`mempilot token --rotate`）或删除 | 0600；命令输出不打印 token 值 |
| `node-id.txt`（v0.97.0） | 稳定节点身份 `n-` + 16 位小写十六进制（自动生成；客户端 nodeId 绑定/错连检测） | 直到手动删除或清除数据目录 | 0600；不是凭据，不随 `node.json` 改动 |
| `mempilotd.lock` | daemon 单实例锁 | 进程存活期间 | 崩溃后由 OS 释放 |
| `gpu-leases.jsonl`（v0.101.0） | 节点本地 GPU 租约账本（追加行、同 id 取最后一行；`active`/`released`/`expired`，含 project/mode/gpuIndex/memoryMb/owner/unit/时间与 endReason） | 无自动过期删除器（过期项写 `expired` 终态行；手工清理） | 0600；由 `mempilot run`/`jobs` 获取/续期/释放、reconciler `ExpireStale` 回收；`gpu leases` 与 `/api/node/gpu/leases` 只读 |
| `gpu-leases.lock`（v0.101.0） | GPU 租约跨进程互斥锁文件（不存业务数据） | 进程存活期间 | 空文件保留；可手工删除（无并发运行时可） |

> 节点 uninstall 脚本默认**保留**数据目录，只有显式 `--purge-data` 才删除；`/reset` 不作用于节点目录。

## 3. 版本检查与可选联网

| 行为 | 默认 | 内容 | 关闭方式 |
|---|---|---|---|
| 更新检查 | **开启**（`UpdateCheckEnabled = true`） | 24 小时最多一次 `GET api.github.com/.../releases/latest`；仅带 `User-Agent: MemPilot/<version>`；检查不等于安装 | 设置页关闭，立即生效（包括启动 8 秒等待期间）；关闭后无更新请求 |
| 在线查询（可选） | **关闭**（`OnlineLookupEnabled = false`） | 仅用户显式启用并配置端点/密钥时发送：VirusTotal 仅发路径 SHA-256；自定义端点按模板发送 `{hash}` 及模板里写了的 `{name}`/`{publisher}`/`{product}`（可带 `x-api-key`） | 不启用/不配置 = 零请求 |
| 网络健康采样 | **开启**（`NetworkSamplingEnabled = true`，约 15 秒/次） | 读系统连接表/网卡统计，并对**本机默认网关**发一次 ICMP ping（仅局域网）；记录 Top 进程名、网卡名、端口/重传/网关 RTT 到 `history/net-*.jsonl`（异常时 `netinc-*.jsonl`）。v0.77.0 网络页「按对象连接归属」只读当前 IPv4 连接表并在内存中展示，**不落盘** | 设置页关闭"网络健康采样"；关闭后不再采样/不再 ping |
| 租约 API | 关闭（`LeaseApiEnabled = false`） | 只监听 `127.0.0.1`，本机入站；不是出站请求 | 设置页关闭 |

客户要求"禁止任何联网"时：关闭更新检查、不启用/不配置在线查询、关闭网络健康采样，并在
**隔离测试网/测试机**验证无出站连接（本机日常机器不作为客户环境证据；标记为待试机）。

## 4. 彻底清理的前置条件（重要）

1. **先核对未结恢复义务**：查看 `suspended.json`（或在界面「已挂起」页确认）。若存在
   `suspended` / `restore-claimed` / `pending-verify` / `intent` 状态的记录，说明可能有进程仍被挂起
   或恢复结果未知；先恢复/人工核对完，再谈删除数据目录。直接删 `suspended.json` 会让这些义务
   失联，不能视为"已清理好"。
2. 需要留档时先导出：对外只使用 `MemPilot.exe report export --preview`（确认后再 `--out`）；
   本地完整报告用 `audit export` 并自行保管。
3. 退出 MemPilot（确认托盘已退出，避免写盘竞争），再删除 `%APPDATA%\MemPilot\` 整个目录
   （或 `MEMPILOT_DATA_DIR` 指向的目录）。
4. 卸载程序本身**不等于**删除数据目录；`/reset` 也不等于彻底清除（它只删三份文件）。
5. 删除后如需重新开始：首次启动会按默认值重建所需文件（更新检查默认开启、租约 API 默认关闭）。

## 5. 脱敏导出（`report export`）与完整报告的区别

- `audit export`：本地完整排查用，含进程名/原因/详情等原文；**不要直接公开发送**。
- `report export`：字段白名单输出（版本、时间区间、固定枚举计数、资源字节区间、匿名事件）；
  不含进程名、路径、用户名、命令行、令牌、自由文本、提示词或客户素材。无 `--out` 或带 `--preview`
  只预览；带 `--out` 先打印预览并确认，非 `y` 取消时不创建目录、不写任何文件；写入失败返回非零
  且不打印成功消息。详见命令 `--help` 与 `tests/MemPilot.Tests/RedactedReportTests.cs`。
