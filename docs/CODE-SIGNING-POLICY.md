# 代码签名政策（Code Signing Policy）

> SignPath Foundation 要求公开的 OSS 项目提供此文档。本页说明：签名什么、从哪构建、
> 谁批准、以及签名后能验证什么。

## 签名对象

只签 **`MemPilot-<version>-win-x64.exe`**（自包含单文件 exe）。

不签名的：

| 产物 | 原因 |
|---|---|
| `MemPilot-<version>-portable.zip` | Authenticode 只支持 PE 文件；zip 完整性由 `SHA256SUMS.txt` 保证 |
| `SHA256SUMS.txt` | 纯文本校验清单 |

## 构建来源（可验证）

签名对象**必须**由 CI 从公开仓库构建，不允许本地手工构建后签名：

| 项 | 值 |
|---|---|
| 源码仓库 | <https://github.com/ShuiQiongChuYunQiShi/MemPilot> |
| 构建工作流 | `.github/workflows/release.yml`（`workflow_dispatch` 触发） |
| 触发条件 | 由 `tools/publish-release.ps1` 在通过码头审批链后派发，**tag 推送不会自动发布** |
| 测试门禁 | 构建前强制跑 `dotnet test`（全量测试，数量见最新 CHANGELOG/CI），失败即中止 |
| 依赖锁定 | `packages.lock.json` + `--locked-mode`，依赖版本不可漂移 |
| 校验清单 | 每个 release 附带 `SHA256SUMS.txt`，在签名**之后**计算 |

## 角色与职责

单人维护项目，角色由同一人兼任但职责分离记录在此：

| 角色 | 职责 | 当前承担者 |
|---|---|---|
| Author | 有权限直接修改主分支源码 | 杜泽军（`ShuiQiongChuYunQiShi`） |
| Reviewer | 审阅外部贡献的 PR | 杜泽军 |
| Approver | 批准每个签名请求 | 杜泽军 |

外部贡献通过 PR 提交，需经 Review 后合入。签名请求逐次批准，不设自动批准。

## 签名执行位置

私钥**不在**本仓库、不在 CI secrets、不在维护者机器上。签名在 SignPath 的托管环境
执行，私钥存放在其 HSM 中。GitHub Actions 只上传待签产物、等待签名完成、取回结果。

## 用户如何验证

```powershell
# 1) 验证 Authenticode 签名
Get-AuthenticodeSignature .\MemPilot-<version>-win-x64.exe | Format-List Status, SignerCertificate

# 期望：Status = Valid，SignerCertificate.Subject 包含 SignPath Foundation

# 2) 验证文件未被改动
(Get-FileHash .\MemPilot-<version>-win-x64.exe -Algorithm SHA256).Hash.ToLower()
Get-Content .\SHA256SUMS.txt
# 两个值必须一致
```

或右键 exe → 属性 → 数字签名，可看到签名者名称。

## 签名能保证什么、不能保证什么

| 能保证 | 不能保证 |
|---|---|
| 文件确实由本项目 CI 构建 | 软件没有 bug |
| 构建后未被第三方篡改 | SmartScreen 立即不再警告（声誉需下载量积累） |
| 签名者身份可追溯到 SignPath Foundation | 程序行为符合你的预期（请读源码与文档） |

## 许可证与合规

- 许可证：**Apache-2.0**（OSI 批准），无商业双许可
- 无专有组件：唯一运行时依赖 `System.Diagnostics.EventLog`（MIT），其余为 P/Invoke
- 无捆绑广告、无遥测上传、无自动安装第三方软件
- 数据留存与出站行为见 [PRIVACY.md](PRIVACY.md)

## 当前状态

**尚未签名。** 签名步骤在 `.github/workflows/release.yml` 中已就位但默认关闭
（仓库变量 `SIGN_ENABLED` 未配置；启用时使用 `SIGN_PFX_BASE64` / `SIGN_PFX_PASSWORD`
经 signtool 签名）。SignPath 的正式签名仍在申请中。接入进度见 [SIGNING.md](SIGNING.md)。

在此之前，请用 `SHA256SUMS.txt` 校验产物完整性；首次运行被 SmartScreen 拦截属预期行为。
