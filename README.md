# 知屿

把本地 Markdown 文档和游戏 CSV 配置表组织成独立的只读站点。每个知识库都能单独启动，有自己的固定链接、搜索范围和索引。同一份文件可以同时出现在多个库里。

## 开始使用

1. 从 [GitHub Releases](https://github.com/woaye168/bgd-zhiyu/releases/latest) 下载 Windows x64 的 `Setup.exe`，按中文安装向导操作。已包含 .NET 运行库，需要 Microsoft Edge WebView2 Runtime。旧版 ZIP 用户请先退出旧版再安装，原知识库和配置会保留。
2. 点击「新建知识库」，填写名称，添加文件夹或单个 `.md`、`.csv` 文件。可以调整顺序、改显示名称、停用来源。默认首页列出文档源，也可以选择一篇 Markdown。
3. 保存后点击「启动站点」和「打开站点」。浏览器可收藏本机链接。按 `Ctrl+K` 搜索，回车跳到匹配章节。不同站点可以同时运行，退出桌面程序会停止所有站点。
4. 用原来的编辑器或 Excel 修改源文件。开启自动刷新后，约每 3 秒检查一次变化，阅读页面随后刷新。关闭自动刷新时可用「重建索引」。删除知识库或解除绑定会保留原始文件。

优先读取 UTF-8，支持 GBK。目录首页可用 `index.md`、`README.md`、`AGENTS.md`。支持代码复制、数学公式、Mermaid 预览和导出、明暗主题及手机布局。CSV 按行分批展示，不解析 Excel 工作簿。

忽略规则每行一条，可写 `node_modules`、`*.draft.md`、`private/*`，用 `/` 分隔相对路径。默认跳过 `.git` 和目录联接。图片请与文档一起绑定整个目录，单文件授权不会开放父目录，独立首页同理。

## 访问与隐私

默认仅本机访问，从 31001 开始分配空闲端口，可手动指定。知识库主页可直接切换局域网访问、AI 问答与自动刷新，本机阅读页会保持连接。网络变化后会重新识别网卡。首选网卡决定哪个地址优先显示，其他私网 IPv4 地址也会提供只读访问。请只在可信网络启用局域网，并按需允许 Windows 防火墙的专用网络访问。能访问地址的设备都能查看文档、搜索和读取绑定目录内未忽略的受支持图片。请只绑定准备分享的目录。

管理操作仅在桌面程序可用。文档、搜索、导航都能离线工作。用户数据位于 `%LOCALAPPDATA%\BGD\Zhiyu`，设置页可打开数据目录、查看日志、备份和恢复知识库列表。备份不含原文、API 密钥或索引。聊天记录按库保存于当前浏览器。

## 可选 AI

1. 打开「应用设置 → AI 配置」，填写支持 Responses API 的服务地址（通常以 `/v1` 结尾）和密钥。回环 HTTP 服务允许留空密钥。
2. 刷新列表后选择或输入模型 ID，点击「测试」检查流式工具调用。检测只发测试指令，不发送文档。星澜使用 `POST /responses` 和 `store: false`，模型列表使用 `GET /models`。仅支持 Chat Completions 的服务无法问答。
3. 新建知识库默认开启 AI，旧库沿用保存的开关。AI 配置中可以批量选择知识库，也可在主页单独开关。保存后配置即时生效。用「打开站点」进入本机地址，右下角会出现「问星澜」。局域网链接不提供问答和语义检索。

星澜支持浮窗、拉高、全屏、历史、导出 Markdown、重试、退回编辑、停止生成和问题导航。展开处理记录可查看实际耗时和服务返回的用量。正文中的有效编号可跳转到原文。引用出处和检索资料默认折叠。星澜能在当前库内列出文件、搜索正文、分页读取文档、列出大纲、定位章节、分页读取和搜索 CSV。每次最多 16 轮，最长 5 分钟。

本机配置文件 `ai.json` 会自动生成。已有的 `models` 列表继续有效，未指定默认模型时使用第一项。

```json
{
  "baseUrl": "",
  "defaultModel": "",
  "apiKey": "",
  "models": [],
  "embeddingDir": "D:\\local_models\\bge-m3\\onnx",
  "rerankerDir": "D:\\local_models\\bge-reranker-v2-m3"
}
```

可直接选择已有的 ONNX 模型目录，也可从 [知屿模型仓库](https://github.com/woaye168/bgd-zhiyu-models/releases/tag/models-v1) 下载 BGE-M3 和 BGE-Reranker-v2-M3，各约 2.3 GB。程序在本机数据目录的 `models` 下并发下载，支持取消、续传和 SHA-256 校验。每次下载建议预留 5 GB 可用空间，合并成功后自动配置，清理分片。每库单独缓存向量，缺少模型时仍可全文搜索。

API Key 可用环境变量 `ZHIYU_API_KEY` 提供，也可通过界面保存在本机配置中。环境变量优先。本机配置含明文密钥，请勿分享或提交。

发起问答时，最近的对话、当前页片段和本库检索到的资料会发送到配置的 OpenAI 兼容服务。可选用本机回环 HTTP 或 HTTPS 服务。模型回答请对照出处核实。

## 构建与验证

Windows x64、PowerShell 7、Node.js 24、.NET 10 SDK。管理端使用 WinForms + WebView2，两个 Vue 入口由 Vite 编译。Kestrel 按库提供只读站点。

```powershell
npm ci
dotnet run --project tests/Tools -c Release
dotnet run --project tests/Downloads -c Release
./scripts/package.ps1 -Version 0.3.1
node web/manager/smoke.mjs
node web/site/smoke.mjs
```

打包脚本自动运行双库测试，输出目录为 `artifacts`。Windows 上可继续用脚本打印的测试目录执行真实桌面联测，替换下方示例目录为本次生成的目录。

```powershell
node scripts/desktop.mjs artifacts/0.3.1/win-x64/Zhiyu.exe artifacts/test-<id>
```

## 发布新版本

将变更提交到 `main`。推送新的 `v主版本.次版本.修订号` 标签，GitHub Actions 自动构建、测试、生成 SHA-256 并发布到 Releases，版本号来自标签。以下为下一次发布示例。

```powershell
git push origin main
git tag v0.3.2
git push origin v0.3.2
```

启动时自动检查一次 GitHub 公开发行版，也可以在「应用设置」中手动检查。点击主界面版本号旁的新版提示，即可下载、校验并安装。升级前程序会停止运行中的站点，安装成功后自动重启桌面端。无需登录 GitHub。

## 许可证

与原型项目一致，源代码采用 [GNU AGPL v3](LICENSE)。模型和第三方组件各自遵循其许可证。
