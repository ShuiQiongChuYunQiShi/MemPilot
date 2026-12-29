# MemPilot 后续路线（v0.102.0+）：自用优先

> 状态：✅ 已批准（负责人 2026-12-29）｜基线：v0.101.0（HEAD `10d10f6`，2026-12-28 发布）
> 依据：`docs/REVIEW-2026-12-29.md` §9.0 方向修订（自用优先 → 开源 → 自然外溢）+ 负责人 2026-12-29 指示：
> 「这个软件首先是服务我自己的，其次是做开源；如果连自己都用不好，那它有什么价值？」跨机（算力机/笔记本）
> 是自己的日常场景，按自用需求做稳，不急于找外部用户。
>
> English summary: Follow-up roadmap (v0.102.0+) — dogfood-first. Make MemPilot stable and comfortable for the
> author's own daily workflow (20 wharf projects, Linux compute nodes, laptop, AI/video workloads) before opening
> it up. Open-source preparation and any external/team traction are later phases, not preconditions.

## 0. 原则（决定取舍）

1. **先服务自己**：自己每天用着舒服、稳定、不添乱 > 外部用户/收入。
2. **先验证再修**：先用真实自用任务拿到真实数据，再决定修什么——不再用单测/dry-run 代替自用。
3. **一版一主题 + 一个验收**：不预设新功能；版本数从 10+ 压到 6 个，减少文档/回执/截图的多副本税。
4. **开源第二阶段**：自用稳定 1–2 周后才做 SignPath / winget / 干净机首试 / 对外文档；外部用户、团队功能、
   商业化是结果，不是前置条件。
5. **发布纪律不变**：发布必须走码头审批链；开发期只本地提交、不 push（除非负责人授权）；只暂存本次改动文件。

## 1. 版本总览

| 版本 | 主题 | 预估 | 主要覆盖（复盘 D 编号） |
|---|---|---|---|
| **v0.102.0** | 自用主链路跑起来（真实数据） | 1–2 周（含 1 周观察） | D01、D06、D05 部署部分 |
| **v0.103.0** | 运行时正确性（自用会疼的 bug） | 1 周 | D05 主体、D11–D20 |
| **v0.104.0** | 自用体验与安全一致性 | 1 周 | D02、D04、D22–D26 |
| **v0.105.0** | 质量门禁与发布一致性 | 3–5 天 | D07–D10、D21、D27（S1–S7、S10、S12、S14） |
| **v0.106.0** | 共享契约 + 跨机自用深化 | 1–2 周 | D28–D36、共享 `Contracts/Policy` 库 |
| **v0.107.0** | 开源准备（自用稳定后） | 1 周 + 外部等待 | D03、S8 |
| *v0.108+* | *自然外溢 / 团队（可选，后置，不预设）* | — | *真实需求驱动* |

## 2. 各版本范围与验收

### v0.102.0 — 自用主链路跑起来（真实数据）

- 20 项目 default 租约真实使用 1–2 周：记录 `lease.started`、准入拒绝、挂起/恢复、fallback、影子超预算；据此校准预算/优先级。
- videoai / model-hub 的真实 GPU 任务开显式开关（`VOPS_TELA_GPU_LEASE=1` / `MEMPILOT_GPU_LEASE=1`）。
- **compute-160 升到 v0.101.x**（当前仍 0.82.0）；`gpu leases` / 作业提交取消 / 多节点页按自用流程走一遍。
- 新增 `mempilot lease report [--days N] [--json] [--data-dir <dir>]`：自用周报（账本/事件/影子/短缺/恢复）。
- 真实使用中暴露的 bug 直接修（不预设；记入 PLAN 记录）。
- 验收：非自测 `lease.started` > 0；有真实 GPU 租约任务记录；compute-160 跑 0.101；自用报告可读；一周无阻断问题。
- 不做：新功能、UI 大改、开源动作、泛化跨机调度。

### v0.103.0 — 运行时正确性

- D05（GPU 租约 owner PID/startTime 存活回收；续期失败处理；`gpu-leases.jsonl` 压缩/轮转）
- D13–D16（ResidentEngine：阶段失败计数、RequestL3 重复、AutoJunkSweep 同步 L3 + 缺 AiActive、AutoCleanup 异步异常/并发）
- D17–D18（LeaseManager 锁内回调/裸对象返回；LeaseApiService 断连幽灵租约、SSE 槽、token 常量时间）
- D19–D20（Node `TryAppendJob` 原子性；冻结成功+账本写失败补偿）
- D11–D12（PolicyStore project 规范化；Upsert 落盘失败处理）
- 验收：每条先写复现测试（旧实现红 → 修 → 绿）+ 注毒 KILLED；全量测试 / Release `-warnaserror` 0 警告；自用复测。
- 不做：架构重构、UI。

### v0.104.0 — 自用体验与安全一致性

