# 数据与隐私说明

MemPilot 读取全系统的进程信息——这份说明告诉你它**记了什么、存在哪、保留多久、什么会离开你的电脑**。

## 记录什么

| 数据 | 内容 | 用途 |
|---|---|---|
| 进程快照 | 进程名、PID、内存指标（工作集/私有/提交）、分类与用途、窗口有无、CPU | 进程页展示、未使用判定 |
| 系统采样 | 总量/可用/提交水位、进程线程总数、当前模式、当期内存 Top10 | 历史页曲线、习惯画像 |
| 显存采样 | 适配器与逐进程显存占用（PDH） | 显存曲线、AI 会话识别 |
| 程序清单 | 注册表卸载项、开始菜单快捷方式、常见安装根的 exe 路径索引 | "所属程序"列、分类证据 |
| 决策/审计日志 | 每个自动动作的原因与前后实测值 | 可解释性、事后追查 |
| 行为画像 | 按进程名累计的在场/空闲/音频次数 | 垃圾驻留分、规则卫生报告 |
| 反馈 | 你右键做的标记（保留/可清理/用途） | 分类修正 |
| 网络健康采样 | 动态端口占用、TCP 连接状态与重传增量、网卡错误/丢弃增量、默认网关延迟（ICMP）、连接数 Top 进程名、网卡名；写入 `history/net-*.jsonl`，异常时另写 `netinc-*.jsonl` | 断连取证、网络页实时指标（默认开启，设置页可关闭） |
| 网络页连接归属（v0.77.0，实时） | 读取当前 IPv4 TCP/UDP 连接表（本机/远端端点与 PID），在内存中按统一占用账本归属到项目 / 应用族 / 未归属 | 网络页「按对象连接归属」实时展示；**不落盘、不写历史、不采集流量字节** |
| 用户配置 | 阈值、名单、模式档案、**API 密钥（DPAPI 加密）** | 设置 |
| 外部项目清单（v0.71.0，可选） | 用户指定的本机 JSON（项目 id/名称/root/预算/端口/单元 pid）；只读解析，用于内存内归属与展示；进程命令行仅用于归属匹配，不落盘 | 「项目」页只读观测与评级 |

外部项目清单来源（`ExternalProjectsPath`，或数据目录下 `external-projects.json`）**只读本机文件、不写盘、不联网**；
`MemPilot.exe projects --json` 只输出项目聚合与证据计数，**不含命令行、进程路径或项目 root**。

## 存在哪

全部在本机 `%APPDATA%\MemPilot\`（数据目录 ~8 MB 量级，含 30 天采样）。列出它：主页首屏说明卡 →「打开数据目录」。

## 保留多久

- 历史/显存/网络采样：**30 天**（`UsageRetentionDays` 可调），过期自动清理
- 决策日志：5,000 条环形（按 Kind 分桶，重要记录不被噪声挤掉）
- 审计日志：2,000 条
- 反馈：`/reset` 出厂重置会删除 `feedback.json`
- 行为画像/程序清单：不随 `/reset` 删除（`PRIVACY.md` 旧文案曾称随重置清空，与 `ResetService` 不符，已更正）；只有手动删文件或删除整个数据目录才会清除

## 什么会离开你的电脑

MemPilot **没有遥测**、不上报任何统计。可能产生的网络行为有且只有三类：

1. **更新检查**（默认开启，`UpdateCheckEnabled = true`）：`GET api.github.com/.../releases/latest`，
   24 小时最多一次，只带 `User-Agent: MemPilot/<version>`，不含机器标识；设置页可关，关闭立即生效。
2. **在线查询**（默认关闭，`OnlineLookupEnabled = false`）：只有你显式启用并配置端点/密钥才发请求。
   - 自定义端点：按模板占位符发送你配置的 `{hash}`（进程文件路径的 SHA-256）、以及可选的
     `{name}`/`{publisher}`/`{product}`（模板里写了才会带）和 `x-api-key`；
   - VirusTotal：只发送上述路径哈希（`x-apikey` 头）；
   - 结果缓存 7 天，`lookups.json` 以路径 SHA-256 为键，不保存路径原文或进程名。
3. **网络健康采样**（默认开启，`NetworkSamplingEnabled = true`）：每约 15 秒对**本机默认网关**
   做一次 ICMP ping（仅局域网、无本机标识），并读取系统连接表/网卡统计；会记录连接数 Top 进程名，
   写入本机 `history/net-*.jsonl`。设置页可关闭。

**关闭更新检查、不配置在线查询、并关闭网络健康采样后，没有任何出站请求**
（租约 API 只监听本机 127.0.0.1，不是出站请求）。

## 怎么全部清掉

1. `/reset` 出厂重置：**只删除** `config.json`、`feedback.json`、`audit.json` 三份文件，
   并逐项报告成功/失败；决策日志、挂起账本、历史采样、行为画像、程序清单等**不会**被删除。
2. 想彻底清除：**先核对 `suspended.json`（界面「已挂起」页）没有未结恢复义务**——存在待恢复/待核对
   记录时先处理完；然后退出程序，再删除 `%APPDATA%\MemPilot\` 整个目录。
3. 逐文件的数据字典、保留期与清理前置条件见 [DATA-DICTIONARY.md](DATA-DICTIONARY.md)；
   对外分享请使用 `MemPilot.exe report export --preview`（确认后才写盘，字段白名单脱敏）。

## 开源可审计

上述行为全部可由源码验证：采样写入 `UsageRecorder`/`GpuRecorder`/`NetworkHealthRecorder`，日志写入
`DecisionLog`/`AuditLogger`；三处出站点分别是 `UpdateService`（更新检查）、
`OnlineLookupService`（联网查询，发送前有 https/localhost 检查）、
`NetworkHealthSampler.SampleGatewayAndLink`（默认网关 ICMP ping）。
仓库内 `docs/archive/HISTORY-AUDIT.md` 是 git 历史本身的隐私审计报告。
