# Benchmark：如何自己验证 MemPilot 的主张

> 脚本：`tools/benchmark.ps1`　结果目录：`benchmarks/`（CSV，不提交到仓库）

## 为什么要有这个

内存工具这个品类被"RAM booster"污染得很厉害：清一下缓存、数字变好看、宣称"提速 50%"。
MemPilot 的核心主张如果只是 README 里的一段话，读者没有理由相信。

所以这里提供**任何人都能跑**的脚本，用 **Windows 自己的计数器**测量，MemPilot 只作为
被测对象，不参与测量。**跑不出结论时脚本会如实说"无结论"，不会凑一个好看的数。**

## 要验证的三条主张

| # | 主张 | 怎么看 |
|---|---|---|
| 1 | 清缓存（standby list / 工作集）只抬高**物理可用**，**commit 不动** | `-Action trim`，看两列的符号 |
| 2 | 只有关闭进程才能降低 commit | 对比 `-Action trim` 与手动关一个大进程 |
| 3 | 同类工具（memreduct / WinMemoryCleaner）同样只做到第 1 条 | 用它们的清理功能代替 `-Action`，其余不变 |

## 怎么跑

```powershell
# 0) 先构建（脚本会用 Release 产物，找不到回退 Debug）
dotnet build src/MemPilot.App/MemPilot.App.csproj -c Release

# 1) 基线：只采样，不做动作
pwsh tools/benchmark.ps1

# 2) 清低优先级 standby（最温和，不压工作集，无软缺页代价）
#    需要管理员：清缓存要 SeProfileSingleProcessPrivilege
pwsh tools/benchmark.ps1 -Action trim -Repeat 3 -IntervalSec 10

# 3) 全量缓存清理
pwsh tools/benchmark.ps1 -Action flush -Repeat 3

# 4) 对照组：用另一个工具的清理代替 MemPilot，标签区分
pwsh tools/benchmark.ps1 -Action none -Label "memreduct-after" -Repeat 3
```

结果写到 `benchmarks/bench-<时间戳>-<label>.csv`，列含义：

| 列 | 含义 | 来源 |
|---|---|---|
| `AvailBeforeGb` / `AvailAfterGb` | 物理可用内存 | `Win32_OperatingSystem.FreePhysicalMemory` |
| `CommitBeforeGb` / `CommitAfterGb` | **已提交字节**（committed bytes） | `\Memory\Committed Bytes` 性能计数器 |
| `CommitFreePct` | commit 余量百分比 | `\Memory\Commit Limit` 推导 |
| `StandbyBeforeGb` / `StandbyAfterGb` | 待机缓存（可回收部分） | `\Memory\Standby Cache Normal Priority Bytes` |

## 一个必须写下来的测量陷阱

**不要用 `Win32_OperatingSystem.FreeVirtualMemory` 推 commit。**

早期版本的脚本这么做了，结果是：清缓存后 `available +0.70 GB`、`commit -0.76 GB`——
两个数字几乎等量反向。看起来像"清缓存居然降低了 commit"，其实是**测量假象**：

- `FreeVirtualMemory` 是**空闲虚拟地址空间**，不是 commit 余量；
- 释放物理页同时也会释放虚拟地址空间，所以两者必然同向变化；
- 用 `TotalVirtualMemorySize - FreeVirtualMemory` 得到的"commit"会跟着物理可用一起动。

`\Memory\Committed Bytes` 才是权威口径（本次实测 29.14 GB，与任务管理器一致）。
修正口径后，同一操作的结果从 `commit -0.76 GB` 变成 `+0.38 GB`——**符号都反了**。

这也是为什么这个脚本坚持"跑不出结论就说无结论"：如果测量口径错了，一个漂亮的数字
比没有数字更糟。

## 判定规则（刻意保守）

- **噪声地板 0.25 GB**：32 GB 机器上 ±0.1 GB 是抖动，不是信号。
- **commit 下降才算"释放了 commit"**：commit *上升* 不算（后台进程一直在长）。
- 三条都不满足时输出 **Inconclusive**，并提示可能原因（没有可清缓存 / 非管理员）。

## 已知限制（不藏）

1. **单机、单点时刻**，不是统计显著性研究。样本量小，只能看方向性结论。
2. **跨机器数字不可比**：内存压力取决于当时跑了什么。
3. **不能证明"游戏更流畅"**：只测可观测的内存计数器，主观体感不在测量范围。
4. **需要内存压力才有信号**：机器很空时没有可清缓存，脚本会如实报 Inconclusive。
   想拿到有说服力的数据，请在接近 OOM 的状态下测（比如跑一个大模型加载）。
5. **commit 计数器在极少数系统上不可用**：此时该列写 `null` 而非 `0`，平均值显示 `n/a`。

## 如何让结果有说服力

1. 同一台机器、相近负载下对照，不要跨机器比。
2. 每组至少 3 次采样（`-Repeat 3`），看平均值而非单次。
3. **制造压力再测**：commit 接近上限时，清缓存与关进程的差别才明显。
4. 把 CSV 一起贴出来，而不是只贴结论——原始数据可被反驳才是证据。
