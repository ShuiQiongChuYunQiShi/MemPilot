# v0.51.0 实施计划：启动项全景与可逆禁用

> 垃圾识别优化 4 个版本的第 2 个。

## 背景

此前 `StartupService` 只枚举 Run/RunOnce + 启动文件夹（`StartupService.cs:19-58`），
不认 `StartupApproved`（任务管理器禁用的项）、不解析 .lnk、不含计划任务与服务启动类型。
另外 `ServiceInfo` 不带启动类型，`StartupItem` 只有 Name/Path/Source。

## 改动

1. **`StartupEntry` 模型**（`src/MemPilot.Core/Services/StartupEntry.cs`）
   - 来源：RunKey / RunOnceKey / StartupFolder / ScheduledTask / Service / UwpStartupTask。
   - 字段：Id、Command、ExecutablePath、Hive、KeyPath、ValueName、Enabled、DisabledAtUtc、
     CanDisable、RunningPid。
2. **`StartupApproval`**：解析/生成 `StartupApproved` 的 12 字节值。
   以第 4–11 字节 FILETIME 是否为零判定启用，兼容实测出现过的 0x01/0x02/0x03/0x06 首字节。
3. **`StartupService.EnumerateDetailed`**：Run/RunOnce（含 WOW64）、启动文件夹（.lnk 目标）、
   计划任务（只读）、自动服务（只读）。`ApprovalPathFor` 统一 Run/Run32/StartupFolder 映射。
4. **`StartupActionLedger`**：可逆禁用。
   - 先写账本（原值 hex）再改系统；账本失败则不动。
   - 恢复时写回原值（无原值则删除）。
   - 服务/计划任务/不可禁用项一律拒绝。
5. **`ServiceInfo.StartType`**：从 `QUERY_SERVICE_CONFIG.dwStartType` 读出（只读）。
6. **UI**：「可清理」页新增启动项 Expander（列表 + 禁用选中 / 恢复全部 / 刷新），
   中英文资源键各 7 个。

## 验证

- `StartupEntryTests` 13 通过：值解析（null/0x02/0x06/0x01/0x03）、往返、
  命令行解析、账本拒绝路径、真实枚举的结构不变量。
- XamlResourceTests / UiTermsTests / NoUiTextAsLogicKeyTests 共 26 通过。
- 真机端到端（禁用→重启→确认未启动→恢复）留给发布前人工验证。

## 尚缺（诚实记录）

- 启动文件夹的禁用目前是账本支持但 UI 仅对 Run 类写入 StartupApproved；
  文件夹重命名方案在 v0.52 联动时补。
- UWP StartupTask 只保留了枚举值，未实现读取。
