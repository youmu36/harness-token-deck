# 采集与持久化

[返回索引](../README.md) · [来源定义](../../src/Engine/Sources/SourceCatalog.cs) · [扫描](../../src/Engine/Collection/ScanCoordinator.cs) · [入账](../../src/Engine/Usage/UsageWriter.cs)

- 五源共用入账和查询。识别本机位置、增量读取、协议解析分别由 Locations、Reader 和 Parser 管理。只读已复核的位置，禁止向来源目录写入数据。
- 首次启动自动启用可确认的来源。Codex 支持空配置根或提前登记 .codex 和 sessions。等待目录创建期间不推进游标。暂停、升级和恢复不能意外重新启用。
- [扫描时钟](../../src/Engine/Collection/ScanClock.cs)按 30 秒调度，手动请求合并，监听器只记录文件变化。先冻结边界，后续追加留给下一轮。截断、原地改写、文件替换和通知溢出要能恢复。
- [Ledger](../../src/Engine/Ledger.cs)统一管理写入。[LedgerSession](../../src/Engine/Storage/LedgerSession.cs)保证去重、事实、统计贡献、余额和游标或补采进度共同提交。失败从原边界重试。历史补采不创建实时会话，不扣钱包。
- 账本结构为 109。SQL 要兼容 Windows SQLite 3.34，UPSERT 显式写出冲突列。旧账本升级前保留一致副本。备份排除授权并恢复至独立位置，再复核来源。
