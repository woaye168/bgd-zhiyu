# 知屿维护入口

知屿为 Windows 用户把 Markdown、CSV、TXT、XLSX 和 DOCX 组织为独立站点。本机桌面支持编辑已有 Markdown。优先保持轻量、少配置、少重复入口。站点内的问答功能名为星澜，实际可用模型取决于部署配置。

## 工程价值观

工程的价值不在于做了多少事情，而在于恰到好处地解决了真实问题。

## 按任务定位

跨端查询用 `npm run inspect -- editor.save` 查调用、字段、处理位置和测试。`manager.save` 保存库配置，两者共用 `web/manager/bridge.js` 但窗口独立。只传 `editor`、`manager` 或 `site` 可列出操作。查询即时读取源码，动态路径和展开对象需结合实现判断。

| 场景 | 入口 | 按需打开 `.agents/skills/<名称>/SKILL.md` |
|---|---|---|
| 工程取舍、复杂性评估及 Agent 工作机制设计 | 当前目标、实际约束与已有实现 | `harness-design` |
| 需求取舍、交互 | 当前用户目标和相邻界面 | `zhiyu-product`、`zhiyu-ui` |
| 库设置、文件列表 | `web/manager`、`src/App/Program.cs`、`manager.files` | `zhiyu-ui` |
| Markdown 编辑与保存 | `web/editor`、`src/App/EditorWindow.cs`、`src/Files` | `zhiyu-editor` |
| 阅读、解析、检索 | `web/site`、`src/App/Site.cs`、`src/Content` | `zhiyu-ui` |
| 问答、索引与下载 | `web/site/Chat.vue`、`src/Ai` | `zhiyu-ai`、`zhiyu-models` |
| 验证、安装与更新 | `scripts/test.ps1`、`installer/Zhiyu.iss`、`src/App/Updates.cs` | `zhiyu-testing`、`zhiyu-release` |
| 工作树、临时文件、清理与提交保护 | `git worktree list`、`npm run clean`、`npm run check` | `workspace-hygiene` |

## 本地开发

完整桌面开发环境为 Windows x64、PowerShell 7.3+、Node 24、.NET 10 SDK、Edge 和 WebView2。仓库根执行 `npm ci`，留意提交保护提示。`npm run build` 构建三个入口，随后 `dotnet build src/App -c Release` 将构建产物放进桌面程序。Vite 单独运行没有管理桥和站点 API。

`./scripts/test.ps1 -Scope Editor` 等按影响范围验证。省略参数包含 `npm run check` 和五组常规回归，真实桌面另用 `-Scope Desktop`。改动通信形式或维护指引时，留意检查结果。边界和设计原因见[架构说明](docs/architecture.md)。

## 需要保留的行为

- 在当前工作树内开发和提交。`.agents/worktrees/` 下的独立检出由 Git 管理，勿当作临时目录清理。临时文件放在 `artifacts/scratch/<任务>/`，会话导出留在仓库外。提交前检查暂存差异，可用 `node scripts/repository.mjs` 核验索引。
- 同一个源可被多库引用。删库、重建索引、关闭服务都不能写原文。工具通过库内 ID 查当前快照，禁止按模型传入的任意路径读盘。
- 仅当目标知识库开启局域网访问、AI 和访客 AI 权限时，才允许访客使用问答和语义搜索。访客不能指定模型。网络切换不能打断本机阅读。
- 编辑只用单文件本机桥，勿把系统打开和保存动作映射成 HTTP 或 AI 工具。
- 编辑器只预览已绑定本地目录内的授权图片。保持未修改块的源码和换行，预览失败仍能取回原文。改动定位逻辑时，用屏外旧光标、折行和媒体异步加载检查双向位置。
- 用独立配置和合成资料测试，不假设开发机已有知识库、模型、密钥或可用的私网。保护当前用户的应用数据目录。私有配置、真实文档、模型权重和带密钥的请求都不能进入日志、公开样例或 Git。
- `BGD-Zhiyu` 文件名、应用标识和更新包命名被旧客户端依赖。修改品牌时保持这些兼容字段，迁移测试覆盖已关闭 AI 的旧库及桌面图标选择。
