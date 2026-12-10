# v0.45.0 实施计划：发布链一致性与脚本门禁

> 本文件是 2026-12-09 复盘（docs/RETRO-2026-12-09.md）落地的第 1 个阶段。
> 5 个阶段全部实现后统一发布 v0.49.0；本文件不代表一次独立发布。

## 背景

复盘根因 A/B/G：承诺、判据、证据分散在多个出口，各出口独立演进，没有一致性断言。

- 安装器在 README 里是 recommended，却 9 个版本没有产物（v0.33→v0.42，bf30cb6）。
- PowerShell 脚本无 BOM 时 PS 5.1 按 GBK 解码中文注释，本轮两次踩中（cd84a9f、71f09b7）。
- 同一进程的版本号有 4 个来源：Metrics 报 0.41.0，更新器报 1.0.0（bf30cb6）。

## 改动

1. **资产清单三处一致性**（tests/MemPilot.Tests/DistributionTests.cs）
   - `AssetLists_AreConsistent_AcrossVerifyScriptReadmeAndWorkflow`：从
     `tools/verify-release.ps1` 的 `$required` 解析资产名，断言中英文 README 与
     release.yml 的 `gh release create` 行都覆盖。
   - 只取 create 所在**单行**而不是 N 字符窗口：窗口会命中 release 正文里的
     setup.exe 校验示例，删掉上传参数也照样绿（打回旧代码时实测过）。

2. **CI 脚本门禁 + 编码收口**
   - `.github/workflows/ci.yml` 新增 `PowerShell script gate`：无 BOM 的脚本必须
     纯 ASCII；所有 `tools/*.ps1` 经 `Parser::ParseFile` 必须 0 错误。
   - `tools/check-runtime.ps1` 第 4 行 em dash 改为 ASCII `-`（该文件自己声明
     ASCII-only，选择遵守它而不是加 BOM）。
   - 本地同口径守卫：`tests/MemPilot.Tests/ToolsScriptEncodingTests.cs`。

3. **版本号单一来源**
   - `Metrics.cs`、`McpServer.cs`、`MainViewModel.cs`、`LeaseApiService.cs` 四处
     裸 `GetEntryAssembly()` 改为 `UpdateService.CurrentVersion`。
   - 守卫 `VersionProviderTests.OnlyUpdateServiceResolvesAssemblyVersion`：
     除 UpdateService 外，src 下不得再出现 GetEntryAssembly/GetExecutingAssembly。

## 验证

- `dotnet test --filter "DistributionTests|ToolsScriptEncodingTests|VersionProviderTests"`：17 通过。
- 红证（逐条打回旧代码）：
  - Metrics 改回 GetEntryAssembly → VersionProviderTests 红。
  - release.yml 删掉 setup.exe 上传参数 → 资产一致性测试红。
  - check-runtime.ps1 改回 em dash → 编码测试红。

## 状态

代码与测试完成（2026-12-09）。等待 5 个阶段全部完成后统一发布。
