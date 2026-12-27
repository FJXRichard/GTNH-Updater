# GTNH 更新器

[![Windows 云端测试](https://github.com/FJXRichard/GTNH-Updater/actions/workflows/windows.yml/badge.svg?branch=main&event=push)](https://github.com/FJXRichard/GTNH-Updater/actions/workflows/windows.yml) · [下载发行版](https://github.com/FJXRichard/GTNH-Updater/releases)

一款用于 Windows x64 的 GT: New Horizons 客户端及本地服务端更新工具。支持自动选择稳定版、下载官方 ZIP、选择要迁移的数据，并在新目录创建独立实例。可以只更新一端，也可以把两端更新到同一版本。

这是独立社区工具。安装包由 [GTNH 官方下载站](https://www.gtnewhorizons.com/downloads/) 提供。发行文件不包含游戏、模组、存档、账号或个人设置。

## 开始使用

1. 下载文件名以 `win-x64.exe` 结尾的应用。需要 Windows x64 和 [.NET 8 桌面运行时 x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/8.0)。已有兼容运行时即可双击打开，无需安装 SDK 或 WebView2。
2. 初次打开会优先查找 Prism Launcher。点击**扫描实例**，或者直接点客户端、服务端行手动指定**原实例目录**。勾选需要的端。默认不会自动遍历实例库，设置页可开启。
3. 默认匹配最新稳定版。点击“自动选择版本”可选择具体版本，测试版需单独打开显示。可在各端的设置里分别选择自动、Java 8 或新版 Java 包。
4. 打开“迁移选项”，分别检查两端需要保留的项目。点击“单人世界”旁的按钮可选择具体世界。需要原包以外的模组时，在高级选项中逐个勾选。
5. 正常退出游戏，保存并正常关闭要更新的服务器。点击“预览更新”，核对版本、原目录、新目录、迁移大小和可用磁盘空间，确认已关闭所选实例后再执行。
6. 完成后，可在结果页打开新目录，或通过已连接的启动器启动新客户端。首次进入新版本请先核对世界、地图、任务和额外模组。原实例仍在原处。

如果只想获取安装包，勾选需要的端并点“仅下载”。这条路径不需要旧实例，也不会解压安装或迁移世界。

## 手动配置

| 需要设置的内容 | 入口与选择方法 |
| --- | --- |
| 启动器 | 设置 → 启动器联动 → 选择程序。优先识别 Prism Launcher，可选择 MultiMC、PolyMC 或其他本地 EXE。也可断开联动。 |
| 便携版或非默认数据目录 | 设置 → 启动器数据目录。选择含 `prismlauncher.cfg`、`multimc.cfg` 或 `polymc.cfg` 的文件夹。只读解析 `InstanceDir`，包括相对路径。 |
| 实例库 | 设置 → 实例库。分别选择存放多个客户端或服务端的**上级文件夹**。这里会影响查找范围和新实例的默认位置，不会修改启动器的设置。 |
| 旧客户端 | 首页 → 客户端设置。选择含 `instance.cfg` 的实例目录、其中的 `.minecraft`，或带有 `mods` 和 GTNH 版本配置的独立游戏目录。 |
| 旧服务端 | 首页 → 服务端设置。选择含 `server.properties`、`mods`、`config` 的服务端根目录。程序按 `level-name` 定位世界。 |
| 本次输出路径 | 在对应的实例设置里指定尚不存在的新目录，也可留空自动生成。指定位置优先于实例库设置。 |
| 本地安装包 | 首页 → 客户端或服务端设置 → 本地安装包 ZIP。指定可信的官方整包，程序会按所选端、内部版本和 Java 类型核对。下载站暂时不可用时，可搭配内置或缓存清单使用。 |
| 旧版默认配置 | 在同一位置可选旧版官方 ZIP。合并配置时跳过仍与旧版默认值一致的字段，无需额外解压一份旧整合包。 |
| 下载位置 | 设置 → 下载与存储。选择上级文件夹后，程序会使用其中的 `GTNH-Packages` 子目录。 |
| 工作限速 | 设置 → 下载与存储 → 工作限速。可选 4、8 或 16 MiB/s，默认 8 MiB/s。 |
| 外观 | 侧栏底部或设置页切换亮色、暗色、跟随系统。 |

指定的启动器、实例库、源实例、Java 类型和分组选项保存在本机。手动目标版本、本次目标路径和 ZIP 路径仅在当前任务中使用。切换源实例会清除具体世界、自选配置与额外模组的选择。自动扫描只检索常用路径和配置的实例库，每个路径最多检查 250 个直接子目录，未识别的实例可手工指定。

### 低负载运行

- 界面使用 Windows 原生 WPF 和软件渲染。没有网页引擎、自动截图、定时扫描或后台更新服务。打开时可选联网检查版本清单，下载和迁移都由用户发起。
- 每次只处理一个任务，双端按顺序执行。下载使用一个连接。官网支持字节范围及强 ETag 时可恢复中断的下载。解压、直接复制、校验的大文件用 64 KiB 分块，批量创建文件和遍历目录另有限速。
- 限速按程序处理的逻辑数据量计费，复制、回读和校验会分别消耗预算。操作系统缓存、文件系统元数据和其他软件的 I/O 不在此预算内。预览、下载和迁移期间可暂停或取消。最终改名时需等操作完成。
- 受监测的单次磁盘操作如达到 3 秒，程序会在该调用返回后停止后续处理。此机制无法强制打断被系统阻塞的调用。若电脑已在卡顿，请等系统恢复后再尝试。
- 取消时只清理本次创建的暂存目录，限制清理速度和时长。慢磁盘、文件占用或强制退出可能留下 `.gtnh-stage-…` 目录。若程序报告残留，请先核对提示中列出的完整路径及内容。程序不会在下次启动时自动递归清理旧目录。

### 启动器与 Java

- 客户端输出采用官方 Prism / MultiMC 实例结构。源目录可以来自其他启动器。其他格式的启动器可能需要手工导入或另行配置运行环境。
- 按实例启动要求新目录直接位于启动器当前实际使用的实例库下。程序使用文件夹名作为实例 ID，启动时不传账号、世界或服务器地址。参见 [Prism 命令行文档](https://prismlauncher.org/wiki/getting-started/command-line-interface/) 及 [数据目录文档](https://prismlauncher.org/wiki/getting-started/data-location/)。
- 非 Prism 系列的自定义 EXE 只提供“打开启动器”。如果新实例没有马上出现，请刷新启动器的实例列表或重新打开启动器。
- Java 选项控制下载的安装包类型。运行游戏所需的 Java 由启动器或服务器环境提供。跨 Java 类型时，程序会略过旧 Java 路径。服务器沿用新版的启动脚本，启动前请检查 Java、内存、端口、服务管理器和外部脚本的路径。
- 本工具不自动接受 EULA，不切换账号，不启动服务器，不会自动进入任何世界。

## 存档、配置与空间

| 项目 | 行为 |
| --- | --- |
| 世界 | 复制选中的完整世界目录，包括维度、区块、玩家、任务、机器及 OpenComputers 数据。跳过旧会话锁。客户端的 NEI 数据独立选择。 |
| 设置 | 画面和语言、按键、多人列表、NEI、JourneyMap、矿脉、规划器、资源包、光影及截图可分开选择。 |
| 配置合并 | 处理同名分类和同类型简单键，以及 JSON 对象里的同类型标量。新版新增项、数组、复杂列表和版本字段优先保留。自选文件在新包中缺失时可整份复制。 |
| 服务器 | 可选已有 EULA 文件、服务端参数、管理员、白名单、封禁、ServerUtilities 和额外数据。即使取消迁移其余服务器参数，选中的世界名也会保留。 |
| 额外模组 | 默认使用新版官方模组。额外 JAR 需手选。程序比对文件名和可读取的 `mcmod.info` ID，跳过与新版冲突的模组。请自行核对依赖、版本及双端要求。 |
| 存储 | 新实例与原实例互相独立。只为每个选中的世界创建一份副本。预览的迁移大小不含新整合包。安装期间还需容纳 ZIP、展开后的整合包及所选数据。 |
| 清理 | 默认跳过旧日志、崩溃报告、常见缓存、历史备份和存档压缩包。自动获取的临时安装包在使用后清理。指定的 ZIP 及“仅下载”的文件保留。取消或中断后的临时包可继续下载，或在设置页清理。 |

整合包与选中的世界都写入新目录。若要回到旧版本，直接使用保留的原实例。新版中产生的进度不会自动同步回旧版。请另外保管重要世界的备份，不要同时启动两个使用相同端口的服务器。

程序要求目标目录不存在，拒绝跨出实例的相对路径、目录联接及符号链接。复制过程会复查源文件清单与修改时间，并对直接复制的文件回读校验。两端都准备好后才把临时目录改成最终名称。如果最后一次重命名失败，已经完成的新目录会保留并报告位置。不要在更新期间启动待迁移的游戏、服务或写入存档的其他程序。

## 版本与隐私

自动选择依据 [官方版本清单](https://downloads.gtnewhorizons.com/versions.json)，连接失败时尝试 [GTNH 官网的 GitHub 清单](https://github.com/GTNewHorizons/GTNewHorizons.github.io/blob/master/public/versions.json)。按版本号匹配所选端和 Java 类型，跳过夜间构建。安装包来自清单中的 GTNH 官方下载域名。缓存及内置清单会显示离线状态。

程序校验 ZIP 结构、版本、文件大小和解压 CRC，并计算本地 SHA-256 供复核。该摘要仅用于本地文件比对，不代表官方数字签名。手工指定的 ZIP 和 EXE 应来自可信来源。

偏好、版本缓存、下载目录和最后一次任务记录默认位于 `%LOCALAPPDATA%\GTNH-Updater`。程序不会上传实例路径、存档或配置，也不会读取启动器账号库。分享截图时请留意本机路径。可在设置关闭启动时的联网检查。

## 在 GitHub 上测试

推送到 `main` 或提交拉取请求时，GitHub 托管的 Windows 虚拟机会执行内存检查、模拟下载、客户端与服务端迁移、启动器参数检查、Windows 打包和界面操作。常规检查不下载完整整合包。顶部徽章显示 `main` 分支推送时的常规检查状态。

有仓库写入权限的维护者可以进入 [Windows cloud tests](https://github.com/FJXRichard/GTNH-Updater/actions/workflows/windows.yml)，点 **Run workflow**，选择分支和需要的检查。使用自己的分支仓库时请从该仓库的 Actions 页面进入。

| 选项 | 云端执行内容 |
| --- | --- |
| `skip`（默认） | 只运行常规检查。 |
| `modern` | 通过常规检查后，下载官方新版 Java 客户端和服务端，校验整包并迁移模拟世界。 |
| `java8` | 使用官方 Java 8 双端整包执行同样的检查。 |
| 勾选测试 Release | 下载仓库已发布的同版本 EXE，对照发行清单验证 SHA-256，并检查窗口交互和偏好保存。需要已有对应版本的发行文件。 |

整包检查读取在线版本清单，使用临时生成的客户端、服务端和模拟存档。写入新副本后会比对源文件内容、修改时间并检查临时文件清理。工作流不接收本地实例路径，不上传整合包或世界，不启动游戏、服务端或真实启动器。云端通过不能保证特定电脑的磁盘和驱动表现，也不能验证进入游戏后的世界兼容性。

## 从源码构建

在 Windows x64 上安装 .NET 8 SDK，从源码根目录运行以下命令。桌面和核心项目只依赖随 SDK 提供的框架。构建会使用单个 MSBuild 任务。

```powershell
$env:DOTNET_PROCESSOR_COUNT = '1'
dotnet publish Desktop/Desktop.csproj -c Release -r win-x64 -m:1 -p:PublishProfile=Windows -o artifacts/win-x64
```

发布目录中的 `GTNH-Updater.exe` 是依赖桌面运行时的单文件应用。生成包含程序、源码和校验值的目录时，可用以下命令。请为每个版本选择一个未使用的目录。

```powershell
.\tools\package.ps1 -Binary .\artifacts\win-x64\GTNH-Updater.exe -Destination .\artifacts\release
```

可选的低负载自检命令为 `dotnet run --project Tests/Tests.csproj -c Release`。默认检查只使用内存中的微型样例及模拟 HTTP 响应，不访问游戏、不下载整包、不启动界面。源码中另有显式选择的微型文件测试，不接受外部实例、存档或整合包路径。图标和矢量插图生成脚本在 `tools` 内，生成物已随源码提供。

## 设计参考

- [GTNH-ClientTweaks](https://github.com/Embrise/GTNH-ClientTweaks) 提供了分组选择、世界单独勾选及默认值保护的思路。
- [GTNH Default Configs](https://github.com/GTNewHorizons/Default-Configs) 提供官方的偏好恢复机制。程序按新版配置范围筛选可带入的偏好。
- [ConfigMigrator](https://github.com/Aedial/ConfigMigrator) 提供了按旧版默认值识别个人设置的思路。
- [GTNH Nightly Updater](https://github.com/GTNewHorizons/gtnh-nightly-updater)、[GTNH Client Updater](https://github.com/Willshaper/GTNH-Client-Updater) 和 [GTNH Dev Build Updater](https://github.com/PinkYuDeer/gtnh-daily-updater) 为双端更新、预览及配置合并提供了参考。

本工具独立实现以上工作流。无需另装这些模组或脚本。GTNH、Prism Launcher 及相关项目的名称仅用于说明兼容性。
