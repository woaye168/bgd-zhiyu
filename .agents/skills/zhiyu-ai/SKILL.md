---
name: zhiyu-ai
description: 修改知屿星澜的 Responses 流、只读工具、检索策略、引用呈现或问答性能时使用。
---

# 星澜问答

`npm run inspect -- site.chat` 定位问答调用和路由，协议边界见 `docs/architecture.md`。

- 读者的 `/api/chat` 接收历史和当前文档 ID。`Site.cs` 按知识库检查访客权限，访客请求只转发消息和文档 ID，模型由服务端决定。上游是 `POST <baseUrl>/responses`，工具名在 `Tools.cs`，模型发现单独访问 `/models`。
- `Rows.cs` 负责原始行和工作表。TXT `t-N`、XLSX `x-可见工作表序号-原始行号` 和 DOCX `h-N` 必须与全文搜索及阅读页一致。工作表从 0、原始行从 1 计数。缓存命中率用全部请求的命中总量除以输入总量，缺少任何一轮用量时避免显示臆测数字。
- `Responses.cs` 按输出序号累积函数参数，续接使用 `call_id`。真实中转可能只在完成事件返回完整项目。无状态模式保留必要输入，模型拒绝或未调用工具时要给出可操作的提示。只把面向读者的内容写进回答和历史。
- `Chat.cs` 并行执行独立查询，按协议顺序写回。`number` 指向本轮资料，前端不能按去重后的下标重新编号。工具持续时间可重叠，不应用求和估计总耗时。模型没有提供的计数留空。
- 新增或调整检索缓存时，用不同库的同名文件、相同查询以及重建前后两份快照验证失效。关注首条命中、取消和引用位置。

`./scripts/test.ps1 -Scope AI` 验证模拟流及检索。涉及呈现时跑 `-Scope Reader`。真实压测入口 `dotnet run --project tests/Benchmark -c Release -- --live 2` 使用当前配置、合成样例和真实服务，可能计费。对比时记录模型、索引状态、样本量与失败行，保留退化案例。历史基线在 `docs/benchmark-0.3.1.md`。
