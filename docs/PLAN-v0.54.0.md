# v0.54.0 实施计划：技术债清理 + 文档整理

> 2026-12-11。用户要求：本轮第一是技术债，第二是文档（过期更新、无用删除、该归档归档）。

## 背景

三份只读盘点（UI 布局 / 技术债 / 文档）给出的证据：

- 挂起页三个按钮被拉成整页高竖条：按钮行是唯一的 `*` 行（`MainWindow.xaml:1015`），
  列表行反而是 `Auto`，水平 StackPanel 中按钮默认 `Stretch`，`PrimaryBtn` 无高度约束。
- 死代码：零引用公开成员 6 个、常量 3 个、只写字段 7 个、死事件 1 个、死配置字段 1 个。
- 重复实现：仓库根定位 47 处、数据目录 2 份、Normalize 2 份、IsAdmin 2 份、
  字节格式化 3 份、垃圾知识库 3 份。
- 文档：测试数四值并存（835/893/907/698）、L4「永不自动」在 6 处不成立、
  12 份历史文档应归档。

## 第 1 块：技术债

- **A1 布局**：行高语义换回（列表 `*`、按钮 `Auto`），`MaxHeight` 挪到 DataGrid 行，删无用行。
- **A2 死代码**：删零引用成员/常量/类型、7 个只写字段、`StartWithWindows`、死事件
  `WpfStrings.Changed`（确认无订阅者后）；同步修正钉住死字段的测试。
- **A3 收敛**：`TestTmp.RepoRoot`（47 处）；`MemPilotPaths.ResolveDataDirReadOnly`
  （保留 `--metrics` 零副作用）；`ProcessFamilyMap.Normalize(stripCopySuffix)`；
  `ElevationInfo.IsAdmin`；`ByteFormat.Split`；`JunkKnowledge` 单一来源 + 交叉测试；
  `StartupJunkPolicy` 引用 `RedThreshold`。
- **A4 注释**：JunkSweeper 摘要、cref、ModalProfiles、各处行号。
- **A6 门禁**：CI 构建加 `-warnaserror`；签名失败改 `WarnAndContinue`；pragma 补理由。

## 第 2 块：文档

- **归档**：15 份移到 `docs/archive/`，并写 `docs/archive/README.md` 索引
  （有意不改写历史原文里的数字）。
- **更新**：README 中英（L4 措辞、测试数改引用 CHANGELOG/CI、体积统一、示例版本）、
  SECURITY / CONTRIBUTING / SKILL（L4）、I18N、SIGNING、JUNK-CALIBRATION、UPDATE、
  LEASE-API、ROADMAP 中英事实基线、HANDOFF。
- **守卫**：`CurrentDocs_DoNotHardcodeTestCounts` 禁止当前声明型文档再写死测试数。
- **scoop manifest**：需要 0.54.0 的已发布 exe hash，发布后更新。

## 验证

- 全量测试（本块开始 1447）；新增守卫均打回旧代码确认变红。
- 布局修复靠真机截图（无自动化布局测试，如实记录）。
- CI `-warnaserror` 本地先跑：0 警告。

## 状态

实现中；完成后发布 v0.54.0 并替换本机（用户默认规则）。
