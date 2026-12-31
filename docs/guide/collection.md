# 采集与持久化

[返回索引](../README.md) · [来源定义](../../src/Engine/Sources/SourceCatalog.cs) · [扫描](../../src/Engine/Collection/ScanCoordinator.cs) · [入账](../../src/Engine/Usage/UsageWriter.cs)

- 五源共用入账和查询。识别本机位置、增量读取、协议解析分别由 Locations、Reader 和 Parser 管理。只读已复核的位置，禁止向来源目录写入数据。
- 首次启动自动启用可确认的来源。Codex 支持空配置根或提前登记 .codex 和 sessions。等待目录创建期间不推进游标。暂停、升级和恢复不能意外重新启用。
- [模型发现](../../src/Engine/Collection/FirstRun.cs)共用七天模型提取规则。首次定位沿用首次扫描的文件边界。「添加模型 → 扫描本地」须手动触发，只读已复核且未暂停的五种来源，从六天前的账务日零时读至扫描开始，先预览再去重添加。取消时不推进采集游标或写入用量。
- [扫描时钟](../../src/Engine/Collection/ScanClock.cs)按 30 秒调度，手动请求合并，监听器只记录文件变化。先冻结边界，后续追加留给下一轮。截断、原地改写、文件替换和通知溢出要能恢复。
- [Ledger](../../src/Engine/Ledger.cs)统一管理写入。[LedgerSession](../../src/Engine/Storage/LedgerSession.cs)保证去重、事实、统计贡献、余额和游标或补采进度共同提交。失败从原边界重试。历史补采不创建实时会话，不扣钱包。
- 当前账本结构为 115。[本机收支记录](../../src/Engine/Wallets/AccountEntries.cs)新增 `book_credit` 和 `book_spend`，按钱包期间和行编号保存收支与核对结果，分别维护上传进度。旧关联沿用原协议。详见 [V6 开账与同步](wallet-v6.md)。
- 114 新增 book_entry 和 book_file，分别保存本机变动与按空间隔离的供应商钱包版本，恢复备份时清除云端缓存。早期 114 未记录远程充值时，按当期本机日账补齐本金起点。已有手工充值或校准的期间保留原值，修复不会生成新的云端收入。110 增加钱包期间、基线、覆盖和命令回执，111 增加到账信号及任务，112 增加同步投影、冻结提交、收件暂存和其他设备缓存，113 增加按本地期间与来源设备保存的导入日账。SQL 兼容 Windows SQLite 3.34，UPSERT 显式写出冲突列。
- [正式入口检查](../../src/Engine/Storage/DesktopLocation.cs)在写锁与 WebView2 初始化前识别旧目录和试用库。安装版默认位置为 `%LOCALAPPDATA%\HarnessDeck.Local\v2`。开发和试用版默认使用 `%LOCALAPPDATA%\HarnessDeck.Local\trial`，启动项为 `HarnessDeck.Local.Trial`。禁止通过启动参数或数据库指向文件混用两版的默认目录。旧 v1 保持原样，101 至 109 的升级链仅用于隔离副本的回归。安装登记及登录启动项为 `HarnessDeck.Local.V2`。安装和卸载清单必须含本代标识。
- [备份与恢复](../../src/Engine/Maintenance/BackupRestore.cs)清除授权、暂存作业与云同步身份，保留账目、用量与资金历史。恢复至新目录后逐项复核，手动选择云钱包和接管范围。重装不代表已清空本代账本。

## Codex 自动选组

[自动识别](../../src/Engine/Pricing/AutomaticGrouping.cs)只缓存有效匹配，最长五分钟。配置文件被短暂占用时，在元数据仍一致的情况下立即重读一次，仍失败则下一轮重新识别，同轮同一标签复用结果。提交前发现快照变化会重新核对。恢复时仍须确认同一价格组、配置版本和请求的有效时间。

[请求归属](../../src/Engine/Pricing/ProviderRoutes.cs)会拒绝无法证明归属、跨越变更或迟到的记录。用量保留，未定价不扣款。在用量账本查看识别原因，在「价格与模型 → 未定价模型」查看待处理笔数，确认报价后预览补算。不会自动重写历史。
