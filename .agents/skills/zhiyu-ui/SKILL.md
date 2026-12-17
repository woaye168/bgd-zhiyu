---
name: zhiyu-ui
description: 调整知屿管理端、阅读站点或编辑窗口的布局、控件、文案、主题、键盘交互与窄屏适配。
---

# 先确定用户在哪个窗口操作

按钮文字、`aria-label` 和相邻组件可定位交互，该目录的 `style.css` 定义窗口风格。跨端可查 `npm run inspect -- manager.files` 或 `site.sheet`。测试命令为 `./scripts/test.ps1 -Scope <范围>`。

| 窗口 | 组件与样式入口 | 范围与检查场景 |
|---|---|---|
| 管理端 `web/manager/` | `App.vue` 组织页面，`FileBrowser.vue` 管文件列表，`ToolMenu.vue` 提供次级操作面板 | `Manager`，用 860×600 和常规窗口检查长路径、菜单边缘与加载中返回。 |
| 阅读站点 `web/site/` | `App.vue`、`Viewer.vue` 管阅读布局，问答另看 `Chat.vue` 和 `chat.css` | `Reader`，检查浅色、`.dark` 和 375px 窄屏。长表格或代码应在内容区滚动。 |
| 编辑窗口 `web/editor/` | `App.vue`、`Toolbar.vue` 管操作区，`nodes.css` 管媒体节点，`position.css` 管行号与定位 | `Editor`，检查窄窗、长行和两个模式。改变文字度量或滚动容器时用 `zhiyu-editor` 复查定位。 |

## 交互自查

- 优先复用已有入口，例如把文件的低频操作放在该行的“更多操作”里，保留键盘可达性。
- 复用所在窗口的颜色变量与图标尺寸。图标按钮提供可读名称和悬停提示，检查 Tab 焦点、Esc 关闭及焦点返回。
- 对异步操作检查等待、空结果、失败后重试和重复点击。只禁用会冲突的操作，避免刷新时清空已有内容或抢走焦点。
- 在对应的 `smoke.mjs` 中按用户可见行为补断言。浏览器模拟未覆盖的原生窗口或桥接行为按 `zhiyu-testing` 做桌面验证。
