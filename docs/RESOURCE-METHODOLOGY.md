# 三域资源治理方法论（v0.100.0）

> English: [RESOURCE-METHODOLOGY.en.md](RESOURCE-METHODOLOGY.en.md)
>
> 适用：MemPilot Windows 0.100.0（三域地基起）。本文件固化**口径、决策顺序与接入清单**；
> 具体字段/端点见 [`LEASE-API.md`](LEASE-API.md)、[`PROJECT-SOURCE.md`](PROJECT-SOURCE.md)、
> [`UNIFIED-SCHEMA.md`](UNIFIED-SCHEMA.md)。只读观测与建议永远不等于处置授权。

## 1. 三域模型（system / third_party / project）

所有进程只归入一个域，判定顺序固定（先强归属，后类别兜底）：

| 顺序 | 域 | 判定 | 治理语义 |
|---|---|---|---|
| 1 | `project` | 外部项目清单 `external-projects.json` 归属（unit → path → cmdline → port → tree，见 `PROJECT-SOURCE.md`） | 项目预算/优先级/服务附着/租约与影子租约；项目策略规则可覆盖外部预算 |
| 2 | `system` | 系统进程/服务，或类别为 `SystemCritical` / `SystemService` / `Driver` / `SecuritySoftware` / `AntiCheat` / `ContainerVm` | **默认排除**：不进入自动压力路径，不生成预检规则建议；系统对象在治理快照中建议优先级 100 |
| 3 | `third_party` | 其余进程（含应用族聚合；未识别的 Unknown 不猜测） | 应用族按 `AppIdentityCatalog` / `MultiProcessApps` 归组；预检可建议优先级/动作 |

规则：
- 归属证据不足时**不猜**：不会因为同名/同发布者把进程硬塞进项目或应用族。
- 系统域判定与 `ResourceGovernance.IsSystemDomain` 同源；快照、预检与压力规划器共用。
- 三域是**同一台机器**上的观测口径，不改变既有租约保护（租约保护按根进程子树并集）。
- `GET /api/resources` 返回 `method: "three-domain-v1"`、三域汇总（固定顺序 `system` / `third_party` /
  `project`）、`topObjects`（前 10）、活跃租约数、影子数；逐进程显存/CPU 不可用时为 `null`，**不伪造 0**。
  宿主未接线时返回 `503 {"error":"resources_unavailable"}`；`/api/status` 的 `capabilities` 只在接线后带
  `resources`。

## 2. 生命周期：观测 → 建议 → 确认 → 租约/压力 → 证据

1. **观测（只读）**：进程枚举、项目归属、应用族识别、GPU/内存水位；不写盘、不处置。
2. **预检（只读建议）**：`ResourcePrecheck.Build` 对清单内全部项目与运行中的第三方应用族给建议
   （Kind/Target/Domain/Running/WorkingSet/SuggestedMode/SuggestedPriority/SuggestedPressureAction/
   ReasonCode/Action）。`mempilot resources precheck` 默认只输出报告，**不写 `policies.json`**。
3. **确认落盘**：只有用户在项目页点击「应用建议」或显式 `--apply` 才调用 `ResourcePrecheck.Apply`：
   - 只新增缺失规则（`Action=add`）；已有规则 `Action=keep`，**绝不覆盖**用户修改；
   - 新规则 `Mode=inherit`（不改变既有自动清理档位）、`Source=precheck`；写入原子落盘；
   - 所有建议的目标类型为 `project` 或 `app`，系统域/Unknown 不出建议。
4. **租约 / 影子**：项目/应用优先级进入租约默认优先级、影子租约与排序；影子只观察不释放活跃租约。
5. **压力动作**：`ResidentEngine.Pressure`（CommitRelief / FloorTrim）与 `LeaseHardPlanner` 共用
   `ResourcePolicyReliefPlanner`，统一过滤与排序；`PolicyRule.PressureAction` / `Priority`（v0.99.0 起）
   与 `PolicyRule.Source`（manual/precheck/priority/import）记录来源。
6. **证据**：决策日志、审计、租约事件/账本、影子事件按既有通道记录；预检报告本身不落盘，直到 `--apply`
   写入策略。

