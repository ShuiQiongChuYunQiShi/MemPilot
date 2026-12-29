# 计划 E：20 项目默认租约切换与全项目核验

> 状态：✅ 完成并随 v0.101.0 统一发布（2026-12-28，19 项目本地提交 + 全项目核验 + 笔记本 L2 通过）。
> 依据：负责人 2026-12-28 批准的 v0.98 后专项窗口多计划工作流（计划 E），承接计划 A/B/C/D。

## 1. 执行范围与顺序

按已批准顺序逐项目执行，只修改 `wharf.project.json` 与确有旧口径的项目文档，不覆盖他人 dirty 改动，不 push：

- **Wave1**：videoai → disk-clean → lookout
- **Wave2**：download-guard → model-hub → memorytool → todotool → guanlan → navigator → taiwei → hongyan → arkpress → dsh-superagent → jishi → yunti
- **Wave3（在跑项目最后，不停止/不重启，前后重测）**：lianghua → zhishiku → guiyi → im-bot → gpu-monitor

每项目验收：`manifest.load` 通过、`wharf test <id> --dry-run` 通过（yunti 蓝图无链返回既有 `E_NO_CHAINS` 如实记录）、`wharf res --json` 预算正确、exporter 临时文件 + 新版 `MemPilot.exe projects --source`（0.101.0，21 项目）读取正确、单项目本地提交。

## 2. 20 项目改动与提交汇总

| 项目 | 类型 | 预算 MB（旧 → 新） | `resources.lease` | 本地提交 | 备注 |
|---|---|---|---|---|---|
| videoai | job | 9216 → **21248** | default / 50 / serviceAttach **true** | `330e9e40` | 保留 `gpu {required:true,vramMb:13312,mode:"exclusive"}`；notes 补本地/算力机两路径；引擎单元需附着持有 GPU 租约故 serviceAttach=true |
| disk-clean | job | 1024 → **3840** | default / 50 / false | `98832ed` | 峰值 3009MB 留余量 |
| lookout | job | 2048 → **5632** | default / 50 / false | `999460e` | 明确 mini/火山远端 systemd 不在本机租约边界 |
| download-guard | job | 1024 → **1280** | default / 50 / false | `a27314c` | 峰值 1023MB 留余量 |
| model-hub | service | 512 → **12288** | default / 60 / true | `4d5a463` | 文档峰值 9.4GiB RAM/15GiB VRAM；notes 明确 20480 与 desktop 动态端口双口径，start_engine GPU 租约路径 |
| memorytool | job | 1024（不变） | default / 50 / false | — | `wharf.project.json` 被项目 `.gitignore` 忽略且从未跟踪；改动已落盘并验收，但不强行 `git add -f`；相关 exporter 改动提交 `3a1305c` |
| todotool | job | 1024（不变） | default / 50 / false | `653fc0a` | — |
| guanlan | service | 2048（不变） | default / 60 / true | `bfaf376` | 火山远端部署不在本机租约边界 |
| navigator | service | 6144（不变） | default / 60 / true | `f05c3fc5` | 工作区原有 `caps.prism` 改动未提交，不纳入本提交；仅按本机声明端口附着 observe-only；生产 tencent-49/152 不在本机租约边界 |
| taiwei | service | 4096（不变） | default / 60 / true | `285e076` | 不声明 units；仅 3000/3001 附着，docker 3100/3101 未声明；生产/远端边界不变 |
| hongyan | service | 512（不变） | default / 60 / true | `976cd9e` | 火山 systemd 不在本机租约边界 |
| arkpress | job | 512（不变） | default / 50 / false | `1a50e8e` | — |
| dsh-superagent | job | 2048（不变） | default / 50 / false | `f590e82` | `wharf.project.json` 此前未跟踪，本次首次纳入 git 跟踪；`.zcode/`、`AGENTS.md` 未动 |
| jishi | job | 1024（不变） | default / 50 / false | `2d98f4a` | 仅本机命令；mini 基础服务不在本机租约边界 |
| yunti | job | 1024（不变） | default / 50 / false | `87856cf` | 工作区原有 `caps.prism` 改动未提交，不纳入本提交；远端部署边界与蓝图 planned 状态不变；`test --dry-run` 返回既有 `E_NO_CHAINS` |
| lianghua | job | 2048 → **27904** | default / 50 / false | `ab35e4a` | 近 8 天峰值 22248MB；在跑项目未停止/未重启 |
| zhishiku | service | 256 → **2304** | default / 60 / true | `83b4d48` | 近 8 天峰值 1839MB；notes + `docs/operations.md` 明确 Ollama 外部共享进程仅 MemPilot 观测、不声明 GPU 租约；未停止/未重启 |
| guiyi | job | 512 → **1792** | default / 50 / false | `0e96ce3` | 近 8 天峰值 1317MB；未停止/未重启 |
| im-bot | service | 1024（不变） | default / 60 / true | `ba82efe` | 更新 `PLAN.md` 旧租约/GPU 段落为默认租约标准与 GpuLeaseStore 路径；未停止/未重启 relay |
| gpu-monitor | job | 1024（不变） | default / 50 / false | `5a36dca` | 远端只读监控不申请本地 GPU 租约 |

