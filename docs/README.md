# 维护文档

[项目首页](../README.md) · [代码地图](../ARCHITECTURE.md) · [贡献说明](../CONTRIBUTING.md)

金额精度、报价导入和分组事务的约束见[工程约束](../ARCHITECTURE.md#工程约束)。根据当前修改选一篇，再跟随文中的链接查代码。日常开发按改动运行定向检查，准备推送时对最终代码做一次完整验证。

- [采集与持久化](guide/collection.md)涵盖来源定位、断点、补采、旧 SQLite 和备份。
- [计价与远程对账](guide/accounting.md)涵盖分组、钱包、账号登录和设备提示。
- [统计与报表](guide/statistics.md)说明事实、会话分页、日级投影、合并和 OneDrive 配置。
- [窗口与界面](guide/desktop.md)说明消息桥、缓存图、内存和托盘。
- [验证选择](guide/checks.md)列出各测试组、窗口场景和打包入口。
