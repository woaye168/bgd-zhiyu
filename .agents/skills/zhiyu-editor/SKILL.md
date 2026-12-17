---
name: zhiyu-editor
description: 修改或排查知屿 Markdown 编辑行为，包括混合语法、源码往返、滚动定位、媒体预览与保存冲突。纯布局调整用 zhiyu-ui。
---

# 从编辑现象找到实现

前端文件相对 `web/editor/`。跨端用 `npm run inspect -- editor.save` 或 `editor.image` 查当前行号。用合成文档或独立副本复现。

| 现象 | 先查 | 核对行为 |
|---|---|---|
| 切换模式后跳走、长图加载后回弹 | `App.vue` 的 `switchMode` → `position.js` 的 `capture`、`restore` | 切换前捕获，DOM 更新后恢复。可见选区保留方向，屏外旧光标让位于阅读区域。检查 `restore` 内的 `align` 和 `stop`，用户滚动后停止校正。 |
| 行号、跳行或折行偏移 | `App.vue` 的 `navigateLine` → `position.js` 的 `jumpToLine`、`gutter` | 区分源码行和屏幕折行。`hybrid.js` 的 `zhiyuRanges()` 连接 ProseMirror 位置和 LF 草稿的 UTF-16 偏移。 |
| 编辑后原文被重排或意外整篇回退 | `markdown.js` 的 `sourceReason`、`visualDocument` → `hybrid.js` 的 `attachHybrid`、`rebuild` | 保留未改块的原文和间距。未知语法先局部保留，整篇无法安全往返时继续允许源码编辑。 |
| 图片、图表、公式无法预览 | `nodes.js` → `media.js` 的 `preview`，本机图片再查 `src/Files/EditorImages.cs` | 保留原始表达式和缺图状态，单文件绑定不授予父目录权限。 |
| 外部改动或保存冲突 | `App.vue` 的 `refresh`、`save` → `src/App/EditorWindow.cs` → `src/Files/MarkdownFile.cs` | 轮询只提供变更通知。保存按用户刚看到的版本核对磁盘，覆盖前仍可能发生第二次冲突。保留提交后的新输入。 |

在仓库根运行 `./scripts/test.ps1 -Scope Editor`。定位问题看 `position-test.mjs`，原文差异看 `hybrid-test.mjs`，交互与冲突看 `smoke.mjs`。复现保存问题时比较完整文本差异，例如勾选一个任务只应改变对应标记。涉及磁盘或桌面桥时按 `zhiyu-testing` 补测。
