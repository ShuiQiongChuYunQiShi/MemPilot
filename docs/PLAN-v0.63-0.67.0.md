# v0.63–v0.67 实施计划：把复盘结论变成门禁

> 2026-12-11。来源：对 `HEAD~20..HEAD`（20 个提交）的独立复盘（全程只读，附证据）。
> 前置：先收尾并提交在途的 0.60–0.62 项目资源台账工作（提交 `8224001`）。
> 版本号说明：0.60–0.62 已被在途工作占用；本计划的开发阶段从 0.63 起编号，
> 实际发布版本在发布审批时确定（见 `docs/VERSIONING.md`，v0.66 落地）。

## 背景

复盘的核心结论：门禁的价值不在于“设了没有”，而在于“红了之后是否改变行为”。

| # | 根因 | 直接证据 |
|---|---|---|
| 1 | 门禁红了没有后果 | f402179、08aad19 的 CI 失败，同刻 v0.54.0、v0.59.0 发布成功 |
| 2 | 脚本/环境假设反复 | BOM 两次、`2>&1` 一次、无证书 runner 一次 |
| 3 | 守卫“会红”靠人工打回 | `mutation-check.ps1` 仅 3 条登记且不在 CI |
| 4 | 验证在发布之后且不阻断 | `publish-release.ps1` 不调用 `verify-release.ps1` |
| 5 | 版本号双语义 | 12 个版本无 tag；CHANGELOG 有 0.49.0 而 release 无 |

## v0.63.0 门禁与发布链闭环  ✅ 已实现（待发布）

- `tools/check-ci-status.ps1`：只读 CI 门禁，红/缺失/未完成一律 exit 1；`-Wait` 轮询。
- `release.yml`：第一步行门禁（防直接 dispatch 绕过）；上传资产后跑 `verify-release.ps1`。
- `publish-release.ps1`：push main → 等 CI 绿 → 打 tag → dispatch → 等 release → verify。
- 覆盖率门槛两处 fail-open 改为失败。
- CI 用 `-p:SkipLocalSign=true`，`-warnaserror` 只覆盖代码警告。
- `CODE-SIGNING-POLICY.md` 与实现对齐（`SIGN_ENABLED` + PFX）。
- 守卫：`tests/MemPilot.Tests/ReleaseGateTests.cs`（6 条，逐条打回验证 6/6 红）。

## v0.64.0 守卫可信性：自动注毒  ✅ 已实现（待发布）

- `mutation-check.ps1` 增加 `-Changed`（按改动文件选择注毒项）、`-List`、`-Max`。
- 注册表迁到 `tools/mutation-registry.json`，9 条覆盖 9 类守卫；全量 9/9 `killed`。
- CI 中运行（push 跑 `-Changed`，手动跑全量；checkout `fetch-depth: 2`）。
- `docs/GUARD-GUIDE.md`：四类反模式（文件级 Contains、窗口式断言、直调内部函数、命中注释）。
- `MutationRegistryTests`：字段齐全、锚点唯一、类别覆盖、过滤器指向真实测试类型。

## v0.65.0 脚本环境契约（PS 5.1）  ✅ 已实现（待发布）

- `tools/ps51-smoke.ps1`：编码规则 + Parser 0 错误 + 安全冒烟（断言退出码）。
- CI 用 `shell: powershell`（5.1）运行它，替换原先只在 pwsh 下的语法门禁。
- 冒烟当场抓到 `check-ci-status.ps1` 在 5.1 下的 `2>$null` 终止错误 bug，已修。
- `mutation-check.ps1` 的 `exit 2` 路径不再被 `Write-Error` 抢先终止。
- `sign.ps1 -Check`：0 有证书、3 无证书、真失败仍为 1。
- `ScriptErrorFlowTests`：`2>&1` 必须配合显式 `Continue`（打回后确认变红，再原样恢复）。

## v0.66.0 版本身份与发布物一致性  ✅ 已实现（待发布）

- `docs/VERSIONING.md`：发布版本 vs 工作阶段的语义。
- `tools/check-version-identity.ps1`：csproj / CHANGELOG / 最新 tag / winget / scoop 一致；
  `-RequireRelease` 额外要求 csproj == 最新 tag 且 release 存在。
- 4 个从未单独发布的 CHANGELOG 段落（0.28.0/0.29.1/0.40.0/0.49.0）标 `(not released separately)`。
- 接入 wharf 的 default/test 链与 `publish-release.ps1` 收尾。
- `tools/check-winget-manifest.ps1`：manifest hash 对照 `SHA256SUMS.txt` 与实际文件；winget.yml 在本地有 manifest 时运行。

## v0.67.0 开放问题与盲区收口  ✅ 已实现（待发布）

- CLI 零副作用补全：`MEMPILOT_DATA_DIR` 覆盖；`ConfigStore(readOnly)`；覆盖
  `--mcp`/`corpus stats`/`audit export`/`lease run`；旧 schema 规则文件 hash 不变。
  过程中发现旧测试改 APPDATA 是假绿（Windows 不读该变量），`--metrics` 实际会写 config.json。
- `tools/suspend-pairing.ps1` 修 PS 5.1 崩溃与 UTF-8 读取；当前 audit 无挂起记录
  （`paired=0 unpaired=0`）。
- ROADMAP 开放问题逐项更新证据：check-runtime 编码已解决；audit.json 消失、游戏断连
  待验证；挂起口径证据不足；签名决定已记录。
- `docs/REVIEW-TEMPLATE.md`；CONTRIBUTING 增加 push/CI/发布后核对规则。

## 跨版本规则

每版本：`dotnet test` 全绿 → 新守卫打回旧代码确认变红 → 提交 → CI 绿 →
走码头审批链发布（`wharf test memorytool` 证据绑 HEAD，`wharf release memorytool --version`）。
