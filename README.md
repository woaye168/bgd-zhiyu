# BGD · 知屿

把本地 Markdown 文档和游戏 CSV 配置表组织成独立的只读站点。每个知识库都能单独启动，有自己的固定链接、搜索范围和索引。同一份文件可以同时出现在多个库里。

## 开始使用

1. 从 [GitHub Releases](https://github.com/woaye168/bgd-zhiyu/releases/latest) 下载 Windows x64 ZIP，完整解压，运行 `Zhiyu.exe`。已包含 .NET 运行库，需要 Microsoft Edge WebView2 Runtime。
2. 点击「新建知识库」，填写名称，添加文件夹或单个 `.md`、`.csv` 文件。可以调整顺序、改显示名称、停用来源。默认首页列出文档源，也可以选择一篇 Markdown。
3. 保存后点击「启动站点」和「打开站点」。浏览器可收藏本机链接。按 `Ctrl+K` 搜索，回车跳到匹配章节。不同站点可以同时运行，退出桌面程序会停止所有站点。
4. 用原来的编辑器或 Excel 修改源文件。开启自动刷新后，约每 3 秒检查一次变化，阅读页面随后刷新。关闭自动刷新时可用「重建索引」。删除知识库或解除绑定会保留原始文件。

优先读取 UTF-8，支持 GBK。目录首页可用 `index.md`、`README.md`、`AGENTS.md`。支持代码复制、数学公式、Mermaid 预览和导出、明暗主题及手机布局。CSV 按行分批展示，不解析 Excel 工作簿。

忽略规则每行一条，可写 `node_modules`、`*.draft.md`、`private/*`，用 `/` 分隔相对路径。默认跳过 `.git` 和目录联接。图片请与文档一起绑定整个目录，单文件授权不会开放父目录，独立首页同理。

## 访问与隐私

默认仅本机访问，从 31001 开始分配空闲端口，可手动指定。局域网开关会为本机私网 IPv4 地址开启只读访问，网络切换后需重启站点。请只在可信网络启用，允许 Windows 防火墙的专用网络访问。能访问地址的设备都能查看文档、搜索和读取绑定目录内未忽略的受支持图片。请只绑定准备分享的目录。

管理操作仅在桌面程序可用。文档、搜索、导航都能离线工作。用户数据位于 `%LOCALAPPDATA%\BGD\Zhiyu`，设置页可打开数据目录、查看日志、备份和恢复知识库列表。备份不含原文、API 密钥或索引。聊天记录按库保存于当前浏览器。

## 可选 AI

在应用设置中打开 AI 配置，编辑本机 `ai.json`。文件首次运行自动生成。每个知识库单独勾选 AI，配置有变化后请重启站点。语义搜索和问答只在本机链接提供。

```json
{
  "baseUrl": "https://openllm.codejoy.games/v1",
  "apiKey": "",
  "models": [],
  "embeddingDir": "D:\\local_models\\bge-m3\\onnx",
  "rerankerDir": "D:\\local_models\\bge-reranker-v2-m3"
}
```

本地 BGE 模型使用 ONNX、对应的外部权重及 `tokenizer.json`，不随程序分发。缺少模型时可继续使用关键词搜索。向量缓存按知识库分开保存。启用远程问答需在 `models` 数组填入可用模型 ID，并通过环境变量 `ZHIYU_API_KEY` 或本机 `apiKey` 字段提供凭据。环境变量优先。请勿提交凭据。

发起问答时，最近的对话、当前页片段和本库检索到的资料会发送到配置的 OpenAI 兼容服务。可选用本机回环 HTTP 或 HTTPS 服务。模型回答请对照出处核实。

## 构建与验证

Windows x64、PowerShell 7、Node.js 24、.NET 10 SDK。管理端使用 WinForms + WebView2，两个 Vue 入口由 Vite 编译。Kestrel 按库提供只读站点。

```powershell
npm ci
./scripts/package.ps1 -Version 0.1.0
node web/site/smoke.mjs
```

打包脚本自动运行双库测试，输出目录为 `artifacts`。Windows 上可继续用脚本打印的测试目录执行真实桌面联测，替换下方示例目录为本次生成的目录。

```powershell
node scripts/desktop.mjs artifacts/0.1.0/win-x64/Zhiyu.exe artifacts/test-<id>
```

## 发布新版本

将变更提交到 `main`。推送新的 `v主版本.次版本.修订号` 标签，GitHub Actions 自动构建、测试、生成 SHA-256 并发布到 Releases，版本号来自标签。以下为下一次发布示例。

```powershell
git push origin main
git tag v0.1.1
git push origin v0.1.1
```

更新时关闭旧版，将新的 ZIP 解压到新目录运行，保留原有知识库配置。设置中的「查看更新」会打开 GitHub 发布页面。
