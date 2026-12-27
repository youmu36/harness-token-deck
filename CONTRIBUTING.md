# 参与开发

先查阅[仓库索引与设计规则](ARCHITECTURE.md)，了解采集、计价、统计、桌面和前端各自负责的内容。

## 日常验证

按[改动范围](docs/guide/checks.md)选择测试组或窗口场景。准备推送 GitHub 时统一做一次全量验证。有安装包交付需求时在同一轮添加打包参数。

## 构建安装包

使用 Windows x64、PowerShell 7、.NET 10 SDK、Node.js 24、Python 3 和 Microsoft Edge WebView2 Runtime。生成安装包另需 NSIS 3，可用环境变量 `HTD_MAKENSIS` 指向 `makensis.exe`。

在仓库根目录运行下列命令。

```powershell
pwsh -NoProfile -File tools/build.ps1 -Long -Package
```

默认执行前端类型检查与生产构建、.NET 编译、引擎回归、独立 WebView2 窗口验证与文档检查。`-Long` 增加托盘、挂起恢复和长列表验证。`-Package` 生成自包含 x64 包并验证独立安装、升级、启动和卸载。已有依赖缓存时可加 `-Offline`。发布构建只生成两项交付物，不再生成便携 ZIP。

- `release/*-Setup.exe` 是唯一上传 GitHub Release 的安装文件。程序使用 `%LOCALAPPDATA%\HarnessDeck.Local\v2`。
- `main/<构建名称>/Harness Token Deck.exe` 供本地试用，保留同级 `app/`。试用版及开发构建使用 `%LOCALAPPDATA%\HarnessDeck.Local\trial`。两版的默认数据库、授权、浏览器档案和自启动项必须隔离。

构建脚本分别编译两版，安装版设置 `DeckInstalled=true`。发布前分别运行启动检查，确认安装与试用的数据目录选择。不得将安装包、试用目录或测试数据提交到源码仓库。

## 提交前

- 用合成数据复现问题，补充对应的引擎检查或窗口自测。测试必须使用独立目录，不要使用个人账本、真实登录信息或实际自启配置。
- 对照 `git status` 和暂存差异检查公开文件。请勿提交本机文档、账号配置、密钥、真实日志、数据库、验证报告和安装包。
- 版本号由根目录 `VERSION` 提供，支持三段或四段数字和可选的 `pre` 后缀。Windows 清单及 NSIS 文件版本固定四段，三段版本才补 `.0`。程序、试用目录和安装包产品版本必须一致。以版本标签关联 GitHub Release，保留历史版本。
- 提交贡献即同意按项目的 [MIT 许可证](LICENSE) 分发。
