# v0.101.0 实施计划：Linux 节点 AMD GPU + 算力机共管 + 真实 Linux 验证

> 状态：✅ 已发布（2026-12-28，v0.101.0 经码头审批链发布；审批 `AR-20261228-0002-43aa` / job `J-20261228-000211-950c` succeeded）。
> 依据：负责人 2026-12-28 批准的 v0.98 后专项窗口多计划工作流，计划 C（MemPilot v0.101.0）。
> 本版在 A/B 之上做 Linux 算力节点：AMD GPU 观测、节点本地 GPU 租约、videoai/model-hub 显式开关包装、
> WSL2 与 compute-160 真实验证；不做码头默认租约/接入自动化（D）、不做 20 项目改造（E）。

## 关键设计决策

1. **AMD GPU 探测与 NVIDIA 兼容**：`GpuProbe` 继续优先 NVIDIA `nvidia-smi`；不可用/0 设备时回退 AMD sysfs
   （`/sys/class/drm/cardN/device`：vendor `0x1002`、`mem_info_vram_total|used`、`unique_id`，名称取
   `product_name` 或 `uevent PCI_SLOT_NAME`；可选 `hwmon` 温度/功耗与 `gpu_busy_percent`，不可读为 null），
   `tool=amd-sysfs`、`vendor=amd`。AMD 计算进程可选调用 `rocm-smi --showpids`（文本/JSON 尽力解析），
   不可用/无进程时 `processes=[]` 并在 `GpuSnapshot.processNote` 如实注明（不拖累 `available=true`）。
   两条路径都不可用时仍返回明确 `available=false + error`。
2. **节点本地 GPU 租约与 Windows 规则对齐**：`GpuLeaseStore` 以 `gpu-leases.jsonl`（追加行、同 id 取最后一行）
   持久化，`gpu-leases.lock`（`FileShare.None`）跨进程串行化。准入：shared 同项目按项目 max 计承诺、
   匿名项目各自独立键、跨项目求和；exclusive 跨项目互斥（同项目可共存）；容量
   `used + committed + req ≤ total − 512 MiB reserve`；探测不可用/用量不可读/多卡未指定索引/索引非法/显存不足
   → fail-closed。租约默认 TTL 3600s，run/worker 存活期间每 30s 检查并在剩余 ≤ 半 TTL 时续期；
   run 结束（含异常/启动失败）、jobs 终态/取消/超时/lost、提交失败都释放；`ExpireStale` 写 `expired` 终态行。
3. **CLI/API 接入**：`run` 与 `jobs submit` 新增 `--gpu-mode shared|exclusive`、`--gpu-index N`，与既有
   `--gpu-memory-mb`/`--project`/`--gpu-devices` 组合；`--gpu-index` 未给且给 `--gpu-devices` 时自动成为该列表
   设备（多卡未给 `--gpu-index` 且无单一目标 → `gpu_index_required`；单卡自动定位）；`--gpu-mode/--gpu-index`
   需要 `--gpu-memory-mb`。SessionRecord/JobRecord 增 `gpuMode`/`gpuIndex`/`gpuLeaseId`。
   只读观测：`mempilot gpu leases [--json] [--data-dir]` 与 `GET /api/node/gpu/leases`
   （`/api/node/meta` 能力增 `gpu-leases`）；Web 仅只读，不开放远程租约写接口。
4. **真实项目显式开关包装（默认关闭，不改手动用法）**：
   - videoai `vops/src/vops/produce/tela_remote.py`：`VOPS_TELA_GPU_LEASE=1` 或
     `engine.tela.gpuLease=true/对象` 启用；显存必填（`engine.tela.gpuLeaseMb` / `gpuLease.memoryMb` /
     `VOPS_TELA_GPU_LEASE_MB`，缺失在 ssh 前抛 `TelaError`）；可选模式（默认 exclusive）、索引（默认 0）、
     project（默认 videoai）、mempilotBin（默认 mempilot；远端 PATH 补 `$HOME/.local/bin`）。启用后远端命令为
     `mempilot run --project ... --gpu-memory-mb ... --gpu-mode ... --gpu-index ... -- <tela>`。
   - model-hub `data/start_engine.sh`：`MEMPILOT_GPU_LEASE=1` + `MEMPILOT_GPU_MEMORY_MB=<MB>` 启用（可选
     `MEMPILOT_GPU_MODE/INDEX/PROJECT/BIN`）；`start` 通过 `launch_detached` 变为
     `setsid --fork mempilot run ... -- <引擎命令>`，引擎退出/被 stop 后 mempilot run 结束并释放租约；
     未设置时命令与旧版逐字一致（测例验证）。

