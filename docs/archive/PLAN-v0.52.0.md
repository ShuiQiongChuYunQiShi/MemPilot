# v0.52.0 实施计划：开机扫描与分级处置（影子先行）

> 垃圾识别优化 4 个版本的第 3 个。这是唯一触及「自动 L4」红线的版本。

## 背景

- 开机时垃圾已在运行，而现有自动路径只有：可选的 AutoJunkSweep（不看证据）、
  每天 19 点后的建议卡、用户手动。
- 证据引擎的判红从未进入自动处置（勘探结论 #2）。

用户决定（2026-12-09）：分级处置；开机清理策略允许 L4；默认关、先影子；
宁可漏杀不可误杀。

## 改动

1. **`StartupJunkPolicy`（Core 纯函数）**
   - 只处理「有启动项来源且正在运行」的进程。
   - 分级：强证据（证据判红 + ≥60 分 + Tier≤B）或已知垃圾分类
     （junk_name / junk_vendor / publisher / program_catalog）→ 无窗口 Kill、有窗口 Close；
     中置信（≥40 分且无窗口）→ Trim。
   - 安全网关以委托传入；拒绝原因随动作返回，影子日志能显示「会 L4，但被 RecentlyActive 拦住」。
2. **配置**（`AppConfig`）：`StartupJunkPolicyEnabled=false`、`StartupJunkShadowMode=true`、
   `StartupJunkDelaySeconds=60`。
3. **接线**（`MainViewModel`）：首次枚举后延迟执行一次；影子只写决策日志
   （`startup_junk.shadow/execute/blocked`），非影子逐条过 `DisposalGuard` 后执行。
   L2 挂起不自动执行（无到期会成为孤儿）。
4. **设置页**：两个复选框（策略 / 影子模式），中英资源键。
5. **红线**：`ARCHITECTURE.md` 从「L4 is never automatic」改为
   「唯一例外是默认关闭、影子先行的开机清理策略，且仍过 DisposalGuard」。

## 验证

- `StartupJunkPolicyTests` 7 通过：无启动项不参与、强证据 Kill、已知垃圾 Kill、
  有窗口只 Close、弱证据只 Trim、无证据无动作、网关拒绝被记录。
- XamlResourceTests / ConfigSemanticsTests 通过。
- 真机影子运行留给发布前（需运行若干天）。

## 边界

- 默认关闭；开启后默认影子。
- 不含 UWP 启动项、不含 L2 自动挂起。
