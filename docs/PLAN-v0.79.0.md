# v0.79.0 实施计划：Linux 算力机 L1（mempilot + cgroup v2 托管会话 + CLI/JSON）

> 状态：✅ 已完成并发布 v0.79.0（2026-12-22；tag `v0.79.0` → `84ff392`，证据 `EV-20261222-003`，审批 `AR-20261222-0003-0554` → job `J-20261222-000182-c923` succeeded）。
> 依据：`docs/ROADMAP-v0.33-plus.md` v0.79 行与 `docs/spike-linux-cgroup-2026-12-21.md`。
> 用户决定：v0.79 只做 CLI/JSON（无可视化）；Linux 二进制加入 GitHub Release 资产；
> compute-160 只做临时目录验证（不持久化安装、不开启 linger）。
> 边界：不动 Windows `MemPilot.Core`/`MemPilot.App` 行为（除版本号）；不做策略/冻结/自动恢复
> （v0.80 L2）、不做 Web/TUI、不做 GPU 硬限、不管理系统/root 进程。

## 背景与探查结论

- compute-160：Ubuntu 24.04.5 / systemd 255 / cgroup v2 统一层级，用户 `duzejun`，`cpu memory pids`
  已委托；无 dotnet/node/go，有 Python 3.12；`Linger=no`。
- 瞬态验证：`systemd-run --user --scope --slice=mempilot.slice --property=MemoryMax=64M` 可用；
  scope cgroup 路径 `/sys/fs/cgroup/user.slice/user-1000.slice/user@1000.service/mempilot.slice/<unit>.scope`；
  `memory.current/peak/max` 可读、退出码透传；`systemctl --user show -p ControlGroup --value` 可解析
  manager cgroup。
- 已实测从 Windows 交叉发布 `net10.0` 自包含 linux-x64 单文件并在 compute-160 `/tmp` 运行成功。
- Core 目标 `net10.0-windows` 且 126 文件中 8 个直接 P/Invoke + 6 个 Windows API，**不重构 Core**。

## 交付

### 1. `src/MemPilot.Node`（net10.0 console，AssemblyName `MemPilot.Node`，Version 0.79.0）

- `Program.cs`：`version`/`doctor`/`run`/`status`/`sessions`/`daemon`；退出码 0/1/2。
- `Cgroup/`：`CgroupV2`（可注入根路径、读 scope/slice/host 统计、manager cgroup 解析/扫描）、
  `SystemdRunArgs`（unit 名/参数构建/MemoryMax 换算）、`SystemdCli`（只读命令探测）。
- `Recording/`：`SessionStore`（`sessions-yyyyMMdd.jsonl` / `history/scopes-yyyyMMdd.jsonl`、
  读最近 N 天、跳过坏行、按日清理 30/14 天）、`SessionAggregator`、`DaemonRunner`。
- `Cli/`：`RunCommand`（systemd-run scope + 轮询采样 + 透传退出码 + 记录）、`StatusCommand`、
  `SessionsCommand`、`DoctorCommand`、`DaemonCommand`。
- `Helpers/`：数据目录解析（`MEMPILOT_DATA_DIR` → `$XDG_DATA_HOME/mempilot` → `~/.local/share/mempilot`）、
  camelCase JSON、人类可读字节数。
- JSON 契约：schemaVersion 1、camelCase、UTC ISO-8601、不可用一律 null 不写 0；字段见 `docs/LINUX-NODE.md`。

### 2. 测试（接入 `tests/MemPilot.Tests`）

- `NodeCgroupTests`：manager 解析、scope 字段解析（`memory.max=max`/坏值/缺目录 → null）、
  slice/scope 列表、host meminfo、runner 回退扫描、`systemd-run` 参数纯函数。
- `NodeSessionStoreTests`：数据目录解析、JSONL 写入/读取/坏行/limit、清理边界、daemon `--once` 快照、
  采样聚合。
- `NodeCliCommandTests`：version/help/未知命令、sessions JSON、参数错误、status 伪 cgroup 树、
  非 Linux 下 supported=false。

### 3. 构建/CI/发布（5 资产）

- `.github/workflows/release.yml`：交叉发布 linux-x64 自包含单文件 → `dist/MemPilot-$VERSION-linux-x64`；
  `SHA256SUMS.txt` 覆盖；版本断言检查 Node csproj 版本与文件非空；`gh release create` 上传；
  未签名说明补 Linux 校验行。
- `tools/verify-release.ps1`：`$required` 增 `MemPilot-<ver>-linux-x64`（5 资产）。
- `tools/check-version-identity.ps1`：校验 Node csproj 与 App csproj 版本一致。
- `.github/workflows/ci.yml`：新增 Node Release `-warnaserror` 构建步骤。
- `tools/publish-linux-node.ps1`（纯 ASCII、PS5.1 兼容，`-Action status|publish`）+ `ps51-smoke.ps1`。
- `DistributionTests`：资产清单三处一致性纳入 `linux-x64`；新增 Linux 资产构建/上传守卫测试。

### 4. 文档

- 新增 `docs/LINUX-NODE.md` / `.en.md`；`README.md` / `docs/README-zh.md` 下载表加 Linux 资产并更新版本说明；
  `CHANGELOG.md` 0.79.0；ROADMAP v0.79 行；`RELEASE-READINESS` 标题/发布后 §1+§16；
  `CONTRIBUTING.md` Linux 构建/验证；本计划文件；HANDOFF/记忆同步。

## 验证

1. `dotnet build src/MemPilot.Node/MemPilot.Node.csproj -c Release -warnaserror`；全量 `dotnet test`；
   `tools/ps51-smoke.ps1`；`python -m unittest discover -s tools/tests -p "test_*.py"`；
   `check-version-identity -Candidate v0.79.0`。
2. `tools/publish-linux-node.ps1 -Action publish` 产出 ELF + sha256。
3. compute-160 临时目录（`/tmp/mempilot-v079-*`，结束清理）：
   - `doctor --json` ok / `version`；
   - `run --project demo --memory-mb 128 --sample-ms 100 -- /bin/sh -c 'python3 -c "..."'` 记录峰值；
   - 退出码透传 `exit 7`；不存在命令明确失败；
   - 后台 run 期间 `status --json` 看到活动 scope；`daemon --once` 写入 `history/scopes-*.jsonl`；
   - 确认无持久化残留。
4. 发布链路照旧（`wharf version start` → `wharf test` → `wharf release` → 看板通过 → 核实 CI/release/5 资产
   → winget/scoop → 回执提交 → 本机替换 0.79.0 → 安装版基本验证 + 下载 Release Linux 资产校验
   → `wharf version complete`）。

## 不做

- Windows 行为改动（仅版本号/文档/发布资产）；`MemPilot.Abstractions` 拆分；Linux 可视化/远程 API；
  策略组/冻结/自动恢复（v0.80 L2）；GPU 硬限；root/系统进程管理；ETW 流量 spike；compute-160 持久化安装。
