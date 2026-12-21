# Linux 算力机 cgroup v2 只读 spike（2026-12-21）

> 并行轨道，**只读/最小瞬态原型**，不改 MemPilot 主仓库运行时结构。
> 目标机：`compute-160`（`192.168.3.160`，用户 `duzejun`，wharf hosts `compute-160` = 「算力机（GPU）」）。
> 方式：本机 SSH 只读采集 + 一次 `systemd-run --user --scope ... /bin/echo` 瞬态 cgroup 验证（命令退出即回收）。
> 未在算力机上做任何持久化改动、未动现有进程（ComfyUI 等）。

## 1. 机器现状（实测）

| 项 | 值 |
|---|---|
| 系统 | Ubuntu 24.04.5 LTS，kernel `7.0.0-44-generic` x86_64 |
| 算力 | 24 逻辑 CPU；内存 62 GiB（当前已用 49 GiB / 可用 12 GiB） |
| 主要占用 | `python main.py --listen 0.0.0.0 --port 8188 ...`（ComfyUI，PID 4932）RSS ≈ 46.5 GiB，位于 `session-29.scope` |
| GPU | AMD Radeon RX 7900 XTX（Navi 31），VRAM 25.75 GB；`/dev/kfd`、`/dev/dri/renderD128` 存在；`rocm-smi` 可用 |
| ROCm 观测 | `rocm-smi --showuse --showmeminfo vram --showpids` 可读：GPU busy 0%、VRAM 总 25.75 GB / 已用约 0.63 GB、KFD 逐 PID 进程表（PID 4932 python） |
| systemd | systemd 255（255.4-1ubuntu8.18）；`systemd-run` 存在 |
| cgroup | 统一层级 `cgroup2fs`；根 controllers：`cpuset cpu io memory hugetlb pids rdma misc dmem` |
| 当前登录 cgroup | `/user.slice/user-1000.slice/session-1381.scope`（sshd session） |
| 用户 cgroup 委托 | `user@1000.service`：`cgroup.controllers = cpu memory pids`；`cgroup.subtree_control = cpu memory pids`；`cgroup.freeze` 存在且 `app.slice` 内文件归 `duzejun` 所有 |
| 权限 | 用户 `duzejun` 的 `sudo -n true` **需要密码**；`Delegate=no`、`Linger=no` |
| 瞬态原型 | `systemd-run --user --scope --slice=mempilot-spike.slice --property=MemoryMax=32M /bin/echo SPIKE_TRANSIENT_OK` → 成功（创建瞬态 scope 并回收） |

## 2. 可行性判断

**结论：方向可行，但必须按「用户态托管边界（opt-in managed scope）」落地，不做内核级全量拦截。**

1. **cgroup v2 + 用户委托可用**：`memory/cpu/pids` 已委托给用户 manager，`systemd-run --user --scope`
   可在无 root 前提下创建带 `MemoryMax/MemoryHigh/CPUWeight` 的瞬态 scope；`app.slice` 等委托目录内
   `cgroup.freeze`、`memory.*` 文件归用户所有。用户态 agent 即可管理**用户自己启动并纳入托管**的进程。
2. **无法覆盖 root/系统进程**：`sudo` 需要密码，`Delegate=no`；不假设 root 权限。若要管理系统服务/所有登录会话，
   需要显式安装 system 级 helper + PAM/sshd 集成（独立授权步骤），不应作为第一版前提。
3. **“所有非系统进程都申请”要落在托管入口**：Linux 不会让任意进程自动“申请”。可行入口：
   - `mempilot run --project X -- <cmd>`：内部 `systemd-run --user --scope --slice=mempilot.slice --unit=...`；
   - 用户态服务/单元：systemd drop-in / `systemd-run --user` 托管；
   - 登录会话/桌面启动器：PAM/sshd `ForceCommand` 或 `.desktop` 包装纳入 slice（需要后续原型验证）；
   - 未托管进程：只读观测（`/proc` + PSI + 可选 eBPF），不强行纳入、不自动处置。
