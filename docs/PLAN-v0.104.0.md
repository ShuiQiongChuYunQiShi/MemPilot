# v0.104.0 实施计划：自用体验与安全一致性

> 状态：✅ 实施完成（2026-12-30，本地提交；候选未发布）
> 依据：`docs/ROADMAP-v0.102-plus.md`（自用优先）、`docs/REVIEW-2026-12-29.md` D02/D04/D22–D26。
> 原则：先修自用会碰到的安全/误操作/入口/英文泄露/可读性问题；每条补复现测试或结构守卫；不做新页面、不扩新语言。

## 范围与实施记录

- [x] **D02 Node Web 回环读接口 Host 校验**（P1，DNS rebinding）：
  - `NodeWebServer.HandleConnectionAsync` 对所有 `/api` 请求（含 GET）先过 `ValidateReadRequest`：
    缺 Host → `400 host_required`；监听回环时 Host 必须是 `127.0.0.1` / `localhost` / `::1`，否则
    `403 forbidden_host`；写请求仍继续走既有 `ValidateWriteRequest`。
  - 测试：`NodeWebSecurityTests.ReadRequest_RejectsNonLoopbackHostWhenBoundToLoopback`；
    `NodeWebServerTcpTests.ApiGetWithForgedHost_IsRejected`（真实 TCP 伪造 Host 的
    `/api/node/sessions` → 403，正常回环 200）。
  - 注毒：`node-web-get-host-check` → killed（`NodeWebSecurityTests`）。
- [x] **D22 memorytool `wharf.project.json` 入库**：
  - `.gitignore` 改为 `!wharf.project.json`（不再忽略）；`wharf.project.json` 已跟踪（`resources.lease.mode=default`）。
  - 测试：`V0104ConsistencyTests.D22_WharfProjectJson_IsNotIgnored_AndKeepsDefaultLease`。
- [x] **D04 L4 统一确认矩阵**：
  - 批量按建议级别（`l4 > 0` 第二次确认列出 L4 清单，在 `BatchCleanupAsync` 之前）；
  - 垃圾驻守计划（`kills > 0` 第二次确认列出 L4 清单，在 `ExecuteJunkSweepAsync` 之前）；
  - 腾内存计划（直接 L4 或 L3 `KillIfCloseFails` 第二次确认列清单，在 `ExecuteMakeRoomAsync` 之前）；
  - 策略规则删除（显示目标/类型/模式）、节点策略组冻结/解冻、节点远程取消作业均先确认再写。
  - 守卫：`V0104ConsistencyTests.D04_ConfirmationMatrix_L4SecondConfirmAndConfirmBeforeWrites`
    （断言确认顺序、取消第一次确认前零写操作、第二次确认文案键位置）。
  - 注毒：`confirm-batch-l4-second` → killed。
- [x] **D23 设置页保存语义**：
  - 设置页顶部显式标注即时生效项（语言/开机自启/启动最小化/隐藏高级页/更新检查）；
  - 延迟字段指纹 `CaptureSettingsFingerprint()` 监控输入事件（`SettingsRoot` 路由事件），底部显示
    「● 有未保存的修改」脏状态；保存后刷新基线；
  - 离开设置页且有脏状态时提示 是=保存并离开 / 否=放弃并重新载入 / 取消=留在设置页；
  - 守卫：`V0104ConsistencyTests.D23_SettingsSemantics_ImmediateNote_DirtyHint_LeavePrompt`。
  - 注毒：`settings-leave-prompt` → killed。
- [x] **D24 关键入口与隐藏页**：
  - 租约页：新增「复制 CLI 示例」（`mempilot lease run --gb 16 -- python gen.py`）与「API 设置」
    （跳设置页滚动到租约 API 卡片并聚焦开关）；仍只读观测，无释放/续期/处置入口；
  - 反馈页：从 `ApplyHiddenPages` 的默认隐藏组拆出（只隐藏 audit/mode），默认可见；`ARCHITECTURE.md`
    可见页数 15 → 16；
  - 节点页：新增「节点设置」直达按钮（滚动到节点设置卡片）；新增只读 GPU 租约卡片
    （`/api/node/gpu/leases`，能力 `gpu-leases`；旧节点/不可用/空态有文案；无任何会改变 GPU 租约的入口）；
  - 策略表单：`PolicyFormHint` 移到表单顶部（第一个字段之前）。
  - 测试：`V0104ConsistencyTests.D24_*` 四组；`NodeGpuPageTests` 新增 3 个 GPU 租约卡片用例。
  - 注毒：`feedback-page-visible` / `node-gpu-leases-endpoint` → killed。