## 3. 优先级与动作矩阵

### 3.1 优先级（0–100）

| 档位 | 值 | 典型用途 / 预检来源 |
|---|---|---|
| low | 20 | 可让位的后台/非关键负载（`mempilot priority set ... low`） |
| media | 40 | 预检给媒体娱乐族：QQ音乐、网易云音乐、Bilibili、抖音、剪映、VLC |
| normal | 50 | 默认；未设规则/未识别时回落 |
| work | 60 | 预检给 DevTool/Game/AI/开发协作族，以及 `kind=service` 项目（清单 `priority` 优先） |
| high | 80 | 关键任务/服务（`mempilot priority set ... high`） |
| system | 100 | 系统对象建议值（仅供展示；系统域默认排除） |

解析顺序：请求显式 `priority` → 应用规则 → 项目规则 → 外部项目清单 `priority` → 50 回落。
排序：`TrimSelection` / `LeaseHardPlanner` 先按有效优先级升序，再按可回收量/空闲度降序。

### 3.2 压力动作（`PolicyRule.PressureAction`）

| 动作 | 允许层级 | 含义 |
|---|---|---|
| `inherit`（默认） | L1 + L2；L3 仅旧全局显式开关开启时 | 沿用默认自动压力口径；新规则不改变既有档位 |
| `none` | 无 | 自动压力路径完全排除（手动操作仍按 `ManualOverride` 与安全不变式） |
| `trim` | L1 | 只回收工作集（压缩），不挂起/关闭 |
| `suspend` | L1 + L2 | 可压缩、可挂起（挂起记录可恢复） |
| `close` | L1 + L2 + L3 | 显式允许优雅关闭（`WM_CLOSE`）；必须显式配置，不继承旧开关 |

**L4 强杀永不自动**：所有自动路径都不产生 L4；强制结束只保留手动双确认（`KillPlan` /
`ProjectKillPlan`），策略中的 `close` 也不会升级为自动 L4。

### 3.3 默认排除（任何显式动作都不能越过）

- 系统域（系统进程/服务/驱动/安全软件/反作弊/容器宿主）；
- `Unknown` 未识别进程；
- 受保护/用户保护/白名单/策略保护；`PolicyMode.Protect` / `PolicyMode.Whitelist`；
- 前台窗口进程、活跃租约根进程（及其子树）、正在发声的进程；
- 自有项目（`IsOwnProject`，`DisposalGuard` 自动路径拒绝）；
- 代理/VPN 名单（`LeaseHardPlanner.DefaultDenyNames`）：默认不挂起、不关闭；压缩仍由
  `DisposalGuard` 的网络基础设施规则单独把关。

`DisposalGuard` 仍是**唯一安全网关**：策略压力动作在偏好层（`ManualOverride` 可越过）生效；
硬不变式（身份/类别/工作负载/租约调用方等）不放宽。

## 4. 预算校准

- **单位**：所有预算 `MB = 1024×1024 bytes`；观测使用工作集（对标码头 `memBudgetMb`/`rssMb`）。
- **取数**：不要拍脑袋；看 `history/projects-*.jsonl` 的 24h/多日峰值与 `mempilot projects --json`。
  历史峰值持续高于预算时先调预算或减并发，不要靠自动处置掩盖。
- **覆盖顺序**：本地策略规则 `BudgetMb`（project 规则）→ 外部清单 `memoryBudgetMb`；本地规则覆盖清单。
  服务/作业类项目按预检 P60/P50 区分，关键路径优先保预算。
- **留余量**：预算应覆盖典型峰值并留出共享内存/GUI/临时波动余量（经验上 20%–30%），避免长期处于
  `over` 触发告警与影子 `over-budget`。
- **GPU**：准入按同项目共享 max 承诺、跨项目 `exclusive` 互斥、容量扣 512 MiB 预留；不可用 fail-closed。
  显存不可测时为 `null`（不按 0 计）。
- **影子建议**：`ok` / `watch` / `over-budget` / `unbudgeted`；只读建议，绝不自动释放活跃租约。

## 5. 接入清单

### 5.1 新项目接入（码头项目或独立项目）

