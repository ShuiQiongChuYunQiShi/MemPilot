# 交付与准入检查单（v0.69.0 / A06）

> English summary: [RELEASE-READINESS.en.md](RELEASE-READINESS.en.md)
>
> 本文件只记录**可核对的事实与未完成项**；发布仍需走码头审批链（当前提交证据 + 看板批准），
> 本文件不构成发布批准。标注说明：**本次实测** = 2026-12-15 在本机/只读接口实际执行得到；
> **代码核查** = 读源码/配置得出；**待试机** = 需要在可回滚的普通账号测试机/隔离网络完成，目前未做。

## 1. 产物清单（v0.69.0，2026-12-16 发布；只读核对 GitHub Release + 本机安装文件）

| 产物 | 大小 (字节) | SHA-256 | 来源 | 签名状态 | 适用安装方式 | 证据类别 |
|---|---|---|---|---|---|---|
| `MemPilot-0.69.0-setup.exe` | 60,314,387 | `af97d91e84abc61a399b847ca611c20cd44b1d405be08b55d9b7e26b5f82ea82` | GitHub Release `v0.69.0`（release workflow run 49734336644 success；审批 `AR-20261216-0001-ae94` / job `J-20261216-000168-eede` succeeded；证据 `EV-20261216-001`，1607 tests） | 未签名（`NotSigned`；`SIGN_ENABLED` 未启用） | 按用户安装（`PrivilegesRequired=lowest`，不弹 UAC）→ `%LOCALAPPDATA%\Programs\MemPilot`；运行时不需另装 .NET | 实测（Release API / 清单）+ 代码核查（iss） |
| `MemPilot-0.69.0-portable.zip` | 790,314 | `d0b6be5f4787c3dbac272c74f8b741dc345e95e1577a4467f493a9f5301b5129` | 同上 | zip 本身不可 Authenticode 签名；内部 exe 未签名 | 解压运行，需 .NET 10 Desktop Runtime | 实测 + 代码核查 |
| `MemPilot-0.69.0-win-x64.exe` | 65,387,860 | `bab5caef5b3cba1ae64734d2c1c427a9188a747cef2471341b1819c50a3817f4` | 同上 | 未签名（本机安装副本 `Get-AuthenticodeSignature` = `NotSigned`，无签名者） | 自包含单文件，无需运行时 | 实测（Release API + 本机文件） |
| `SHA256SUMS.txt` | 284 | `63d6e171f1fe684d4df3bdeaba38277d4c3f6c33a1113c5230866ee7de82ce40` | 同上 | 纯文本，不签名 | 用于校验下载完整性；**哈希不等于签名/发布者身份** | 实测 |

本机安装副本（`%LOCALAPPDATA%\Programs\MemPilot\MemPilot.exe`）**本次实测（已替换为 0.69.0）**：
`FileVersion=0.69.0.0`、`ProductVersion=0.69.0+eb48c191dcf612a9fc5363aa35844829415050ab`、
SHA-256 `bab5caef…3817f4` 与 Release 的 `win-x64.exe` 一致、签名状态 `NotSigned`；
旧版 0.68.0 已备份为 `MemPilot-0.68.0.0.exe.bak`；`--version` 输出 `0.69.0`，进程已按 `--minimized` 重启。
winget/scoop manifest 已更新到 0.69.0，`check-winget-manifest.ps1 -Version v0.69.0` 通过。

声明一致性：`README.md` / `docs/README-zh.md` / `SECURITY.md` / `docs/SIGNING.md` /
`docs/CODE-SIGNING-POLICY.md` 均写明**当前产物未签名**，与实测一致；没有把哈希写成签名。
不存在的渠道（如 winget 尚未提交）未写成可执行安装命令。

## 2. SignPath 适用性与签名计划

- 代码核查（`docs/SIGNING.md`，2026-12-04 核实条款）：Apache-2.0 无商业双许可、公开仓库持续维护、
  已有 release、无专有组件、公开隐私政策与签名政策、定义了 Author/Reviewer/Approver 角色 →
  符合所记录的 SignPath 免费开源签名条件，**申请已备好材料但尚未提交/获批**（未验证审批结果）。
