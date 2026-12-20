# 栖迁 Arca

**由 MomentumWS 开发 · [GPL-3.0-only](LICENSE)**

栖迁 Arca 是面向 Windows 重装系统和更换电脑的软件迁移与数据保全工具，使用 C#、.NET 10 和 WPF 开发，可在 Visual Studio 2026 中打开。内部项目与命名空间暂保留 `AppPort`，桌面程序名称为 `Arca`。

**v0.3 已从计划预览进入真实备份与恢复：保存所选文件、目录和注册表数据，校验后恢复到可审阅的目标位置，并在覆盖前保存目标旧内容。** “已发现范围备份完成”表示该范围内记录的内容已保存并校验，不表示软件的全部外部数据已找到，或已在另一台电脑验证可用。

当前版本为 **v1.1.0**：备份会保存开始菜单、桌面快捷方式和 App Paths 入口，并记录安全的程序列表显示元数据。恢复创建程序列表后会回读目标注册表逐项核对，错误会明确显示具体字段。恢复报告支持安全撤销本次恢复，用户修改过的目标会保留并报告冲突。开始菜单、程序列表和 App Paths 分别报告结果。完整恢复报告支持查看、复制和保存，修改覆盖方式或入口选项后需要重新确认。原生 Windows MSI 向导保留，单个 `.arca` 备份及资料提取模式继续可用。真实软件恢复仍需核对资料、设置和官方安装依赖。

包含 v0.3.1 的完整性修复：保留单文件原名与扩展名，复查备份结束前的源文件变化，拒绝重复源标识和冲突目标元数据，保留已有目录属性及手动恢复路径，并隔离旧操作的进度消息。非命名流卷的兼容分支会核对卷能力后处理；实际 FAT32/exFAT 整体迁移仍待独立卷验证。

## 当前能力

- 扫描当前用户及本机的 Win32 卸载清单，展示程序目录、AppData、Documents、ProgramData 与注册表关联依据。
- 提供 22 条位置规则、多配置文件与版本目录发现、搜索筛选和规则来源查看；可手动补充软件专用文件或目录。
- 选择软件后，可备份全部已发现内容，或仅备份手动勾选范围。全部已发现模式同时纳入程序目录与补充数据，并将无法读取的关联项记为问题。
- 保存文件正文、空目录、文件命名数据流和部分时间/属性；按原始类型保存注册表默认值、多字符串、二进制及空键。
- 使用最大 4 MiB 分块、块与完整内容的 SHA-256 校验；可用密码加密内容和整个清单。
- 恢复前验证备份及所有目标映射；软件恢复模式按名称、发布者、版本和视图匹配安装位置，歧义需要选择目录；AppData、Documents 与软件专属 ProgramData 映射到目标系统。
- 按已捕获的 EXE 重建开始菜单，并可创建标记为“由栖迁恢复”的当前用户程序记录与 App Paths，保留已有入口；登记不替代 MSI、COM、驱动及服务部署。
- 备份保存开始菜单、桌面和 App Paths 入口，以及卸载登记中的安全显示字段。不会复制卸载命令、MSI 产品码、服务、驱动或 COM 注册。
- 恢复程序登记后逐项读取目标注册表验证。恢复日志支持“撤销本次恢复”，回滚前会检查目标内容是否仍保持本次写入状态。
- 默认保留目标同名文件，相同文件与命名流校验后保留，不同内容记为冲突。覆盖前保存旧副本与日志。软件恢复模式默认恢复允许的应用用户注册表；HKLM 仍需明确允许，提取模式默认导出 JSON。

扫描范围不等于整台电脑：完整商店应用、其他用户的软件、所有便携软件及配置里引用的外部工程、素材、数据库尚未自动穷尽。22 条规则均是 `discovery-only`，范围和官方依据见[软件支持清单](docs/software-support.md)。

## 使用桌面程序

