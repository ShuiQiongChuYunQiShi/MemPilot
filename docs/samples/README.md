# 公开可复现样例（合成数据）

> English version: [README.en.md](README.en.md)

这组样例全部是**合成数据**，不来自任何真实设备、客户或用户日志。它们用于让陌生人只凭本页和仓库文档
就能复核 `MemPilot.exe preflight` 的判定口径，而不依赖作者的机器。

每个样例目录包含：

- `input.json`：合成的机器快照（观测值）+ 用户声明的需求
- `expected.json`：参照答案（`assessment` / `reasons` / 各维度状态与缺口）

**自动复核**（仓库内，需要 .NET 10 SDK）：

```powershell
dotnet test tests/MemPilot.Tests/MemPilot.Tests.csproj -c Release --filter "FullyQualifiedName~PreflightSampleTests"
```

这条测试会把三个样例的 `input.json` 代入纯函数 `Preflight.Evaluate`，逐字段对照 `expected.json`。
只用样例与文档（不跑代码）也能人工核对：每个维度 `observed` 与 `required` 都给了明确数值或 `null`，
`shortfall = max(0, required - observed)`（观测为 `null` 时 `shortfall` 也是 `null` 且状态 `unknown`）。

---

## 样例 1：资源不足 + 设备未知（`sample-01-insufficient`）

**输入要点**：物理可用 2 GiB、提交余量 10 GiB、目标显存未知（`target_gpu_unavailable`）；
声明需求：物理 16 GiB、额外提交 6 GiB、目标显存 8 GiB。

**参照答案**：`assessment = insufficient`；`ram` = `observed 2 / required 16 / shortfall 14`；
`commitHeadroom` 满足（10 ≥ 6）；`targetGpu` 为 `unknown`（`observed: null`，`shortfall: null`）；
`reasons = [ram_below_target, target_gpu_unavailable]`；`actionsTaken = []`。

**不能下的结论**：

- 不能断言任务一定会失败或 OOM（本检查只说明此刻已声明条件不满足）。
- 不能把"GPU 不可读"说成"没有显卡"，也不能把缺失显存当成 0 GiB。
- 不能把 hard 租约的"上界估计"（当前 + 计划挂起进程的私有提交）当作已释放。
- 不能推断任何进程原名或用户任务内容。

**复现方法**：读取 `input.json`，按上式计算三个维度并对照 `expected.json`；或运行上面那条测试。

---

## 样例 2：设备未知（双卡不可定位）（`sample-02-device-unknown`）

**输入要点**：物理可用 24 GiB、提交余量 20 GiB 均满足；存在两张显卡导致目标单卡不可识别
（`target_gpu_unidentified`）；声明需求：物理 12、额外提交 4、目标显存 10 GiB。

**参照答案**：`assessment = unknown`；物理与提交均为 `meets`；`targetGpu` 为 `unknown`
（`observed: null`，`source: multi-device`）；`reasons = [target_gpu_unidentified]`。

**不能下的结论**：

- 不能把多卡显存相加（例如 2×12 GiB）当作目标单卡可用量，也不能据此放行。
- 不能把未知说成满足，也不能说成不足。
- 物理/提交满足只代表"此刻整机水位满足已声明条件"，不保证多任务独占。

**复现方法**：同样例 1。

---

## 样例 3：内存条件满足但任务因非内存原因失败（`sample-03-meets-but-job-failed`）

**输入要点**：物理可用 24 GiB、提交余量 20 GiB、单卡可用显存 12 GiB；
声明需求：16 / 6 / 8 GiB，三项均满足；任务随后因应用插件错误失败（非内存原因）。

**参照答案**：`assessment = meets_declared_requirements`；三个维度均为 `meets`；`reasons = []`。

**不能下的结论**：

- `meets_declared_requirements` **不保证任务成功**，只代表采样时已声明的内存条件成立。
- 任务失败时不能归因于内存不足：插件异常、驱动、用户取消、输入错误等非内存原因必须单列排查。
- 不能据此判断其他时刻或其他任务的资源需求。

**复现方法**：同样例 1；另注意 `input.json` 里的 `taskOutcome` 只是说明，`preflight` 不读取作业正文、
不启动任务，也不会给出"任务成功"的结论。