- D02 Node Web 回环 GET 校验 Host / 默认 token（DNS rebinding）
- D04 L4 确认矩阵统一（批量/计划/删除/远程写）
- D22 memorytool `wharf.project.json` 入库
- D23 设置保存语义统一；D24 租约页申请入口 / API 关闭直达设置 / 节点页 GPU 租约卡 / 反馈撤销
- D25 i18n 核心（英文界面无中文、补 `Process_PathMissing`、清硬编码中文）；D26 布局/对比度/可访问名称/截图刷新
- 验收：真机 UI 走查 + 截图更新到当前版本；复现测试/结构守卫通过。
- 不做：新页面、新语言扩展。

### v0.105.0 — 质量门禁与发布一致性

- D07 CI：Linux job、Python 工具测试入链、CI test 改 Release、`-warnaserror`、App/Node 覆盖率门槛
- D08 `publish-release.ps1` 审批字段缺省 fail-closed；明确 `release.yml` 直接 dispatch 的边界
- D09 修 9 处文档矛盾；D21 文档单一来源 + 发布后一致性脚本（S6/S12）
- D10 单日 ≤2 版 / 必须 tag 机械校验
- D27 + S1–S7：静默跳过测试改显式 skip/夹具；全量注毒/锚点完整性入发布预检；真实集成测试（`lease run` 管道、
  跨仓 manifest、rollout 真跑）；`OnlineLookupService` 静态缓存；hermetic bash
- 验收：脚本/门禁负例先红后绿；CI Linux 绿；全量注毒通过；文档零矛盾。
- 不做：新功能。

### v0.106.0 — 共享契约 + 跨机自用深化

- 抽 `Contracts/Policy` 纯库（`net10.0`）：Core/Node 共享 DTO、GPU 准入、鉴权、持久化原语
- P3 清理：D28 ExternalProjectLedger（IPv6 / 无 StartTime 不盲信）、D29 AutoOptimize 守卫、D30 PolicyStore 损坏、
  D31 planner 自有项目、D32 PolicyEngine 单组、D33 GpuProbe 多卡映射、D34 ServiceLeaseCoordinator、D35 JobObject 时序、
  D36 社区样例
- 跨机自用：节点健康/作业/GPU 租约/失败恢复；真实 Linux NVIDIA 验证（若可得机器）
- 验收：Node 引用共享库测试全绿；真机记录（或明确未验证）；各项测试。
- 不做：泛化 Coordinator、多租户/团队功能。

### v0.107.0 — 开源准备（自用稳定后）

- D03：SignPath 申请或签名方案；配置 `WINGET_TOKEN` + winget PR 更新到最新；A05-C3 陌生人干净机按 README 安装；
  README/README-zh/隐私/支持边界/发布说明；benchmark 可复现；MCP registry 收录（可选）
- 对外文档清理、截图更新、公开 release 说明
- 验收：干净机安装记录；winget PR/上架；公开文档无 stale；license/隐私声明一致。
- 不做：团队功能、商业 SLA、社区运营。

### v0.108+（可选，后置，不预设）

只在出现**真实**用户/需求时再做：多机视图、集中审计、策略分发、许可（Open Core 边界）。不主动销售、不预造多租户。
明确不做：内核驱动、K8s 调度器、通用清理器、更多语言全量铺开、无需求的新功能。

## 3. 债务覆盖核对（`docs/REVIEW-2026-12-29.md` §6）

| 版本 | 覆盖 |
|---|---|
| v0.102.0 | D01（自用真实验证）、D06、D05 部署部分（compute-160 升级） |
| v0.103.0 | D05 主体、D11–D20 |
| v0.104.0 | D02、D04、D22–D26 |
| v0.105.0 | D07–D10、D21、D27（+ S1–S7、S10、S12、S14） |
| v0.106.0 | D28–D36、共享契约库（架构债） |
| v0.107.0 | D03、S8 |
| 后置/不做 | 泛化跨机 Coordinator、团队/多租户（除非真实需求）、内核驱动、GPU 硬显存配额、暗色/换 UI、商业证书 |

## 4. 执行约定

- 每版：`docs/PLAN-v0.10x.0.md`（状态行）+ 实施记录 + 测试/注毒结果 + 文档同步；单主题本地提交。
- 版本号与 CHANGELOG 走既有候选流程（候选期间用 `## [Unreleased]` + `### x.y.z` 里程碑；完成后再 `## [x.y.z]`）。
- 发布：走码头审批链（`wharf version start` → `wharf test` 绑 HEAD → 审批 → `verify-release` → 本机替换/回执 →
  `wharf version complete`）。开发期只本地提交、不 push。
- 自用数据（真实租约/影子/预算）写入自用周报；观察到的问题回流到下一版 PLAN。
- 本路线取代 2026-12-24 复盘中的 v0.99+ 跨机控制面“后置”描述吗？——**不取代**：跨机只按自用需求做稳（v0.102/v0.106），
  泛化 Coordinator / 多租户仍后置。
