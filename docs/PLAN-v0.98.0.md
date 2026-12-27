# v0.98.0 实施计划：Linux IV：GPU 与深度隔离

> 状态：✅ 已发布（2026-12-27，tag v0.98.0）。
> 依据：`docs/REVIEW-2026-12-24.md` 路线图 v0.98.0；负责人 2026-12-27 确认计划
> （GPU 观测/准入、深层 cgroup 限额与观测、meta 能力/controllers 预留、节点页只读 GPU 卡片）。
> 本版只做 GPU 观测/准入与深度隔离：`nvidia-smi` 只读 GPU 快照与进程归属、提交时设备可见性与显存准入、
> `--cpus`/`--memory-min-mb`/`--io-weight` 深层限额、更深的 scope 统计、Windows 节点页 GPU 卡片；
> 不做硬 VRAM 配额、不做 AMD/ROCm/Intel、不做控制面实现。

## 关键设计决策

1. **GPU 限额的诚实边界**：无 root/MIG/cgroup device controller 时无法对 VRAM 做硬配额。本版「GPU 限额」=
   ① **设备可见性**：`--gpu-devices 0,1` → `CUDA_VISIBLE_DEVICES=0,1`（环境变量级软隔离，子进程可自行改写，
   **不是安全边界**）；② **提交时显存准入**：`--gpu-memory-mb N` 在 `run` / `jobs submit` 启动前按所选设备
   （未指定则全部）查询 nvidia-smi 空闲显存；不足、设备不存在/free 未知或探测不可用 → fail-closed 拒绝；
   ③ **观测**：GPU 快照 + 进程→托管 unit 归属（`cgroup.procs`）。不做硬 VRAM 配额、不做运行时强制回收。
2. **GPU 探测只支持 NVIDIA `nvidia-smi`**（CSV 查询 `--query-gpu` / `--query-compute-apps`）；缺失/失败/0 设备
   返回 `available=false` + `error`（不伪造 0）；`tool`/`vendor` 字段为后续多厂商预留；`/api/node/gpu` 可注入
   provider，单测用固定 CSV/快照夹具；真实 GPU 行为留待真实 Linux 主机验证（不连 compute-160）。
3. **深层 cgroup 隔离保持用户级、失败即明示**：`--cpus`（`AllowedCPUs` → `cpuset.cpus`）、`--memory-min-mb`
   （`MemoryMin` → `memory.min`）、`--io-weight`（`IOWeight` → `io.weight`，1..10000），CLI > policy.json 组 >
   默认；`systemd-run --user` 未委托 `cpuset`/`io` 控制器时直接失败并报错，不静默降级。
4. **控制面预留只做稳定契约，不做 Coordinator**：`/api/node/meta` 增 `controllers[]`（读 `cgroup.controllers`）
   与只读能力 `"gpu"`（protocolVersion 保持 2，纯增量字段）；`SessionRecord`/`JobRecord` 增限额与观测字段。
5. **节点页 GPU 卡片只读**：不新增任何远程 GPU 操作按钮/POST；旧节点无 `gpu` 能力（meta 404 或无该能力）时
   不请求 `/api/node/gpu`，显示 legacy 文案；新节点探测不可用显示错误原因；选中节点失败/过期时卡片随详情清空。

## 设计摘要

### 1. GPU 探测与归属（节点侧）

- 新 `src/MemPilot.Node/Gpu/GpuProbe.cs` + 模型（`NodeModels.cs`）：`GpuDevice`（Index/Name/Uuid/显存 bytes/
  utilization/temperature/power）、`GpuProcess`（Pid/GpuIndex/GpuUuid/UsedMemoryBytes/Unit）、`GpuSnapshot`
  （`schemaVersion=1`、`available`、`tool`、`vendor`、`t`、`devices[]`、`processes[]`、`error`）。
- `GpuProbe.Collect(runner, cgroup, utcNow)`：runner 可注入（复用 `SystemdCli.Run` 签名）；设备查询失败/空 →
  `available=false` + error；进程查询失败不影响设备（processes 空）；`Available = devices.Count > 0`；
  `[N/A]`/`[Not Supported]` → null；MiB → bytes；进程 PID 按各 unit `cgroup.procs` 映射到托管单元。