1. 在项目清单/码头 manifest 声明预算、`kind`（service/job）、可选 `priority` 与 `serviceAttach`；
   `tools/wharf-projects-export.py` 导出到 `external-projects.json`。
2. 运行 `mempilot resources precheck --json` 审阅建议（不写盘）。
3. 确认后 `mempilot resources precheck --apply` 或项目页点「应用建议」；已有规则不会被覆盖。
4. 需要手工调整时用 `mempilot policy set project <id> ...` 或策略页；优先级用
   `mempilot priority set project <id> <low|normal|high|0-100>`。
5. 如为长期服务：`serviceAttach: true`（按导出端口找监听 PID 自动附着观察租约），或
   `mempilot lease attach --project <id> --pid <pid>`；作业型用 `mempilot lease run --project <id> -- <cmd>`。
6. 用 `mempilot projects --source <file>`、`Get /api/resources`（若启用租约 API）核对归属与预算。

### 5.2 第三方应用监管

1. 确认应用族由 `AppIdentityCatalog` / `MultiProcessApps` 识别（覆盖 QQ音乐/网易云/腾讯会议/抖音/剪映/
   Bilibili 等；新增族需加清单与显示名并补测试）。
2. 预检会给媒体娱乐族 P40、后台服务/膨胀软件 P30+`trim`、其他应用族 P50（`inherit`）。
3. 确认：`mempilot policy set app <family-or-display-name> [--priority N]
   [--pressure-action inherit|none|trim|suspend|close]`；或策略页表单设置。
4. 默认不要对普通应用设 `close`；`close` 只对明确可优雅关闭且无未保存数据风险的应用显式配置。
   任何应用都不会被自动 L4。
5. 用策略页/`policy list --json` 核对 `Source`（manual/precheck/priority/import）与动作。

### 5.3 算力机接入（Linux 节点，计划 C 起）

1. 节点侧独立数据目录与独立预算；节点 GPU 以本机探测为准（NVIDIA/AMD），不可测如实标注，不伪造。
2. 节点本地 GPU 租约（shared/exclusive 规则与 Windows 租约一致）与作业限额；未授权的模型/引擎不得
   通过纳入治理而自动加载。
3. 多机共管时每节点保留自己的 `ResourceGovernance`/资源快照与节点标识；跨机控制面只做聚合/参考，
   不把单机预算相加承诺。
4. 验证优先在隔离前缀/临时目录/只读探针完成；真实节点变更与卸载回滚必须有记录。

## 6. 边界与不做

- 不做内核驱动、不做硬显存配额、不做自动 L4 强杀；
- 系统域、Unknown、保护、前台、活跃租约根、发声、自有项目默认排除；
- 预检/观测/影子只读，不修改进程、不写盘（除显式确认/`--apply`）；
- 不把不可用指标写成 0；不把建议写成承诺；不把本机快照当成跨机实时同步；
- 不替代码头审批链：发布/部署仍按码头流程与负责人批准。

## 7. 快速参考

```bash
# 只读预检（JSON；默认不写盘）
mempilot resources precheck --json

# 审阅后落盘（只新增缺失规则，不覆盖既有规则）
mempilot resources precheck --apply

# 策略与优先级
mempilot policy set app qqmusic --priority 40 --pressure-action trim --note "media family"
mempilot policy set project zhishiku --budget-mb 512 --pressure-action inherit
mempilot policy list --json
mempilot priority set project zhishiku high

# 治理快照（需宿主接线；否则 503）
curl -H "Authorization: Bearer <token>" http://127.0.0.1:52717/api/resources
```

## 8. 验收对应

- 纯函数与矩阵：`tests/MemPilot.Tests/ResourceGovernanceTests.cs`（三域、AppIdentity 扩展、策略压力、
  DisposalGuard 矩阵、规划器默认排除/代理/优先级、预检 Build/Apply 不覆盖/幂等、CLI）；
- API：`tests/MemPilot.Tests/ResourceApiTests.cs`（`/api/resources` 200/503 与 capabilities）；
- UI：`tests/MemPilot.Tests/ResourceV0100UiTests.cs`（预检卡片只读刷新/确认应用、策略表单持久化与保留）。
