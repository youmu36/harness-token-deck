# 仓库索引与设计规则

[用户指南](README.md) · [构建与贡献](CONTRIBUTING.md) · [数据保护](SECURITY.md)

应用由 Windows 桌面宿主、.NET 引擎和本地 Vue 页面组成。用量记录、计价和查询可离线运行。测试通过独立的控制台项目与 Debug 窗口执行。

## 代码入口

| 修改目标 | 入口与职责 |
| --- | --- |
| 增加来源或适配日志 | [Sources](src/Engine/Sources) 中的 SourceCatalog 定义来源能力，Locations 负责定位，Reader 和 Parser 负责增量读取及协议分派 |
| 调整采集节奏或来源设置 | [Collection](src/Engine/Collection) 管理首启、扫描预算、文件轮转与调度 |
| 修改用量、会话或分支 | [Usage](src/Engine/Usage) 管理去重、事实、会话编号和分支。[UsageWriter](src/Engine/Usage/UsageWriter.cs) 组织批次写入 |
| 修改报价、分组或钱包 | [Pricing](src/Engine/Pricing) 负责版本选择和纯计价，[Wallets](src/Engine/Wallets) 负责余额、结算、校准和日记账 |
| 修改汇总与读取 | [Statistics](src/Engine/Statistics) 生成小时桶、速度和已发布统计。[Queries](src/Engine/Queries) 提供用量、报表、流水和供应商查询 |
| 数据持久化 | [Ledger](src/Engine/Ledger.cs) 提供统一入口，[Storage](src/Engine/Storage) 管理连接、事务、结构和迁移，[Maintenance](src/Engine/Maintenance) 负责补采、重算、保留和备份 |
| 站点与授权 | [Remote](src/Engine/Remote) 负责协议、授权校验、余额和倍率调度。[Login](src/Desktop/Login) 负责交互，桌面宿主负责受保护存储 |
| 窗口和消息 | [Host](src/Desktop/Host) 管理启动、托盘与窗口。[Bridge](src/Desktop/Bridge) 把只读请求与写命令分开 |
| 页面和状态 | [Web](src/Web/src) 从 App.vue 进入，contracts.ts 定义传输类型，bridge.ts 管消息，useRead.ts 管可取消查询，usage 目录复用五个来源的页面逻辑 |
| 验证与构建 | [引擎检查](tests/Checks)、[脱敏夹具](tests/fixtures)、[窗口自测](src/Desktop/Smoke)、[构建工具](tools) |

## 设计规则

1. 来源适配器只读本机已复核的路径，输出统一的用量与游标候选。缺失目录只在明确的 Codex 等待场景放行。新增来源沿用同一套入账、查询和页面。
2. 同一批的去重键、事实、统计贡献、钱包变化和游标或补采进度共同提交。失败后允许从原边界重试。历史补采不生成实时会话，不扣钱包。调度器在提交后再触发远程工作。
3. 按记录生效时的账务偏移归日。时间区间左闭右开。金额使用 decimal，跨消息桥以字符串传输。未知价格、零价、缺少样本分别处理，保留币种。
4. 即时用量与发布报表有不同的可见时点。报表只读完整修订，旧页面不拼接新修订。价格变动向后生效，历史重算先预览并校验原状态。
5. 余额与倍率分别调度。登录、余额、分组密钥与公开报价按用途隔离。密码与动态码只在原生窗口输入，公开报价不附带登录信息。禁止把密钥、原始日志和个人账本写入测试、提交或安装包。
6. 页面按需加载。查询按使用者取消，隐藏、切换来源和卸载后丢弃失效结果。页面不驱动采集时钟或自行计算扣款。

## 日统计与多设备边界

[Ledger.StatisticsFor](src/Engine/Statistics/DailyStatistics.cs) 按账务日读取已发布修订。未发布时返回 null。每行保留来源、模型、历史标记、计数、各币种金额和计算比率所需的分子分母。接口不写入账本，不导出会话、分支、供应商、文件路径或授权。模型名也可能是用户自定义信息。

未来同步时需额外区分设备和账本世代，按同一设备、同一账务日的修订整日替换，处理恢复、重复来源与删除维度。不能累加重复快照或直接平均百分比。目前没有传输、合并或云端存储功能。

## 测试分工

协议、回滚、迁移、分页顺序和计价用合成账本验证。窗口自测只在 Debug 构建启用，覆盖交互、原生登录、异步页面、托盘和虚拟列表。相同输入优先共用夹具，分别保留有不同失败条件的边界。

运行方式见[构建说明](CONTRIBUTING.md)。默认使用 Windows 系统 SQLite。旧版兼容检查可用测试项目的 --sqlite 参数指定可信的 3.34.x x64 库，仅该进程装载。安装包不分发该库，也不替换系统文件。
