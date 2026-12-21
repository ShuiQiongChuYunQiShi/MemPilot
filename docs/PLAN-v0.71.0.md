# v0.71.0 实施计划：码头项目观测与评级（只读）

> 状态：✅ 已实现并随 v0.71.0 发布（2026-12-20；commit `1a1f160`，证据 `EV-20261220-001`，
> 1683 tests；审批 `AR-20261220-0003-b3cf` → job `J-20261220-000172-95d4` succeeded）。
> 2026-12-20。依据：`docs/retro-2026-12-20.md` 的实测缺口与用户批准的方向。
> 第一轮范围：只读观测 + 评级 + 可视化；不接租约、不做任何处置。

## 目标

让 MemPilot 能识别码头管理的项目（外部项目清单），按证据把进程归到项目，
观测每个项目的内存 / 显存 / CPU，给出可解释的评级，并提供 CLI 与界面。

## 契约：外部项目清单 JSON（schemaVersion 1）

```json
{
  "schemaVersion": 1,
  "generatedAt": "2026-12-20T08:00:00Z",
  "source": "wharf",
  "projects": [{
    "id": "zhishiku", "name": "zhishiku", "kind": "service",
    "root": "D:\\work\\zhishiku",
    "memoryBudgetMb": 256, "vramBudgetMb": null,
    "ports": [7801],
    "units": [{ "id": "server", "pids": [{ "pid": 1234, "startTime": "2026-12-20T08:00:00Z" }] }]
  }]
}
```

- 预算 MB = 1024×1024 bytes（与码头 `memBudgetMb`/`rssMb` 同口径，文档写出）。
- `root` / `ports` / `units` 可缺省；`ports` 只写本机声明端口（`host == "remote"` 不写入）。
- 未知字段忽略；缺省为 null/空；schemaVersion 不是 1 或解析失败如实报错，不崩溃。
- 生成器：`tools/wharf-projects-export.py`（只读 `~/.wharf/registry.json` + 各项目
  `wharf.project.json` + `~/.wharf/instances/<project>-*.json`），默认写
  `%APPDATA%\MemPilot\external-projects.json`。
- MemPilot 的默认来源：`AppConfig.ExternalProjectsPath`（设置页可配）→ 否则数据目录下
  `external-projects.json`；CLI 可用 `--source` 覆盖。详见 `docs/PROJECT-SOURCE.md`。

## 归属（`ExternalProjectLedger.Observe`，纯函数）

证据优先级（每条记录 Basis）：

1. `unit`：unit 实例 pid + startTime（UTC 容差 ≤2s，防 PID 复用；无 startTime 仅按 pid）
2. `port`：项目声明的本机端口 → 监听 PID（`GetExtendedTcpTable`，LISTEN）
3. `path`：可执行路径在 root 下（路径边界匹配）
4. `cmdline`：命令行含 root（斜杠/大小写归一 + 边界）
5. `tree`：父已归属则继承（子进程已有直接证据则以其为准）

一进程只归一个项目；未匹配进程不计入码头项目；不猜。

## 观测口径（不可用一律 null，不写 0）

| 指标 | 口径 |
|---|---|
| 内存（主） | `workingSetBytes`（对标码头 rssMb/budgetMb）；另出 `privateBytes` |
| 显存 | `GpuMemorySnapshot.ProcessDedicated` 按 pid 求和；GPU 不可用 → null |
| CPU | GUI 用 tick 的 `CpuPercent`；CLI 用 `UnusedDetector.SampleRates` 双采样（`--sample-ms`，默认 1000） |
| 进程 | `processCount` / `running`（匹配到进程数 > 0） |

## 评级（`ProjectRating.Evaluate`，纯函数，只读展示）

- 无进程 → `idle`；内存观测缺失或 `memoryBudgetMb` 缺失 → `unknown`
- `memoryRatio = workingSet / memoryBudget`；GPU 同理 `vramBudget`；取最差：
  `> 1.0 → over`，`≥ 0.7 → high`，否则 `ok`
- 输出 `level / memoryRatio / gpuRatio`（结构化，不拼中文）；CPU 只展示，不参与评级。

## CLI

`MemPilot.exe projects [--source <file>] [--json] [--pretty] [--sample-ms N] [--help]`

- 在单实例检查之前拦截；全只读（`ResolveDataDirReadOnly`、`ConfigStore(readOnly:true)`），不建目录/不写盘/不联网。
- JSON：`schemaVersion / ts / source{path,ok,projectCount,generatedAt,error} / machine / projects[]`
  （`observed`、`budget`、`rating`、`basis` 计数）；**不含命令行与进程路径**。
- exit：0 完成（清单缺失/不可读是 `source.ok=false`）；1 采集失败；2 参数错误。

## 可视化（WPF）

- 新页签「项目」（`Tag="projects"`，排在「进程」后）：来源状态 + 只读说明；每项目一行
  （名称、kind、评级徽章、内存 已用/预算/占比进度条、显存、CPU%、进程数、归属依据）；
  排序 over→high→ok→idle→unknown，再按内存降序；集合整体替换。
- 设置页新卡片「项目观测」：外部项目清单路径；`AppConfig.ExternalProjectsPath`。
- 资源键：`Strings.en.xaml` / `Strings.zh-CN.xaml`（ja/ko/de/ru 缺键回退英文）。

## 不做

自动租约/自动处置/挂起/压缩；加入保护名单或处置白名单；改 `--metrics` v1 或 `/api/*`；
改码头仓库；远端主机观测；历史趋势落盘；CPU 参与评级。

## 验收

- 17 个项目全部可识别；运行中的项目按证据归属与观测；缺值为 null；未运行为 idle。
- CLI JSON 与 UI 一致；全只读（运行前后数据目录无变化）。
- 全量 `dotnet test` 绿；`dotnet build -c Release -warnaserror` 0 警告；本地化/XAML 守卫通过。
- 导出脚本生成真实清单后 `MemPilot.exe projects --source <file> --json` 端到端通过。
