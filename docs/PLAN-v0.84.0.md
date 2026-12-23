# v0.84.0 实施计划：安全收紧（Windows 处置面 + Linux 节点 P0，修完冻结）

> 状态：✅ 已完成并发布 v0.84.0（2026-12-23；tag `v0.84.0` → `c20eb82`，证据 `EV-20261223-001`（1922 tests），
> 审批 `AR-20261223-0002-c9c4` → job `J-20261223-000189-12ba` succeeded）。
> 依据：`2026-12-22 综合复盘`（R-03/R-04/R-05/R-06/R-08）与用户批准的 5 版渐进计划。
> 本版不加新功能；所有改动都是收紧既有行为或消除明确的语义缺陷。

## 范围

1. **R-03 KillPlan 使用 live 快照**：删除候选内嵌 `ProcessInfo` 优先分支，始终按传入的 live 快照解析；
   计划层身份容差与执行层 `OpenVerified` 口径写清并测试。
2. **R-04 归族安全**：`AppIdentityCatalog` 的发布者兜底仅用已验证签名主体；通用运行时
   （python/node/git 等）不提供整族静默 L4（确认框展示全部目标 + 路径/命令行 + 跨项目警示）；
   `MultiProcessApps` 补 `wechat`/`wecom` 旧名。
3. **R-08 统一 KillService**：预览冻结 `PlanId`（PID+startTime），执行只接受该集合并再校验 live 身份；
   合并项目页与占用账本两套流程与互斥。
4. **R-05 Node observe-only 不写 cgroup**：解冻仅限本工具拥有的 scope；重启后重建 ownership 与超时计时；
   `UnfreezeAll` 写失败不移除。
5. **R-06 Node web 错误语义与安全**：写失败返回非 2xx；写操作要求 token 或严格 Origin/Content-Type；
   token 常量时间比较；`NodeApiClient` 禁重定向、限响应体、拒绝链路本地地址。

## 不做

- 不再扩 Linux 功能（本版修完 P0 即冻结）；不新增页面/观测维度；不改处置判定规则（只收紧边界）。

## 验收

- 每个新守卫先证明「旧代码红」，再在新代码绿；必要时登记 `tools/mutation-registry.json`。
- 全量 `dotnet test` 绿；App/Node `-warnaserror` 0 警告。
- 开发版 UI 冒烟（dummy 项目 + 临时数据目录，不碰真实进程）覆盖确认框与并发。
- Node 修复只在 Windows 伪树上验证，文档如实标注「真实 Linux 未验证」。
- 走码头审批链发布 v0.84.0，完成回执/本机替换/`wharf version complete`。
