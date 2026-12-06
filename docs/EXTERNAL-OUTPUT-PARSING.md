# 外部命令输出解析约定

> 本文是**硬约定**，不是建议。违反它的代码会在 review 里被打回。

## 一句话

**永不按位置解析外部命令的输出。**

## 为什么

`ScheduledTaskService` 是这个规则的代价。

旧实现：

```csharp
Arguments = "/query /fo CSV /nh";
...
Name    = parts[0];
Path    = parts[1];   // ← 以为是「要运行的任务」
Status  = parts[2];
LastRun = parts[3];
NextRun = parts[4];
```

真实输出（2026-12-06 实测）：

```
"\AliProctectUpdate","2026/12/6 14:46:17","就绪"
```

只有 **3 列**。于是 `Path` 被填成「2026/12/6 14:46:17」，`Status` 被填成「就绪」。

后果不是崩溃，是**静默失效**：

- `IsScheduledTaskProcess` 拿路径去比，永远比不中
- `IsScheduledTask` 恒为 `false`
- `UnusedDetector` 里「计划任务不算闲置」的排除规则，从上线起就是死的
- 计划任务管理的进程（各类更新器、遥测任务）一直被当作闲置候选

这条 bug 活了多个版本，因为**没有任何东西会报错**——数据看起来"有值"，只是全错。
这比崩溃难发现得多。

## 规则

### 1. 先确认输出形态，再写解析

拿到命令后，**第一件事是在真机上看它到底输出什么**：

```bash
# Git Bash 下必须加 MSYS_NO_PATHCONV=1，否则 /query 会被当路径转换
MSYS_NO_PATHCONV=1 schtasks /query /fo CSV /nh | head -1
MSYS_NO_PATHCONV=1 schtasks /query /fo CSV /v  | head -1
```

不要根据文档或记忆写。Windows 各版本、各语言下输出都可能不同。

### 2. 优先用「带表头 + 按列名」

| 方式 | 是否可接受 |
|---|---|
| 按位置索引 `parts[3]` | ❌ **永不** |
| 硬编码列名 | ⚠️ 仅当输出语言固定，且要写明依据 |
| 列名别名表（多语言） | ✅ 首选 |
| 表头 + 值形态兜底 | ✅ 未知语言时的降级 |
| 表头都没有 | ❌ 换一种调用方式 |

`ScheduledTaskService` 的实现是三层：

```csharp
1. FindColumn(header, TaskNameHeaders)      // 中/繁/英/日/韩/德/法
2. GuessTaskNameColumn(sample, ...)         // 值以 \ 开头 = 任务名
   GuessTaskToRunColumn(...)                // 值含 .exe/.bat/... = 路径
3. 都失败 → 返回空 + 记 diag
```

### 3. 列名不存在时，**宁可不可用，也不要猜**

第三层是硬要求。返回空会让人发现"这个字段没了"；返回错数据会让人以为什么都正常。

```csharp
if (nameCol < 0 || pathCol < 0)
{
    // 拒绝猜测：宁可不识别，也不把时间戳当路径
    return result;
}
```

### 4. 必须有 diag

失败要能解释。`ScheduledTaskService.LastDiag` 取值：

| 值 | 含义 |
|---|---|
| `ok` | 按列名或形态正常解析 |
| `shape_fallback` | 列名不认识，按值形态定位成功 |
| `columns_unknown` | 表头有了但定位不到 → 返回空 |
| `no_header` | 找不到表头 → 返回空 |
| `timeout` / `process_start_null` / `exception:...` | 调用层失败 |

排查"为什么计划任务识别不到"时，第一眼看这个值。

### 5. 必须有源码守卫

加一条测试断言文件里不含位置索引：

```csharp
Assert.DoesNotContain("parts[0]", src);
Assert.DoesNotContain("parts[1]", src);
```

这不是形式主义。位置索引的问题在于它**永远不报错**，唯一能拦住它的就是结构断言。

### 6. 可单测的解析函数与 IO 分离

```csharp
public List<ScheduledTaskInfo> Enumerate()          // 调外部命令
public static List<ScheduledTaskInfo> Parse(string output, out string diag)   // 纯函数
```

`Parse` 是 `static` 且不碰文件系统——这样真实输出可以粘进测试做回归，
不需要在 CI 上跑 `schtasks`。

## 已应用的地方

| 位置 | 做法 |
|---|---|
| `ScheduledTaskService` | `/fo CSV /v` + 列名别名 + 形态兜底 + `LastDiag` |

## 新增外部命令解析时的检查清单

- [ ] 真机抓过真实输出（含表头）
- [ ] 确认过当前语言的列名与列数
- [ ] 按列名解析（有别名表）
- [ ] 未知语言有形态兜底
- [ ] 定位失败返回空，不猜位置
- [ ] 有 `LastDiag` 之类的可观测状态
- [ ] 有源码守卫断言不含 `parts[N]`
- [ ] `Parse` 是纯函数，能被单元测试覆盖
