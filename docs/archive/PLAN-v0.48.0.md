# v0.48.0 实施计划：取证能力（机制加固）

> 2026-12-09 复盘落地的第 4 个阶段；5 个阶段完成后统一发布 v0.49.0。
> 按用户决定：只做机制加固，不承诺定位 audit 消失或游戏断连的根因（需真机现场）。

## 背景

复盘根因 F：可观测性只在"有动作"时写入。

- 3ccbb3f 靠 audit.json 事后抓住 6 次压缩代理内核；
- 24fa577 发现 audit.json 自己整个消失，零动作日与"账本被删"无法区分；
- fe60be3 的两次推断都错，因为"断连那一刻没有任何现场记录"。

## 改动

1. **audit 篡改检测**：侧车从"一个时间戳"升级为 `{bytes, sha256}`。
   - 文件变短 → 截断；等长但 hash 不同 → 改写；都记 `audit:tampered`。
   - 旧格式侧车（空文件/ISO 时间戳）向下兼容，视为"只知道曾经存在"。
   - 测试：`TruncatedLedger_IsDetectedViaMarker` / `IntactLedger_IsNotReportedAsTampered`。

2. **网络阈值自适应（只升不降）**：`NetworkDetectorState` 保留最近 120 帧重传率，
   ≥30 个样本时有效阈值 = `max(5%, P95×2)`；`Reset` 复位。
   判定仍先于样本入队，本帧不影响自己的结论；incident 带上判定时的阈值。
   - 测试：样本不足仍用 5%；40 帧 4% 后阈值 ≥8%，6% 不再报、9% 仍报。

3. **挂起口径可复核**：`tools/suspend-pairing.ps1` 读 audit.json，
   按 PID + 时间序配对 L2Suspend/Resume，输出配对表与未配对数，未配对时 exit 1。
   把 fdd80f3「3 个」与 bf30cb6「v0.41.0 错了」的冲突变成可重跑的输出。

4. **断连现场一键导出**：`NetworkHealthRecorder.ExportIncidentBundle(outDir)`
   复制最近异常文件 + 最近一天平时帧 + audit.json，并写 MANIFEST。
   构造参数 `pruneOnCreate` 让 CLI 导出不创建、不清理 history。
   新 CLI：`mempilot network export [--out <dir>]`（单实例之前拦截）。
   - 测试：`ExportIncidentBundle_CopiesFiles_WithoutPruningHistory`（过期文件必须原样保留）。

5. **顺带修一个测试竞态**：`Incident_SwitchesToFastInterval` 在 `LastIncident` 赋值后
   立即断言间隔，而间隔在 `finally/ScheduleNext` 才更新。改为等待目标条件
   （实测单跑也会红，与本轮产品改动无关）。

## 验证

- 相关测试：20 通过（AuditBaseline + NetworkMonitor），12 通过（NetworkExport + AuditBaseline）。
- 脚本编码：`suspend-pairing.ps1` 纯 ASCII（ToolsScriptEncodingTests 同口径）。

## 状态

代码与测试完成（2026-12-09）。
