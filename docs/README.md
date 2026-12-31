# 维护文档

[项目首页](../README.md) · [代码地图](../ARCHITECTURE.md) · [贡献说明](../CONTRIBUTING.md)

**下一轮开发**　[钱包修复、页面归属与月度归档计划](guide/update-plan.md)列出五项已复现的问题、涉及的代码和验收场景。以 0.6.2.0pre 为基线，计划中的归档及入口调整尚未实现。

钱包的本机收支、云端历史金额与日流水，以及金额精度、报价导入和分组事务的要求见[工程约束](../ARCHITECTURE.md#工程约束)。根据当前修改选一篇，再跟随文中的链接查代码。日常开发按改动运行定向检查，准备推送时对最终代码做一次完整验证。

- [采集与持久化](guide/collection.md)涵盖来源定位、断点、补采、旧 SQLite 和备份。
- [V6 钱包与重新开账](guide/wallet-v6.md)说明新基线、跨设备防重、余额待核对和云盘数据目录。
- [共同钱包](guide/accounting.md#共同钱包)说明本机记账、云端每日收支和历史金额校准。故障排查见[自动充值核对](guide/accounting.md#自动充值核对)和[Codex 自动选组](guide/collection.md#codex-自动选组)。
- [计价与远程对账](guide/accounting.md)涵盖分组、钱包、账号登录和设备提示。
- [统计与报表](guide/statistics.md)说明事实、会话分页、日级投影、合并和 OneDrive 配置。
- [跨设备报表](guide/statistics.md#跨设备报表)列出数据源、后端接口、合计规则和版本兼容范围。两台电脑已经各有用量时，先看[双机同步顺序](guide/statistics.md#两台设备已有用量时怎么同步)和[双机回归](guide/checks.md#双机报表回归)。
- [窗口与界面](guide/desktop.md)说明消息桥、缓存图、内存和托盘。
- [验证选择](guide/checks.md)列出各测试组、窗口场景和打包入口。