- `CgroupV2` 增 `ReadPids(unitDir)` / `ReadPidsForUnit(unit)` / `ReadControllers(root)`。
- 新 CLI `mempilot gpu [--json] [--pretty]`；`doctor` 增非 critical `gpu` 检查（不改变总 Ok）。
- 新 Web 端点 `GET /api/node/gpu`（不可用也 200 + `available=false`）；`NodeWebContext` 增 `GpuSnapshotProvider`
  与 `CgroupControllersProvider`；meta `capabilities` 增 `"gpu"`、增 `controllers[]`（排序去重）。

### 2. 深度 cgroup 限额与观测

- `SystemdRunArgs.BuildArgs`/`BuildServiceArgs` 新增可选参数：`memoryMinBytes` → `MemoryMin=`、`cpus` →
  `AllowedCPUs=`、`ioWeight` → `IOWeight=`、`gpuDevices` → `--setenv=CUDA_VISIBLE_DEVICES=`。
- 校验纯函数 `ResourceLimits`：`TryNormalizeCpus`（`0-3,8` 规范化排序去重）、`TryParseGpuDevices`（0..63，
  最多 16 个）、`TryNormalizeGpuDevices`、`FormatGpuDevices`、`IsValidIoWeight`。
- `RunCommand` 与 `jobs submit` 新增参数：`--cpus`、`--memory-min-mb`、`--io-weight`、`--gpu-devices`、
  `--gpu-memory-mb`；`policy.json` 组新增 `cpus`/`memoryMinMb`/`ioWeight`/`gpuDevices`（数组）/`gpuMemoryMb`
  （Normalize 非法置 null/钳制）；`RunPolicy`/`ResolvePolicy` 统一 CLI > 组 > 默认；`config` 文本/JSON 体现。
- GPU 准入 `GpuAdmission.Check(snapshot, devices, requestedMb)`：无请求放行；给了设备/显存时探测不可用 →
  拒绝；设备索引不存在 → 拒绝；显存不足/free 未知 → 拒绝（错误含请求/可用 MB）。`run` 拒绝 exit 1（语法错 2）；
  `jobs submit` 拒绝不写 job、不调 systemd-run。`RunCommand`/`JobWorker` 另在 `ProcessStartInfo.Environment`
  设 `CUDA_VISIBLE_DEVICES`（不经 systemd-run 也生效）。
- 观测加深：`ScopeStats` 增 `MemoryMinBytes`、`Cpus`、`IoWeight`（`io.weight` 的 `default N`）、`CpuThrottledUsec`、
  `CpuThrottledCount`、`MemoryMaxEvents`；`SessionAggregator` 增 `CpuThrottledUsec`/`OomKills`/`MemoryMaxEvents`
  （最大观测值），写入 `SessionRecord`/`JobRecord`；旧 `ReadCpuUsageUsec`/`ReadMemoryEvents` 签名兼容。

### 3. 数据契约与 Windows DTO

- `SessionRecord`/`JobRecord` 增 `memoryMinBytes`、`cpus`、`ioWeight`、`gpuDevices`（int[]?）、`gpuMemoryMb`、
  `cpuThrottledUsec`、`oomKills`、`memoryMaxEvents`（可选字段；schemaVersion 仍 1）。
- `NodeApiModels.cs` 增 `NodeGpuResponse`/`NodeGpuDeviceInfo`/`NodeGpuProcessInfo`；`NodeMetaResponse` 增
  `Controllers`。
- `docs/DATA-DICTIONARY` 更新说明；`docs/LINUX-NODE{,.en}.md` 补全命令、API、契约、doctor 与非目标。

### 4. Windows 节点页 GPU 卡片

- 详情获取仅在 meta `capabilities` 含 `gpu` 时请求 `/api/node/gpu`；旧节点不请求、显示 legacy。
- 新 `NodeGpuRow { LineText }` 与 `NodeGpuSummaryText`/`NodeGpuRows`/`NodeGpuProcessText`：summary（N 张 GPU ·
  显存合计 · 最高利用率/温度/功耗）、每设备一行、占用进程行；不可用显示 `GPU 信息不可用：<error>`；请求失败
  显示说明；选中节点失败时清空。
