# 采集与持久化

[返回索引](../README.md) · [来源定义](../../src/Engine/Sources/SourceCatalog.cs) · [扫描](../../src/Engine/Collection/ScanCoordinator.cs) · [入账](../../src/Engine/Usage/UsageWriter.cs)

- 五源共用入账和查询。识别本机位置、增量读取、协议解析分别由 Locations、Reader 和 Parser 管理。只读已复核的位置，禁止向来源目录写入数据。
- 首次启动自动启用可确认的来源。Codex 支持空配置根或提前登记 .codex 和 sessions。等待目录创建期间不推进游标。暂停、升级和恢复不能意外重新启用。
- [模型发现](../../src/Engine/Collection/FirstRun.cs)共用七天模型提取规则。首次定位沿用首次扫描的文件边界。「添加模型 → 扫描本地」须手动触发，只读已复核且未暂停的五种来源，从六天前的账务日零时读至扫描开始，先预览再去重添加。取消时不推进采集游标或写入用量。
- [扫描时钟](../../src/Engine/Collection/ScanClock.cs)按 30 秒调度，手动请求合并，监听器只记录文件变化。先冻结边界，后续追加留给下一轮。截断、原地改写、文件替换和通知溢出要能恢复。
- [Ledger](../../src/Engine/Ledger.cs)统一管理写入。[LedgerSession](../../src/Engine/Storage/LedgerSession.cs)保证去重、事实、统计贡献、余额和游标或补采进度共同提交。失败从原边界重试。历史补采不创建实时会话，不扣钱包。
- 账本结构为 113。110 增加钱包期间、基线、覆盖和命令回执，111 增加到账信号及任务，112 增加同步投影、冻结提交、收件暂存和其他设备缓存，113 增加按本地期间与来源设备保存的导入日账。SQL 兼容 Windows SQLite 3.34，UPSERT 显式写出冲突列。
- [正式入口检查](../../src/Engine/Storage/DesktopLocation.cs)在写锁与 WebView2 初始化前识别旧目录和试用库。安装版默认位置为 `%LOCALAPPDATA%\HarnessDeck.Local\v2`。开发和试用版默认使用 `%LOCALAPPDATA%\HarnessDeck.Local\trial`，启动项为 `HarnessDeck.Local.Trial`。禁止通过启动参数或数据库指向文件混用两版的默认目录。旧 v1 保持原样，101 至 109 的升级链仅用于隔离副本的回归。安装登记及登录启动项为 `HarnessDeck.Local.V2`。安装和卸载清单必须含本代标识。
- [备份与恢复](../../src/Engine/Maintenance/BackupRestore.cs)清除授权、暂存作业与云同步身份，保留账目、用量与资金历史。恢复至新目录后逐项复核，手动选择云钱包和接管范围。重装不代表已清空本代账本。
