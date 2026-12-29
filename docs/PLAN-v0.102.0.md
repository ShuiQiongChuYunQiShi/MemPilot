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

- [ ] **A. `mempilot lease report`**：`src/MemPilot.App/Cli/LeaseReport.cs` + App 路由 + 测试（`LeaseReportCommandTests`）；
      输出含账本（outcome/verdict/policy/project/requester/短缺/等待/续期/挂起恢复）与事件（类型/项目/影子/服务续期）。
- [ ] **B. 自用真实链路**：`wharf run/wharf test` 经 default 租约真实执行若干次（记录命令、结果、`lease.started`、输出）；
      用真实 `lease report` 看真实数据；如暴露 bug 登记并修复。
- [ ] **C. compute-160**：备份现有 0.82.0 二进制/unit → 上传 0.101.0 linux-x64 资产并校验 sha256 →
      `upgrade-linux-node.sh`（自动回滚）→ 验证 `health`/`doctor`/`gpu leases`/两服务 active；记录证据。
- [ ] **D. 文档/版本**：csproj 0.102.0（App/Node）、CHANGELOG `[Unreleased]` + `### 0.102.0` 里程碑、README/README-zh、
      RELEASE-READINESS 标题/候选段、LEASE-API.md `lease report` 说明、`docs/PLAN-v0.102.0.md` 回填。
- [ ] **E. 验证**：全量 `dotnet test -c Release`、定向新测试、Release `-warnaserror` 构建、`check-version-identity.ps1`。
- [ ] **F. 自用观察（1–2 周）**：连续观察自用真实数据与问题；每周 `mempilot lease report` 记录 → 决定 v0.102.0 收尾（Go/No-Go）。

## 验收标准

- `mempilot lease report` 有行为测试（账本/事件/过滤/--json/参数错误/只读不建目录），并可用于真实数据输出。
- 有**非自测**真实租约证据（`lease.started` > 0，来源为真实 `wharf`/任务而非 `memorytool` CLI 自测）；
  原始命令/输出/账本证据记入本文件或 `docs/PLAN-v0.102.0-record.md`（若长）。
- compute-160 版本 = 0.101.x，`gpu leases` 正常，两服务 active；升级过程可回滚；无残留临时目录。
- 全量测试通过、Release `-warnaserror` 0 警告、版本身份检查通过；工作树只含本次文件。
- 自用一周无阻断问题（或列出已知问题并决定是否进入 v0.103.0）。