- 当前没有任何专有扩展或双授权计划；若未来引入，需**单独复核**签名渠道与成本，不能默认沿用开源免费签名。
- 现状：release workflow 的自签步骤默认关闭（`SIGN_ENABLED` 未配置），签名仅用于本机开发验证，
  不能解决"他人机器信任"。签名后的 `SHA256SUMS` 必须在签名之后计算（代码核查 workflow 顺序）。

## 3. 安装 / 卸载 / 重置 / 回滚说明与状态

| 项目 | 说明 | 状态 |
|---|---|---|
| 下载来源 | GitHub Releases（`ShuiQiongChuYunQiShi/MemPilot`）；winget 未上架 | 实测（Release API）；winget 未上架 — 文档标注 |
| 版本/哈希核对 | `(Get-FileHash ... -Algorithm SHA256).Hash.ToLower()` 对照 `SHA256SUMS.txt` | 实测（本机安装文件与 release 资产一致） |
| 签名核对 | `Get-AuthenticodeSignature` 期望 `NotSigned`（声明即未签名）；签名接入后应期望 `Valid` | 实测 |
| 权限 | 安装器按用户安装（`PrivilegesRequired=lowest`，不弹 UAC）；提权相关功能（清备用列表）需管理员权限 | 代码核查（iss / 源码）；普通账号安装**待试机** |
| 网络行为 | 默认仅更新检查（24h 最多一次，可关且立即生效）；可选在线查询默认关；租约 API 仅 127.0.0.1 | 代码核查；客户禁止联网时的隔离验证**待试机** |
| 数据位置与重置 | 见 [DATA-DICTIONARY.md](DATA-DICTIONARY.md)：`/reset` 只删 `config.json`/`feedback.json`/`audit.json`；卸载不删数据；彻底清理前先核对 `suspended.json` 未结恢复义务 | `/reset` 逐项逻辑：代码核查+单测（GUI 确认框未真机点击）；卸载数据保留：**本次实测**（见下） |
| 安装/重装/升级/回退/卸载 | 临时标准用户（`New-LocalUser` + `Start-Process -Credential`，非管理员）静默安装 v0.59.0 → 重装 v0.59.0 → 升级 v0.68.0 → 回退安装 v0.59.0 → 静默卸载：程序目录/版本按预期（`--version` 0.59.0 / 0.68.0 / 0.59.0），卸载后安装目录移除、`%APPDATA%\MemPilot` 下 `config.json`/`decisions.json`/`suspended.json` 保留；安装器 v0.69.0 由本机 ISCC 编译通过（卸载改为默认不勾选的数据删除复选框） | **本次实测**（临时账号已于验证后删除，未触碰本机真实安装/运行中进程/用户数据） |
| 升级失败回滚 | 自替换脚本 `move 当前 exe → .old → copy 新 exe → 失败 move 回`（`UpdateInstaller`）；无 `taskkill` | 代码核查 + 既有测试；失败注入式回滚演练**待试机** |
| 旧挂起记录 | `suspended.json` 旧记录加载时迁移（intent→pending-verify；`restore-claimed` 无动作标记→suspended 接管、已开始动作→pending-verify），不静默丢弃 | 单元测试已覆盖；测试机升级场景**待试机** |
| 启动项重复操作与用户自改值 | 首次原值不覆盖；恢复冲突/待同步如实显示（`StartupActionLedger`，v0.68.0） | 既有测试覆盖；测试机**待试机** |
| 回滚版本 | 保留上一版本安装包/旧 exe；回退前先导出/备份 `config.json` 并确认无未结恢复义务 | 步骤已列；实际回退演练**待试机** |
| 支持边界 | **单人维护**；仅支持**最新发布版**；通过 GitHub Issues 尽力响应；**不提供 7×24 或 SLA**；不承诺长期维护旧版 | 声明（本文档） |

### 普通账号测试机检查表（待试机，未完成前不能声称 A06-C1 通过）

