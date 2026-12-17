# 知屿维护入口

知屿为 Windows 用户把 Markdown、CSV、TXT、XLSX 和 DOCX 组织为独立站点。本机桌面支持编辑已有 Markdown。优先保持轻量、少配置、少重复入口。星澜是助手名，实际模型由用户选择。

## 从哪里改

| 场景 | 入口 | 关联代码 |
|---|---|---|
| 库列表、设置、开关 | `web/manager/App.vue` | `bridge.js` 通过 WebView2 发消息给 `src/App/Program.cs` 的 `DispatchAsync` |
| 独立站点、网络监听 | `src/App/Site.cs` | `Adapters.cs`、`Library.cs`、`src/Content/Catalog.cs` |
| 导航、全文检索、图片 | `web/site/App.vue` | `src/Content/Search.cs`、`Images.cs` |
| 星澜回答与引用 | `web/site/Chat.vue`、`ChatMessage.vue` | `src/Ai/Chat.cs`、`Responses.cs`、`Tools.cs` |
| 语义索引和下载 | `src/Ai/AiService.cs` | `BgeModel.cs`、`ModelDownload.cs`、`Settings.cs` |
| 安装、升级 | `installer/Zhiyu.iss` | `src/App/Updates.cs`、`.github/workflows/` |
| 文件工具和编辑窗口 | `web/manager/FileBrowser.vue`、`web/editor` | `src/App/FileTools.cs`、`EditorWindow.cs`、`src/Files` |
| 混合节点、往返和定位 | `web/editor/hybrid.js`、`nodes.js`、`position.js` | `src/Files/EditorImages.cs`、`web/editor/media.js` |
| Word、Excel、纯文本 | `src/Content/OfficePackage.cs`、`Word.cs`、`Workbook.cs` | `web/site/Workbook.vue`、`PlainText.vue`、`src/Ai/Rows.cs` |

## 本地开发

Windows x64、PowerShell 7.3+、Node 24、.NET 10 SDK、Edge 和 WebView2。仓库根执行 `npm ci`。`npm run build` 一次构建三个入口，随后 `dotnet build src/App -c Release` 将构建产物放进桌面程序。Vite 单独运行没有管理桥和站点 API。

`./scripts/test.ps1 -Scope Manager`、`Reader` 或 `Editor` 运行相应浏览器检查。`-Scope AI` 使用模拟服务和本地样例，`Files` 覆盖 Office 和文件冲突。省略参数运行这五组。`-Scope Desktop` 另行打包并验证隔离的真实桌面、站点和模拟 Responses 服务。

## 需要保留的行为

- 同一个源可被多库引用。删库、重建索引、关闭服务都不能写原文。工具通过库内 ID 查当前快照，禁止按模型传入的任意路径读盘。
- 局域网问答随库受 `LanAi` 控制，服务端固定默认模型。编辑只用单文件本机桥，勿把系统打开和保存动作映射成 HTTP 或 AI 工具。网络切换不能打断本机阅读。
- 编辑器只预览已绑定本地目录内的授权图片。保持未修改块的源码和换行，预览失败仍能取回原文。改动定位逻辑时，用屏外旧光标、折行和媒体异步加载检查双向位置。
- `%LOCALAPPDATA%\BGD\Zhiyu` 属于用户。用自动生成的隔离目录做测试。私有配置、真实文档、模型权重和带密钥的请求都不能进入日志、测试样例或 Git。
- `BGD-Zhiyu` 文件名、应用标识和更新包命名被旧客户端依赖。修改品牌时保持这些兼容字段，迁移测试覆盖已关闭 AI 的旧库及桌面图标选择。

## 深入维护

参见 [架构与决策](docs/architecture.md) 和 [性能记录](docs/benchmark-0.3.1.md)。专用流程放在 `.agents/skills/` 下，按需打开 `zhiyu-ai`、`zhiyu-testing`、`zhiyu-models` 或 `zhiyu-release` 中的 `SKILL.md`。修改接口或验证命令时同步相应入口。
