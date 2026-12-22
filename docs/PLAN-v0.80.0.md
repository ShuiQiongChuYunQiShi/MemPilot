# v0.80.0 实施计划：Linux 算力机 L2（策略组 / 优先级 / 冻结与自动恢复）

> 状态：✅ 已完成并发布 v0.80.0（2026-12-22；tag `v0.80.0` → `2dfcd1e`，证据 `EV-20261222-006`（1869 tests），
> 审批 `AR-20261222-0004-1fd5` → job `J-20261222-000183-ce83` succeeded）。
> 依据：`docs/ROADMAP-v0.33-plus.md` v0.80 行、`docs/LINUX-NODE.md`、`docs/spike-linux-cgroup-2026-12-21.md`。
> 用户决定（2026-12-22）：做完整 L2 最小闭环（策略 + 冻结 + 自动恢复）；自动冻结**默认关闭**、
> 显式开启；**无可视化**；compute-160 只做**临时目录验证**（不持久化安装、不开启 linger）。
> 边界：不动 Windows `MemPilot.Core`/`MemPilot.App` 行为（除版本号）；不做 Web/TUI/远程界面；
> 不做 GPU 硬限；不做 root/系统进程管理；不在 compute-160 写 systemd unit 或开启 linger。

## 背景

v0.79.0 L1 已交付 `mempilot` CLI + cgroup v2 托管 scope + 会话/峰值记录，但只有**读**能力：
`CgroupV2` 不写任何 cgroup 文件，也未涉及 `cgroup.freeze`、`memory.high`、`memory.events`。
spike 已确认 compute-160 上 `cgroup.freeze` 在委托 slice 内归用户所有、冻结父组作用于子树，
L2 的目标就是在用户态托管边界内实现「策略组 → 优先级 → 内存压力下冻结低优先级组 → 压力解除自动恢复」。

## 已定语义与默认值

- 优先级 `priority` 1..10（10 最高），默认 5；组名白名单 `^[a-z0-9][a-z0-9_-]{0,31}$`，默认组 `default`。
- 托管 scope 的 unit 名扩展为 `mempilot-<group>-<ts>-<pid>-<rand>.scope`（无状态携带组归属；
  L1 旧格式视为 `default`）。
- 策略配置 `$DATA/policy.json`（schemaVersion 1）：

  ```json
  { "schemaVersion": 1, "autoFreeze": false, "minAvailableMb": 2048,
    "hysteresisMb": 512, "maxFrozenMinutes": 10, "maxFreezePerTick": 2,
    "groups": { "ai-high": { "priority": 8, "memoryMaxMb": null, "memoryHighMb": null, "freezable": true },
                "batch-low": { "priority": 2, "freezable": true } } }
  ```

  坏文件/缺字段回退默认值；未在 `groups` 中显式配置的组 `freezable=false`，不参与自动冻结。
- 压力判定：`/proc/meminfo` 的 `MemAvailable` < `minAvailableMb` 时触发；
  回升到 `minAvailableMb + hysteresisMb` 才解冻（防抖）。
- 冻结顺序：priority 升序；最高优先级组永不自动冻结；每 tick 最多 `maxFreezePerTick` 个；
  冻结超过 `maxFrozenMinutes` 强制解冻；`populated=0` 的组直接解冻。
- 自我保护：daemon 永不冻结自身所在 cgroup（读 `/proc/self/cgroup`）。
- 恢复：daemon 启动时按 `history/policy-*.jsonl` 账本恢复「由本工具冻结且已超时/无压力」的组；
  正常退出（finally）解冻本实例冻结的全部组；单实例锁 `$DATA/mempilotd.lock`；
  账本缺失时不擅自解冻他人冻结的组（`--restore-orphans` 才强制）。

## 交付

1. **cgroup 读写层**（`src/MemPilot.Node/Cgroup/CgroupV2.cs`）：写原语 `TryWriteFile`/`TryWriteLong`
   （null → 字面量 `max`）；读取 `memory.high`、`memory.swap.max`、`cgroup.events`（populated/frozen）、
   `memory.events`（high/oom/oom_kill）、`cpu.weight`；`ScopeStats` 增 `MemoryHighBytes`、`SwapMaxBytes`、
   `CpuWeight`、`Frozen`、`Populated`、`OomKills`（不可用为 null）。
