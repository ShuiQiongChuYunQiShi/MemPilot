# v0.95.0 实施计划：Linux I：单机可靠

> 状态：✅ 已发布（2026-12-26，v0.95.0，tag `v0.95.0` → `23aa5f3`；审批 `AR-20261226-0004-8019` →
> job `J-20261226-000206-3969` succeeded；证据 `EV-20261226-004`；回执见 `docs/RELEASE-READINESS.md` §33）。
> 依据：`docs/REVIEW-2026-12-24.md` 路线图 v0.95.0；负责人 2026-12-26 确认计划（配置拆分/健康判定/日志轮转范围/卸载默认保留数据/验证边界）。
> 本版只做 Linux 节点单机可靠（node.json 配置化与热重载 / 日志轮转 / daemon 心跳、自恢复与 health /
> doctor 增强 / 安装·升级·卸载脚本 / 节点页与 Web 看板健康状态）；不碰 v0.96 后台作业与限额、
> v0.97 多节点、v0.98 GPU；不改 Windows 既有页面行为（只在节点页加健康卡）。

## 范围

### T01 配置化（node.json + config 命令 + 热重载）

- 新 `Config/NodeConfig.cs`：`NodeConfig`（schemaVersion 1，`<data>/node.json`）：
  `daemon.intervalSeconds`（1..3600 默认 5）、`retention.{sessionsDays=30, historyDays=14,
  maxJsonlBytes=16 MB, maxJsonlFiles=3}`、`logging.{maxBytes=1 MB, maxFiles=3}`、
  `web.{host=127.0.0.1, port=52718, readOnly=false}`；坏文件/缺字段回退默认、范围钳制（不抛异常）。
- 职责分工：`policy.json` 继续管策略；`node.json` 管运行参数。优先级：CLI 显式参数 > `node.json` > 默认。
- `mempilot config [--json] [--pretty]`：只读输出生效配置与来源（default/file/invalid）。
- daemon / web 读取 node.json 默认值（daemon 间隔、web host/port/read-aware、run/daemon/web 的 JSONL 轮转）。
- 热重载：`PolicyConfigWatcher` / `NodeConfigWatcher` 按文件指纹（存在/长度/修改时间）检测变化；
  解析成功即替换，坏文件**保留上次有效配置**并记 `ConfigError`/warn；文件删除回默认；daemon 每 tick 检查。

### T02 日志轮转

- 新 `Helpers/FileRotation.cs`：`JsonlRotation(MaxBytes, MaxFiles)`、`RotateIfNeeded`、`RotateNow`
  （降序改名单覆盖最旧）、`EnumerateWithRotations`（旧→新；Windows 上不用 `name.*` 通配，避免匹配基文件）。
- 新 `Logging/NodeLog.cs`：`<data>/logs/{mempilotd,web}.log`，UTC 时间戳 + `[info|warn|error]`，
  按大小轮转（默认 1 MB × 3，0600，fail-soft）；daemon 记录启动/停止/配置重载/恢复/错误/降级，
  web 记录监听/停止/监听失败；`ReadTail` 合并轮转文件。
- JSONL 按大小轮转：`SessionStore` 构造可注 `JsonlRotation`（缺省 16 MB × 3），`AppendLine` 超限先轮转；
  `ReadSessions` / `ReadRecentSnapshots` / `ReadPolicyEvents` / `ReadAllPolicyEvents` 合并 `.1..N`（旧→新）；
  `PruneDaily` 同时清理旧日期的轮转文件（`prefix-YYYYMMDD.jsonl.N`）。
- `mempilot logs [--tail N] [--json] [--pretty]`：只读查看 daemon/web 运行日志尾部（默认 50，1..2000）。

### T03 daemon 心跳、自恢复、health 与 doctor 增强

- 新 `Health/NodeHealth.cs`：`HealthSnapshot`（`<data>/health.json` schemaVersion 1：pid/version/startedUtc/
  lastTickUtc/running/ticks/intervalSeconds/lastTickDurationMs/consecutiveErrors/lastError/configError/
  managerCgroup/policyMode/uncleanRestarts/updatedUtc）、`HealthHeartbeatFile`（原子写 tmp→rename，0600，fail-soft）、
  `DaemonHealthView` / `NodeHealthEvaluator`（过期阈值 `max(3×interval, 30s)`；`/proc/<pid>` 存活判断；
  连续错误 ≥3 或配置错误 → degraded；`StatusFromDaemon`: ok/degraded/down）、`DaemonHeartbeat`（启动/每 tick/停止，
  上次 `running=true` 且旧 PID 不在 `/proc` → `uncleanRestarts+1`）。
