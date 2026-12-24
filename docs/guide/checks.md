# 按改动验证

[返回索引](../README.md) · [环境准备](../../CONTRIBUTING.md) · [引擎入口](../../tests/Checks/Fixtures/CheckSuite.cs) · [窗口入口](../../src/Desktop/Smoke/SmokeRunner.cs)

日常开发只执行相关检查。以下命令在仓库根目录运行，依赖已缓存时可用 -Offline。

| 范围 | 测试组 |
| --- | --- |
| 采集、日志解析、首次定位与会话 | usage |
| 余额、到账、消费归属与日记账 | wallet |
| 账户登录、令牌与网页倍率 | accounts |
| 报价、计价和模型导入 | pricing |
| 统计快照、分析、监控容量与分页 | reports |
| 保留、升级、恢复、发布事务 | storage |
| 时钟、监听、托盘与重试 | scheduling |

运行一个引擎组可用以下命令。

~~~powershell
pwsh -NoProfile -File tools/build.ps1 -Group wallet -Offline
~~~

界面改动先运行 npm.cmd --prefix src/Web run build。已还原 .NET 依赖后，按需选择窗口场景。markers 验证两种主题和远程账目。memory 覆盖快速切回、任务繁忙时推迟回收、前后台网页倍率查询与长时间隐藏。early-memory 在首屏出现约一秒后最小化。两组内存场景分别记录宿主与浏览器的私有工作集、专用提交，以及后台新账目恢复显示的耗时。

~~~powershell
pwsh -NoProfile -File tools/smoke.ps1 -Scenario markers
pwsh -NoProfile -File tools/smoke.ps1 -Scenario memory
pwsh -NoProfile -File tools/smoke.ps1 -Scenario early-memory
~~~

旧库定向测试可用 dotnet run --project tests/Checks -- --sqlite <本机可信的旧版库路径> --group wallet。仅测试进程加载该库。日常按需用 python -X utf8 tools/lint-docs.py 检查文档。

准备推送 GitHub 时在最终代码上运行一次 tools/build.ps1 -Long，需要交付本地安装包时在同一次运行加 -Package。失败后复查受影响的步骤。测试使用隔离数据和模拟站点。禁止上传安装包、个人配置、账本或测试记录。
