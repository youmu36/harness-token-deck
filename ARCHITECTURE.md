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

- 金额从引擎到页面以十进制字符串传递。统一用 [format.ts](src/Web/src/format.ts) 的 money 或 amounts 显示，向零截断至多四位。仅用量账本余额栏和托盘固定两位。输入框、计算、比较、预览提交和同步文件保留原精度。
- 远程价格先解析为[本地报价](src/Engine/Pricing/Quote.cs)，逐行预览并复核选择。禁止执行站点表达式、从调用密钥推断原价或将分组倍率并入模型池。公开报价不附带账户凭据。
- 批量创建价格组在单一事务内完成。密钥和倍率关联在创建成功后逐组处理，取消不会回滚已建分组。活动分支只阻止自动定时同步，手动操作仍可用。
