---
name: zhiyu-testing
description: 为知屿选择适合改动范围的回归测试，复现桌面、浏览器或多站点集成问题。
---

# 选择验证入口

在项目根目录用 PowerShell 7.3 或更新版本执行，首次检出运行 `npm ci`。

| 改动 | 命令与判据 |
|---|---|
| 管理界面 | `./scripts/test.ps1 -Scope Manager` 在 Edge 模拟 WebView 消息，覆盖导航、保存、错误与升级按钮 |
| 阅读或引用 | `./scripts/test.ps1 -Scope Reader` 在 Edge 用内存构建及模拟 API 验证窄屏、流式渲染、历史与出处 |
| 只读工具或模型 | `./scripts/test.ps1 -Scope AI` 使用固定样例，不请求真实模型服务 |
| 文件或 Office 解析 | `./scripts/test.ps1 -Scope Files` 校验锁、权限、编码、并发、隐藏内容、分页和锚点 |
| Markdown 编辑器 | `./scripts/test.ps1 -Scope Editor` 覆盖所见即所得、源码、差异与显式保存 |
| 桥接、网络、站点及完整联调 | `./scripts/test.ps1 -Scope Desktop` 启动隔离的 WinForms、WebView2、Edge 与本机模拟服务，打印截图目录 |

默认 `./scripts/test.ps1` 运行前五组。桌面检查需要可交互的 Windows 桌面，命令会暂时监听测试站点的私网端口。使用新建的 `artifacts/test-<32位ID>` 配置，不要传用户数据目录。应用的 `--smoke` 参数要求目标目录尚不存在，失败时查看该测试目录的 `error.log`。`--preview` 只用于独立测试配置。

若 CI 的桌面环境无法连接 WebView2，分别记录模拟 UI 的覆盖范围和真实安装模块的结果。版本升级验收可使用 `zhiyu-release` 中的干净测试机流程。
