# v0.106.0 实施计划：共享契约 + 跨机自用深化

> 状态：✅ 实施完成（2026-12-30，本地提交；候选未发布）
> 依据：`docs/ROADMAP-v0.102-plus.md` v0.106.0、`docs/REVIEW-2026-12-29.md` D28–D36。

## 范围

- [x] **共享 `Contracts` 纯库（`net10.0`）**：新建 `src/MemPilot.Contracts`（无 NuGet 依赖）
  - `BearerAuth`：常量时间 Bearer 比较，Node Web（`NodeWebRoutes.IsAuthorized`）与 Core Lease API
    （`LeaseApiService.IsAuthorized`）共用同一实现；
  - `FileRotation`/`JsonlRotation`：Node 迁入共享库（删除 Node 重复文件）；
  - `GpuDevice`/`GpuProcess`/`GpuSnapshot`/`GpuLeaseRecord` + `GpuAdmission`：从 Node 迁入共享库；
  - Core 的 `NodeGpuDeviceInfo`/`NodeGpuProcessInfo`/`NodeGpuLeaseInfo` 继承共享 DTO；Node 全局 using
    共享库并删除重复定义；`packages.lock.json` 更新，CI/release `--locked-mode` 增列 Contracts。
- [x] **D28 ExternalProjectLedger**：`NativeMethods.AF_INET6` + 统一的 `ParseTcpTableBuffer` 解析
  IPv4 24B / IPv6 56B 监听行；`SnapshotListeningTcpPortsByPid` 同时查 AF_INET 与 AF_INET6；
  缺 `StartTimeUtc` 的 unit 不再按 PID 匹配（`UnitStartMatches` 返回 false）；`PROJECT-SOURCE.md/.en.md`
  同步；测试含合成 IPv4/IPv6 缓冲与真实 IPv6 loopback 监听（`[EnvironmentFact("ipv6-loopback")]`）。
- [x] **D29 RunAutoOptimize 守卫**：`AfterRefresh` 传入 `procs`；全屏/游戏（`IsGameActive`）或 AI 会话
  活跃（`AiSessionActive || IsAiActive`）时跳过并记录 `auto_optimize.skipped_guard`（MarkRan 冷却）；
  `ResidentEngineFixesTests` 行为级断言 AI 与游戏两条路径。
- [x] **D30 PolicyStore 损坏**：`SaveLocked` 前把当前可读旧文件复制为 `.bak`；`Load` 主文件损坏时从 `.bak`
  恢复并修回主文件；主/备都坏时 `LoadDegraded=true` + Diag 记录；`ResidentEngine.PolicyDataUnreliable`
  （由 `MainViewModel` 从 `Policies.LoadDegraded` 注入）时 `AfterRefresh` 跳过 autoclean/commit-relief/
  auto-optimize/available-floor/junk-sweep，每小时记录一次 `policy.degraded_auto_paused`；观测/建议/手动/
  挂起恢复不变。`PolicyStoreTests` 覆盖恢复/降级/缺失三种路径，`ResidentEngineFixesTests` 覆盖暂停与告警。
- [x] **D31 planner 自有项目**：`ResourcePolicyReliefPlanner.Resolve` 对 `p.IsOwnProject` 标记
  `DefaultExcluded`（`own-project`），显式 close 规则也不能越过；测试。
- [x] **D32 Node PolicyEngine 单组**：保留"最高优先级组永不自动冻结"语义；新增
  `PolicyConfigFile.AutoFreezeWarnings(config)`（autoFreeze 开启但无可冻结候选时告警）与 doctor
  非 critical 检查 `policy-autofreeze`；`LINUX-NODE.md` 说明单组配置语义；测试。
- [x] **D33 GpuProbe**：AMD 设备记录 sysfs `CardNumber`（诊断映射，写入共享 `GpuDevice`）；rocm-smi
  文本解析拒绝数字/内存单位/表头行（`IsNumericOrUnitToken`），越界 GPU 索引保留 PID 但 `GpuIndex=null`；
  负例测试；NVIDIA 优先行为保持在文档/注释边界内。
