# 自动更新：设计边界与失败模式

> v0.33.0 起。本文说明"为什么这样做"，实现见
> `src/MemPilot.Core/Services/UpdateService.cs` 与
> `src/MemPilot.Core/Helpers/UpdateInstaller.cs`。

## 默认检查，可关闭

> v0.68.0 更正：早期版本默认关闭，2026-12-11 已决定改为默认开启检查；本文此前滞后，
> 与 `AppConfig.UpdateCheckEnabled = true` 不符。

一个"读进程内存、挂起/结束进程"的工具，联网行为必须说清楚：

- `AppConfig.UpdateCheckEnabled` 默认 **true**；设置页有显式开关，关闭**立即生效**
  （包括启动后 8 秒等待期间）。
- **唯一**的出站请求是 `GET api.github.com/.../releases/latest`。
- 不带机器名、用户名、进程列表、使用统计、token。只带 `User-Agent: MemPilot/<version>`。
- 24 小时最多一次（`UpdateLastCheckUtc` 节流），避免每次启动都打一次。
- **检查不等于安装**：发现新版本只弹托盘气泡，下载与安装都必须用户显式确认。
- 旧配置里保存的 `false` 保持不变（不暗改用户偏好）。

## 六个失败模式与对应处置

更新器出错的代价远高于"没更新"，所以每一条都默认**保守**。

| 失败模式 | 处置 | 在哪 |
|---|---|---|
| 离线 / 超时 / DNS 失败 | 静默返回 `Checked=false`，不弹窗、不打断用户 | `UpdateService.CheckAsync` catch |
| GitHub API 非 200 | 返回错误信息，设置页显示"检查失败：…"，不影响当前版本 | 同上 |
| 版本号不可解析（`nightly-2026`） | **拒绝**，不做任何猜测；宁可漏更新 | `VersionCompare.TryParse` |
| 候选版本不严格新于当前 | 不提供更新（防降级攻击） | `VersionCompare.ShouldUpgrade` |
| release 缺 `-win-x64.exe` 或 `SHA256SUMS.txt` | 检查算成功，但**拒绝安装**并说明原因 | `UpdateService.CheckAsync` |
| 下载后 SHA256 不匹配 | **删除文件**并返回失败；不留半成品 | `UpdateService.DownloadVerifiedAsync` |

## 自替换为何要一个批处理

Windows 不允许覆盖正在运行的 exe。业内常见做法是"退出时起个小脚本 sleep 几秒再 copy"，
它有三个已知坏结果：

1. 主进程没退干净 → copy 时文件被锁 → 目录半更新；
2. 新 exe 起不来 → 旧 exe 已被覆盖 → 彻底不可用；
3. 用 `taskkill /f` 杀 → 连带用户未保存的工作。

生成的 `apply-update.cmd` 对应地做四件事：

```
等 PID 退出（最多 ~30s，等不到就 exit 3 放弃）
  → move 当前 exe 为 .old
  → copy 新 exe 到位
  → 重启，删除下载文件，自删
任何一步失败 → 把 .old move 回去（:rollback）
```

**关键约束**（由 `UpdateInstallerTests` 钉住）：

- 脚本里**不出现** `taskkill`（断言 `DoesNotContain`）；
- `move → .old` 必须在 `copy` 之前（否则失败时无回滚素材）；
- 成功路径与回滚路径都要删除下载文件（否则半成品会被下次误用）；
- 脚本**纯 ASCII**（cmd 按 ANSI 读 UTF-8 会乱码），且**行尾统一 CRLF**
  （只有 LF 时 `goto`/label 解析失败——这条是本版真机上抓到的）。

## 为什么不做

| 不做 | 原因 |
|---|---|
| 增量（delta）更新 | 收益是省流量，成本是一整套 patch 格式与回滚矩阵；单个 exe 才 ~0.7 MB zip / 62 MB |
| 后台常驻更新进程 | 又一个常驻进程，与"内存工具不该自己吃内存"直接冲突 |
| 静默自动安装 | 对一个会结束进程的工具，静默替换二进制是不可接受的风险 |
| 自带安装 runtime | 会把安装包从 ~600 KB 推到 60+ MB；改为检测后引导 |

## 与 winget 的关系

两条路径并存，互不干扰：

- winget 用户由 `winget upgrade` 更新（`tools/gen-winget-manifest.ps1` +
  `.github/workflows/winget.yml` 维护 manifest）；
- 便携版用户由本模块更新。

**没有**让自动更新去调用 winget：那会在未安装 winget 的机器上失败，
也会让"谁在改我的文件"变得不可追踪。
