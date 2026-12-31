# 按改动验证

[返回索引](../README.md) · [环境准备](../../CONTRIBUTING.md) · [引擎入口](../../tests/Checks/Fixtures/CheckSuite.cs) · [窗口入口](../../src/Desktop/Smoke/SmokeRunner.cs)

日常开发只执行相关检查。以下命令在仓库根目录运行，依赖已缓存时可用 -Offline。

| 范围 | 测试组 |
| --- | --- |
| 采集、日志解析、首次定位与会话 | usage |
| 钱包开账与切换、补记、消费归属和日记账 | wallet |
| 余额到账、实付比例、异步订单、网页导入与重放 | receipts |
| 旧版账本升级、既有分支、会话与旧流水兼容 | compatibility |
| 账户登录、令牌、余额查询与网页倍率 | accounts |
| 报价、输入多档与分时、渠道缺价及冲突、批量建组事务 | pricing |
| 统计快照、分析、监控容量与分页 | reports |
| 保留、升级、恢复、发布事务 | storage |
| 时钟、监听、托盘与重试 | scheduling |
| 钱包恢复与三机合并、独立日用量、计价设置导入与隐私、定时间隔和分支冻结、冻结重试、跨月续传、模拟 Graph | sync |

运行一个引擎组可用以下命令。命令输出按组统计断言数，单个场景通常包含多条断言。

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

sessions 检查两处翻页、切换范围、折叠时无额外读取、筛选和窄屏。wallet-v2 检查开账、暂存、混合到账、两站模拟列表、实付币种调整、跨月、连续两次余额失败、授权失效及重登。sync 窗口在模拟目录检查首次拉取、共享开关、共同余额、取消和断开，另用第二个合成账本验证从备份建钱包、导入价格组、日用量筛选和来源流水，并在两个报表页切源检查柱状图、成本折线、缓存、TPS、性价比和合计范围。同步组还会输出 30 天合成会话与分支摘要的压缩体积，供评估额外空间。引擎组额外用隔离的普通目录执行两个节点的 OneDrive 文件夹协议往返。安装脚本检查使用合成目录，不注册本机启动项。真实站点和真实微软登录需分别记录，模拟结果不能替代。

旧库定向测试可用 dotnet run --project tests/Checks -- --sqlite <本机可信的旧版库路径> --group wallet。仅测试进程加载该库。日常按需用 python -X utf8 tools/lint-docs.py 检查文档。

## 双机报表回归

