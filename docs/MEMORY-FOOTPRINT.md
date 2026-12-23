# MemPilot 自身内存构成

> **本文件如实记录「我们自己占多少、为什么、能优化到什么程度」。** v0.39.0 起维护。
>
> **v0.68.0 口径断点**：`SelfCostRecorder` 此前复用同一个 `Process` 对象且从不 `Refresh()`，
> `WorkingSet64`/`PrivateMemorySize64` 会长期停在首次快照（复盘实测：分配并触页 64 MiB 后
> 记录仍为 9/34 MiB，新对象读到 72/98 MiB）。因此 **v0.68.0 之前写入的 `history/self-*.jsonl`
> 不能用于内存回归比较**；断点之后的数据才具备同向增量。不要补造历史值。

## 一句话结论

**v0.39.0 实测**常驻约 **140MB 私有内存**，其中**托管堆只有 27–37MB**，其余约 110MB 是
.NET 运行时与 WPF 的固有开销。**这部分不是靠改业务代码能砍掉的。**

> **2026-12-23 复核（v0.68 口径断点之后，15 天 `history/self-*.jsonl`，1936+ 测试的代码库）**：
> 私有内存**按天中位 205–280 MB**，单分钟峰值 398 MB；工作集按天中位 15–61 MB（托盘 trim 后），峰值 415 MB；
> 枚举耗时（`EnumMs`）中位约 198 ms、P95 约 410 ms、单日常见最大值约 1.6 s（15 天窗口另有一次异常尖峰 43,380 ms，出现在 2026-12-09，疑似休眠恢复后首拍）。功能面从 v0.39 的十几个页面长到
> 15 个 Tab（3 个默认隐藏）、多了项目/网络/占用账本/节点等常驻数据，140 MB 已不能代表当前版本。
> 这些是**实测中位与峰值**，不是回归阈值；本节表格的 140 MB 是 v0.39 的历史结论，保留供对照。

## 实测数据（v0.39.0 历史基线，Windows 10，440 个进程的环境）

> 下表是 v0.39.0 的记录；当前数值见上方 2026-12-23 复核。

| 指标 | 值 | 说明 |
|---|---|---|
| 工作集（任务管理器看到的） | ~213 MB | 含与其他进程共享的 DLL 文件页 |
| **私有内存** | **~140 MB** | 真正独占的提交，**这才是验收指标** |
| 托管堆（`GC.GetTotalMemory`） | 27–37 MB | 我们自己的对象 |
| GDI 对象 | 42 个 | 正常范围（上限 10000） |
| USER 对象 | 52 个 | 正常范围（上限 10000） |

### 私有内存的构成

```
140 MB 私有
├─  30 MB  托管堆（ProcessInfo 列表、决策日志、行为账本等）
└─ 110 MB  非托管
          ├─ WPF 的 D3D/Direct2D 表面与内部缓冲
          ├─ .NET 运行时自身（JIT 代码、Loader 堆、GC 段元数据）
          └─ 各 DLL 映射中落在私有页的部分
```

## 为什么不是 80MB：三次实验的结论

### 实验 1：最小化窗口 → 工作集掉到 4.7MB，私有内存不变

第一次以为找到了「界面占内存」的证据，实际上恰恰相反：WPF 可视化树确实被回收了
（工作集可证），但**私有提交纹丝不动**。这说明占用在堆外的非托管区域。

### 实验 2：`System.GC.ConserveMemory = 6` → 私有内存**增加** 11MB

这是 .NET 6+ 的「省内存」旋钮，直觉上应该有用。实测（同一份代码，只切这个开关）：

| 配置 | 私有内存 |
|---|---|
| 不设 | 153 MB |
| `ConserveMemory = 6` | **164 MB** |

原因：它让 GC 更积极地 compact 堆段，而 compact 本身需要临时副本。
**这个旋钮对 WPF 桌面应用是负收益，v0.39.0 明确设为 0。**

> 附带发现：`<GCConserveMemory>` 作为 **MSBuild 属性会被 SDK 静默忽略**——
> runtimeconfig 里根本不会出现。必须写进 `runtimeconfig.template.json` 的
> `configProperties`。

### 实验 3：软件渲染（`WPF_USE_SOFTWARE_RENDERING=1`）→ 147MB

如果 GPU 驱动是关键，软件渲染应该显著降低。实测 147MB，与硬件渲染的 140MB 相当。
**说明显卡驱动不是主因**——虽然 `nvgpucomp64.dll` 看着 105MB，但那大部分是共享文件页。

## v0.39.0 实际优化了什么（收益 -8MB）

用 `git worktree` 编译改前版本做同条件对照：

| 版本 | 私有内存 |
|---|---|
| v0.38.0 基线 | 148 MB |
| v0.39.0 | **140 MB** |

具体改动：

| 改动 | 依据 |
|---|---|
| 删除死字段 `ProcessInfo.Threads` | 全项目从未填充，每个进程白送一个空 List |
| 删除死数据 `JunkSignals` / `JunkUnknownAxes` | 只写不读，却每轮对全部进程各 `ToList()` 两次 |
| `ChildPids` 改惰性创建 | 多数进程没有子进程 |
| `ThreadCount` 改每 10 轮采集 | 为填一个历史统计字段枚举 6900 个线程，没必要每轮做 |
| 合并两次 `StartTime` 查询 | 预扫与循环体重复调同一次系统查询 |
| `Process` 对象显式 `Dispose` | 每轮 440 个 IDisposable，旧实现全靠终结器 |
| 父进程索引字典复用 | 每轮新建与进程数同大的 Dictionary |
| 搜索筛选用 `OrdinalIgnoreCase` | 替掉 3×440 次 `ToLowerInvariant` 临时字符串 |

## 踩过的坑（供以后参考）

1. **`GCConserveMemory` 没有 MSBuild 属性**：写了 `<GCConserveMemory>` 会被静默忽略，
   必须用 `runtimeconfig.template.json`。而且对 WPF 是负收益，别开。
2. **工作集不是内存占用的好指标**：它包含共享 DLL 页（74MB），而且会被系统 trim 到 4.7MB。
   **私有内存才是「我们真正占了多少」**。
3. **`Modules` 的 `ModuleMemorySize` 之和会严重高估**：模块总计 350MB，但工作集只有 225MB，
   因为大量页没驻留。
4. **对比必须同条件**：开头用不同时刻的数据比，得出「枚举从 269ms 变 294ms」的错误结论；
   实际同条件对比是 **129–137ms**（快了近一倍，因为线程计数不再每轮枚举）。

## 还能做什么（如果将来要更低）

- **砍功能**：托盘模式下卸载主窗口（`MainWindow` 直接 `Close()` 重建），可省 WPF 表面，
  代价是重新打开要加载 UI。中等工作量。
- **换 UI 技术栈**：WinForms/WinUI 的非托管开销不同，但这是重写级别。
- **接受现状**：140MB 对 WPF + GPU 加速的常驻应用是正常范围
  （对比：`msedgewebview2` 45MB 但功能简单，`explorer` 237MB，`dwm` 420MB）。

## 相关

- `src/MemPilot.Core/Services/SelfCostRecorder.cs` — `PrivateMb` / `GcHeapMb` 采样字段
- `src/MemPilot.App/runtimeconfig.template.json` — GC 配置唯一有效位置
- `src/MemPilot.App/MainWindow.xaml.cs` — `ScheduleSelfTrim`（托盘时 GC + trim）
