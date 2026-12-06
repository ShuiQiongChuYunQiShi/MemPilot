# MemPilot 中文说明

<p align="center">
  <b>中文</b> ｜ <a href="../README.md">English</a>
</p>

> 界面为**中英双语**（设置 → 界面语言，运行时切换，无需重启）。
>
> 当前版本 **v0.40**（0.40.2 为保护证据 + 计划任务解析修复）：便携包 `~632 KB`（需 .NET 10 Desktop Runtime），自包含单文件 62 MB。

MemPilot 是 Windows 常驻内存与进程领航员，面向「并行开发 + 游戏 + AI 生图/生视频」混合场景：
识别每个进程的真实身份，判定谁真正未使用，**按进程**腾内存/回收内存——让 ComfyUI 拿到它需要的
内存，而不把你的 IDE、浏览器、游戏当代价。

核心立场：**清缓存和降提交是两件事，我们两件都做，但界面分开、风险分级**。
standby list 本来就是"可用"内存，游戏纹理和文件缓存驻留其中——全量 purge 只会让游戏重新读盘，
**而且不降提交**。因此清缓存（清备用列表 / 刷文件缓存 / 压缩工作集）在「清缓存与工作集」页
显式提供：需管理员权限、逐项勾选、结果如实标注"仅物理占用，不降提交"。

<p align="center">
  <img src="screenshots/zh/home.png" width="760" alt="MemPilot 主界面（中文）" />
</p>

## 为什么不是又一个内存清理器

11 天 1,839 个采样实测：**这台机器真正紧张的指标是提交（commit），不是物理内存**——
提交峰值 73.3 GB vs 物理仅 31.7 GB，11.2% 的时间提交余量 <10%。清 standby list 不降提交，
这就是"清了 3 GB 却照样 OOM"的原因。所以 MemPilot 把提交当一等公民：
提交告急时唯一真正有效的动作（优雅关闭闲置后台）由你逐次确认；其余动作只针对物理内存，
并且**在结果里明确写出"不降提交"**——不拿"释放 2 GB"冒充"下次不会 OOM"。

## 下载

| 渠道 | 文件 | 体积 | 需要 |
|---|---|---|---|
| **便携版（推荐）** | `MemPilot-<ver>-portable.zip` | **~600 KB zip** | [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0) |
| 自包含 | `MemPilot-<ver>-win-x64.exe` | ~62 MB | 无需额外运行时 |