开发时按改动选择下列检查。双端先后顺序及差异排查见[两台设备已有用量时怎么同步](statistics.md#两台设备已有用量时怎么同步)。

| 修改范围 | 验证入口与判据 |
| --- | --- |
| 已有数据首次共享、重复同步 | [TwoExistingLedgers](../../tests/Checks/Sync/TwoExistingLedgers.cs) 在两个隔离账本先建立跨月历史，再用同一个普通目录运行两个文件夹客户端。检查首次只拉取、双向增量、无变更零传输、本机事实条数和双方图表 |
| 查询、分片和隐私 | [PeerReportChecks](../../tests/Checks/Sync/PeerReportChecks.cs) 核对三台设备、同名别名、混合币种、旧分片、撤销授权、迟到速度和过期分页。跨设备合计不应返回命中率或 TPS |
| 存储评估 | [ReportSizeChecks](../../tests/Checks/Sync/ReportSizeChecks.cs) 以 30 天合成样本比较压缩体积，不访问个人账本，不上传会话。结果不含历史版本累积和 OneDrive 元数据 |
| 展示与切换 | [CloudScenarios](../../src/Desktop/Smoke/CloudScenarios.cs) 验证两天的柱图和成本折线、筛选、缓存、速度和性价比。切到合计再返回分析仍应看到此前的单台设备 |

~~~powershell
pwsh -NoProfile -File tools/build.ps1 -Group sync -Offline
pwsh -NoProfile -File tools/build.ps1 -Group reports -Offline
npm.cmd --prefix src/Web run build
pwsh -NoProfile -File tools/smoke.ps1 -Scenario sync
~~~

## 登录与故障恢复

- `accounts` 的[网页登录续期](../../tests/Checks/RenewalChecks.cs)覆盖未提供到期时间、毫秒时间戳、提前拒绝、并发查询、重启、刷新后账号不符、服务不可用和验证页。验证时使用合成账号及模拟站点。
- `scheduling` 的[连续失败](../../tests/Checks/BalanceFailureChecks.cs)区分网络失败次数和授权失败次数，核对暂停、手动恢复及过期回调。窗口场景 `wallet-v2` 检查站点验证提示、受保护文件保留和重试成功。

## 共享钱包和到账回归

- `sync` 中的[远程钱包互通](../../tests/Checks/Sync/RemoteExchangeChecks.cs)对比两台授权设备及一台只读设备的快照、余额、日账和流水。检查后到读数、历史补记、排除与恢复、只读副本不转发。连续读取余额不应再次合并历史。[体积测试](../../tests/Checks/Sync/ReportSizeChecks.cs)另测 30 天、每天 10、100、500 笔结算，每天更新一次或三次的最新月片和累计字节。
- `sync` 的[已有远程账本](../../tests/Checks/Sync/ExistingRemoteWallets.cs)覆盖不同开账时间、双方已有消费、待补历史、余额变化、重复拉取、第三台只读恢复、日账争议与默认实付覆盖。空闲余额轮询检查合并次数及待发布状态。
- `receipts` 的[模拟接口](../../tests/Checks/ReceiptChecks.cs)检查 201 条订单、待付款转成功、同额不同订单、数字字符串、日志和兑换。[实付比例](../../tests/Checks/PaymentChecks.cs)检查重启、旧比例、异步回执、更正优先级与索引清理。[调度](../../tests/Checks/ReceiptSignalChecks.cs)检查独立队列、任务合并及重启。
- `wallet-v2` 在隔离 WebView2 中核对同源资料、Cookie 登录、读取中切换账号拒绝、原生与自定义筛选、订单卡片、活动区和设置比例。
- `storage` 的[自动选组回归](../../tests/Checks/ReleaseChecks.cs)只独占合成配置。核实默认与命名供应商在五分钟复查时失败，释放后下一轮恢复，锁定中的请求只保留一次且不扣费。

## 0.6.1.4pre 回归

- [三机合并](../../tests/Checks/Sync/BookChecks.cs)覆盖初始日流水、双机同日合计、跨日充值、赠送与更正、空设备恢复、同账户授权、仅拉取保留待办、截止边界、重复及乱序、同字段冲突和未订阅管理。另测月度撤回和重新授权。
- [预警](../../tests/Checks/BalanceFailureChecks.cs)使用模拟时钟区分启动、定时、补试、冷却与交互验证。并发续期覆盖共享成功和共享失败。
- sync 窗口分别走兼容备份和独立钱包，确认管理页首次合并、日流水展示、历史消费和历史充值精确校准，重开后检查本机金额和日流水不受影响。wallet-v2 使用 8、8、7 条的订单分页样本。真实网站的跨日登录、真实 OneDrive 文件到达和回收站行为须另行核实。

## 0.6.2.0pre 回归

- `usage` 中的 [Codex 计时检查](../../tests/Checks/CodexTimingChecks.cs)覆盖长时间推理、工具返回、集中上报、重启、分钟回填及旧数据修正。核对有效测速样本、完整输出量和账务金额。
- `sync` 复核旧速度修正重新发布后，对端日吞吐和模型速度同步更新，请求数和 Token 不变。[V6 钱包检查](../../tests/Checks/Sync/SplitBookChecks.cs)覆盖独立开账、订单修订、核对决定、完整补记抵扣、断开重连和丢失回执。
- [下一轮更新计划](update-plan.md)列出尚需新增的缺陷回归和归档场景。现有回归通过不能证明这些问题已修复。

## 安装包交付

准备推送 GitHub 时在最终代码上运行一次 tools/build.ps1 -Long，需要交付本地安装包时在同一次运行加 -Package。失败后复查受影响的步骤。测试使用隔离数据和模拟站点。安装版与试用版分别启动并核对默认目录。只向 GitHub Release 附加 Setup EXE，不生成便携 ZIP。源码仓库禁止提交安装包、个人配置、账本或测试记录。