## 设计摘要

### 1. AMD 探测与模型（C1）
- `GpuProbe.Collect` 新增可选 `amdSysfsRoot`（测试注入）与 `TryCollectAmd`；解析 sysfs 设备、可选 hwmon/
  busy 百分比，按 card 编号排序赋 index；`ProcessNote` 注释；`ParseRocmSmiProcesses` 支持 JSON/常见文本行
  （`GPU[n]`/`PID`/显存单位）。NVIDIA 主路径与既有测试契约不变。
- `GpuSnapshot.ProcessNote`（null 时不序列化）；doctor/`mempilot gpu` 文本输出 AMD 与 processNote。

### 2. GpuLeaseStore 与 run/jobs（C2）
- 新 `src/MemPilot.Node/Gpu/GpuLeaseStore.cs`：请求校验、纯 `Evaluate`、`Acquire`（锁内过期回收→评估→追加）、
  `Release`、`RenewIfNeeded`、`ExpireStale`、`List`、`LoadLatest`；`GpuLeaseRecord`/`GpuLeaseStatus`。
- `RunCommand`：Options/RunPolicy 增 `GpuMode`/`GpuIndex`；`ValidateGpuOptions`/`RequestedGpuIndex`；
  获取租约 → 子进程循环内定期续期 → `finally` 释放；会话记录写租约字段。
- `JobSubmitter`：提交前获取租约（拒绝不写 job、不写租约、不调 systemd-run），失败路径释放；
  `JobRecord` 写 `gpuMode/gpuIndex/gpuLeaseId`。`JobWorker`：采样循环续期、外层 `finally` 释放（含启动失败等）。
  `JobReconciler`：每轮 `ExpireStale`，lost 作业释放租约。`JobCommands`/`RunCommand` 解析
  `--gpu-mode`/`--gpu-index` 并更新 usage。
- `NodeWebRoutes`：`GET /api/node/gpu/leases`、`ReadCapabilities` 增 `gpu-leases`；`GpuCommand` 增
  `gpu leases` 子命令。

### 3. 真实项目包装（C3）
- videoai：`tela_remote.py` 增 `tela_gpu_lease_config`/`_remote_exe`、run_tela 命令前缀包装、模块文档；
  新增 `vops/src/tests/test_tela_gpu_lease.py`（4 测：默认不变/配置开关/env 缺显存报错/关闭覆盖）。
- model-hub：`data/start_engine.sh` 增 `launch_detached`/`prepare_lease` 与显式环境变量开关；
  新增 `tools/test_start_engine_lease.py`（4 测：语法/默认不变/参数校验/包装命令，假 setsid/pgrep/python3）。

### 4. 测试、真实 Linux 验证与文档（C4）
- MemPilot 新测试 `NodeGpuV0101Tests.cs`（AMD sysfs/rocm-smi/JSON/回退、租约 shared max/exclusive/
  fail-closed/reserve/过期/续期/并发锁/CLI 校验/worker/reconciler/Web endpoint）；更新
  `NodeGpuAndIsolationTests` 的 JobSubmitter 夹具（显式索引与 total/used/lease 断言）。
- 真实验证（2026-12-28，临时目录/dummy/只读；禁止未授权模型/引擎加载）：
  - WSL2（root@192.168.3.240:2222，未改 linger）：0.101.0 二进制版本、`gpu --json available=false`、
    dummy `run` exit 0、GPU `run`/`jobs` fail-closed、`gpu leases` 0、`Linger=no` 前后不变、临时目录清理。
  - compute-160（duzejun@192.168.3.160，用户级）：隔离 prefix 安装（假 systemctl）→ AMD `gpu --json`
    `available=true/tool=amd-sysfs/vendor=amd/total=25,753,026,560 B/processNote` → dummy `run` ok →
    exclusive 跨项目并发 rejected（exit 1）→ 租约 active→released；真实 upgrade 到 0.101.0 →
    `health.ok=true`、`doctor.gpu=1 device(s) via amd-sysfs`、Web API `meta/gpu/gpu-leases` 正确；
    真实 uninstall（停用移除 unit/二进制、数据保留）→ 恢复升级前备份的 0.82.0 二进制与 units →
    两服务 active、`--version 0.82.0`；清理新版本元数据文件与临时目录。
  - 真实 Linux NVIDIA 主机：未验证（按计划记录）。
