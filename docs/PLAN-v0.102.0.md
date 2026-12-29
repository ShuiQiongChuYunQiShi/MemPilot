# v0.102.0 实施计划：自用主链路跑起来（真实数据）

> 状态：🚧 实施中（2026-12-29 开始；自用验证阶段，待 1–2 周真实数据后收尾）
> 依据：`docs/ROADMAP-v0.102-plus.md`（自用优先）、`docs/REVIEW-2026-12-29.md` §9.0 方向修订（负责人 2026-12-29）。
> 本版目标不是加功能，而是把已有机制放到自己的真实任务上跑起来、拿到真实数据，并打通自用算力机。

## 目标与范围

1. **自用真实租约数据**：让 20 仓库项目 default 租约 / 服务租约 / 影子租约、videoai/model-hub 的 GPU 租约在真实自用任务上
   跑 1–2 周；记录 `lease.started`、准入拒绝、挂起/恢复、fallback、影子超预算；据此校准 20 项目预算/优先级。
   （对应 D01/D06）
2. **算力机自用**：compute-160 从 0.82.0 升到 v0.101.x；`gpu leases`、作业提交/取消、多节点页按自用流程走一遍。
   （D05 部署部分）
3. **自用周报 `mempilot lease report`**：读 `lease-ledger.jsonl` + `lease-events.jsonl`，输出近 N 天（默认 7）的
   账本/事件/影子/短缺/恢复摘要；`--json` 给机器。只读，不写任何文件。（新增 CLI + 测试）
4. **真实使用暴露的 bug 直接修**：不预设范围；在本 PLAN 的「实施记录」里登记问题、根因、修复与验证。
5. 版本、CHANGELOG、README/README-zh、RELEASE-READINESS、LEASE-API/CLI 说明同步为 v0.102.0 候选；测试/注毒/Release 0 警告。

### 不做

- 不加新页面、新语言、新机制；不改 UI 大布局；不做开源动作（SignPath/winget/干净机）；
- 不做泛化跨机 Coordinator / 多租户 / 团队功能；不碰 `%APPDATA%` 真实业务数据；
- 不停止/不重启正在运行的项目；不 push、不发布（等自用观察完成 + 负责人决定）。

## 实施记录（Checklist）

- [x] **A. `mempilot lease report`**：新增 `src/MemPilot.App/Cli/LeaseReport.cs`（只读 `lease-ledger.jsonl` +
      `lease-events.jsonl`，默认近 7 天；`--days/--json/--data-dir`；输出终态/verdict/policy/短缺/等待续期/挂起恢复/影子/项目/发起方）；
      `App.xaml.cs` 单实例前路由 + `LeaseClient` usage；测试 `LeaseReportCommandTests`（3/3 通过）。
      2026-12-29 用真实 `%APPDATA%` 只读运行成功：账本 10 条（全部 `memorytool` cli `observed_only`，含下面 wharf run 那条），
      事件 152 条（legacy 影子/服务续期可见）。
- [x] **B. 自用真实链路（起步）**：
      `cd D:\tool-yunwei && .\dist\wharf.exe run memorytool --confirm -- git rev-parse --short HEAD`
      → `[mempilot] lease 37de3424210f: achieved 9.5/1.0 GB`、`child exited with code 0`、`verdict: observed_only`、
      `leaseRelease=ok/restore=ok`；`lease report` 已计入（10 条）。
      另：`wharf test memorytool`（2026-12-29，default 租约）→ pass，证据 `EV-20261229-001`（绑定 commit `208427c`，
      工作树干净，2489 用例，步骤 `dotnet test` + `version identity` 均经 default 租约）；新增账本
      `ed08bee90f3c` / `ea9b96475c90`（`observed_only/released`），此时 `lease report --days 1` 为账本 12 条 / 事件 157 条。
      未做：20 项目 1–2 周连续观察、videoai/model-hub 真实 GPU 任务（待后续自用安排）。
- [x] **C. compute-160 升级**：2026-12-29 备份由脚本保留 `~/.local/bin/mempilot.prev`（0.82.0）；上传
      `MemPilot-0.101.0-linux-x64`（sha256 `22d09c9c…06d` 与发布 SHA256SUMS 一致）并执行
      `upgrade-linux-node.sh --bin …`（exit 0，自动 restart 两服务）。验证：`--version` 0.101.0；`mempilotd` /
      `mempilot-web` active；`health`: ok（daemon pid 16267 v0.101.0，0 errors）；`doctor`: ok（gpu 1 device via amd-sysfs）；
      `gpu --json`: available=true / amd-sysfs / AMD RX 7900 XTX 25.75GB（27.9MB used）/ `processNote: rocm-smi --showpids: no KFD processes`；
      `gpu leases`: 0 active；GPU run smoke（`mempilot run --project selftest --gpu-memory-mb 1024 --gpu-mode shared
      --gpu-index 0 -- /bin/echo gpu-lease-ok`）exit 0，`gpu-leases.jsonl` 记录 active→released（`gl-1153cef1973a`）。
      远端 `/tmp/mempilot-upgrade-20261229` 已清理，临时数据目录未触碰。
- [x] **D. 文档/版本**：csproj 0.102.0（App/Node）、CHANGELOG `[Unreleased]` + `### 0.102.0` 里程碑、README/README-zh、
      RELEASE-READINESS 标题/候选段、LEASE-API.md `lease report` 说明、ROADMAP 注记已完成；最终验证数字已回填。
- [x] **E. 验证**：定向 `LeaseReportCommandTests` 3/3；`DocsGuardTests+LeaseReportCommandTests` 24/24；
      `check-version-identity.ps1 -Candidate 0.102.0` → `version identity ok: csproj 0.102.0, latest tag v0.101.0`；
      全量 `dotnet test -c Release -v q -warnaserror` → **2489 passed / 0 failed / 0 skipped**（41s）；
      App/Node Release `-warnaserror` 0 警告 0 错误。
- [ ] **F. 自用观察（1–2 周）**：尚未完成；连续观察自用真实数据与问题；每周 `mempilot lease report` 记录 → 决定 v0.102.0 收尾（Go/No-Go）。

## 自用验证待办 / 已发现

- 当前账本 10 条全部是 `memorytool`（`requester=cli`、`soft`、`observed_only`）——`wharf run` 的 default 租约也是
  `requester=cli`，无法从字段上区分自测/真实；本轮以命令输出与租约 id 作为真实调用证据。后续可考虑在 `lease run`
  记录调用来源（`wharf`/`cli`）以便周报区分（留给 v0.103.0 或之后）。
- `compute-160` 升级后新增 v0.101 运行时文件（`gpu-leases.jsonl` / `node-id.txt` / `health.json` / `logs/` /
  `sessions-20261229.jsonl` / `timelines-20261229.jsonl`）属正常运行产物；`sessions-20261222.jsonl` 保留。

## 验收标准

- `mempilot lease report` 有行为测试（账本/事件/过滤/--json/参数错误/只读不建目录），并可用于真实数据输出。
- 有**非自测**真实租约证据（`lease.started` > 0，来源为真实 `wharf`/任务而非 `memorytool` CLI 自测）；
  原始命令/输出/账本证据记入本文件或 `docs/PLAN-v0.102.0-record.md`（若长）。
- compute-160 版本 = 0.101.x，`gpu leases` 正常，两服务 active；升级过程可回滚；无残留临时目录。
- 全量测试通过、Release `-warnaserror` 0 警告、版本身份检查通过；工作树只含本次文件。
- 自用一周无阻断问题（或列出已知问题并决定是否进入 v0.103.0）。
