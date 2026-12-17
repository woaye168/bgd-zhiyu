---
name: zhiyu-testing
description: 为知屿选择适合改动范围的回归测试，复现桌面、浏览器或多站点集成问题。
---

# 选择验证入口

在项目根目录用 PowerShell 7.3 或更新版本执行，首次检出运行 `npm ci`。

| 改动 | 命令与判据 |
|---|---|
| 技能、跨端消息、站点路由 | `npm run check` 或 `./scripts/test.ps1 -Scope Knowledge` 检查指引、静态调用和分析工具样例。动态路径只提示，字段展开和业务行为按对应模块验证。 |
| 管理界面 | `./scripts/test.ps1 -Scope Manager` 在 Edge 模拟 WebView 消息，覆盖导航、保存、错误与升级按钮 |
| 阅读或引用 | `./scripts/test.ps1 -Scope Reader` 在 Edge 用内存构建及模拟 API 验证窄屏、流式渲染、历史与出处 |
| 只读工具或模型 | `./scripts/test.ps1 -Scope AI` 使用固定样例，不请求真实模型服务 |
| 文件或 Office 解析 | `./scripts/test.ps1 -Scope Files` 校验锁、权限、编码、并发、隐藏内容、分页和锚点 |
| Markdown 编辑器 | `./scripts/test.ps1 -Scope Editor` 运行基本交互、混合语法往返和长文定位三组检查，包含选区、行号、媒体加载与外部重载 |
| 桥接、网络、站点及完整联调 | `./scripts/test.ps1 -Scope Desktop` 启动隔离的 WinForms、WebView2、Edge 与本机模拟服务，打印截图目录 |

默认 `./scripts/test.ps1` 运行除 Desktop 外的各组。桌面检查需要可交互的 Windows 桌面。`--smoke` 与 `--preview` 在 127.0.0.1 和 127.0.0.2 分别验证本机和访客权限。只在可信网络上验证真实网卡时使用 `./scripts/test.ps1 -Scope Desktop -RealLan`，该模式会临时对私网开放测试站点。

`artifacts/runs/<32位ID>/profile` 是本轮隔离配置，`--smoke` 要求目标尚不存在，`--preview` 仅打开本轮测试配置。截图和失败日志查看终端打印的诊断目录。

临时工程放在 `artifacts/scratch/` 的独立子目录，用完清理自己的文件。`npm run clean` 仅预览，`-- --apply` 清理已过期的受管诊断。中断或归属不明的目录保留，避免误删正在运行的资料。

混合编辑需要对比修改前后的原文，覆盖待办单字符变化、特殊片段、重复段落和跨模式编辑。真实桌面检查包含 Ctrl+G 定位往返。用户文档只用独立副本验证，不随测试或发布提交。文件列表性能要区分等待数据和主线程停顿，测量大目录首页传输条数及读取时的返回能力。

若 CI 的桌面环境无法连接 WebView2，分别记录模拟 UI 的覆盖范围和真实安装模块的结果。版本升级验收可使用 `zhiyu-release` 中的干净测试机流程。
