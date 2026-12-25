# 栖迁 Arca

**Arca 1.2.0** · Windows x64 · 由 [MomentumWS](https://github.com/MomentumWS) 开发 · [GPL-3.0-only](LICENSE)

重装 Windows 或换电脑前，用栖迁把选中的程序、设置和个人资料保存为一个 `.arca` 压缩包。在新电脑上，你可以核对每个软件的安装目录，恢复配置和开始菜单入口，也可以只把文件提取到新目录。

[下载正式版](https://github.com/MomentumWS/Arca/releases/tag/v1.2.0) · [快速上手](docs/quick-start.txt) · [22 条软件规则](docs/software-support.md) · [验证记录](docs/validation.md)

![栖迁首页提供备份这台电脑和从备份恢复两个入口](docs/images/arca-welcome.png)

## 下载与安装

适用于 Windows 10 1809 及以上版本和 Windows 11 的 x64 系统。两种发行包都带有 .NET 10 运行时，无需另装 .NET 或 Visual Studio。

| 选择 | 下载 | 使用方式 | 校验文件 |
| --- | --- | --- | --- |
| 安装版 | [Arca-1.2.0-win-x64-Setup.msi](https://github.com/MomentumWS/Arca/releases/download/v1.2.0/Arca-1.2.0-win-x64-Setup.msi) | 使用 Windows 安装向导，支持从 1.1.0 升级、修复和卸载 | [MSI SHA-256](https://github.com/MomentumWS/Arca/releases/download/v1.2.0/Arca-1.2.0-win-x64-Setup.sha256) |
| 便携版 | [Arca-1.2.0-win-x64.zip](https://github.com/MomentumWS/Arca/releases/download/v1.2.0/Arca-1.2.0-win-x64.zip) | 完整解压后运行根目录的 `Arca.exe`，保留 `app` 等子目录 | [ZIP SHA-256](https://github.com/MomentumWS/Arca/releases/download/v1.2.0/Arca-1.2.0-win-x64.sha256) |

安装版默认装到当前用户的 `%LOCALAPPDATA%\Programs\Arca`，可在向导中选择其他目录。升级前请退出栖迁。便携版请解压到独立文件夹，避免混用不同版本的程序文件。

本版未附 Windows 代码签名。请从本仓库的正式发行页下载，并在运行前核对 SHA-256。

<details>
<summary>如何校验下载文件</summary>

下载对应的校验文件，在下载目录打开 PowerShell。下面以安装版为例，输出 `True` 表示文件哈希一致。

```powershell
$expected = (Get-Content .\Arca-1.2.0-win-x64-Setup.sha256 -Raw).Split(' ')[0]
(Get-FileHash .\Arca-1.2.0-win-x64-Setup.msi -Algorithm SHA256).Hash -eq $expected
```

若结果为 `False`，请停止安装并从正式发行页重新下载。校验便携版时，换用表中 ZIP 和对应的校验文件。

</details>

## 从旧电脑迁移到新电脑

### 在旧电脑上备份

1. 点击 **扫描本机软件**，勾选需要迁移的软件。按 `Ctrl+F` 搜索，按 `Esc` 清空搜索。便携软件可以通过 **手动添加软件目录** 加入。
2. 打开 **只看已选**，逐个核对右侧的程序目录、资料与注册表位置。补充项目文件、素材、数据库导出文件等自定义位置。选中的文件夹包含子目录和其中的文件。
3. 退出相关软件，停止数据库写入或先使用软件自带的导出功能。点击 **创建备份**。手动取消的位置默认保持取消，切换到 **包含全部已发现内容** 时请重新核对范围。
4. 选择重装时会保留的磁盘和新的 `.arca` 文件名。可设置密码，请单独保管。确认软件已关闭后开始备份。生成过程中需要额外空间存放临时文件。
5. 查看完整报告。若提示备份不完整，请先处理具体错误，再换一个文件名重新备份。

![软件清单示例，左侧选择软件，右侧核对设置、快捷键和代码片段](docs/images/arca-workspace.png)

*截图来自 GitHub 托管 Windows 上的 WPF 渲染。清单使用内置示例数据。*

### 在新电脑上恢复

1. 安装或解压栖迁，复制 `.arca` 文件。使用 **从备份恢复**，也可把单个备份拖入主窗口。拖入只打开审阅窗口。加密包需输入密码，再点击 **校验备份**。旧目录包可通过 **旧版目录** 打开。
2. 按需要选择模式。**恢复软件与配置** 会匹配目标安装记录，并映射 AppData、文档和软件专属 ProgramData。**仅提取文件** 会把资料提取到指定目录，注册表保存为 JSON，不写入系统。
3. 核对每个软件的安装位置。匹配受名称、发布者、版本和注册表视图影响。遇到多个候选或找不到目录时，选择具体目录并点击 **更新恢复目标**。
4. 检查 **文件与注册表目标**、开始菜单和程序登记。若提示设置重复，点击 **定位重复设置**，取消重复行的 **写入设置**，该位置会改为导出 JSON。机器级设置需要单独允许和相应权限。
5. 默认保留同名文件，内容不同时会报告冲突。确认需要覆盖才选 **保留旧副本后覆盖**。关闭相关软件，勾选底部确认框，点击 **开始恢复**。
6. 查看报告，分别核对文件、开始菜单、Windows 程序列表和 App Paths。实际启动软件，打开原有项目并检查设置、外部引用和常用功能，按需重新登录或激活。

> **确认新电脑上的资料齐全、软件能正常使用后，再清理旧盘。** 请保留源数据、原始备份、恢复日志和覆盖前副本，直到验收结束。密码丢失无法找回。

## 能恢复哪些内容

| 项目 | 栖迁的处理方式 |
| --- | --- |
| 程序与资料 | 扫描当前用户和本机的 Win32 安装记录，结合规则、名称候选和手动位置。保存所选文件、空目录、文件命名流及部分属性和时间。 |
| 软件设置 | 保存注册表值类型和视图。软件恢复模式可写入允许的应用分支，对已备份位置的字符串路径前缀做映射，写入后回读核对。 |
| 启动与登记 | 从开始菜单、桌面和 App Paths 采集可确认的程序入口。恢复时核对 EXE 哈希，按新目录重建开始菜单并可登记当前用户程序列表和 App Paths，已有冲突项会保留并报告。 |
| 完整性与隐私 | 最大 4 MiB 分块，校验块和完整内容的 SHA-256。可用密码加密清单和数据。请只恢复可信来源的包，妥善保存包含用户名、路径和设置的日志。 |
| 撤销 | 桌面报告中的 **撤销文件与设置…** 会核对本次写入的内容，遇到后续修改会保留并报告。开始菜单、程序列表和 App Paths 需要单独核对。 |

22 条规则帮助查找软件数据位置，覆盖范围见[软件支持清单](docs/software-support.md)。商店应用、其他 Windows 用户、外部工程、自定义资料库和所有便携软件都可能需要手动补充。旧备份里没有保存的内容无法在恢复时补回。

**带 MSI 组件、服务、驱动、COM 或打印组件的软件，请先用匹配版本的官方安装器部署，再恢复数据。** 栖迁创建的程序记录标明“由栖迁恢复”，不会复制源电脑的卸载命令或 MSI 产品码。账号或硬件绑定的加密数据可能需要原软件导出。当前不提供 VSS 快照、在线数据库一致性备份或整机系统还原。详见[备份格式与恢复边界](docs/backup-format.md)。

## 1.2.0 验证了什么

- Windows Installer 全新安装、从 1.1.0 升级、修复和卸载均通过。升级沿用了原安装目录，卸载后保留了测试创建的用户资料。
- 在两台独立的 GitHub 托管 Windows 上，源端生成单个备份包，目标端恢复后从开始菜单启动隔离测试程序。程序能读取中文资料、含空格的新路径和注册表设置。
- 在同一台托管 Windows 上，把 7-Zip 命令行程序、DLL 和用户压缩文件恢复到新目录。恢复后的程序能解开压缩文件，文档内容与原件一致。

以上检查的环境和限制见[验证记录](docs/validation.md)。实际迁移前，请核对所用版本及外部组件。

## 命令行

在发行目录打开 PowerShell。以下命令使用示例盘符，请先准备自己的备份目录。扫描生成的 JSON 计划只包含建议且存在的位置和关联信息，请先检查计划，执行 `backup` 后才有实际数据。

```powershell
.\Arca.Cli.exe rules
.\Arca.Cli.exe scan --output E:\Arca\inventory.json
.\Arca.Cli.exe backup E:\Arca\inventory.json --to E:\Arca\Workstation.arca --closed --encrypt
.\Arca.Cli.exe verify E:\Arca\Workstation.arca --ask-password
.\Arca.Cli.exe restore E:\Arca\Workstation.arca --to D:\Arca-Restored --closed --ask-password
```

- `--closed` 表示已关闭相关程序。密码只在交互控制台输入。未加密包省略 `--ask-password`。
- CLI 默认只提取文件，注册表导出为 JSON。用 `--map-user` 映射已知用户目录，或用 `--replace` 在保存旧副本后覆盖。
- 若需撤销普通提取，请确认使用本机原始日志，再执行 `.\Arca.Cli.exe rollback "恢复时输出的完整日志路径" --closed`。仅支持原提取目录内的文件，包含外部映射或注册表写入的日志会被拒绝。
- 退出码 `0` 表示本次操作完成，`2` 表示不完整、有冲突或已取消，`1` 表示参数或执行错误。

## 开发与验证

源码使用 C#、WPF 和 .NET 10。用 Visual Studio 2026 的“.NET 桌面开发”工作负载打开 `AppPort.slnx`，将 `AppPort.Desktop` 设为启动项目。内部项目名保留为 `AppPort`。

```powershell
dotnet build AppPort.slnx -c Release
dotnet run --project src/AppPort.Desktop -- --demo
dotnet run --project tests/AppPort.Checks -c Release
dotnet run --project tests/Arca.Transfer.Checks -c Release
dotnet run --project tests/AppPort.Desktop.Checks -c Release
```

[Windows 发布工作流](https://github.com/MomentumWS/Arca/actions/workflows/windows-release.yml) 由维护者手动启动。在 GitHub 托管环境构建安装版和便携版，检查发行目录、图标、命令行、桌面界面、Windows Installer 和跨机恢复。打包脚本位于 `tools/`，需要 PowerShell 7、Python 和 .NET 10 SDK，原生测试程序还需要 MSVC x64 工具。

[1.2.0 对应源码](https://github.com/MomentumWS/Arca/tree/v1.2.0) · [设计说明](docs/design.md) · [验证记录](docs/validation.md) · [提交问题](https://github.com/MomentumWS/Arca/issues)

Copyright © 2026 MomentumWS. 栖迁 Arca 采用 [GNU GPL v3.0 only](LICENSE)。随发行包分发的 .NET 运行时及第三方组件遵循各自许可，声明见发行目录的 `licenses/`。