- 注毒 17 条新增（GPU/AMD/租约/worker/reconciler/CLI/Web）：`gpu-amd-fallback`、`gpu-amd-vendor-filter`、
  `gpu-amd-vram-used`、`gpu-amd-process-note`、`gpu-lease-shared-max`、`gpu-lease-exclusive-conflict`、
  `gpu-lease-reserve`、`gpu-lease-failclosed`、`gpu-lease-index-required`、`gpu-lease-expire`、
  `gpu-lease-release-status`、`job-submit-gpu-lease`、`job-worker-release-lease`、
  `job-reconciler-release-lease`、`run-gpu-index-validation`、`web-gpu-leases-capability`、
  `web-gpu-leases-count`；旧 `node-gpu-availability` / `node-meta-gpu-capability` 锚点随代码更新。
- 文档/版本：新增本文件；更新 `LINUX-NODE{,.en}.md`、`CHANGELOG.md`（0.101.0；0.100.0/0.99.0 标 not released）、
  `RELEASE-READINESS{,.en}.md`、`README.md`/`docs/README-zh.md`、`ARCHITECTURE.md`、
  `DATA-DICTIONARY{,.en}.md`、`ROADMAP-v0.33-plus{,.en}.md`、`HANDOFF.md`；版本 0.101.0（App/Node）。

## 不做 / 约束
- 不做码头默认租约/新项目接入自动化（D）、20 项目改造/全项目切换（E）；不做 GPU 硬显存配额、不做 Intel 探测、
  不做远程 GPU 租约写接口/跨机 Coordinator；真实 Linux NVIDIA 未验证；不 push；不改已发布 tag/Release；
  不加载任何未授权模型/引擎（compute-160 仅 dummy/只读）。

## 实施记录

- 编译：`dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release --nologo -warnaserror` 与
  `dotnet build src/MemPilot.Node/MemPilot.Node.csproj -c Release --nologo -warnaserror` → 0 警告 0 错误。
- 全量测试：`dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --nologo`
  → **2486 passed / 0 failed / 0 skipped**（v0.100.0 基线 2470，+16；新增 `NodeGpuV0101Tests`、
  发布准备期间新增的 `lease run` 管道输出测试，并更新 `NodeGpuAndIsolationTests` 的 JobSubmitter 夹具）。
- 外部测试：videoai `.venv/Scripts/python.exe -m pytest src/tests/test_tela_gpu_lease.py
  src/tests/test_s134_f2_production_wiring.py -q` → **14 passed**；model-hub
  `python -I tools/test_start_engine_lease.py` → **4 ok**；`bash -n data/start_engine.sh` 通过；
  MemPilot `python -m unittest discover -s tools/tests -p "test_*.py"` → 38 tests OK。
- 注毒：17 条新增全部 **killed**（`tools/mutation-check.ps1 -Name <name>` 逐条验证，文件按原哈希恢复）：
  `gpu-amd-fallback`、`gpu-amd-vendor-filter`、`gpu-amd-vram-used`、`gpu-amd-process-note`、
  `gpu-lease-shared-max`、`gpu-lease-exclusive-conflict`、`gpu-lease-reserve`、`gpu-lease-failclosed`、
  `gpu-lease-index-required`、`gpu-lease-expire`、`gpu-lease-release-status`、`job-submit-gpu-lease`、
  `job-worker-release-lease`、`job-reconciler-release-lease`、`run-gpu-index-validation`、
  `web-gpu-leases-capability`、`web-gpu-leases-count`；同时更新旧条目
  `node-gpu-availability` / `node-meta-gpu-capability` 的锚点（随 GpuProbe/能力列表重构）。
- 版本/构建：`MemPilot.App.csproj` 与 `MemPilot.Node.csproj` 0.101.0；
  `powershell -File tools/check-version-identity.ps1 -Candidate 0.101.0` →
  `version identity ok: csproj 0.101.0, latest tag v0.98.0`；CHANGELOG 0.99.0/0.100.0 标 `not released`。
- 真实 Linux 验证（2026-12-28，临时目录/dummy/只读；未加载任何模型或引擎）：WSL2 与 compute-160
  结果见上文「4. 测试、真实 Linux 验证与文档」及 `RELEASE-READINESS.md` 的 v0.101.0 候选节。
- 提交：MemPilot 本地提交（本文件所在提交）；videoai 本地提交 `0fc7a34e`；model-hub 本地提交
  `bd4b792`；均未 push、未建 tag、未走审批/发布（按负责人指示延后到全部计划完成）。
