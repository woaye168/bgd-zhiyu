---
name: zhiyu-models
description: 维护知屿 BGE 向量和重排模型的来源、清单、GitHub 分片下载、校验及本地推理。
---

# 模型分发

[模型仓库](https://github.com/woaye168/bgd-zhiyu-models) 单独维护来源、许可证及发布流程。应用仓库仅存固定版本、文件名、大小和摘要。更换上游版本时先核对转换来源和再分发条款。

`src/Ai/ModelDownload.cs` 以固定版本读取清单，校验每片和完整文件，合并后由桌面端保存目录。更改清单结构、片大小或版本时同时调整验证和 `tests/Downloads`。保持旧版资源地址有效。已有文件校验失败时保留原件，取消后保留可续传分片。

```powershell
dotnet run --project tests/Downloads -c Release
dotnet run --project tests/Search -c Release -- --models $ModelRoot
```

第一条使用离线样例。第二条要求 `$ModelRoot` 下有 `bge-m3/onnx` 和 `bge-reranker-v2-m3`。校验输出维度、相似度排序、缓存命中和失效。完整下载验证用 `dotnet run --project tests/Downloads -c Release -- live embedding $EmptyRoot`，重排用 `reranker`，每套需要约 2.3 GB 流量和约 5 GB 空间，选择独立空目录。
