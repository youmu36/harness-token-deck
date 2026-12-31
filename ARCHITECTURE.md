# 仓库索引与设计规则

[文档索引](docs/README.md) · [构建说明](CONTRIBUTING.md) · [安全与隐私](SECURITY.md)

Windows 宿主、账本引擎和本地 Vue 页面通过消息桥协作。新增功能时先查下表，再读对应模块的文档和测试。

| 修改范围 | 代码入口 | 设计规则 |
| --- | --- | --- |
| 日志与首次定位 | [Sources](src/Engine/Sources)、[Collection](src/Engine/Collection) | [采集与游标](docs/guide/collection.md) |
| 记账与远程授权 | [Usage](src/Engine/Usage)、[Pricing](src/Engine/Pricing)、[Wallets](src/Engine/Wallets)、[Remote](src/Engine/Remote) | [金额与对账](docs/guide/accounting.md) |
| 数据库与维护 | [Storage](src/Engine/Storage)、[Maintenance](src/Engine/Maintenance) | [事务与备份](docs/guide/collection.md) |
| 用量与报表 | [Statistics](src/Engine/Statistics)、[Queries](src/Engine/Queries) | [修订与统计](docs/guide/statistics.md) |
| 钱包、日用量和计价设置同步 | [同步引擎](src/Engine/Sync)、[传输与授权](src/Desktop/Sync)、[云同步](src/Web/src/sync)、[共同钱包](src/Engine/Sync/ReplicaView.cs) | [同步范围](docs/guide/statistics.md) |
| 桌面与界面 | [Desktop](src/Desktop)、[Web](src/Web/src) | [窗口及显示](docs/guide/desktop.md) |
| 验证 | [Checks](tests/Checks)、[Smoke](src/Desktop/Smoke)、[tools](tools) | [按改动选择检查](docs/guide/checks.md) |

## 工程约束

- 以用户明确的目标和已有设计为准。不得自行增加预期外的功能、入口、操作步骤或展示细节。若歧义会实质改变记账口径、同步范围或原有行为，且无法从上下文判断，先确认再改。
- 钱包用于辅助记账，优先保证余额与总额可用。日账、单笔时间、分类和分摊允许近似，标明估算范围并支持人工校准。明细缺页或解析失败不得阻塞独立可用的余额和总额。账户归属、期间、币种、计量口径、金额精度和防重复入账仍须校验。
- [本机钱包](src/Engine/Wallets/DeviceBook.cs)分别展示本机收支、可编辑历史与总计。重新分类只计本金差额，实付、赠送、退款、余额读数和结算不重复入账。本机历史只影响本机总计，云端校准只调整供应商钱包。
- [供应商钱包](src/Engine/Sync/BookMerge.cs)按空间、钱包、期间、账户引用、币种和账务偏移隔离。每个字段使用最近有效目标加尚未纳入的净变动。校准只覆盖预览时已纳入的贡献，不改写日流水。同字段并发分歧保留共同值，各字段独立。
- 余额与累计计数、到账补偿和订单属于核对依据。下载读数不改本站基线。V6 规则见[分开同步与核对](docs/guide/wallet-v6.md)。V5 钱包的[日流水](src/Engine/Sync/BookDays.cs)只传账务日的消费和充值净额。逐笔时间、原账编号、正文、订单号、备注和授权不得进入 V5 文件。历史、补记、V1–V4 日账保留用于兼容和迁移。
- 仅拉取不得调用创建或删除。订阅、实际发布、授权和单次管理互相独立。先核对版本和冻结回执，再发布确认过的对象。独立钱包无需等待报表结算。删除前须能证明本机所有权、内容未变及无清单引用。
- 金额从引擎到页面以十进制字符串传递。统一用 [format.ts](src/Web/src/format.ts) 的 money 或 amounts 显示，向零截断至多四位。仅用量账本余额栏和托盘固定两位。输入框、计算、比较、预览提交和同步文件保留原精度。
- 远程价格先解析为[本地报价](src/Engine/Pricing/Quote.cs)，逐行预览并复核选择。禁止执行站点表达式、从调用密钥推断原价或将分组倍率并入模型池。公开报价不附带账户凭据。
- 批量创建价格组在单一事务内完成。密钥和倍率关联在创建成功后逐组处理，取消不会回滚已建分组。活动分支只阻止自动定时同步，手动操作仍可用。