- [x] **D34 ServiceLeaseCoordinator**：`FindListeningPid` 要求 PID 命中项目观测 PID，无观测 PID 时
  fail-closed 返回 0（移除任意监听 PID 回退）；监听者 `StartTime` 不可验证（MinValue）时不附着并释放旧租约
  （Diag `root_identity_unverified`）；同根去重要求双方启动时间均存在且 ≤2 秒；测试含无观测 PID、
  不可验证启动时间、同 PID 启动时间变化重建。
- [x] **D35 LeaseRun**：`Console.CancelKeyPress` 改为具名 handler 并在 `finally` 解绑；`JobObject` 绑定在
  `Process.Start` 之后的窗口以注释明确边界（.NET Process.Start 不提供 CREATE_SUSPENDED；硬限失败仍终止子进程）；
  `LeaseRuntimeFixes_CodeGuards` 断言成对注册/解绑。
- [x] **D36 社区样例**：新增 `sample-04-single-gpu-usage-unavailable`（input/expected，登记
  `PreflightSampleTests` InlineData 与样例列表）；新增 `sample-05-anonymized-failure/failure-report.md`
  （合成匿名失败记录）；`PreflightSampleTests` 新增样例存在 + 敏感标记扫描守卫；`PreflightTests` 新增
  Task B 双语 preflight 语义守卫；样例 README 中英更新；`COMMUNITY-TASKS(.en).md` 标记 A/B/C 完成；
  `bug_report.yml` 原有"不要上传原始日志/客户材料/令牌"提示已核对存在。
- [x] **跨机自用**：只读 SSH 核查 compute-160（192.168.3.160）：安装 0.101.0，`mempilot health` → `ok`
  （daemon pid 1840 v0.101.0，last tick 1s ago，ticks 1240，errors 0，unclean exits 2 既有观测），doctor
  `os-linux/cgroup-v2/user-manager/delegated-controllers/cgroup-freeze/systemd-run/data-dir/policy-config/
  node-config/data-dir-writable/disk-space/daemon-heartbeat` 全 ok；GPU 探测双 AMD（2×24 GB，uuid
  ed58b70c…/5d93c315…，`rocm-smi --showpids` 进程 47399/46809 的 gpuIndex/usedMemoryBytes/unit 为 null，
  与 D33 边界一致）。**未**在 compute-160 上安装 v0.106 候选（发布纪律）；**Linux NVIDIA 真实主机验证
  仍未完成（无可用机器）**；v0.102 自用观察持续进行。
- [x] **版本/文档/测试/注毒/提交**：csproj 0.106.0、CHANGELOG `### 0.106.0`、README/README-zh、
  RELEASE-READINESS 中英标题与候选段、release-facts 候选、I18N 1654→1656 与 ROADMAP 基线同步、
  ARCHITECTURE 四个项目、GUARD-GUIDE 类别计数刷新；本地提交（不 push、不发布）。

## 验证

- 全量（`dotnet test -c Release -v q -warnaserror`）：**2545 passed / 3 skipped（显式环境跳过）/ 0 failed**（49s）。
- Python 工具测试：`python -m unittest discover -s tools/tests -p "test_*.py"` → **Ran 39 tests OK**。
- App/Node Release `-warnaserror`：**0 警告 0 错误**。
- 版本身份：`check-version-identity.ps1 -Candidate 0.106.0` 通过（csproj 0.106.0，最新 tag v0.101.0）。
- 发布一致性/节奏：`check-release-consistency.ps1` 通过；`check-release-rhythm.ps1 -Version 0.106.0` 通过。
- 注毒：183→198 条（新增 15 条）；新增 15 条与 4 条迁移条目（`node-log-rotate-size`/`node-log-max-files`/
  `node-gpu-admission-guard`/`node-gpu-admission-failclosed`）逐条 `mutation-check.ps1 -Name` 均 killed；
  修复 `mutation-check.ps1` 未映射 `src/MemPilot.Contracts/` 导致变异不被编译的缺口；
  **全量 198 条**（4 个隔离 git worktree 分片并行，shard 50/50/49/49）**198/198 killed**，
  0 SURVIVED / 0 TOOL ERROR / 0 COMPILE ERROR，实测 **11.2 分钟**（分片实测 11.2 分钟；
  单进程顺序估算约 45–50 分钟，未单独实测；发布预检 provider timeout 3600s 覆盖）。
