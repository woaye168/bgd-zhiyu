---
name: zhiyu-release
description: 发布知屿的 Windows 版本，排查 GitHub Actions、安装包校验、升级重启或快捷方式迁移问题。
---

# 安装与发布

安装器为当前用户安装。用户数据和安装目录独立。旧客户端依据 `BGD.Zhiyu`、`Zhiyu.exe` 和 `BGD-Zhiyu-vX.Y.Z-win-x64-Setup.exe` 找到安装位置及附件。中文版显示名可变化。跨语言测试机识别中文快捷方式时需要校验其目标、工作目录和参数，识别失败就保留原链接。

本地验证用 `./scripts/package.ps1 -Version $Version`，传数字版本。完整打包在 Inno Setup 前检查发布目录，安装包和摘要留在 `artifacts/`。`-NoArchive` 也检查内容，保留终端打印的发布目录。可单独运行 `node scripts/publish-check.mjs <目录>`。临时资料勿放进发布目录。

完整脚本可使用 `-IsccPath` 或自动下载校验编译器。验证迁移改动时可先在主分支运行 `gh workflow run upgrade.yml -f fixture=true`，用测试包覆盖真实旧版。此流程仅在干净的 Actions 机器运行。

已获发布授权时，把工作树中的验收成果合入 `main` 并同步远端。确认待发提交与未使用的版本号，再对该提交打标签。`release.yml` 检查标签提交已在远端 `main` 历史中，按标签版本编译，创建安装程序和 SHA-256 摘要。成功后查看 `gh release view $Tag --json assets,url`。客户端会检查公开发行附件的大小和 GitHub 提供的摘要，再调用安装向导。匿名接口限流时可直接核对公开附件。

发行后执行 `gh workflow run upgrade.yml` 验证真实旧版更新模块。更新基准旧版时同步工作流里的版本与 SHA-256、`tests/Upgrade/Program.cs` 及旧版快捷方式名称。报告重启后的版本、配置文件校验及是否保持桌面图标选择。
