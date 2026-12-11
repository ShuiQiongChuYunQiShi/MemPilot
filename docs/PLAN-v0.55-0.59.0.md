# v0.55–v0.59 实施计划：产品打磨（统一发布 v0.59.0）

> 2026-12-11。四份勘探（自动更新 / 租约 API / 标定 / 开机清理 / 通知）之后的实施。
> 分发与签名按用户决定暂缓。

## v0.55.0 自动更新体验
- `DownloadVerifiedAsync` 返回 `UpdateDownloadResult` + 进度回调；任何失败都删除半成品并记 `Diag`。
- 设置页：进度条、取消、失败原因、重试、release notes；`Update_Installing` 移到校验通过之后。
- 托盘气球可点击（`NIN_BALLOONUSERCLICK`）→ 打开更新区；托盘菜单加「检查更新」。
- `UpdateCheckEnabled` 默认开启（用户 2026-12-11 决定）；开关即时保存；手动检查不写 24h 节流。

## v0.56.0 开机清理可用化
- 修 `audit export`：兼容单行 JSON 数组的热文件（旧实现实际导出 0 条）。
- `StartupJunkShadowReport`：近 N 天 would-Tier、网关拒绝 Top N、涉及进程名。
- `StartupJunk` 进 `DecisionLog.ImportantKinds`。
- `StartupJunkPolicy.ExecutableActions`：影子恒空、未放开时排除 Kill、永不自动 L2（有测试钉住）。
- `StartupJunkAllowKill` 默认 false：先只放开 Trim/Close。

## v0.57.0 租约 API
- `LeaseReliefResult` 加结构化字段，`LeaseInfo.Relief` 与 `Details` 并存。
- plan 与 execute 同输入（游戏/AI/迟滞/今日活跃/minAge）。
- 自动租约先与账本对账；409 永远带 holder（含 reserving）；reserving 的自动租约可让位。
- 单请求 15s 时限、并发连接上限 32、chunked 明确 411、`reservation_lost` 先恢复挂起进程。
- 401/400/409 记 `Diag`（文档曾承诺但未实现）。

## v0.58.0 标定基础设施
- 语料条目绑定 `RulesVersion` + 规则集指纹；`ReadAll` 纳入轮转文件。
- `CorpusStats` 只把"判红且被否定"算误报，新增 confirmed_tp / false_negative；clean 标记入库。
- 阈值附近（30–60）分层采样。
- `tools/fit-junk-thresholds.py`：只读拟合，输出 FP/TP/Wilson 上界表；样本 <400 明确拒绝采用。
  实测当前 392 条全部未复核 → 脚本如实输出"cannot fit; keep the priors 60/25"。

## v0.59.0 通知收敛 + 文档
- `NotifyKind` 登记更新/网络/开机清理/租约/模式切换/WSL；`Rank` 改显式表并加守卫。
- 30 分钟冷却抽成可测的 `NotificationCooldown`。
- `NOTIFICATION-POLICY.md`：补 2026-12-11 更正块，修正 5 处事实错误，记录新事件与"刻意不走总开关"的完整列表。

## 验证
- 每阶段 `dotnet build -warnaserror` + 全量测试；新守卫逐条打回旧代码确认变红。
- 全量：**1461 通过**（本轮开始 1451，+10）。
- 真机项（需用户）：更新流程点一次、启动项禁用→重启→恢复、开机清理影子一周。