从 [GitHub Releases](https://github.com/MomentumWS/Arca/releases/tag/v1.1.0) 下载 `Arca-1.1.0-win-x64-Setup.msi`，按原生 Windows 安装向导选择目录并安装。默认安装到当前用户的 `%LOCALAPPDATA%\Programs\Arca`，提供开始菜单入口和 Windows 程序列表中的修复、卸载；同一产品的新版安装包支持升级。安装当前用户的 Arca 与恢复目标软件所需的管理员权限分别处理。

同一发行页提供便携版 `Arca-1.1.0-win-x64.zip`，解压后运行根目录的 `Arca.exe`，请保留完整发行目录。安装版和便携版均自带 .NET 10.0.13，目标电脑无需安装 Visual Studio 或 .NET。操作系统、权限和被迁移软件自身的依赖条件仍需满足。旧的 `AppPort-win-x64/AppPort.exe` 是历史版本。

```text
Arca-1.1.0-win-x64/
  Arca.exe             桌面入口
  Arca.Cli.exe         命令行入口
  README.md
  LICENSE              Arca 源码的 GPLv3 许可证
  开始使用.txt
  app/                 程序、运行库、语言资源与 adapters/ 规则
  docs/                使用与格式说明
  licenses/            运行时许可证与第三方声明
```

`app/` 中的语言目录需要与对应程序集保持相对位置，请不要单独移动。开发原始发布输出位于 `artifacts/publish/win-x64/`，整理后的发行目录与 ZIP 位于 `artifacts/releases/`；调试符号保留在原始输出。运行入口仍在同一个进程内加载应用，不改变调用方工作目录。

1. 扫描本机，选择软件，检查关联依据，并补充自定义工程、素材、数据库与其他数据位置。
2. 关闭相关软件。数据库优先使用软件官方备份或导出方式，再把导出结果加入范围。
3. 点击“创建备份”，核对全部已发现或手动范围，选择存放目录与新的 `.arca` 文件名，可设置密码。备份必须放在重装时会保留的磁盘上；生成期间需要暂存对象与压缩候选文件的额外空间。
4. 等待备份和校验结束。出现“不完整”时，查看全部问题并处理，使用新包名重新备份；保留源数据。
5. 在目标电脑点击“从备份恢复”，校验后查看每个软件的程序、配置和注册表数量。确认安装目录；修改目录后重新生成映射。需要 Program Files 写入时，可用“以管理员身份重开”，再输入备份密码。
6. 需要 MSI、服务、驱动或打印组件的软件先用匹配版本的官方安装器部署，再关闭软件恢复配置。核对开始菜单、程序登记及注册表选项和冲突策略，再执行恢复。只取出资料时选择“仅提取资料到新目录”。
7. 实际启动软件，打开原有资料、检查设置和典型操作，按需重新登录或激活。旧目录包仍可读取；只有程序目录的旧包无法补回从未备份的 AppData 等状态。

**确认目标资料完整且软件使用正常前，同时保留源电脑数据和原备份包。** 文件校验不能代替应用层验证。无法读取、源文件变化、EFS、链接/云占位及目录命名流等问题会使包不完整；不要据此清空旧盘。密码丢失没有恢复通道。

软件恢复模式会调整应用注册表字符串中与本软件已选文件根匹配的路径前缀，保留值类型、原始备份和覆盖前副本；不会修改二进制设置、数据库或普通配置文件正文。未匹配位置保留在提取区并显示依据。开始菜单只接受包中保存的 EXE，无法确认入口时明确报告。

## 命令行

以下命令在仓库根目录执行；发布后的 CLI 为 `Arca.Cli.exe`。

```powershell
# 只读扫描并导出计划；计划 JSON 不含备份数据
dotnet run --project src/AppPort.Cli -- scan --output reports/inventory.json
dotnet run --project src/AppPort.Cli -- rules

# 按计划内选中的关联项备份到尚不存在的新压缩文件
dotnet run --project src/AppPort.Cli -- backup reports/inventory.json --to E:\Arca\Workstation.arca --closed --encrypt

# 校验加密包；密码在交互控制台输入
dotnet run --project src/AppPort.Cli -- verify E:\Arca\Workstation.arca --ask-password

# 默认提取到新目录，保留已有文件；注册表导出 JSON
dotnet run --project src/AppPort.Cli -- restore E:\Arca\Workstation.arca --to D:\Arca-Restored --closed --ask-password
```

`--closed` 表示已关闭相关软件。恢复可加 `--map-user` 映射已知用户目录，或加 `--replace` 在保存回滚副本后覆盖。CLI 当前不直接写入注册表。未加密包不需要 `--ask-password`；密码不接受明文命令行参数或重定向输入。退出码：`0` 为操作范围完整完成，`2` 为不完整或取消，`1` 为错误。

计划仍标为 `AppPort.PreviewOnly`，其中 `containsBackedUpData`、`canRestore` 均为 `false`。只有执行备份形成的数据包包含实际内容。演示计划不能执行真实备份。

## 数据与环境边界

备份包不使用旧电脑的 DPAPI 密钥加密，因此可以凭备份密码在另一台电脑读取；源软件本来采用的机器或账号加密仍可能无法使用。允许掉登录不等于这些加密内容可解密，聊天记录、浏览器密码等需要各软件专门导出与验证。

当前未实现 VSS、数据库在线一致性备份、自动安装、驱动/服务迁移、通用配置内部路径重写和续传。回滚功能针对 Arca 本次恢复日志中记录的文件与应用注册表，不能作为系统级还原点。取消或故障可能留下部分已恢复内容和日志，工具不会自动删除它们。

未加密计划会包含软件、用户名路径和关联元数据；未加密备份还包含实际配置和数据。加密包仍会暴露包大小、对象数量与对象哈希等结构信息。详情见[备份格式与恢复边界](docs/backup-format.md)。

## 开发与检查

v1.1.0 的完整源码及构建、打包脚本见[版本标签](https://github.com/MomentumWS/Arca/tree/v1.1.0)。随安装包和便携版提供的 .NET 运行时依各自许可证分发，声明见 `licenses/`。

开发环境为 Windows、.NET 10 SDK、Visual Studio 2026 的“.NET 桌面开发”工作负载。打开 `AppPort.slnx`，将 `AppPort.Desktop` 设为启动项目，或执行：

```powershell
dotnet build AppPort.slnx -c Release
dotnet run --project src/AppPort.Desktop -- --demo
dotnet run --project tests/AppPort.Checks -c Release
dotnet run --project tests/Arca.Transfer.Checks -c Release
dotnet run --project tests/AppPort.Desktop.Checks -c Release
powershell -File tools/Test-ArcaCli.ps1
dotnet publish src/AppPort.Desktop/AppPort.Desktop.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish/win-x64
dotnet publish src/AppPort.Cli/AppPort.Cli.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish/win-x64

pwsh -File tools/Package-Arca.ps1
pwsh -File tools/Test-ArcaDeployment.ps1 -ReleaseDirectory artifacts/releases/Arca-1.1.0-win-x64
```

发布时把桌面和 CLI 输出到同一原始目录；打包脚本按依赖清单复制应用文件到 `app/`，通过 SDK 的 HostWriter 生成指向应用子目录的根入口，核对七种尺寸图标并逐文件核对 ZIP。打包需要 Windows .NET SDK（含匹配的 apphost pack）、Python 和 PowerShell 7，用户运行不需要这些开发工具。可执行根目录的 `Arca.exe --check-installation` 进行不显示窗口、不扫描本机的 WPF/图标/规则自检；部署检查另在独立工作目录执行根 CLI 的规则、中文空格相对路径和备份恢复检查。

若覆盖同一路径后资源管理器仍显示旧图标，可运行 `pwsh -File tools/Refresh-ArcaIcon.ps1`，仅向 Shell 通知该 EXE 及所在目录变化；也可直接使用新版独立目录。该工具不清空全局图标缓存、不重启资源管理器。Shell 通知本身不保证已打开窗口立即重绘。

离屏界面图片位于 `artifacts/ui/`；它们不覆盖真实文件对话框与系统窗口交互。隔离数据的往返检查也不能证明某个真实软件已完成跨电脑迁移。见[设计说明](docs/design.md)与[验证记录](docs/validation.md)。