- XAML 详情卡健康块之后、scope 之前插入只读 GPU 区块；不新增可见页（15 页不变）；新 zh/en 键 11 个（共 1576）。

## 范围

### T01 GPU 探测/CLI/Web

- `Gpu/GpuProbe.cs`、`Gpu/GpuAdmission.cs`、`Cgroup/ResourceLimits.cs`、`Cli/GpuCommand.cs`、`NodeModels.cs`
  （GPU 模型/新字段）、`CgroupV2.cs`（ReadPids/ReadControllers/ReadCpuStat/ReadIoWeight/深字段）、
  `InspectCommands.cs`（doctor gpu）、`NodeWebRoutes.cs`（`/api/node/gpu`、meta `gpu`/`controllers`）、
  `WebCommand.cs`、`Program.cs`。

### T02 深度 cgroup 与 GPU 限额

- `SystemdRunArgs.cs`、`PolicyConfig.cs`、`RunCommand.cs`、`JobSubmitter.cs`、`JobWorker.cs`、`JobCommands.cs`、
  `SessionStore.cs`（SessionAggregator）、`ConfigCommands.cs`。

### T03 Windows DTO/节点页 GPU 卡片/i18n

- `NodeApiModels.cs`、`MainViewModel.NodePage.cs`、`MainWindow.xaml`、`Strings.zh-CN.xaml`/`Strings.en.xaml`、
  `UiStructureTests.cs`。

### T04 测试与注毒

- 新 `NodeGpuAndIsolationTests.cs`（GpuProbe CSV/单位/`[N/A]`/归属/unavailable、GpuAdmission 不足/缺失/fail-closed、
  ResourceLimits/policy/CLI/Systemd 参数/JobSubmitter/ScopeStats/Aggregator/worker 真实子进程 `CUDA_VISIBLE_DEVICES`/
  Web `/api/node/gpu`+meta+status/doctor、`mempilot gpu`/`config` CLI）；新 `NodeGpuPageTests.cs`（GPU 卡片渲染/
  不可用/请求失败/旧节点 legacy/无进程/失败清空）；`UiStructureTests.NodePage_HasGpuCardBindings`。
- 注毒 13 条全部 killed：`node-gpu-csv-mib`、`node-gpu-availability`、`node-gpu-admission-guard`、
  `node-gpu-admission-failclosed`、`node-gpu-env-arg`、`node-cpus-arg`、`node-memorymin-arg`、
  `node-ioweight-arg`、`node-api-gpu-endpoint`、`node-meta-gpu-capability`、`node-scope-deeper-stats`、
  `node-worker-gpu-env`、`node-page-gpu-binding`。

### T05 文档/版本/截图

- 新 `docs/PLAN-v0.98.0.md`；更新 `LINUX-NODE{,.en}.md`、`ARCHITECTURE.md`、`DATA-DICTIONARY{,.en}.md`、
  `I18N.md`、`ROADMAP-v0.33-plus{,.en}.md`、`CHANGELOG.md`、`README.md`/`docs/README-zh.md`、
  `RELEASE-READINESS{,.en}.md`、`HANDOFF.md`；版本号 0.98.0；新增 `docs/screenshots/{zh,en}/node-gpu.png`
  （1600×975；Release 构建 + 临时数据目录 + 双回环假节点 API 含 `/api/node/gpu`；拍前暂停本机运行版、拍后恢复
  `--minimized`；不触碰真实 `%APPDATA%`）。

### T06 发布链（照旧）

- `wharf version start memorytool --version 0.98.0` → `wharf test memorytool`（证据绑 HEAD）→
  `wharf release --dry-run` → 负责人在码头看板点「通过并执行」→ `verify-release.ps1`、本机替换、winget/scoop
  manifest、`RELEASE-READINESS` §1/§36 回执、`wharf version complete`、项目记忆记录。

## 不做 / 约束

