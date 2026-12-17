# 知屿维护入口

知屿为 Windows 用户把分散的 Markdown 和 CSV 组织为独立站点。用户用自己的编辑器或 Excel 管理文件。优先保持轻量、少配置、少重复入口。星澜是助手名，实际模型由用户选择。

## 从哪里改

| 场景 | 入口 | 关联代码 |
|---|---|---|
| 库列表、设置、开关 | `web/manager/App.vue` | `bridge.js` 通过 WebView2 发消息给 `src/App/Program.cs` 的 `DispatchAsync` |
| 独立站点、网络监听 | `src/App/Site.cs` | `Adapters.cs`、`Library.cs`、`src/Content/Catalog.cs` |
| 导航、全文检索、图片 | `web/site/App.vue` | `src/Content/Search.cs`、`Images.cs` |
| 星澜回答与引用 | `web/site/Chat.vue`、`ChatMessage.vue` | `src/Ai/Chat.cs`、`Responses.cs`、`Tools.cs` |
| 语义索引和下载 | `src/Ai/AiService.cs` | `BgeModel.cs`、`ModelDownload.cs`、`Settings.cs` |
| 安装、升级 | `installer/Zhiyu.iss` | `src/App/Updates.cs`、`.github/workflows/` |

## 本地开发

Windows x64、PowerShell 7、Node 24、.NET 10 SDK、Edge 和 WebView2。仓库根执行 `npm ci`。`npm run build` 一次构建两个入口，随后 `dotnet build src/App -c Release` 将构建产物放进桌面程序。Vite 单独运行没有管理桥和站点 API。

`./scripts/test.ps1 -Scope Manager` 或 `Reader` 运行相应浏览器检查。`-Scope AI` 使用模拟服务和本地样例。省略参数同时运行这三组。`-Scope Desktop` 另行打包并验证隔离的真实桌面、站点和模拟 Responses 服务。根据改动选择能覆盖风险的检查。

## 需要保留的行为

- 同一个源可被多库引用。删库、重建索引、关闭服务都不能写原文。工具通过库内 ID 查当前快照，禁止按模型传入的任意路径读盘。
- 本机管理桥和局域网阅读分离。只在本机提供模型接口。网络切换不能打断本机阅读。
- `%LOCALAPPDATA%\BGD\Zhiyu` 属于用户。用自动生成的隔离目录做测试。私有配置、真实文档、模型权重和带密钥的请求都不能进入日志、测试样例或 Git。
- `BGD-Zhiyu` 文件名、应用标识和更新包命名被旧客户端依赖。修改品牌时保持这些兼容字段，迁移测试覆盖已关闭 AI 的旧库及桌面图标选择。

## 深入维护

参见 [架构与决策](docs/architecture.md) 和 [性能记录](docs/benchmark-0.3.1.md)。专用流程放在 `.agents/skills/` 下，按需打开 `zhiyu-ai`、`zhiyu-testing`、`zhiyu-models` 或 `zhiyu-release` 中的 `SKILL.md`。修改接口或验证命令时同步相应入口。
