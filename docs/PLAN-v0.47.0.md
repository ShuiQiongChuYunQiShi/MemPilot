# v0.47.0 实施计划：判据单点与测试时钟

> 2026-12-09 复盘落地的第 3 个阶段；5 个阶段完成后统一发布 v0.49.0。

## 背景

复盘根因 C/B：名单散落多处、测试依赖 runner 时区。

- 网络排除名单先在租约路径（555ccf7），10 天后才进 DisposalGuard（3ccbb3f）。
- 时区依赖测试历史上至少修过 3 次（56faee7、9b90cc6、84a54f4）。
- wetype_service 在三个名单里有、家族表里没有（1722171）。

## 改动

1. **集合断言统一口径**：新增 `tests/MemPilot.Tests/CollectionGuards.cs`
   （`AssertAllAccepted` / `AssertDisjoint`），`NetworkInfraProtectionTests` 与
   `InputMethodProtectionTests` 的交叉断言改用它。
2. **家族表自一致性**：`NameListConsistencyTests`
   - 每个家族成员经 `FamilyOf` 必须回到自己家族，且不得属于两个家族；
   - 网络/输入法名单里的每个条目必须能被自身识别（Normalize 口径一致）。
   家族表通过反射读取（守卫绑定实现细节是有意的）。
3. **测试时钟注入**：`TrimSelection.BuildSafeTrimSet(..., DateTime? nowOverride = null)`。
   生产不传，行为不变；测试同时断言"10 分钟前启动 → 保留"与"1 分钟前启动 → 排除"，
   在任何 runner 时区下结论相同。

## 验证

- 阶段测试：92 通过；`TZ=UTC` 下 NetworkInfraProtectionTests 31 通过。
- 红证：
  - `SecuritySoftwareVerified => true` → 证据矩阵红；
  - 忽略 `nowOverride` → 时钟测试红。

## 状态

代码与测试完成（2026-12-09）。