1. 使用可回滚快照的 Windows 普通（非管理员）账号，记录初始 `%APPDATA%\MemPilot\` 与安装目录文件哈希。
2. 重复安装→升级→回退→卸载：逐项记录磁盘差异，与上表/DATA-DICTIONARY 对照一致。
3. 存在旧 `suspended.json`（含 `intent`/`restore-claimed`/`pending-verify`）时升级：启动后记录谁接手、是否可见。
4. 禁止自动检查：关闭更新检查后在隔离网络抓包/防火墙确认无出站请求。
5. 启动项重复禁用/用户自改值：验证原值不被覆盖、恢复结果如实显示。
6. 重置（`/reset`）与彻底清理：确认只删三份文件且逐项报告；先确认未结义务有负责人。
7. 任一项失败：**阻断发布**，记录证据与修复项。

## 4. 客户准入判断规则（A06-C3）

出现以下任一情况，准入结论必须为**暂停**并写出缺口，不得口头承诺绕过：

| 情形 | 结论 | 缺口 / 下一步 |
|---|---|---|
| 签名状态与声明不符（例如声明已签名但实测 `NotSigned`，或反之） | **暂停** | 停止共享产物；复核 `SIGNING.md` 与实际文件；必要时走正式签名流程 |
| 客户禁止未签名制品 | **暂停**，仅停在样例/源码评审 | 需 SignPath（或客户认可的签名方案）；不得要求客户绕过 IT 安全策略 |
| 客户禁止联网 | **暂停**，直到隔离网络实测完成 | 关闭更新检查、不配置在线查询；交付前在测试网验证并留存记录 |
| 客户不接受"仅支持最新版 / 单人维护 / 无 SLA" | **暂停**或明确拒绝 | 重新约定支持范围；未签约前不承诺响应时限与长期版本支持 |
| 发生未授权动作、数据外流、运行受扰或误传数据 | 立即停止共享/撤出 | 通知数据负责人、核查机器与遗留记录、验证清除后重新评估 |

每次候选版本都要**重新**核对签名、哈希与这份检查单；不得沿用上一个版本的结论。

## 5. 本次本地验证结果与待外部事项

- 本次已实测/代码核查/测试覆盖项见上表与 `tests/MemPilot.Tests/RedactedReportTests.cs`、
  `docs/DATA-DICTIONARY.md`、`ResetAndUpdateSwitchTests` 等。
- **本次新增实测（2026-12-16）**：临时普通账号中的重复安装/升级/回退/卸载（v0.59.0→v0.68.0→v0.59.0）
  已完成，程序目录与用户数据保留行为与文档一致；临时账号与临时目录已清理。卸载交互从
  歧义 Yes/No 弹窗改为默认不勾选的复选框（`installer/mempilot.iss`，ISCC 编译通过）。
- **仍未完成（A06-C1/C3 剩余项）**：GUI `/reset` 确认框真机点击、把 `suspended.json` 旧记录/启动项账本
  放入真实升级流程的演练、客户禁止联网时的隔离网络抓包验证、失败注入式升级回滚演练。
  在补齐前准入结论仍按"暂停（剩余项待试机）"，只交付源码、合成样例与本地检查单；
  不得宣称已满足企业级分发条件。

## 6. v0.69.0 发布回执（2026-12-16）

- 提交 `eb48c19`（`feat: v0.69.0 执行手册 A01–A06 落地… + 卸载复选框`），tag `v0.69.0`。
- 审批 `AR-20261216-0001-ae94`（看板「通过并执行」由负责人点击）→ job `J-20261216-000168-eede`
  **succeeded**（exit 0，约 8.4 分钟）；release workflow run `49734336644` **success**。
- 验证证据：`EV-20261216-001`（`wharf test memorytool`：default 链 pass，1607 tests，绑定 `eb48c19`，工作树干净）。
- 四项资产齐全（大小/哈希见 §1）；`verify-release.ps1 -Version v0.69.0` → `RELEASE VERIFIED (version)`；
  `check-version-identity.ps1 -RequireRelease` → `version identity ok: csproj 0.69.0, latest tag v0.69.0`。
- manifest：`manifests/s/ShuiQiongChuYunQiShi/MemPilot/0.69.0/` 与 `manifests/scoop/mempilot.json`
  已更新并通过 `check-winget-manifest.ps1 -Version v0.69.0`。
- 本机安装已替换为 0.69.0（备份 `MemPilot-0.68.0.0.exe.bak`，`--version` = 0.69.0，重启正常运行）。
- 本次发布包含卸载界面歧义修复：卸载提示由模糊的 Yes/No 弹窗改为默认不勾选的「同时删除用户数据」复选框；
  静默卸载/升级跳过窗体并保留数据（ISCC 编译通过）。