4. **冻结可逆**：`cgroup.freeze` 在每个 cgroup（含 `app.slice` 内用户所有的子 cgroup）存在；
   冻结父 cgroup 会作用于其子树（需在下一轮原型验证写权限与对整组进程的效果）。这比 Windows 逐进程
   `SuspendThread` 更干净、可整组恢复，适合「AI 会话抢占 → 低优先级组冻结 → 会话结束解冻恢复」。
5. **GPU 边界（诚实）**：AMD ROCm 可观测（`rocm-smi` GPU 利用率/VRAM/KFD 逐 PID），但**没有**类似
   cgroup `memory.max` 的逐进程显存硬限；GPU 侧只能做观测、排队/时间片调度与策略建议，不能承诺硬隔离。
   NVIDIA 机器需另用 `nvidia-smi`/NVML（算力机当前是 AMD）。
6. **现状印证需求**：机器 62 GiB 内存被 ComfyUI（≈46.5 GiB）吃掉大半、可用仅 12 GiB；且它运行在普通
   `session-29.scope` 而非托管 slice——说明“把工作负载放进可观测/可冻结/可限额的托管单元”是有价值的。

## 3. 建议的 Linux agent 架构（供立项参考）

- **形态**：`mempilotd`（用户态常驻，systemd user service，可选 `Linger=yes` 常驻）+ `mempilot` CLI +
  本地 Unix socket/HTTP API（可复用 Windows 侧 `/api/*` 与 MCP 语义）；Windows WPF 为独立客户端，
  未来可加 Web/TUI 看板。
- **Core 复用**：平台无关模型（项目/租约/策略/优先级/历史账本/事件）从 `MemPilot.Core` 抽为
  `MemPilot.Abstractions`；Windows 保留现有 Win32 provider；Linux 新增 cgroup provider。
- **托管单元**：一个项目/会话 = 一个 cgroup（`mempilot.slice/<project-or-session>.scope`），
  通过 `systemd-run --user --scope` 或 systemd unit drop-in 创建；申请 = 在 agent 注册托管单元（自动策略通过），
  记录 = cgroup 统计 + agent 事件账本，可视化 = 项目/会话时间线、工作时段、峰值/均值。
- **策略组**：复用现有优先级/租约语义。AI 生成会话可申请最高优先级/内存预算；内存紧张时按策略
  **默认冻结低优先级托管组（可逆）**，而非默认强杀；强杀必须显式策略允许/人工确认；会话结束解冻恢复。
- **统计数据源**：`memory.current / memory.peak / memory.events / memory.stat`、`cpu.stat`、
  `pids.current`、`cgroup.events`、`cgroup.pressure`（PSI）；GPU 用 `rocm-smi`/NVML 只读查询；
  进程归属优先走 cgroup 成员关系（比 Windows 的路径/端口/命令行证据更确定）。

## 4. 下一轮原型待验证（不阻塞 Windows 主线）

1. 在 `mempilot.slice` 下创建两个陪测 scope：写 `memory.max/memory.high` 验证 OOM/节流行为；
2. 写 `cgroup.freeze=1/0` 验证整组冻结/解冻与子进程继承（作为租约抢占/自动恢复的基础）；
3. `systemd-run --user --scope` 的 `--unit`/`--slice` 命名与清理语义；用户 `systemd --user` 在无登录
   （Linger=no）时的限制；
4. PAM/sshd/桌面启动器纳入托管 slice 的最小侵入方案；
5. AMD GPU：`rocm-smi` 轮询开销与 KFD 逐 PID VRAM 口径；NVIDIA 机器需单独验证 NVML。

## 5. 结论

- **立项建议：通过（P1，独立轨道）**；先做用户态 `mempilotd` + cgroup v2 托管，不追求 root 级全量拦截。
- 与 Windows 主线的关系：v0.75+ 新代码尽量保持平台无关数据结构，不新增难抽象的 Win32 依赖；
  等 Windows 项目线稳定后再启动 Linux 实现，避免同时做跨平台重构与功能开发。
