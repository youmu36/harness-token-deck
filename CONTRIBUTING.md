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

默认执行前端类型检查与生产构建、.NET 编译、引擎回归、独立 WebView2 窗口验证与文档检查。`-Long` 增加托盘、挂起恢复和长列表验证。`-Package` 生成自包含 x64 包并验证独立安装、升级、启动和卸载。已有依赖缓存时可加 `-Offline`。产物位于 `main/` 和 `release/`。

## 提交前

- 用合成数据复现问题，补充对应的引擎检查或窗口自测。测试必须使用独立目录，不要使用个人账本、真实登录信息或实际自启配置。
- 对照 `git status` 和暂存差异检查公开文件。请勿提交本机文档、账号配置、密钥、真实日志、数据库、验证报告和安装包。
- 版本号由根目录 `VERSION` 提供，发布时同步 Windows 程序清单。以版本标签关联 GitHub Release，保留历史版本。
- 提交贡献即同意按项目的 [MIT 许可证](LICENSE) 分发。
