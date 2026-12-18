---
name: zhiyu-release
description: 发布知屿的 Windows 版本，排查 GitHub Actions、安装包校验、升级重启或快捷方式迁移问题。
---

# 安装与发布

安装器为当前用户安装。用户数据和安装目录独立。旧客户端依据 `BGD.Zhiyu`、`Zhiyu.exe` 和 `BGD-Zhiyu-vX.Y.Z-win-x64-Setup.exe` 找到安装位置及附件。中文版显示名可变化。跨语言测试机识别中文快捷方式时需要校验其目标、工作目录和参数，识别失败就保留原链接。

本地验证用 `./scripts/package.ps1 -Version $Version`，传数字版本。完整打包在 Inno Setup 前检查发布目录，安装包和摘要留在 `artifacts/`。`-NoArchive` 也检查内容，保留终端打印的发布目录。可单独运行 `node scripts/publish-check.mjs <目录>`。临时资料勿放进发布目录。

完整脚本可使用 `-IsccPath` 或自动下载校验编译器。验证迁移改动时可先在主分支运行 `gh workflow run upgrade.yml -f fixture=true`，用测试包覆盖真实旧版。此流程仅在干净的 Actions 机器运行。

获授权后，确认验收提交已进入远端 `main`，使用未占用的版本号打标签。GitHub Actions 构建成功、正式 Release 及安装包和 SHA-256 摘要可用即完成发布。用户通过客户端自行升级，未经明确要求不额外下载复验或操作本机正式环境。

仅当变更影响安装、升级、校验或迁移行为，或用户明确要求时，执行 `gh workflow run upgrade.yml`。升级测试的基准版本、目标版本及基准安装包 SHA-256 不随普通发布更新，验证前按需同步工作流与 `tests/Upgrade/Program.cs`，确认升级重启、配置及快捷方式保留正常。