- [x] **D25 i18n 核心**：
  - `HabitProfile.Describe()` 改走 `UiStrings`（`Habit_DescribeBalanced`/`Habit_DescribeTight`/
    `Habit_RangeSingle`/`Habit_RangeSpan`），`ResidentEngine.Pressure` 时段提醒走 `Habit_AlertTitle`/`Habit_AlertBody`；
  - `CompactWindow` 可用内存文案走 `Mini_Available`（Run OneWay 绑定）；
  - 托盘更新气泡（`Update_BalloonTitle`/`Update_BalloonBody`）、更新下载错误 8 个键、反馈计数（`Run` 绑定
    `Feedback_CountPrefix/Suffix`）、语料备注（`Feedback_NoteKeep/Clean`）、`App_UnhandledException` 走资源键；
  - 补 `Process_PathMissing` 键；更新 `Settings_ShowHiddenPages`（移除反馈页）；
  - 4 个部分翻译语言（ja/ko/de/ru，44 键）在 README / README-zh / I18N.md 明确声明为「部分翻译」；
  - 守卫：`V0104ConsistencyTests.D25_*`（UI 代码隐藏中文字面量、XAML 含绑定属性的硬编码中文、部分翻译声明）、
    `HabitProfileTests.Describe_English_UsesEnglishAndNoChinese`。
  - 注毒：`habit-describe-i18n` → killed。
- [x] **D26 布局/对比度/可访问性/截图**：
  - 最小宽度 1000 → 1120；项目页两处 `Width="500"` 改 `2*`/`3*` 弹性；程序/策略/租约右侧栏收紧并设 MinWidth；
  - 节点趋势图改 `Viewbox` 自适应（去掉 940 固定宽溢出）；模式芯片改 `WrapPanel` + 收紧内边距（英文不裁切）；
  - 租约活跃/队列/账本列宽收紧，Requester/Memory 列加 ToolTip（默认 1280 宽不截断）；
  - 颜色令牌：`AccentAmber #B45309`、`TextMuted #5F5F7A`、`TimestampMuted #5A6B80`，CardBg/PanelBg 上 ≥4.5:1
    （测试计算）；页面主标题统一 `PageTitle`；
  - 图标按钮（占用账本展开/收起、迷你条关闭）补 `AutomationProperties.Name`，展开按钮 ToolTip 改为
    `Occupancy_ToggleExpand`（不再错绑行数据）；
  - 截图：`docs/screenshots/{zh,en}/home.png` 与 `processes.png` 由 0.104.0 Release 构建 + 临时数据目录
    重拍（1600×975，左下角版本 v0.104.0；截图前临时退出已安装 0.101.0，拍完立即重启恢复）；
  - 附带修复：`ProjectHistoryTests.RecentUtc` 改本地正午，消除本地午夜前后跨本地日导致的双文件 flake。
  - 守卫：`V0104ConsistencyTests.D26_ContrastTokens_Meet4Point5OnLightSurfaces`、
    `D26_Layout_IsResponsive_AndAccessible`。
  - 注毒：`app-contrast-textmuted` → killed。
- [x] **版本/文档/测试/注毒**：csproj 0.104.0（App/Node）、CHANGELOG `[Unreleased] ### 0.104.0`、
  README/README-zh、RELEASE-READINESS 标题与候选段、I18N.md（en/zh 1654 键，ja/ko/de/ru 44 键 2.7%）、
  ROADMAP 事实基线键数同步；`tools/mutation-registry.json` 更新 `node-write-guard-before-body` 并新增 7 条。

## 验证

- 全量（`dotnet test -c Release -v q -warnaserror`）：**2519 passed / 0 failed / 0 skipped**（44s）。
- App/Node Release `-warnaserror`：**0 警告 0 错误**。
- 版本身份：`check-version-identity.ps1 -Candidate 0.104.0` 通过（csproj 0.104.0，最新 tag v0.101.0）。
- 注毒（逐条 `mutation-check.ps1 -Name`）：**全部 killed**：
  `node-web-get-host-check` / `confirm-batch-l4-second` / `settings-leave-prompt` / `feedback-page-visible` /
  `habit-describe-i18n` / `app-contrast-textmuted` / `node-gpu-leases-endpoint` / `node-write-guard-before-body`
  （`confirm-batch-l4-second` / `settings-leave-prompt` / `app-contrast-textmuted` 首跑行尾恢复校验 TOOL ERROR，
  重跑 killed；工作树干净）。
- 截图：见 `docs/screenshots/{zh,en}/home.png`、`processes.png`（v0.104.0）。
- 未做/限制：完整 25×2 页面截图集未全量重拍（仅刷新 README 引用的 4 张）；真机逐页点击走查受限于自动抓取，
  已通过 Release 构建启动 + 主页/进程页实拍验证；更全面的 UI 走查留待自用观察窗口。