- daemon 集成：启动写初始心跳；每 tick 测耗时、记录错误/连续错误/配置错误/manager 路径；退出写 `running=false`；
  周期性（每 12 tick 或连续错误时）重解析 systemd user manager cgroup，变化时 `CgroupV2.UpdateManagerCgroup`
  （不丢 `PolicyRunner` 冻结所有权）；tick/策略/恢复异常都写日志；连续 3 次错误写 degraded 日志。
- Web：`/api/node/health` 保留 `ok`（API 可达）旧语义，新增 `schemaVersion`/`nodeStatus`/`nowUtc`/`uptimeSeconds`/
  `daemon`（心跳评估视图）；`NodeWebContext` 增 `StartedUtc`/`ProcRoot`（测试注入）。
- `mempilot health [--json] [--pretty]`：doctor 检查 + 心跳 → `{schemaVersion, ok, status: ok|degraded|down,
  generatedUtc, dataDir, daemon, checks[]}`；退出码 0 仅 ok，其余 1，参数错 2。
- `doctor` 新增（均非 critical，不改变既有 `ok` 口径）：`node-config`、`data-dir-writable`（临时探针即删）、
  `disk-space`（<100 MB 提示）、`daemon-heartbeat`（缺失/停止/过期/PID 不在/连续错误/配置错误）、
  `systemd-units`（用户 unit 文件存在 + `systemctl --user is-active`；未安装提示安装脚本）、
  `linger`（`loginctl show-user <user> -p Linger --value`）；可注入 commandRunner/utcNow/userHome/userName。

### T04 安装 / 升级 / 卸载脚本

- 新 `tools/install-linux-node.sh`：`--bin/--prefix/--unit-dir/--data-dir/--web-host/--web-port/--no-web/
  --no-daemon/--systemctl/--dry-run/--allow-non-linux/--help`；原子复制二进制 + `mempilotd` 链接；
  生成 `mempilotd.service` / `mempilot-web.service`（`Restart=always`、`RestartSec=3`、`KillSignal=SIGTERM`、
  `TimeoutStopSec=15`、可选 `Environment="MEMPILOT_DATA_DIR=..."`）；`daemon-reload` → `enable` → `restart` →
  `is-active --quiet` 校验；幂等重装；无需 root。
- 新 `tools/upgrade-linux-node.sh`：要求已安装；备份 `mempilot.prev` → 原子替换 → 重启已安装 unit →
  `is-active` 校验；失败自动回滚旧二进制并重启、exit 1。
- 新 `tools/uninstall-linux-node.sh`：`disable --now` 已安装 unit、删 unit 文件与 `daemon-reload`、删二进制/链接/
  `.prev`；**默认保留数据目录**，`--purge-data` 才删除并拒绝 `/`、`$HOME` 等危险路径。
- 三个脚本在 Git Bash（测试）与真实 Linux bash 下可执行（`bash -n` + 临时目录 + fake systemctl 实测）。

### T05 可视化

- Windows「算力节点」页新增健康卡（策略摘要与 scope 之间）：`NodeHealthText`（健康/降级/守护离线/不可用）
  与 `NodeHealthDetailText`（PID/最近心跳/Web 运行时长/间隔/连续错误/上次异常退出/最近错误/配置错误）；
  旧节点无 `daemon` 字段 → 「节点未提供健康信息」；失败/过期清空健康文案；不新增页面（15 可见页不变）。
- `NodeApiModels` 增 `NodeHealthResponse` / `NodeDaemonHealthInfo`；`MainViewModel.NodePage` 拉 `/api/node/health`
  并格式化（`BuildNodeHealthTexts` / `FormatNodeUptime`）；新增 zh/en 键 9 个（共 1515，ja/ko/de/ru 44 / 2.9%）。