`memorytool` 的 `wharf.project.json` 改动说明：`.gitignore` 第 24 行忽略该文件且 `git ls-files` 无记录，故未强制纳入版本控制；文件本体已写入 `resources.lease: {mode:"default",priority:50,serviceAttach:false}` 和 notes，验收通过。`git status --short` 保持干净（忽略文件不显示）。

## 3. 预算调整依据

- 近 8 天历史峰值/预算偏差：lianghua 22,248MB/2,048、zhishiku 1,839/256、disk-clean 3,009/1,024、guiyi 1,317/512、lookout 4,323/2,048、videoai 16,879/9,216、download-guard 1,023/1,024；model-hub 文档本机峰值约 9.4GiB RAM/15GiB VRAM（历史 244MB 仅 dashboard）。
- 调整后全部项目均有 `resources.lease.mode="default"`：service 默认 priority 60/serviceAttach true，job 默认 priority 50/serviceAttach false（videoai 因长驻引擎需持有 GPU 租约显式 serviceAttach true）。
- 未给任何项目盲加 GPU 租约字段；videoai 的本地 GPU 需求仍由 units `launch.resource`（comfyui `vramMb=13312`/`gpuMode=exclusive`）承载，算力机路径由 `tela_remote.py` 显式开关走节点 `GpuLeaseStore`。zhishiku 的 Ollama 不声明 `resources.lease.gpuVramMb`，仅观测。

## 4. 专项文档同步

- videoai：清单 notes 明确本地（units → wharf 本地 `nvidia-smi` 显存准入 + MemPilot check/attach）与算力机（`tela_remote.py` → 节点本地 `GpuLeaseStore`，`--gpu-mode` 指定共享/独占）两路径。
- model-hub：清单 notes 明确 dashboard 固定 20480（`0.0.0.0`）与 desktop.exe 动态 127.0.0.1 端口双口径；`serviceAttach` 只按声明端口 20480 附着；算力机 `start_engine.sh` 显式开关走节点 GPU 租约。
- im-bot：`PLAN.md` 撞车保护 GPU/租约章节与“租约（已经能用）”整段更新为 v0.154.0 默认租约三态、`lease check/attach/release`、units check→attach→release、算力机 `GpuLeaseStore`，保留“绕过 wharf 直接起进程会绕过保护”的缺口说明。
- navigator/taiwei：清单 notes 明确本地声明端口附着与生产/远端边界；部署门禁与审批口径不变。
- zhishiku：清单 notes + `docs/operations.md` §7 明确 Ollama 为外部共享常驻进程，GPU 仅由 MemPilot 观测，不做项目级独占租约准入。
- 跨仓：MemPilot `docs/PROJECT-SOURCE{,.en}.md` 示例同步为 2304/60/serviceAttach true，与 exporter `--self/--extra` 字段一致；码头 `docs/ops-platform/05`/`03`/`CONTRACTS §15` 已在计划 D 同步实际实现。

## 5. 全项目切换核验

