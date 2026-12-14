# 版本约定（VERSIONING）

> v0.66.0。背景：2026-12-11 复盘发现 `v0.45–v0.52`、`v0.55–v0.58` 共 12 个版本号
> 从未打过 tag，而 CHANGELOG 里又有 `0.49.0` 这样的段落却没有对应 release。
> 根因是同一个数字同时承担了两种含义。

## 两种含义

| 名称 | 用途 | 例子 | 是否必须有 tag/release |
|---|---|---|---|
| **工作阶段（milestone）** | 开发期的阶段编号，写在 PLAN 标题、CHANGELOG 小节里 | `PLAN-v0.45.0.md`、`### 0.63.0` | 否 |
| **发布版本（release version）** | 用户可见的产物标识：tag、GitHub Release、winget/scoop manifest、`<Version>` | `v0.59.0` | 是 |

规则：**tag 只给发布版本打**。一个阶段如果没有单独发布，就不要给它造 tag，也不要在
后续文档里把它当成已发布版本引用。

## CHANGELOG 规则

1. 未发布的工作放在 `## [Unreleased]` 下，用 `### x.y.z - 主题` 分阶段。
2. 发布时把对应内容移到 `## [x.y.z]`，并使 `MemPilot.App.csproj` 的 `<Version>` 等于它。
3. 历史上从未单独发布的版本，标题必须标 `(not released separately)`；否则
   `tools/check-version-identity.ps1` 会报 MISMATCH。当前标记：0.28.0、0.29.1、0.40.0、0.49.0。
4. 当前正在开发的版本（`<Version>`）允许暂时没有 tag。

## 发布物链路

`csproj <Version>` → tag `vX.Y.Z` → GitHub Release → winget manifest 目录 / scoop json。

- `tools/check-version-identity.ps1`（只读）核对：csproj 在 CHANGELOG 中存在、已发布版本都有 tag、
  csproj 不落后于最新 tag、manifest 不超前于最新 tag。
- `-RequireRelease` 额外要求 csproj == 最新 tag 且 GitHub Release 存在（发布脚本收尾时用）。
- **`-Candidate vX.Y.Z`（v0.68.0）**：打 tag **之前**的拟发核对——csproj 必须等于候选版本、
  CHANGELOG 必须有该版本段（`## [x.y.z]` 或 Unreleased 下的 `### x.y.z`），不要求 tag 已存在。
  `publish-release.ps1` 在 `git tag` 之前调用它；`release.yml` 在 `gh release create` 之前
  读取三个产物的内嵌 `FileVersion` 与 tag 对照。两者任一不符都停止公开。
- `tools/check-winget-manifest.ps1 -Version vX.Y.Z` 下载真实资产，比对 manifest 的
  `InstallerSha256`、`SHA256SUMS.txt` 与实际文件 hash。
- `wharf test memorytool` 的 default/test 链已包含版本一致性检查。

## 发布后清单

1. `powershell tools/check-version-identity.ps1 -RequireRelease`
2. `powershell tools/check-winget-manifest.ps1 -Version vX.Y.Z`
3. 提交 winget/scoop manifest，并推送（manifest 提交不触发 CI，见 `ci.yml` 的 `paths-ignore`）。
