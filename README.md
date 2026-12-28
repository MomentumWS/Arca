# 栖迁 Arca

**Arca 1.3.0 正式版** · Windows x64 · [MomentumWS](https://github.com/MomentumWS) · [GPL-3.0-only](LICENSE)

换电脑或重装系统时，栖迁帮你找到个人设置和资料，存进一个可校验的 `.arca` 文件。你可以在新电脑上先提取资料，再按需要恢复到软件使用的位置。

[下载含 .NET 的离线安装包](https://github.com/MomentumWS/Arca/releases/download/v1.3.0/Arca-1.3.0-Offline-x64.zip) · [发行说明和 SHA-256 校验文件](https://github.com/MomentumWS/Arca/releases/tag/v1.3.0)

| 下载 | 适用情况 | 使用方法 |
| --- | --- | --- |
| [离线安装包](https://github.com/MomentumWS/Arca/releases/download/v1.3.0/Arca-1.3.0-Offline-x64.zip) | 新电脑、刚重装系统，或不确定是否已安装运行时 | 完整解压后运行 `Setup.cmd`。缺少运行时会先打开微软的安装向导，再安装栖迁。 |
| [MSI 安装版](https://github.com/MomentumWS/Arca/releases/download/v1.3.0/Arca-1.3.0-win-x64-Setup.msi) | 已安装 .NET 10 桌面运行时 x64 | 双击 MSI。支持从 1.2.0 升级。 |
| [ZIP 便携版](https://github.com/MomentumWS/Arca/releases/download/v1.3.0/Arca-1.3.0-win-x64.zip) | 已安装运行时且希望免安装使用 | 完整解压到新目录，运行 `Arca.exe`，保留所有子目录。 |

运行环境为 Windows x64 和 [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/zh-cn/download/dotnet/10.0)。离线包附微软原版运行时安装程序，安装运行时可能需要管理员权限。Arca 程序和安装包尚未签名。安装前可用 PowerShell 的 `Get-FileHash -Algorithm SHA256` 核对下载文件。

1.0.0 至 1.2.0 的下载仍暂停，[历史源码与标签](https://github.com/MomentumWS/Arca/tags)可查。

[快速上手](docs/quick-start.txt) · [50 条软件规则](docs/software-support.md) · [授权与资料检查](docs/migration-rights.md) · [备份格式](docs/backup-format.md)

![栖迁首页提供备份、恢复和按规则查找设置的入口](docs/images/arca-welcome.png)

## 1.3 的变化

- **按规则查找设置**　即使安装清单中找不到某款软件，也能按名称、路径或设置类型查找留在标准目录里的资料。新增 Blender、Krita、KiCad、Windows Terminal、PowerToys 等 28 款软件的位置规则。
- **按需保存**　优先选择有建议的个人资料。自行选择的文件和目录会保留。安装目录、同名候选及注册表需要明确勾选。显示未找到的位置可核对其他版本或自定义路径。
- **保留原有内容**　恢复默认进入“仅提取文件”，遇到同名文件优先保留目标内容。切换备份包会重置写入与覆盖选项。
- **运行环境**　使用系统安装的微软桌面运行时。打包脚本逐项检查程序文件和软件规则，限制进入 MSI 与 ZIP 的内容。

## 在旧电脑备份

1. 首页选择 **备份这台电脑**，按 `Ctrl+F` 搜索，或用 **按规则查找设置**。在左侧勾选软件，右侧核对具体位置。找不到的工程、素材和官方导出文件可手动添加。
2. 点击项目名查看来源与路径。选中的目录会包含下级内容。请确认有权处理这些资料，检查账号、密钥和其他用户的数据。程序目录仅在许可允许时选择。
3. 退出相关软件，数据库先完成官方导出或停止写入。点击 **创建备份**，选择重装后仍可访问的磁盘和新的文件名，可设置密码。确认范围后开始备份。
4. 备份完成后核对报告。出现不完整提示时处理问题后再用新文件名备份。密码请单独保管。

![在示例清单中选择设置、快捷键和代码片段](docs/images/arca-workspace.png)

## 在新电脑恢复

1. 打开 **从备份恢复**，选择或拖入自己信任的备份。旧目录包使用 **旧版目录**。如有密码，请填写后点击 **校验备份**。
2. **仅提取文件** 会将内容保存到指定目录，注册表导出为 JSON。确认范围后点击 **开始提取**。
3. 需要写回实际位置时，先通过厂商渠道安装相应软件和依赖，按要求激活后关闭软件。选择 **恢复软件与配置**，核对安装目录、文档、AppData 和软件专属共享目录。改变模式或路径后，点击 **更新恢复目标**。
4. 开始菜单、程序列表与 App Paths 登记、应用注册表写入均需单独选择。遇到重叠的注册表分支，使用 **定位重复设置** 并取消重复行的写入。机器级设置需要额外权限。
5. 关闭相关程序，核对同名冲突策略。选择覆盖时会保留旧副本。按下 **开始恢复** 后可查看完整报告，按需使用 **撤销文件与设置…**。已修改的内容将报告冲突，新建的菜单和程序登记需单独核对。

**打开原资料、核对配置和外部引用后，再清理旧盘。** 规则用于查找常见位置。服务、驱动、COM、打印组件和设备绑定的授权需要厂商支持。涉及账号、软件副本及他人资料时，请遵循对应的许可及数据处理要求。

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

[1.3.0 对应源码](https://github.com/MomentumWS/Arca/tree/v1.3.0) · [设计说明](docs/design.md) · [验证记录](docs/validation.md) · [提交问题](https://github.com/MomentumWS/Arca/issues)

Copyright © 2026 MomentumWS. 栖迁 Arca 采用 [GNU GPL v3.0 only](LICENSE)。程序入口所用的 .NET apphost 许可见[声明](licenses/dotnet-apphost.txt)。
