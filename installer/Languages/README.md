# installer/Languages/ChineseSimplified.isl

Inno Setup 的简体中文语言文件（安装向导界面文案）。

## 为什么仓库里要放一份

Inno Setup 官方发行版**不含**中文语言文件。实测 6.7.1 的 `Languages/` 目录有 29 个
`.isl`（Arabic、Japanese、Korean、Russian…），**没有中文**；官方仓库的
`Files/Languages/Unofficial` 目录里也没有。

原 `mempilot.iss` 写的是：

```
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
```

`compiler:` 前缀指向 **Inno Setup 安装目录**。那个文件不存在 → `ISCC` 报
`Couldn't open include file` → **安装器从写出来那天起就编译不过**。

没人发现的原因很简单：`release.yml` 里从来没有 ISCC 步骤，
所以这个 `.iss` 从 0.33.0 写出来到 0.41.0 之间一次都没被真正编译过。

## 来源

| 项 | 值 |
|---|---|
| 仓库 | https://github.com/kira-96/Inno-Setup-Chinese-Simplified-Translation |
| 文件 | `ChineseSimplified.isl`（main 分支） |
| 许可 | **MIT** |
| 适用版本 | Inno Setup **6.5.0+**（本项目用 6.7.1） |
| 维护者 | Zhenghan Yang (Kira) |
| 活跃度 | 417 stars / 58 forks，2026-11 仍在更新 |
| 取用日期 | 2026-12-06 |

该仓库 README 明确给出了 CI 用法：**文件入库 + 相对路径引用**，即
`MessagesFile: "Languages\ChineseSimplified.isl"`（相对 `.iss` 所在目录）。
这正是我们采用的方式 —— 不依赖构建机上有这份文件。

## 怎么更新

```bash
gh api repos/kira-96/Inno-Setup-Chinese-Simplified-Translation/contents/ChineseSimplified.isl \
  --jq '.content' | base64 -d > installer/Languages/ChineseSimplified.isl
```

（用 `gh api` 而不是 `curl raw.githubusercontent.com`：后者在本机网络下会被重置。）

升级 Inno Setup 大版本时，先确认这份翻译的「适用版本」区间覆盖新版本。
`tests/MemPilot.Tests/DistributionTests.cs` 有一条守卫断言这个文件存在，
删掉它会让测试变红。