- 不做 GPU 硬显存配额、不做 NVIDIA MIG/设备 cgroup 控制器、不做 AMD/ROCm/Intel 探测；不做 GPU 历史持久化，
  不做远程 GPU 限额 POST；不做自动调度/Coordinator/租约改革（v0.98 后专项窗口）。
- 不新增可见页（仍 15 页）；不改 Windows 其它页面；不碰真实 `%APPDATA%`；不连 compute-160、不做真实节点
  安装/重启；不自动开 linger；不打印 token。
- 探测/解析失败按“不可用 + 原因”处理，不伪造 0；GPU 设备可见性标注为软隔离、非安全边界。

## 实施记录

- 测试：`dotnet test` **2366 passed**（+29）：新 `NodeGpuAndIsolationTests`（GpuProbe/Admission/ResourceLimits/
  Policy/CLI/Systemd 参数/JobSubmitter 准入/ScopeStats+Aggregator/worker 真实子进程 `CUDA_VISIBLE_DEVICES`/
  Web GPU+meta controllers+status 深字段/doctor gpu/`mempilot gpu`+`config`）、新 `NodeGpuPageTests`（GPU 卡片
  6 用例）、`UiStructureTests.NodePage_HasGpuCardBindings`；App/Node Release `-warnaserror` 0 警告；
  `python -m unittest discover -s tools/tests -p "test_*.py"` OK；`check-version-identity.ps1 -Candidate 0.98.0` 通过。
- 注毒 13 条全部 killed：`node-gpu-csv-mib`（ParseDevices/Collect）、`node-gpu-availability`
  （Collect_RunnerFailureThrowOrEmpty）、`node-gpu-admission-guard`（Check_Memory_...）、
  `node-gpu-admission-failclosed`（Check_DevicesOnly/Check_Memory）、`node-gpu-env-arg`/`node-cpus-arg`/
  `node-memorymin-arg`/`node-ioweight-arg`（BuildArgs/JobSubmitter）、`node-api-gpu-endpoint`（GpuEndpoint）、
  `node-meta-gpu-capability`（Meta_IncludesGpuCapability）、`node-scope-deeper-stats`（ScopeStats 深字段）、
  `node-worker-gpu-env`（Worker_SetsCudaVisibleDevices）、`node-page-gpu-binding`（UiStructure GPU 绑定）。
- 截图 zh/en：新增 `docs/screenshots/{zh,en}/node-gpu.png`（1600×975；0.98.0 Release 构建 + 临时数据目录
  `.test-tmp/v098-shot-{zh,en}` + 双回环假节点 API 52796/52797（A 节点 2 张 GPU + 2 条进程归属，B 节点 degraded）；
  多节点总览 + 选中节点详情含 GPU 卡片；未连真实节点、未触碰真实 `%APPDATA%`；拍前暂停本机运行版、拍后恢复
  `--minimized`）。
- 偏差/发现：
  - cgroup v2 的 `io.weight` 实际格式为 `default N`（可带 per-device 行），不能按裸整数读取；新增 `ReadIoWeight`
    解析 `default N`（并兼容裸数字）。
  - `ScopeStats.IoWeight` 为原始值 long?；请求记录 `IoWeight` 为 1..10000 的 int?，两者类型分开。
  - protocolVersion 保持 2（只增可选字段/能力/controllers），避免破坏 v0.97 客户端契约；`capabilities` 增 `"gpu"`。
  - GPU 准入对显式请求 fail-closed（探测不可用/设备缺失/free 未知/不足均拒绝）；纯 `--gpu-devices` 也会校验
    设备存在性，不依赖探测的请求不受影响。
  - 自检发现并修复变量名冲突与 `IoWeight` 类型错配（编译期）。
- 未验证 / 遗留：真实 Linux + NVIDIA 驱动上的 `nvidia-smi` 探测/进程归属、`AllowedCPUs`/`MemoryMin`/`IOWeight`
  属性生效与 cpuset/io 控制器委托、GPU 显存准入在真实显存上的行为；v0.96/v0.97 遗留的 transient service /
  `CPUQuota` / `TasksMax` / meta / cancel 等真实主机行为（compute-160 未连接，留待真实 Linux 专项窗口）。