- 注册表 20/20 项目 `wharf.project.json` 均通过 `manifest.load` 且均声明 `resources.lease.mode="default"`，预算/优先级/serviceAttach 与目标表一致（程序化核验 `checked 20 bad 0`）。
- `wharf res --json` 显示各项目目标预算；20 项 `wharf test <id> --dry-run` 实跑：19 项 rc=0，yunti 因蓝图无 `test.chains` 返回既有 `E_NO_CHAINS`（rc=1）如实记录；memorytool 的 wharf.project.json 被 `.gitignore` 忽略但在加载时有效。
- exporter 临时文件输出 21 项目（registry 20 + 自托管 wharf），新版 `MemPilot.exe projects --source <tmp> --json --sample-ms 0`（0.101.0）返回 rc=0、`source.ok=true, projectCount=21, projects=21`，含 wharf/zhishiku，videoai 读出 `memoryBudgetMb=21248, vramBudgetMb=13312, priority=50, serviceAttach=true`。
- Wave3 五个在跑项目改造期间未执行任何停止/重启命令；改造后进程查询可见 zhishiku MCP×2、guiyi MCP×2、im-bot tray/supervisor 存活（lianghua、gpu-monitor 采样时处于 idle），未做任何停止/重启动作。

## 6. 笔记本 Windows 便携 L2 验证

- 环境与方法（2026-12-28，SQCYQS 笔记本）：临时目录 `%TEMP%\mp-l2-test` + 临时数据目录 `%TEMP%\mp-l2-test\data`，不安装、不加服务、不触碰真实 `%APPDATA%\MemPilot`；验证后整目录删除。
- 使用本地 0.101.0 便携单文件（`dotnet publish -r win-x64 --self-contained true -p:PublishSingleFile=true` 构建并复制），`--minimized` 启动；临时 config 仅开启 `LeaseApiEnabled`（监听 127.0.0.1:52717）。`/api/status` 返回 `version=0.101.0`。
- dummy：独立 `mpdummy.exe`（.NET 10，1536MB 私有内存 + 500ms 心跳文件），通过 WMI `Win32_Process.Create` 启动，脱离测试脚本进程树（避免被 requesterPid 的调用方子树硬不变式排除）。
- 等待超过 `MinProcessAgeSeconds=120`（实测约 125s）后调用 `/api/plan`（hard，`targetAvailableGb=free+0.5GB`）：`feasible=True`，`wouldSuspendCount=1`，`wouldSuspend=mpdummy:4156:1565MB`；脚本严格校验候选仅含 dummy 后才申请。
- `/api/lease` 返回 `id=f8231e144aee state=active policy=hard suspendedCount=1 suspended=mpdummy:4156:1565MB`。挂起后连续 3 秒心跳不变（`hbUnchangedAfter3s=True`，`hbAgeSec=6.25`，dummy 仍存活），证明 L2 实际冻结。
- `DELETE /api/lease/f8231e144aee` 返回 `state=released`、`suspended=4156:outcome=restored:restored=True`；等待 3+2 秒后心跳继续更新（`hbResumed=True`，dummy 存活，心跳索引从挂起前推进到 255）。
- 临时账本 `lease-ledger.jsonl` 存在且记录 `outcome=released verdict=shortfall`。
- 清理核对：`rootExists=False portListening=False mempilotProcs=0 dummyProcs=0 appdataUntouched=True`。
- 说明：先前尝试因 dummy 作为脚本子进程被 requester 子树排除（plan 只列出系统小进程）而中止未申请，以及心跳冻结基线取在租约返回前导致误判；最终用 WMI 脱离进程树、在 lease 返回后取基线复测通过，两次中止均未挂起任何系统进程。

## 7. 限制与未做项

- 已完成并随 v0.101.0 发布（2026-12-28，审批 `AR-20261228-0002-43aa` / job `J-20261228-000211-950c`）；
  相关提交已 push；后续按 `docs/ROADMAP-v0.102-plus.md`（自用优先）推进。
- memorytool 的 `wharf.project.json` 在 v0.104.0（D22）已改为入库跟踪（`.gitignore` 放行），
  包含 `resources.lease.mode=default` 等自用配置。
- navigator/yunti 清单中既有的 `caps.prism` 改动保持未提交状态；videoai/zhishiku 等项目的其余既有 dirty 改动全部保留未动。
- 本计划只改清单与文档/配置，未改项目业务代码；项目业务测试未逐项全量重跑（按要求仅跑清单、dry-run、res、exporter 与 MemPilot projects 验收）。
- 真实硬件项沿用计划 C 记录：WSL2/compute-160 已验证，真实 Linux NVIDIA 未验证；本计划不做内核驱动/GPU 硬显存配额/自动 L4 强杀。
