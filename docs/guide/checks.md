# 按改动验证

[返回索引](../README.md) · [环境准备](../../CONTRIBUTING.md) · [引擎入口](../../tests/Checks/Fixtures/CheckSuite.cs) · [窗口入口](../../src/Desktop/Smoke/SmokeRunner.cs)

日常开发只执行相关检查。以下命令在仓库根目录运行，依赖已缓存时可用 -Offline。

| 范围 | 测试组 |
| --- | --- |
| 采集、日志解析、首次定位与会话 | usage |
| 余额、到账、消费归属与日记账 | wallet |
| 账户登录、令牌与网页倍率 | accounts |
| 报价、输入多档与分时、渠道缺价及冲突、批量建组事务 | pricing |
| 统计快照、分析、监控容量与分页 | reports |
| 保留、升级、恢复、发布事务 | storage |
| 时钟、监听、托盘与重试 | scheduling |
| 钱包恢复与三机合并、独立日用量、计价设置导入与隐私、定时间隔和分支冻结、冻结重试、跨月续传、模拟 Graph | sync |

运行一个引擎组可用以下命令。

~~~powershell
pwsh -NoProfile -File tools/build.ps1 -Group wallet -Offline
~~~

界面改动先运行 npm.cmd --prefix src/Web run build。已还原 .NET 依赖后，按需选择窗口场景。markers 验证两种主题、橙色压缩标记和远程账目。默认窗口场景另外核对单建与批建、按公司导入、逐组密钥及倍率衔接和 GLM 阶梯预览。memory 覆盖快速切回、任务繁忙时推迟回收、前后台网页倍率查询与长时间隐藏。early-memory 在首屏出现约一秒后最小化。两组内存场景分别记录宿主与浏览器的私有工作集、专用提交，以及后台新账目恢复显示的耗时。

~~~powershell
pwsh -NoProfile -File tools/smoke.ps1 -Scenario markers
pwsh -NoProfile -File tools/smoke.ps1 -Scenario sessions
pwsh -NoProfile -File tools/smoke.ps1 -Scenario wallet-v2
pwsh -NoProfile -File tools/smoke.ps1 -Scenario sync
pwsh -NoProfile -File tools/check-installer.ps1
pwsh -NoProfile -File tools/smoke.ps1 -Scenario memory
pwsh -NoProfile -File tools/smoke.ps1 -Scenario early-memory
~~~

sessions 检查两处翻页、切换范围、折叠时无额外读取、筛选和窄屏。wallet-v2 检查开账、暂存、混合到账、两站模拟列表、实付币种调整、跨月、连续两次余额失败、授权失效及重登。sync 窗口在模拟目录检查首次拉取、共享开关、共同余额、取消和断开，另用第二个合成账本验证从备份建钱包、导入价格组、日用量筛选和来源流水。引擎组额外用隔离的普通目录执行两个节点的 OneDrive 文件夹协议往返。安装脚本检查使用合成目录，不注册本机启动项。真实站点和真实微软登录需分别记录，模拟结果不能替代。

旧库定向测试可用 dotnet run --project tests/Checks -- --sqlite <本机可信的旧版库路径> --group wallet。仅测试进程加载该库。日常按需用 python -X utf8 tools/lint-docs.py 检查文档。

准备推送 GitHub 时在最终代码上运行一次 tools/build.ps1 -Long，需要交付本地安装包时在同一次运行加 -Package。失败后复查受影响的步骤。测试使用隔离数据和模拟站点。安装版与试用版分别启动并核对默认目录。只向 GitHub Release 附加 Setup EXE，不生成便携 ZIP。源码仓库禁止提交安装包、个人配置、账本或测试记录。