两个都在 [Releases](https://github.com/ShuiQiongChuYunQiShi/MemPilot/releases/latest)。
每个 release 附 `SHA256SUMS.txt`，运行前先校验：

```powershell
(Get-FileHash .\MemPilot-<ver>-win-x64.exe -Algorithm SHA256).Hash.ToLower()
Get-Content .\SHA256SUMS.txt
# 两个值必须一致
```

Release 文件**未签名**——SmartScreen 或杀软首次运行会提示，这是新项目的常态，不代表文件损坏。

## 60 秒试一下

1. 解压便携版，双击 `MemPilot.exe`（托盘图标出现，不弹窗）。
2. 主页看三个数字：**可用物理 / 提交余量 / 进程数**。
3. 点「立即腾内存」——只压缩低负载后台的工作集，不结束任何进程。
4. 打开进程页，按「证据分」排序，看每个进程被判为什么、为什么。

## 给外部程序取数（`--metrics --json`，v0.32.0）

码头（wharf）等外部工具需要一个**标准、只读**的机器状态快照。一条命令拿全：

```
MemPilot.exe --metrics --json [--pretty] [--top N]
```

- 一次性输出后退出；**无 GUI、无管理员、可在 GUI 已运行时并发执行**
- stdout **只有 JSON**，日志/横幅一律不进；错误只写 stderr
- 退出码：`0` 成功 / `1` 采集失败 / `2` 参数错误
- `--top N`：进程条数，默认 20，`0` = 全部，上限 500

```json
{
  "schemaVersion": 1,
  "ts": "2026-12-03T04:50:29.4958886Z",
  "version": "0.34.0",
  "memory": {
    "totalBytes": 34028793856, "availableBytes": 5253791744,
    "commitBytes": 38017716224, "commitLimitBytes": 67314790400,
    "availableGb": 4.89, "commitFreePct": 43.5
  },
  "gpu": {
    "available": true, "usedBytes": 2250489856,
    "totalBytes": 17103323136, "freeBytes": 14852833280,
    "source": "pdh-adapter",
    "processes": [{ "pid": 2160, "name": "dwm", "dedicatedBytes": 454406144,
                    "sharedBytes": 16187392, "percent": 2.7 }]
  },
  "processes": [{
    "pid": 9836, "name": "ZCode", "path": "C:\\Program Files\\ZCode\\ZCode.exe",
    "rssMb": 928.9, "privateRssMb": 823.0,
    "category": "ThirdPartyApp", "workload": "Unknown",
    "isProtected": false, "accessDenied": false
  }],
  "truncated": { "processes": true, "gpuProcesses": true }
}
```

契约要点：

- **不可用一律 `null`，绝不写 0 冒充**——写 0 会让下游把"读不到显存"当成"显存全空"
- `category` 是 `ProcessCategory` 的**枚举名字符串**，不是数字
- `schemaVersion` 是独立常量（当前 `1`），与应用版本演进节奏无关
- 只读保证：不构造 `UsageRecorder`/`GpuRecorder`/`GpuMonitor`（它们会写 JSONL），
  程序清单用只读加载，不写任何文件

## 让 agent 直接用（MCP）

MemPilot 内置一个极简 MCP server（stdio 传输），agent 不写任何 HTTP 就能查内存、申请租约。
在你的 MCP 客户端里加：

```json
{
  "mcpServers": {
    "mempilot": {
      "command": "C:\\Program Files\\MemPilot\\MemPilot.exe",
      "args": ["--mcp"]
    }
  }
}
```

路径换成你自己的 `MemPilot.exe` 位置。等 winget 包被收录后（**目前尚未提交**），
portable 安装会把 `mempilot` 放进 PATH，那里写 `"command": "mempilot"` 也可以。

只有三个 tool——每多一个，模型选错的概率就多一分：

| Tool | 作用 |
|---|---|
| `mem_status` | 内存状态、`capabilities`（`lease` / `lease.plan`）、`limits` |
| `mem_plan` | **零动作**预演：实时可用、上界预估、**将会**被挂起的进程、以及被安全边界挡掉多少（附原因） |
| `mem_lease` | acquire（返回**实测**腾出量）/ release / renew |

这个 server 只当**客户端**：它把请求转发给 127.0.0.1 的租约 API。租约账本必须留在
唯一那个长驻进程里——第二个进程自带账本，就是"进程被挂起、没人负责恢复"的老路。
MemPilot 没在跑或租约 API 没开时，tool 会返回一条说清"该去哪里打开"的错误。

`mem_lease` 支持 `waitSeconds`（0–120）：若已有活跃租约，按服务端建议的退避
（`retryAfterSeconds`，封顶 10 秒）重试，直到空出或等待超时，两种情况都会报出当前持有者。
重试放在 MCP 客户端而不是服务端——服务端长轮询会留下"授予了但客户端已断开"的僵尸租约。

`mem_plan` 不做任何动作：读上一次进程快照、返回预估。`projectionBasis` 说明这个数字怎么来的——
`hard-upper-bound`（当前 + 将会挂起进程的私有提交）或 `current-only`（下界，soft 的回收量不可预测）。
`samplingWarm=false` 时说明 CPU/IO 还没有基线（刚启动），此时"看起来都忙"是假象，约 30 秒后重试。

可选的 skill 文件——让 agent 知道**什么时候该用**，而不只是"有这个东西"：

```powershell
# [CC]：安装 skill
Copy-Item -Recurse skills\mempilot $env:USERPROFILE\.claude\skills\mempilot
# Codex / ZCode：把片段粘进项目的 AGENTS.md
Get-Content docs\agents\mempilot-agents-snippet.md
```

### 或者直接把命令包起来

如果任务就是一条命令行（agent 起任务时最常见的样子），把它包起来：

```powershell
mempilot lease run --gb 16 -- python gen.py
```

它会 plan → 申请 → 跑子进程 → 子进程退出时归还（失败与 Ctrl+C 同样归还）。
`--policy hard` 同时挂起闲置后台，`--dry-run` 只打印计划不申请，`--wait 60` 在别人占用时排队。
退出码：子进程码透传 / `2` 用法错误 / `3` 不可用 / `4` 冲突 / `130` Ctrl+C。

（等 winget 包被收录后 `mempilot` 才会在 PATH 里；在那之前直接用 `MemPilot.exe`。）

## 核心能力

### 1. 先分类，再动手
精确名规则 + 路径片段 + **WinVerifyTrust 签名验证后的发布者规则**（自签证书冒充
"Microsoft" 骗不过）+ Steam 库解析 + 程序清单证据。未识别（Unknown）**永不自动处置**。

v0.31.0 修掉了一个从签名验证上线起就存在的 bug：验证用的是**驱动**验证策略而不是文件策略，
对所有用户态 exe 返回 `CERT_E_UNTRUSTEDROOT`（连 `svchost.exe` 都如此），导致签名永远读不到。
修复后本机实测 289/389 个进程能读到签名。

### 2. 诚实的"未使用"判定
最小存活期（默认 120 秒）+ 连续 N 轮空闲观察 + 无窗口 + 低 CPU/IO + **无音频活动**
（WASAPI 峰值检测——后台放歌的进程不算未使用）。空闲状态按 `(pid, startTime)` 累计，
PID 复用不会污染。

### 3. 动作阶梯，永不跳级
L1 回收工作集 → L2 挂起（原子、可恢复）→ L3 优雅关闭（需确认）→ L4 强制结束（**永不自动**，
人工双确认）。自动路径只到 L1/L2。

v0.30.0 起所有处置入口收敛到**单一安全网关**（`DisposalGuard`）。此前每个入口各写一份排除
列表，修一份漏三份——2026-11-30 打游戏时压缩了 91 个进程导致断网，就是这么来的。

### 4. 决策可解释、可导出
每个自动决定——切了什么模式、执行/跳过了谁、**哪条守卫拦下的**——写入 `decisions.json`
（5,000 条，按 Kind 分桶保护重要记录）。没有管理员权限时日志写「跳过：需要管理员」，
而不是假装成功。决策日志页支持**按 Kind 筛选**与 **CSV/JSON 导出**；原因带稳定 code，
界面与导出按当前语言渲染（旧记录回退原文）。

### 5. 租约 API——像申请锁一样申请内存
AI 任务开跑前申请、结束后归还；返回**实测达成量**而非承诺量。详见
[LEASE-API.md](LEASE-API.md)。默认关闭，设置页打开。

`409` 冲突会带当前持有者与建议退避时间；长任务可 `renew` 延长（不重置"内存被侵蚀"的告警）。
挂起代理/VPN 内核（`FlClashCore`、`tailscaled`、`mihomo`、`sing-box` 等）会切断**全部**网络
（包括调用方自己的 LLM API 连接），所以有一份默认排除名单。

### 6. 垃圾进程识别（v0.28 起四轴证据，v0.31 接入决策）
不是"名字在黑名单里就算垃圾"。四个独立证据轴——**身份 / 行为 / 关系 / 生命周期**：

- **身份**：签名主体命中已知捆绑推广厂商、文件自述为更新器、安装路径特征
- **行为**：行为账本里的无窗口占比、空闲占比、是否真的在干活（CPU/IO/网络）
- **关系**：父进程是否已退出、是否登记为开机自启**且今天从未使用**
- **生命周期**：驻留时长、CPU 时间占比、内存是否持续增长

判定纪律（借鉴 download-guard）：

- **数据不足记 Unknown，不记 Pass**——"没观测过"不等于"没问题"
- **同一轴的信号取最大值，不同轴求和**——同一件事记三遍不会变成三件事
- **判红必须有 Tier A/B 的结构性证据**——"名字含 helper"这类推断只能加分，不能是支柱
- **已验证正常后台硬判绿**——系统组件与驱动配套直接 Pass，不再反复评估
- **数据不完备时必须 Unknown**（v0.38.0：一致性矩阵发现身份轴曾在数据不完备时仍判
  Fail，已修——这正是"轴说它有罪，但这个轴的数据是缺的"那类矛盾）
- **每条判据 ID 都有契约测试**（v0.38.0，15 条信号 ID 各一个用例 + 源码交叉自检）

关于"准不准"，本项目采用 download-guard 的统计纪律——**样本不够就不许宣称误报率**：

| 目标误报率 | 观测 0 误报时所需最小已标注样本 |
|---|---|
| ≤5%（黄级） | 60（精确约 73） |
| **≤1%（红级）** | **400** |

当前阈值（红 60 / 黄 25）是**先验值、未经语料标定**；已标注样本远未达标，
所以正确的说法是「样本内未发现误报，样本量不足以估计误报率」。
每次判红都会落进 `junk-corpus.jsonl` 供将来标定，`mempilot corpus stats` 可查当前够不够。
详见 [JUNK-CALIBRATION.md](JUNK-CALIBRATION.md)。

本机实测（v0.31.0）：在 389 个进程里判红 6 个（WPS / 微信输入法 ×3 / 阿里保护 / 罗技更新器），
人工复核后**这 6 个都是对的**；判绿 30 个。

> **v0.38.0 更正：此前这里写"零误报"，那是统计幻觉。**
> 样本量 n=6、观测 0 误报时，按 Wilson 95% 置信上界，真实误报率**最高可能到约 39%**——
> "这 6 个都对"是事实，"零误报"不是。
>
> 按 download-guard 的标定纪律：要宣称红级误报率 ≤1% 需要 **n≥400** 个已标注样本；
> 要宣称黄级 ≤5% 需要 **n≥60**。我们当前远未达到，所以这里的正确说法是
> 「**样本内未发现误报，样本量不足以估计误报率**」。
> 阈值 60/25 也因此标注为**先验值、未经语料标定**（见 [JUNK-CALIBRATION.md](JUNK-CALIBRATION.md)）。

每天最多一次：主页给一张卡——挂起 2 小时 / 挂起 8 小时（到期自动恢复）/ 结束（走确认流程）/ 忽略。
你的选择会被学习：反复忽略同一个进程，下次提示间隔从 7 天升到 30 天再到 90 天；
**永不自动加白名单**。

### 7. 长驻未用建议（v0.21.0，默认关闭）
跑满 8 小时、今天零活动、私有提交 ≥512MB 的非垃圾进程（如厂商服务）——**只建议挂起**，
不提供结束。与垃圾建议共用学习冷却，每天最多一张卡。

### 8. WSL 常驻提示（v0.22.0，默认开启）
`vmmemWSL` 占用 ≥2GB 且今天没有 WSL 活动时，主页提示可 `wsl --shutdown`
（只提供复制命令，**绝不自动执行**）。`vmmem` 一族永久排除在压缩/挂起/make-room 之外。

### 9. 显存观测与 AI 会话识别
逐进程专用/共享显存（PDH）+ 30 秒采样（高位期自动降到 15 秒）+ AI 会话识别（N-of-M 滞回，
单点回落不劈断会话）。谁吃了 15 GB 显存、吃了多久，事后可查。

v0.31.0 修了两处：阈值按显存总量归一（`max(8GB, 总量×50%)`，17 GB 显卡 → 8.5 GB），
且**主导进程是游戏/反作弊时不算 AI 会话**。此前 DeltaForce 稳定占 8.0–8.6 GB 正好撞上
8 GB 阈值，129 次「AI 会话开始」里 9 次是游戏。

**v0.37.0（核心修复）：通过 `python.exe` 启动的 AI 任务终于能被认出来了。**

此前 `python`/`pythonw` 在开发工具名单里，而开发工具判定**先于** AI 判定——于是所有用
python 启动的 ComfyUI / SD WebUI / InvokeAI 都被标成"开发工具"。代码里甚至有注释承认
这个妥协：*"python 跑扩散模型不会被分类识别，但会触发显存会话"*——显存信号是补丁，
身份识别才是正解。

现在分类器读**命令行**（本来就采集了，只是只用于显示）：

- 命令行点名了已知框架（comfyui / stable-diffusion / sd-webui / automatic1111 / invokeai /
  fooocus / koboldcpp / llama-server …）→ **强证据，单独定案**
- 否则对通用解释器（python/node/java）加权：模型目录 +30、显存 ≥2GB +30、真在干活 +20，
  阈值 60，且必须有一条结构性证据——"忙"不能单独定案
- 非 AI 脚本特征（`-m pip`、`pytest`、`manage.py`、`jupyter`、`flask` …）直接否决 AI 路径

真机验证：41 个解释器进程（node/java/python/pythonw）全部保持 `DevTool`，没有任何一个
在无证据的情况下被提升为 AI。

连带修好的：场景打分的 AI 信号此前永远为 0；AI 会话日志只记 `python` 看不出在跑什么
（现在记 `ComfyUI (python)`）；Trim 保护此前靠"工作用途"意外兜底，现在靠 AI 身份。

同时补齐**AI 生成态的处置收紧**（与游戏态对称）：跑扩散模型时 CPU 常常很低（在等 GPU），
恰好落进"看起来没在干活"的区间，压它的工作集会让模型/张量从页面文件重新读回。
现在 AI 活跃时同样只允许最保守的 L1，且要求无窗口 + CPU<1% + IO<256KB/s。

顺带说明：`ffmpeg` 已从 AI 名单移除——它是通用转码工具，OBS 录制、格式转换都在用，
按名字判成 AI 会污染会话与场景打分。

### 10. 提交兜底（v0.13 起三级）
提交告急时：清备用列表 → （失败或不达标）**立即**安全子集压缩 → 低可用兜底
（可用 <3GB 或提交余量 <10% 直接触发，10 分钟去重）→ 可选 L3（非模态确认卡）。

低可用兜底分三档：`<1.5 GB` 全量压缩（OOM 比短时读回更糟）；`1.5–3 GB` 只压最大的 20 个
再问是否继续；压完只换来几百 MB 且仍紧张时，直接提示"该减负了"而不是继续问。
**游戏运行中另有收紧档**：只压无窗口、CPU<1%、IO<256KB/s 的纯后台，上限 5 个。

**v0.37.0：清备用列表不再当提交兜底的第一动作。**

`PurgeStandby` 只搬动物理页，**不降提交**——提交告急时先做它纯属浪费。近两周实测：

| 动作 | 次数 | 中位收益 |
|---|---|---|
| 清备用列表 | 13 | **−102 MB**（负数） |
| 安全子集压缩 | 113 | **+522 MB** |

现在按触发原因分流：提交压力直接走压缩；物理内存低而提交健康时才用清备用列表。
并且记住上次收益——零/负收益下次直接跳过，执行成功但一点没释放也立即升级压缩，不再
白白占用 2 分钟复查窗口。清备用列表在它唯一有价值的场景（物理内存低、提交健康）保持原样。

### 11. 定时内存整理（v0.31.0 起真正生效）
设置页可开「定时系统内存整理」：按周期或低内存触发，动作只有一件——清**低优先级备用列表**。
这是唯一零副作用的整理动作（不 trim 任何进程工作集，不产生软缺页），与提交兜底分工明确。

> 历史说明：这个开关（`AutoOptimize*`）在 v0.10.0 就被摘掉了实现但字段留在配置里，
> 结果是"复选框点了没反应"。v0.31.0 补齐了实现。

## 我们自己也吃内存——这是实话

一个"帮你省内存"的工具自己占 **约 140 MB 私有内存**，这事得说清楚。

| 指标 | 值 |
|---|---|
| 工作集（任务管理器看到的） | ~213 MB |
| **私有**（真正独占） | **~140 MB** |
| 其中托管堆（我们自己的对象） | 27–37 MB |
| 其余非托管 | ~110 MB（.NET 运行时 + WPF 的 D3D 表面 + DLL 私有页） |

v0.39.0 做了能做的优化（删死字段、去重复查询、显式释放句柄），同条件对照降了 8MB，
枚举耗时从 ~260ms 降到 **129–137ms**。

**降不到 80MB，因为托管堆只有 30MB。** 其余是 .NET 与 WPF 的固有开销——除非卸载主窗口
或换 UI 技术栈（重写级别），否则砍不动。三次实验（GC 省内存旋钮反而增加 11MB、
软件渲染无差别、最小化不降私有）的完整数据见 [MEMORY-FOOTPRINT.md](MEMORY-FOOTPRINT.md)。

作为参照：`msedgewebview2` 45MB（功能简单得多）、`explorer` 237MB、`dwm` 420MB。

## 代理 / VPN 内核永不自动压缩（0.40.1 P0 修复）

**教训**：曾经有一段时间，MemPilot 会压缩你的代理内核（FlClash / Clash / mihomo /
tailscaled 等），导致**网络卡顿甚至断连**——尤其实时对战游戏会直接掉线。

自己的审计日志留下了 6 次记录：

```
2026-12-02 04:07  L1TrimAll  压缩: ..., FlClashCore×2, FlClash, ..., tailscaled, ...
2026-12-02 12:16  L1TrimAll  压缩: ..., FlClashCore×2, tailscaled×2, ...
2026-12-03 01:44 / 02:01 / 02:28 / 04:30  同上
```

**机理**：压缩把代理内核的工作集换出到页面文件 → 它处理网络包时要读回 →
请求堆积 → 表现为"网络卡了一下"。浏览器有重试能掩盖，游戏丢几个包就掉线。

**根因**：排除名单只存在于硬租约路径，而所有处置入口都走 `DisposalGuard`——
那里没有网络基础设施判断，于是代理内核（无窗口 + 空闲 + 第三方应用）
完美符合"可以压缩"的画像，每次都被选中。

**现在**：37 个代理/VPN/隧道/虚拟网卡进程名在 `DisposalGuard` 里被硬拦，
**任何自动路径都不能压缩它们**。手动点「结束」仍可越过（那是明确的人工意图）。

## 保护必须有可信证据（0.40.2 P0 修复）

**教训**：曾经，只要进程的签名主体里出现 "Norton"，MemPilot 就把它当成杀软并永久保护。
这等于允许任意 exe 伪造签名自称杀软，从而**永久免疫全部处置路径**。
（已实测复现：临时目录里的 `evil.exe` + `Subject="CN=Norton"` → `SecuritySoftware + Protected`。）

**根因**：同一个 `SignatureSubject` 字段，两侧标准不一致——
处置侧的发布者规则要求 `SignatureVerified`（严），保护侧只做字符串包含（松）。
而签名验证在**链验证失败时也会填 Subject**（为了让垃圾证据的身份轴能工作），
所以"Subject 里有 Norton"只证明"文件带签名"，不证明"签名可信"。

**现在**：

1. **保护**统一走 `ProtectionEvidence.Grant`，未验证签名一律不授予保护；
2. **分类同时降级**——`DisposalGuard` 对 `SecuritySoftware` 是硬拒绝，
   只去掉保护标记而保留分类，冒充者照样免疫。未验证的落到 `Unknown`
   （原因 `security_software_unverified`），不再显示为受保护软件；
3. 每处保护都记录**依据**（`ProtectionBasis`），日志与 UI 可以区分
   「系统强制」「用户名单」「反作弊」「签名验证的杀软」；
4. 源码守卫断言 `ClassificationEngine` 里不存在裸 `IsProtected = true`，
   第九处不可能悄悄再挖一个洞。

同一版本还修了两个同源问题：

- **标记用途不再覆盖分类**。旧模型里 `ReportedCategory` 是非空枚举、默认 `Unknown`，
  于是「标记用途=工作」会顺带把进程判成未识别。现在可空，`null` = 不改分类。
- **计划任务识别从上线起就是失效的**。`schtasks /fo CSV /nh` 只有 3 列，
  旧代码按 5 列解析，把「下次运行时间」当成了可执行路径。
  现改为按列名解析，见 [EXTERNAL-OUTPUT-PARSING.md](EXTERNAL-OUTPUT-PARSING.md)。

## 今天用过的应用不会被自动压缩（0.40.2）

微信、ZCode、Chrome 关掉主窗口后仍然常驻：无窗口、CPU 近 0、IO 近 0——
在判定链眼里是完美的压缩候选。压完之后你切回窗口，页面要从页面文件读回，表现为卡一下。

**现在**多了一问：「你**今天**还打算用它吗？」
数据来自行为账本的真实使用记录（弹窗不算），按本地日界。
这条属**偏好性**拒绝：你手动点「压缩」仍然可以越过，但任何自动路径都不能碰。

## 自己验证，别信我们

内存工具这个品类被"RAM booster"污染得很严重。所以这里提供**任何人都能跑**的验证手段，
测量全部走 Windows 自己的计数器，MemPilot 只作被测对象，不给自己打分。

### 跑 benchmark

```powershell
dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release
pwsh tools/benchmark.ps1 -Action trim -Repeat 3 -IntervalSec 10
```

逐次打印物理可用与 commit 的变化量并给出结论。**数据撑不起结论时它输出「无结论」，
不会凑一个好看的数**——判定规则与已知限制见 [BENCHMARK.md](BENCHMARK.md)。

> 这个脚本抓到过一个真问题：用 `Win32_OperatingSystem.FreeVirtualMemory` 推 commit，
> 会让"清缓存"看起来**降低了 commit**——因为释放物理页同时也会释放虚拟地址空间。
> 权威口径是 `\Memory\Committed Bytes`。同一操作，错口径读作 `−0.76 GB`，对口径读作 `+0.38 GB`。

### 导出可审计报告

```powershell
mempilot audit export --out report.md      # 或 --format json
```

按原因聚合、进程排行、实际处置与内存变化、完整未过滤时间线。
**拒绝类原因在数量上多于实际动作是设计使然**——那是安全边界在生效。
只读：除 `--out` 指定的文件外不写任何东西，不联网。

## 安全模型

| 防线 | 行为 |
|---|---|
| 分类保护 | 系统关键/安全软件/反作弊/驱动/服务/启动项 永不候选 |
| Unknown 豁免 | 未识别进程永不自动处置 |
| 前台/音频豁免 | 前台、全屏、正在发声的进程永不触碰 |
| 游戏态收紧 | 游戏运行时只压无窗口/CPU<1%/IO<256KB/s 的纯后台 |
| 租约调用方豁免 | 申请方及其子树永不处置（硬不变式） |
| 生长迟滞 | 上次压完没涨回 8 MB 就不再重复压 |
| PID 复用复检 | 每次状态变更前按 `(pid, startTime)` 复核 |
| L4 双确认 | 强制结束只能人工、两次确认 |
| 诚实日志 | 权限缺失记「跳过」，失败记「失败 + 原因」 |

这些规则全部在 `DisposalGuard` 一个纯函数里实现，所有处置入口都必须经过它。
源码守卫测试逐调用点断言"每个 `Execute` 都传了网关上下文"，漏传是编译错误。

## 工程

- **测试**：835 条（`dotnet test`）。含行为测试与源码守卫两类——后者断言"导致事故的写法不能回来"。
- **决策日志**：`decisions.json` 按 Kind 分桶，重要记录（租约/AI 会话/提交兜底）永不因噪声被挤掉。
- **审计日志**：每次处置记录目标进程名，可追溯"压了谁"。
- **构建可复现**：`packages.lock.json` 入库，CI 用 locked-mode。

## 构建

```bash
git clone https://github.com/ShuiQiongChuYunQiShi/MemPilot.git
cd MemPilot
dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release
dotnet test  tests/MemPilot.Tests/MemPilot.Tests.csproj
```

无 `.sln`（有意为之），命令显式指定 csproj。需要 .NET 10 SDK + Windows 10/11。
**构建前先退出正在运行的 MemPilot**——托盘会锁住 `MemPilot.Core.dll`。

## 已知边界

- 提权进程的内存/命令行读取受限（已标记，不影响分类）
- 混合显卡笔记本：适配器用量按 LUID 匹配，匹配不上显示"不可用"而非猜测
- `EmptyWorkingSet` 没有反向 API：压完的页面只能等进程再次访问才回来（软缺页约 175 μs/MB）
- 关闭显存采样时"AI 会话结束"的收尾逻辑只在关闭那一刻走一次，正常使用走不到该路径
- 无内核驱动，看不到被保护进程的真实占用

## 许可

[Apache-2.0](../LICENSE)。第三方组件见 [NOTICE](../NOTICE)。