- Web 内嵌看板：header 健康 pill（daemon ok/degraded/down）+ 摘要卡（Daemon/Last heartbeat/Web uptime/Tick errors）。
- 截图：新增 `docs/screenshots/{zh,en}/node-health.png`（本地 fake 节点 API + 临时数据目录 + Release 构建）。

### T06 测试 / 注毒 / 文档 / 版本 / 发布

- 新测试：`NodeConfigTests`、`NodeLogRotationTests`、`NodeHealthTests`、`NodeInstallScriptTests`；
  扩展 `NodeCliCommandTests`（config/health/logs/doctor 增强）、`NodeWebTests`（health 新字段/旧字段兼容）、
  `NodeClientAndPageTests`（健康卡/旧节点/失败清空/时长格式）、`UiStructureTests`（XAML 精确闭合绑定）。
- 注毒 13 条：`node-config-cli-override`、`node-config-reload-keep-last-good`、
  `node-nodeconfig-reload-keep-last-good`、`node-log-rotate-size`、`node-log-max-files`、`node-jsonl-rotate`、
  `node-health-stale-threshold`、`node-health-degraded-threshold`、`node-api-health-daemon-field`、
  `node-health-exit-code`、`node-doctor-heartbeat-check`、`node-page-health-binding`、`node-install-units`。
- 文档：新 `docs/PLAN-v0.95.0.md`；更新 `LINUX-NODE{,.en}.md`、`ARCHITECTURE.md`、`DATA-DICTIONARY.md`、
  `I18N.md`、`ROADMAP-v0.33-plus{,.en}.md`、`CHANGELOG.md`、`README.md`/`docs/README-zh.md`、
  `RELEASE-READINESS{,.en}.md`、`HANDOFF.md`；版本号 0.95.0；winget/scoop manifest（发布后）。
- 发布链照旧：`wharf version start memorytool --version 0.95.0` → `wharf test` → `wharf release --dry-run` →
  负责人看板点击 → `verify-release` / 本机替换 / manifest / 回执 / `wharf version complete`。

## 不做 / 约束

- 不做 v0.96 后台作业与限额、v0.97 多节点、v0.98 GPU；不改 Windows 既有页面行为；不新增可见页（15 页不变）；
- 不自动开启 linger；安装脚本不调用 root/sudo；uninstall 默认不删数据；
- 不改 `policy.json` 语义（只加 `node.json` 与热重载）；不连 compute-160、不覆盖 `%APPDATA%`、不改已发布 tag/Release；
- 本机验证只用 Windows 假 cgroup 树 + Git Bash 脚本实跑（fake systemctl）+ 本地 fake 节点 API 截图；
  真实 systemd/linger/cgroup 留待真实 Linux 机验证。

## 验收

1. `dotnet test` 全绿（App/Core/Node `-warnaserror`），13 条新注毒全部 killed；
2. 临时数据目录验证：`mempilot config/health/logs --json`、fake cgroup 树 doctor 新检查、JSONL/运行日志轮转；
3. Git Bash 实跑安装/升级（含回滚）/卸载（保留与 purge）脚本；
4. 节点页 zh/en 健康卡截图可用、旧节点回退与失败清空正确、15 可见页不变；
5. 文档/版本/i18n/数据字典/路线图/CHANGELOG/README 同步；发布回执补入 `docs/RELEASE-READINESS.md`。

## 实施记录

- 测试：`dotnet test` **2260 passed**（+50：新增 `NodeConfigTests` / `NodeLogRotationTests` /
  `NodeHealthTests` / `NodeInstallScriptTests`，扩展 `NodeCliCommandTests` / `NodeWebTests` /
  `NodeClientAndPageTests` / `UiStructureTests`）；`python -m unittest discover -s tools/tests -p "test_*.py"`
  **38 passed**；PS 5.1 冒烟通过；App/Node Release `-warnaserror` 0 警告；`check-version-identity -Candidate 0.95.0` 通过。
- 注毒：13 条全部 killed：`node-config-cli-override`、`node-config-reload-keep-last-good`、
  `node-nodeconfig-reload-keep-last-good`、`node-log-rotate-size`、`node-log-max-files`、`node-jsonl-rotate`、
  `node-health-stale-threshold`、`node-health-degraded-threshold`、`node-api-health-daemon-field`、
  `node-health-exit-code`、`node-doctor-heartbeat-check`、`node-page-health-binding`、`node-install-units`。
