# v0.81.0 实施计划：Linux 算力机可视化与远程控制（Web 看板 + HTTP API + Windows「算力节点」页）

> 状态：✅ 已完成并发布 v0.81.0（2026-12-22；tag `v0.81.0` → `9608227`，证据 `EV-20261222-007`（1893 tests），
> 审批 `AR-20261222-0005-3577` → job `J-20261222-000184-f2e8` succeeded）。
> 依据：`docs/ROADMAP-v0.33-plus.md`、`docs/LINUX-NODE.md`、`docs/spike-linux-cgroup-2026-12-21.md`。
> 用户决定（2026-12-22）：三种形态（无界面 Linux / 有界面 Linux / 远程投放）都要适配；
> 监听默认回环、**可选远程 + token**；compute-160 本次**允许持久化安装**；
> v0.81 仍不做 Linux 桌面原生 GUI（用内嵌 Web 看板替代）。

## 背景

v0.79/v0.80 的 Linux 节点只有 CLI/JSON，可视化一直被延后。用户提出三种使用形态并希望统一适配。
本计划用同一套服务端支撑全部三种：

1. **无界面 Linux**：`mempilot web` 提供 JSON API；无浏览器时用 CLI 或 SSH 隧道。
2. **有界面 Linux**：同一个 `mempilot web` 的内嵌看板，本机浏览器打开。
3. **远程投放**：Windows MemPilot 新增「算力节点」页，通过同一 HTTP API 远程观测并冻结/解冻策略组。

现有可复用事实：`MemPilot.Node` 是 `net10.0` console、零 NuGet 依赖（`TcpListener` 手写 HTTP 可用，
模式见 Windows `LeaseApiService`）；JSON 契约在 `Models/NodeModels.cs`、`Cli/PolicyCommand.cs`、
`Cli/InspectCommands.cs`；WPF 页签模式见 `MainWindow.xaml` 的 `Tag`/`NavTab`、`MainWindow.Tabs.cs`、
`MainViewModel.*.cs`；配置在 `Models.cs:AppConfig` + `ConfigStore`（DPAPI 先例 `OnlineLookupApiKey`）；
本地化要求 zh-CN/en 键集合一致、XAML 无裸中文；PRIVACY 有「没有任何出站请求」守卫断言。

## 交付

1. **节点 Web 服务**：`mempilot web [--port 52718] [--host 127.0.0.1] [--token T] [--read-only] [--open] [--json]`；
   `TcpListener` HTTP（并发上限、15s 超时、64KB body 上限、`Connection: close`）；
   路由 `GET /`（内嵌看板）、`/api/node/{health,status,sessions,history,policy,policy/events}`、
   `POST /api/node/{freeze,unfreeze}`；回环默认免 token，非回环强制 Bearer（`node-token.txt`，0600）。
   看板为单文件内嵌 HTML（无 CDN）。
2. **复用重构**：`PolicyReports` + `PolicyActions`（CLI 与 Web 共用）；`SessionStore.ReadRecentSnapshots`。
3. **Windows 客户端**：`INodeApi`/`NodeApiClient`（明文 http 仅回环/私有地址）、DTO、
   `AppConfig.NodeApiEndpoint/NodeApiToken`（DPAPI）、`MainViewModel.NodePage`、
   「算力节点」Tab（状态/scope 冻结解冻/趋势/会话/事件）、设置卡片。
4. **测试**：NodeWeb 路由 + 真 TCP、token 文件、web 参数；NodeApiClient、NodePage；守卫与版本断言。
5. **文档与版本**：LINUX-NODE 中英、PRIVACY、CHANGELOG、ROADMAP、README-zh、RELEASE-READINESS、
   PLAN；App/Node csproj 0.81.0；winget/scoop manifest。

## 验证

1. 本地：Node `-warnaserror` 构建；全量 `dotnet test`；`tools/ps51-smoke.ps1`；
   `python -m unittest discover -s tools/tests -p "test_*.py"`；`check-version-identity -Candidate v0.81.0`。
2. `tools/publish-linux-node.ps1 -Action publish` 产出 ELF + sha256。
3. compute-160 持久化安装：`~/.local/bin/mempilot` + `mempilotd` 链接；`mempilotd.service`、
   `mempilot-web.service`（`ExecStart=%h/.local/bin/mempilot web --host 0.0.0.0 --port 52718`）；
   `systemctl --user enable --now`；尝试 `loginctl enable-linger`（失败如实记录）。
   验证：带/不带 token 的 `/api/node/status`、sessions、history、policy；真实 run 后 POST freeze
   （`cgroup.events frozen=1`）与 unfreeze；`--read-only` 拒绝 POST；从 Windows 侧访问 LAN 地址。
4. 发布链照旧：`wharf version start memorytool --version v0.81.0` → `wharf test memorytool` →
   `wharf release memorytool --version v0.81.0` → 看板「通过并执行」（AI 不代点）→ 核实 CI/release/5 资产
   → winget/scoop → 回执 → 本机替换 0.81.0 → `wharf version complete`。

## 不做

- 多节点管理/集群（单节点配置；多节点留后续）。
- HTTPS 证书/用户体系（token + SSH 隧道/内网；公网明文 http 客户端直接拒绝）。
- Linux 桌面原生 GUI（用内嵌 Web 看板替代）；不改 Windows 既有页面行为。
- 远程任意命令执行/强杀（只暴露冻结/解冻与只读数据）。
- ETW 逐进程流量产品化（spike 结论：归属在代理下不可靠）。