2. **策略模型与引擎**（`src/MemPilot.Node/Policy/`）：
   `PolicyConfig.cs`（读 policy.json、规范化、坏文件回退）、`PolicyEngine.cs`（纯决策函数）、
   `PolicyRunner.cs`（落 cgroup 写、维护本实例冻结集合、写账本、启动恢复、退出解冻）。
3. **命令面**：
   - `run` 新增 `--group`、`--priority`、`--memory-high-mb`、`--swap-max-mb`；CLI 覆盖组配置；
     记录组/优先级；`ResolvePolicy` 纯函数可测。
   - `daemon` 每 tick 评估策略；新增 `--auto-freeze`、`--no-policy`、`--policy-dry-run`、`--restore-orphans`；
     单实例锁；启动恢复；退出解冻。
   - 新 `policy`（查看生效配置与活动 scope 的组/优先级/冻结状态）、
     `freeze --group G`、`unfreeze --group G|--all`（手动，写账本，支持 `--dry-run`）。
   - `status` 显示组/优先级/冻结；`doctor` 重构为可注入并新增 `cgroup-freeze`、`policy-config` 检查。
4. **记录**（`SessionRecord` 增 `policyGroup`/`priority`/`memoryHighBytes`/`swapMaxBytes`；
   `history/policy-yyyyMMdd.jsonl` 策略账本；保留 14 天）。
5. **测试**：`NodePolicyTests.cs`（配置、决策矩阵、unit 名解析、账本、执行器/恢复）；
   扩展 `NodeCgroupTests`（写原语、events 解析）、`NodeCliCommandTests`（run/daemon/policy 参数、
   `ResolvePolicy`、doctor 假树）。
6. **文档与版本**：`LINUX-NODE{,.en}.md`、`CHANGELOG.md`、ROADMAP、`RELEASE-READINESS{,.en}.md`、
   `README-zh.md`、本计划；App/Node csproj 0.80.0；winget/scoop manifest。

## 验证

1. 本地：`dotnet build src/MemPilot.Node -c Release -warnaserror`；全量 `dotnet test`；
   `tools/ps51-smoke.ps1`；`python -m unittest discover -s tools/tests -p "test_*.py"`；
   `tools/check-version-identity.ps1 -Candidate v0.80.0`。
2. `tools/publish-linux-node.ps1 -Action publish` 产出 ELF + sha256。
3. compute-160 临时目录（`/tmp/mempilot-v080-*`，结束清理；不持久化、不开启 linger）：
   - 两个后台 `mempilot run`（高/低优先级）；`mempilot freeze --group <low>` 后 `ps` 状态 `T`、
     `cgroup.events` frozen=1；`unfreeze` 后恢复。
   - 写 `memory.high` / `memory.max` 并读回验证。
   - `daemon --once --auto-freeze` 在调高 `minAvailableMb` 时冻结最低优先级组并写账本；调低后解冻。
   - 杀掉 daemon 留下冻结 → 新 daemon 启动按账本恢复。
   - `policy --json`、`status --json` 展示组/优先级/冻结；确认无持久化残留。
4. 发布链照旧（`wharf version start` → `wharf test` → `wharf release` → 看板通过 → 核实 CI/release
   → winget/scoop → 回执 → 本机替换 → `wharf version complete`）。

## 不做

- 可视化（Web/TUI/远程界面）：按 2026-12-22 指示延后。记录在案：此前偏好要求计划必须含可视化，
  用户本次明确 v0.80 不做。
- compute-160 持久化安装、写 systemd unit、开启 linger。
- GPU 硬限、PAM/sshd 纳入托管、root/系统进程管理、ETW 流量 spike、Windows 行为改动。

## 风险与应对

- `cgroup.freeze` 写权限未实测：先在 compute-160 临时验证写 `1/0`，失败则如实降级并回退范围。
- daemon 崩溃遗留冻结：启动恢复 + 超时上限 + 账本；正常退出 finally 解冻。
- run 与 daemon 并发：只操作账本内、可冻结组；写前读 `cgroup.events` 幂等；单实例锁。
- 误冻结高优先级任务：默认关闭自动冻结、最高优先级永不冻结、显式 `freezable`、dry-run。