- 截图 zh/en：新增 `docs/screenshots/{zh,en}/node-health.png`（0.95.0 Release 构建 + 临时数据目录
  `.test-tmp/v095-shot-{zh,en}` + 本地回环假节点 API `127.0.0.1:52795`：2 个托管 scope、会话、趋势、策略事件、
  健康心跳 PID 4821/运行 2h 15m/上次异常退出 1 次；未连真实节点、未触碰 `%APPDATA%`；拍摄时停止开发构建并
  重启本机已安装 0.94.0 `--minimized`；发布后本机已替换为 0.95.0）。
- 偏差/发现：
  - **真机截图暴露基线 XAML 缺陷**：节点页 scope 行 `<Run Text="{Binding Group}"/>` 等 6 处绑定只读
    `NodeScopeRow` 属性，而 `Run.Text` 默认 TwoWay 绑定 → 有 scope 数据时抛 `XamlParseException`（此前
    没有节点页截图/真机覆盖，单测只查 XAML 文本）。已全部改为 `Mode=OneWay` 并在 `UiStructureTests` 加闭合断言；
  - `FileRotation.EnumerateWithRotations` 初版用 `Directory.EnumerateFiles(dir, name + ".*")`，Windows 通配符
    会匹配基文件导致后缀切片越界、异常被 catch 吞掉返回空列表（既有会话读取全挂）→ 改为遍历目录按前缀精确
    判断 + 长度校验；
  - GitHub CI 仅 windows-latest：脚本测试在 Git Bash 下用临时目录 + fake `systemctl` 实跑（`--allow-non-linux`），
    真实 systemd/linger/cgroup 未验证。
- 仍遗留：真实 Linux 主机（compute-160 未更新、未连接）上的 systemd/linger/cgroup 安装/升级/卸载与心跳验证；
  其余 Windows/租约遗留同 v0.94.0。

## 发布记录（2026-12-26）

- 提交：`856d6ab`（feat：含 Run.Text OneWay 修复）、`6cbf5d9`（docs/截图）、`a5e1082`（fix：发布 job 精简 PATH
  优先 Git Bash）、`23aa5f3`（fix：NetworkHardeningTests 串行化）；tag `v0.95.0` → `23aa5f3`。
- 证据：`EV-20261226-004`（default 链 pass，2260 tests，绑定 `23aa5f3`，工作树干净）。
- 审批 `AR-20261226-0004-8019`（负责人看板点击）→ job `J-20261226-000206-3969` **succeeded**（exit 0，约 297 s）；
  CI `51896744733` success；release workflow `51897273988` success；winget workflow `51897713774` success
  （未配 `WINGET_TOKEN` 按设计跳过提交）；`verify-release.ps1 -Version v0.95.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` 通过；`check-winget-manifest.ps1 -Version v0.95.0` 通过。
- 两次失败（均非功能问题，按 SOP abandon 后重走，生命周期归档 `abandoned-0.95.0-*.json`）：
  - `J-20261226-000204-7195`：发布 job 精简 PATH 命中 `C:\Windows\System32\bash.exe`（WSL 占位）导致
    `NodeInstallScriptTests` 9 例失败 → `a5e1082` 优先 Git 安装路径、跳过 System32/WindowsApps 占位并用精简 PATH 复现验证；
  - `J-20261226-000205-8299`：既有并行竞态 `NetworkHardeningTests`（静态缓存 `_cachePath`）与 `MainViewModel`
    构造里的 `OnlineLookupService.LoadCache` 交错 → `23aa5f3` 独立 `DisableParallelization` 集合。
- 资产：setup 60,488,811 `1b712bd2…358a8a`；portable 1,260,745 `217f4966…b465975`；win-x64 65,565,047
  `179b0838…0ef6e1`；linux-x64 39,368,754 `1e684791…78d7cc4`；SHA256SUMS 377 `caa72a27…d4a4f96`；manifest 0.95.0
  与 scoop 已更新；本机替换为 0.95.0（备份 `MemPilot.exe.0.94.0.bak`，sha 与 release 一致，`--version`=0.95.0，
  `--minimized` 运行中，crash.log 无新增）。
