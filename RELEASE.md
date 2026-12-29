# GTNH 更新器 v1.0.3 发布候选版

Windows x64 · GT: New Horizons 客户端与服务端更新工具 · 社区独立制作

## 下载

- [GTNH-Updater-v1.0.3-win-x64.exe](GTNH-Updater-v1.0.3-win-x64.exe) 需要 [.NET 8 桌面运行时 x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0) 或兼容版本。此版本未做 Windows 代码签名。
- [源码包](GTNH-Updater-v1.0.3-source.zip) 包含构建说明、检查程序及 GitHub Actions 工作流。
- [SHA256SUMS.txt](SHA256SUMS.txt) 列出发行文件校验值。

## 更新内容

- 下载、校验、解压和迁移不再限速。旧版本保存的工作限速设置自动忽略，其他设置继续保留。
- 取消 Windows 事件日志预检、磁盘延迟监测、自动降速和超时中止。任务仍支持手动暂停、继续和取消。
- 界面使用 WPF 默认渲染方式。进度页显示实际传输速度和已处理的数据量。
- 继续在新目录生成实例，并保留源文件复核、路径检查及安装包和存档副本校验。

## 使用提示

默认匹配稳定版并识别 Prism Launcher，也可手动选择版本、启动器、客户端、服务端或本地官方 ZIP。请在迁移选项中核对世界、配置和额外模组。更新前正常退出客户端和服务器。只生成新实例，原实例保留。

请独立保管重要存档的备份。服务端首次启动前请检查 Java、端口和启动脚本。

[完整使用说明](README.md)
