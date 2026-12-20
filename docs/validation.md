## v1.1.0 软件入口、注册表验证与恢复回滚

备份入口采集扩展到当前用户和公共开始菜单、桌面、公共桌面以及匹配已捕获 EXE 的 HKCU/HKLM App Paths。卸载登记只保留安全显示元数据，恢复登记不会复制卸载命令、MSI 产品码、服务、驱动或 COM 注册。程序列表写入后会回读目标字段核对，注册表应用设置写入后会回读每个键和值核对类型与数据。

恢复日志的文件条目保存本次写入内容的长度、SHA-256 和命名流指纹。`RestoreRollback` 会倒序处理已应用条目。目标仍保持本次写入内容时，恢复覆盖前副本或删除本次新建文件。目标被用户修改、日志副本缺失或注册表状态变化时，保留现状并记录 `RollbackConflict` 或 `RollbackFailed`。桌面恢复报告增加“撤销本次恢复”，CLI 增加 `rollback restore-journal.json`。

全套传输回归 **59 通过、0 失败、0 跳过**，覆盖回滚成功、用户修改后冲突、注册表写后校验、开始菜单/桌面/App Paths 入口元数据计划和原有备份恢复路径。桌面离屏回归通过，恢复窗口保持蓝白布局、报告操作区和固定底部操作区。
# 验证记录

文档更新日期：2026-12-20。开发环境：Windows x64、.NET SDK 10.0.402、Visual Studio 2026。下面按版本保留历史检查记录。

## v0.5.3 登记重试与完整恢复报告（历史记录）

已有快捷方式会核对目标、参数和工作目录；Arca 程序列表记录核对名称、版本、发布者、安装位置、图标和维护标志，App Paths 核对默认 EXE 目标。按[微软应用登记规范](https://learn.microsoft.com/en-us/windows/win32/shell/app-registration)，保留可省略或包含多目录、展开字符串的 Path 环境设置。中断留下的半成品或冲突项保持原状并报错，不能计为登记成功。开始菜单、程序列表、App Paths 分别处理并记录结果，菜单冲突不会阻断同一软件的程序登记尝试。

恢复完成或失败后可打开可调整大小的完整报告窗口，复制或保存文本报告，并打开实际存在的日志目录。错误先于普通目录保留说明显示。报告包含版本、时间、计数、具体失败位置和覆盖前副本位置；报告生成不读取备份密码。写入前失败而没有日志时，仍可保存报告。改变覆盖方式、开始菜单或登记选项使旧确认失效，执行后再次恢复需重新确认。

Release 构建 0 警告、0 错误。传输检查 56 通过（历史记录）、0 失败、2 项宿主 HKCU 限制跳过；新增真实隔离快捷方式创建、重试、参数冲突与文件未被覆盖检查，以及登记必要值的半成品检查。WPF 按钮流程、确认变化、报告错误排序/密码排除、无日志导出状态与最小尺寸渲染通过。最小窗口同时展开管理员提示、恢复条件和报告时，上部内容可滚动，软件行和恢复条件不再重叠裁剪，底部确认和执行按钮固定。预览位于 `artifacts/ui-restore-report/`，桌面日志为 `artifacts/desktop-0.5.3-checks.log`，传输日志为 `artifacts/restore-integration-0.5.3-checks.log`。

MSI 维护页在 Reinstall 前增加原生 ReinstallMode 事件并验证顺序。非安装生命周期检查通过；宿主未安装产品，完整安装、修复、升级、卸载和真实 PDFelement 恢复仍需在虚拟机实际验收。v0.5.1 的来宾隔离探针结果不代表本版真实软件验收。

`tests/Arca.InstallerLab` 提供独立的 VMware 安装验收工具，自带运行时与固定 SHA256 的 0.5.2、0.5.3 MSI。测试在唯一 GUID 目录安装旧版、升级、移走已核验的程序文件后修复、卸载，并检查所有文件哈希、产品登记、开始菜单与自建资料保留。宿主运行 `--guard-check` 实际返回 10（拒绝），未调用安装动作、未创建用户测试目录。门禁要求 VMware BIOS 与原始 SMBIOS，已有 Arca 产品或入口时拒绝测试；未知剩余文件保留并判为失败。输出在 `artifacts/vm-debug/installer-lab/`，安全门禁证据位于 `artifacts/installer/installer-lab-host-guard.json`。2026-10-24 指定 Windows 10 虚拟机已启动，但停在锁屏；尚未执行来宾安装验收，需用户手动登录。

## v0.5.2 恢复界面、权限诊断与 MSI

校验操作移到备份选择区左侧并使用浅蓝次级样式；底部确认独占固定一行，返回与恢复按钮分列左右。修改安装目录、恢复目标或模式后重新确认。软件列表与标签页采用蓝白样式，详细记录按需展开。恢复结果分别统计开始菜单和 Windows 程序登记，未完成时直接展示错误；新入口保留原软件名称，来源标记位于“栖迁恢复”父目录。

恢复前以只读方式申请目标目录/应用注册表写入句柄，提前发现已知权限问题与只读覆盖；不创建探测文件或更改 ACL。中断记录实际路径、阶段、异常类型和 HResult，最终日志保存失败仍保留已恢复计数。各软件按自身恢复错误判定能否登记，未知或全局错误继续阻止登记。传输回归 53 通过、0 失败、2 项宿主 HKCU 环境限制跳过。

用户的 PDFelement 9 日志显示 775 文件、143.45 MB 后出现无具体位置的 Access denied。新版补充预检与定位信息，尚不能凭旧日志认定根因或宣称真实 PDFelement 已恢复可用；需要以新版日志继续验收。隔离探针 v0.5.1 的 ALL PASS 记录保留在下方。

MSI 使用系统 msi.dll 和 makecab 构建，按当前用户安装；中文原生向导包含目录选择、确认、进度与完成，提供开始菜单及 Windows Installer 修复/卸载、升级元数据。检查读取 MSI 表、UI 控件/事件/安装序列，并解出内嵌 CAB 核对全部发行文件；未在宿主安装产品，安装/升级/卸载仍待虚拟机实际验收。

临时构建与抽取材料位于 D 盘项目 artifacts，构建后仅清理本次 GUID 所有的目录。C 盘宿主未发现 Arca/AppPort 临时目录，宿主 LocalAppData/ArcaEnvironmentLab 不存在；来宾同名测试目录属于另一套文件系统，不能当作宿主文件删除。用户原软件资料、备份包与证据截图保留。

## v0.5.1 快捷方式恢复修正

修复子目录 EXE 的显式安装根工作目录，避免 `bin/tool.exe` 启动后从错误目录读取相对配置。快捷方式参数按 Windows 参数语义映射同一软件已选的程序、AppData 和文档来源；处理新目标含空格、最长目录前缀、引用及反斜杠，并保留未修改参数。安装目录以外的工作目录暂不能自动保存，新备份会记录 `StartMenuWorkingDirectoryUnmapped`，需要人工确认。

Release 解决方案构建通过，0 警告、0 错误。传输检查 50 通过、0 失败、2 跳过（沙箱拒绝实际 HKCU 写入）；扫描检查 22 通过、0 失败、1 跳过（符号链接能力）。新增回归包括无引号旧路径迁移到含空格目标、`Tool Backup` 等独立相近目录不误改、Windows 实际 argv 中的引号/反斜杠含义、原空白和未修改 token 保留。WPF 按钮往返与绑定检查通过，预览位于 `artifacts/ui-restore-fix/`。

自带 .NET 10.0.13 的发行包通过根入口 WPF 自检、22 条规则加载、中文及空格相对路径、真实 CLI 备份/校验/恢复/覆盖前保全和 SHA-256 对照；检查禁用了外部运行时查找。ZIP 的 436 个文件逐项哈希验证通过，EXE 七尺寸图标与源 ICO 一致。对应日志为 `artifacts/restore-fix-build.log`、`restore-fix-transfer-checks.log`、`restore-fix-scan-checks.log`、`restore-fix-ui-checks.log`、`restore-fix-package-checks.log`、`restore-fix-deployment-checks.log` 和 `restore-fix-cli-checks.log`。

虚拟机验证工具增强为实际采集并重建开始菜单，恢复至含空格的新资料目录，由恢复后的本机探针检查启动参数、工作目录、Unicode 文件与带类型的注册表状态。失败也写入 `results.txt`，日志包含系统、核心版本和 SHA-256，便于核对测试是否针对本次构建。

VS2026 静态链接探针编译通过，WPF 工具自带运行库，位于 `artifacts/vm-debug/lab/`；独立传输包为 `artifacts/vm-debug/Arca-0.5.1-EnvironmentLab-win-x64.zip`，426 个文件逐项哈希核对通过。只包含生成的测试工具与说明，未放入用户软件数据。运行后会保留 GUID 专属测试文件、菜单入口和注册表供审阅。

2026-10-23 已重新确认 Windows 10 x64 虚拟机运行。用户提供的来宾运行截图显示测试 `ALL PASS`，系统为 Windows 10.0.19045.0、进程 X64，核心版本 0.5.1.0，SHA-256 为 `7129CB76FD2CC8103D11906712D968FC116E410C782EFD9E04F56433BF537729`，与正式发行包及独立工具核心一致。测试运行标识为 `c12ef74013e04c9ebee4aced1bc0dba9`。结果来源是用户提供的运行截图，尚未取回来宾原始日志文件。

截图记录全部检查通过：真实开始菜单采集；单文件包保存程序、Unicode 资料、空目录与带类型注册表；源路径移走后映射到新目录；重建程序列表、App Paths 和开始菜单；实际通过恢复后的快捷方式启动探针，核对安装根工作目录、含空格的单个 `--profile` 参数、原资料及布局、缩放和资料路径。此结果覆盖同一来宾内模拟源路径失效的隔离程序恢复，未覆盖旧电脑生成备份后在不同用户或不同机器上的真实软件验收。

上次已授权的只读 `ArcaDebug` 临时共享配置已精确移除；本次采用用户已开启的复制/剪贴板方式传入工具。PDFelement、MSI、服务、打印组件及其他真实软件的数据状态仍待分别验收。

## v0.5.0 安装位置与 Windows 入口恢复

软件恢复与资料提取分别提供。环境规划覆盖安装记录匹配、版本/发布者/视图冲突、多记录歧义、手动目录、目标 Known Folder、专属共享数据，以及旧包只有程序目录时缺少状态的提示。应用注册表受原有路径限制约束，HKLM 另需允许；字符串路径只按同软件的已选文件根映射。开始菜单由已捕获 EXE 重建，当前用户程序列表记录与 App Paths 独立登记并保留现有记录。新增登记不等于重建 MSI/COM/服务/驱动。

Release 解决方案构建 0 警告、0 错误。扫描与规则检查 22 通过、0 失败、1 跳过（符号链接能力）；传输检查 45 通过、0 失败、2 跳过（主机沙箱 HKCU 写入受限）。新增检查覆盖异盘安装、用户名变化、版本冲突、手动映射、旧包范围、注册表路径与类型、Unicode 快捷方式读写，以及已有相同文件/数据流的校验保留。WPF 真实按钮检查同时覆盖资料提取和安装目录编辑后的软件恢复，未写主机开始菜单或真实应用注册表。

`tests/Arca.EnvironmentLab` 是供干净虚拟机运行的独立 WPF 验证工具，配套用 VS2026 静态链接编译的 Win32 状态探针。测试把源程序/资料移到同 GUID 目录内保留、移除测试注册表，再恢复至新目录、重建菜单/登记，并实际从快捷方式启动恢复的探针读取文件、注册表类型与新路径。测试只涉及自己的 GUID 数据，保留结果与日志。实际虚拟机运行结果尚待记录，不能据此声称 PDFelement 已完成跨机恢复验收。

发行包 `artifacts/releases/Arca-0.5.0-win-x64` 自带 .NET 10.0.13；根入口在禁用外部运行时查找时通过 WPF 自检、22 条规则加载与 CLI 备份/校验/恢复/覆盖前保全检查。ZIP 内 436 个文件逐一通过 SHA-256 对照，七种尺寸 EXE 图标与源 ICO 一致。相关日志为 `artifacts/environment-build.log`、`environment-ui-checks.log`、`environment-transfer-checks.log`、`environment-scan-checks.log`、`environment-package-checks.log`、`environment-deployment-checks.log` 与 `environment-cli-checks.log`。

恢复窗口在 960×680 内容区保持软件行和底部确认操作可见。虚拟机调试工具输出在 `artifacts/vm-debug/lab/`，目录中不放用户软件备份；此版本未取得来宾实测结果。

## v0.4.1 发布结构与备份确认

原始 SDK 发布输出改为 `artifacts/publish/win-x64/`；面向用户的目录与 ZIP 位于 `artifacts/releases/`。根目录保留桌面与 CLI 入口、README、开始使用及 app/docs/licenses 三个目录。依赖程序集、运行时、各文化资源及规则一起位于 app 内，保持相对加载关系；不是把卫星资源目录单独挪到任意位置。根 EXE 使用 SDK HostWriter 生成同进程 apphost，管理入口位于 app 子目录；PE 图标、版本和权限清单沿用应用资源，CLI 不包装子进程也不切换工作目录。源码 adapters 与文档结构不变，发行文档中的规则链接在打包时映射到 app/adapters。

“我已关闭相关软件”移到固定底部操作区，与开始按钮始终可见；默认不勾选，备份期间禁用。输入卡片边框位于滚动区外，文件名与可选密码并排，避免向下滚动时截断卡片轮廓。常规与最小内容尺寸的预览位于 `artifacts/ui/backup-confirmation/`。

Release 构建 0 警告、0 错误，Desktop.Checks 通过；740×610 内容区和继承 16px 字体的检查中，确认框与开始按钮都在可视范围。根入口在独立工作目录、DOTNET_ROOT/DOTNET_ROOT_X64 指向不存在位置时通过 WPF 自检及 21 条规则加载。`tools/Test-ArcaDeployment.ps1` 验证中文／空格的相对计划与备份路径、错误退出码、备份校验恢复与 SHA-256；恢复目标按现有 API 约定使用绝对路径。发布 CLI 的覆盖前保全检查也通过。日志为 `artifacts/organized-release-build.log`、`backup-confirmation-ui-checks.log`、`backup-confirmation-large-font.log`、`organized-deployment-checks.log` 和 `organized-published-cli-checks.log`。

成品包含 435 个文件，逐文件 SHA-256 对照压缩包，根 EXE 七尺寸图标与源 ICO 一致；发行文档的 21 条规则链接均指向可读取的 app/adapters。SDK 生成入口的图形／控制台子系统、版本与权限清单另经本机探针核对，日志为 `artifacts/layout-apphost-probe.log`。仍未在另一台真实电脑验收还原。

## v0.4.0 单文件备份与性能

桌面与 CLI 默认创建单个 `.arca` ZIP 压缩文件，压缩候选文件完整校验后以不覆盖方式提交；恢复无需整包临时解压，并保留旧目录入口。缓冲区复用、暂存对象合并刷盘、去掉暂存目录的重复整体验证（正式压缩候选仍必须验证）及 120ms 界面进度合并，减少小文件备份开销。顶部改为内嵌步骤条，底部区分当前状态与可展开扫描范围；默认和最小尺寸已渲染检查，预览位于 `artifacts/ui/archive-layout/`。

使用 `tools/Measure-ArcaBackup.ps1` 在同一台电脑、同一份生成数据上比较固定 v0.3.4 目录包程序与新压缩实现的开发构建。数据为 2,503 个文件、73.8 MiB，含 2,500 个独立小文件、随机大文件、重复内容及空目录；计时包含备份内部校验，新实现也包含压缩与暂存清理。这是单次暖缓存样本，不代表所有磁盘与软件的速度。

| 项目 | v0.3.4 目录包 | 新压缩文件 |
|---|---:|---:|
| 备份总耗时 | 11.886 秒 | 5.786 秒 |
| 独立校验 | 0.856 秒 | 0.512 秒 |
| 物理存储文件数 | 2,510 | 1 |
| 包总大小（已包含去重效果） | 49,927,336 字节 | 36,888,972 字节 |
| 恢复耗时 | 52.404 秒 | 51.235 秒 |

此样本备份耗时减少 51.3%，包大小较已去重目录再减少 26.1%；恢复速度没有实质改善。两次恢复的全部 2,503 个文件 SHA-256 对照一致、源内容未变、空目录保留。记录位于 `artifacts/perf/backup_f0a11cdf701e46689f6c0bdedec8dc90/comparison.json`，保存了固定 CLI 快照与结果日志。尚未在另一台真实电脑测试恢复；源路径不可用的本机隔离测试也不能替代跨机或真实软件验收。

新增 7 组压缩文件检查覆盖普通与加密往返、移动文件且原路径不可用、空目录和命名流、错误密码、损坏对象／清单在目标写入前拒绝、异常 ZIP 条目及大小、提交碰撞不覆盖、取消保留暂存而不生成正式包。迁移检查为 36 通过、0 失败、2 跳过（实际 HKCU 写入受沙箱限制）；桌面按钮与 CLI 真实压缩文件的备份—校验—映射—恢复、覆盖前旧内容保全及哈希对照也通过。日志为 `artifacts/archive-transfer-checks.log`、`archive-ui-checks.log` 与 `archive-cli-checks.log`。

v0.4.0 Release 全解决方案构建为 0 警告、0 错误；扫描检查 22 通过、0 失败、1 跳过（符号链接创建能力）。自带运行时的桌面安装自检和发布 CLI 压缩文件往返检查通过，日志为 `artifacts/archive-release-build.log`、`archive-scan-checks.log`、`archive-install-checks.log` 与 `archive-published-cli-checks.log`。

## v0.3.4 筛选控件与顶部区域

软件清单筛选框替换为 38px 高的浅蓝圆角控件，展开菜单统一边框、选中标记与键盘高亮；全局滚动条采用较细的蓝灰滑块。主窗口使用 WPF WindowChrome，将品牌和窗口按钮合并到 78px 的白色顶部区域，取消重复的原生标题文字。标题栏按钮、标题双击和系统菜单的窗口状态命令使用一致的处理，最大化时按当前 DPI 的系统边框指标留出内容边距。

现有 Desktop.Checks 通过，包含软件选择、搜索与筛选、21 条规则详情、备份恢复按钮往返、状态回归和绑定告警检查；界面已在默认和最小内容尺寸渲染检查。另在本程序的透明窗口上检查实际 HWND：筛选弹出布局及选中绑定、标题拖动区域和按钮的命中测试、最大化/还原/最小化、标题双击与系统最大化命令通过。本机最大化内容为 1920×1040、屏幕原点为 (0,0)，未被系统的不可见边框裁切。未验证其他真实显示器的 DPI 切换。

预览位于 `artifacts/ui/control-theme/`，包括 `arca-main.png`、`arca-main-minimum.png` 与单独渲染的 `arca-filter-popup.png`。日志为 `artifacts/control-theme-build.log`、`control-theme-ui-checks.log` 和 `control-theme-window-smoke.log`。离屏图不等同于用户桌面的实际截图。

## v0.3.3 资源管理器图标

检查发现 v0.3.2 发布 EXE 的主图标资源已与蓝色文件夹 ICO 的七种尺寸（16、24、32、48、64、128、256px）逐帧一致；旧的 `artifacts/AppPort-win-x64/AppPort.exe` 仍存在。同名路径的 Shell 缓存或打开历史版本均可能造成显示旧图标，尚不能仅凭此确定用户看到的是哪一种情况。

新增 `tools/Check-ExecutableIcon.py` 直接读取 PE 资源并与 ICO 原始帧比较，不依赖 Shell 缓存；打包将图标核对作为必要检查。新包采用 `Arca-0.3.3-win-x64` 独立目录，打包后通过 `SHChangeNotify` 通知 EXE 和父目录变化。`tools/Refresh-ArcaIcon.ps1` 也可单独执行；不删除缓存、不重启 Explorer。通知成功不等于已经目测确认用户资源管理器窗口完成刷新。

v0.3.3 的桌面和 CLI 自带运行时发布成功，WPF 安装自检与 21 条规则加载通过；新目录复制和 ZIP 内 438 个文件均完成逐文件 SHA-256 对照。旧发布路径的 `SHGetFileInfoW` 也返回蓝色文件夹图标，诊断图片为 `artifacts/ui/arca-shell-before.png`。日志为 `artifacts/explorer-icon-publish.log`、`explorer-icon-cli-publish.log`、`explorer-icon-install-checks.log` 和 `explorer-icon-package-checks.log`。

## v0.3.2 图标与布局

主题更新为白色、靛蓝按钮与浅蓝选中态，备份及恢复窗口同步配色。Arca 主图标为蓝色文件夹与迁移箭头，重新生成 SVG、512px PNG 和 16–256px 多尺寸 ICO；实际软件图标保留原有颜色。小字辅助说明与不可用状态的文字增加对比度。

软件清单及右侧详情优先读取卸载记录的 DisplayIcon 资源，支持带引号路径、环境变量、资源索引与负资源 ID；缺失时仅从安装目录顶层的有限程序候选提取，最终使用无文字的窗口图形。后台三路限流、冻结图像、缓存和 UI 线程通知检查通过。仅提取资源，不启动目标应用或卸载程序，也不下载网络图标。

右侧采用固定软件身份区、操作区与独立滚动的数据位置，迁移说明和位置依据按需展开。路径继续支持选择复制；切换软件会回到列表顶部并收起说明。主界面在 1320×900 和 1040×720 已离屏渲染检查；自身 WPF 按钮备份恢复流程、现有状态回归和绑定检查通过。

Release 构建为 0 警告、0 错误；原有扫描检查 22 通过、1 跳过，迁移检查 29 通过、2 跳过。新增图标检查覆盖元数据解析、真实 EXE 资源、安装目录回退、缓存与 UI 通知。日志位于 `artifacts/visual-build.log`、`visual-scan-checks.log`、`visual-transfer-checks.log`、`visual-ui-checks.log`。

蓝白主题的 v0.3.2 自带运行时发行版已完成 WPF 安装自检，以及 CLI 备份、校验、恢复和覆盖保全往返；源资料保持原样。日志为 `artifacts/visual-install-checks.log` 与 `visual-published-cli-checks.log`。发行包为 `artifacts/Arca-0.3.2-win-x64.zip`，附 SHA-256 校验文件。

通过显式 `--installed-preview` 选项只读扫描本机 130 条安装记录，查看真实图标和关联位置，未执行用户软件备份或恢复；图标异步加载，预览记录数是截图时已完成的数量。截图为 `artifacts/ui/arca-installed.png`、`arca-installed-minimum.png` 和 `arca-installed-notes.png`。默认自动检查不枚举本机安装清单。

可复现图标与布局预览：

```powershell
dotnet run --project tests/AppPort.Desktop.Checks -c Release -- --installed-preview
```

## v0.3.1 Debug 回归

迁移检查新增 11 项，合计 29 项通过、0 项失败、2 项 HKCU 权限跳过。覆盖原始长文件名与扩展名、大小写混合的用户目录映射、已有目录元数据保留、重复目标元数据冲突与相同内容去重、卷命名流能力、重复源标识拒绝、备份结束前再次变更、安装目录末尾分隔符和扫描提示保存。

WPF 检查新增注册表模式切换保留自定义路径、旧操作排队进度隔离、不完整包的恢复前问题列表和扫描提示。新增自身视图的按钮流程检查，在隔离资料上点击备份、读取校验和恢复按钮，验证映射、恢复字节与源内容保全；该检查使用 WPF 调度器与事件处理器，仍未覆盖系统文件选择对话框或第二台电脑。

非命名流卷的 Win32 87 错误分支已验证：仅在卷能力明确不支持命名流时接受；能力未知、支持命名流或访问错误均不会静默忽略。当前工作卷的能力和真实文件命名流测试通过；实际 FAT32/exFAT 整体流程尚未实测。

最终 Release 构建通过，0 警告、0 错误。扫描检查仍为 22 通过、1 项符号链接能力跳过；加上迁移检查，共 51 通过、0 失败、3 项环境限制跳过。WPF 状态、布局、排队进度和实际按钮往返通过。对应日志位于 `artifacts/debug-build.log`、`debug-scan-checks.log`、`debug-transfer-checks.log` 和 `debug-ui-checks.log`。

自带运行时的 v0.3.1 发行版启动自检通过，CLI 帮助显示 0.3.1，实际发行版 CLI 的备份、校验、恢复和覆盖保全完整往返再次通过；禁用全局运行时查找，测试源未改变。日志为 `artifacts/debug-install-checks.log` 与 `artifacts/debug-published-cli-checks.log`。发行包为 `artifacts/Arca-0.3.1-win-x64.zip`，配套 `.sha256` 文件。

## v0.3 验收范围

本次新增真实备份与恢复引擎、密码保护、回滚材料、目标映射及桌面操作入口。下表记录本次构建与隔离检查结果；这些结果不代表已完成真实软件跨电脑验收。

| 检查 | 本次记录 |
|---|---|
| Release 解决方案构建 | 最终构建通过，0 个警告、0 个错误 |
| 扫描核心回归 | 22 项通过、0 项失败、1 项跳过 |
| 隔离数据备份/恢复检查 | 18 项通过、0 项失败、2 项跳过；仅使用测试自有目录与测试注册表分支 |
| WPF 初始化、状态和离屏布局 | 通过；无绑定告警，最小尺寸下主要操作按钮仍可见 |
| CLI 真实命令往返检查 | 通过：备份、校验、恢复、覆盖后回滚材料与源内容保全，失败参数未写入目标 |
| 桌面与 CLI 发布 | `artifacts/Arca-win-x64/` 自带 .NET 10.0.13 运行时，Windows x64；不要求目标机安装 VS 或 .NET |
| 发布包启动自检 | 通过：GUI 安装自检、CLI 帮助和 21 条规则均退出 0；禁用全局运行时查找并将 DOTNET_ROOT 指向不存在目录 |
| ZIP 发行包 | 已生成，约 62.5 MiB；438 个文件逐项对比 SHA-256 通过，附归档校验文件 |
| 真实软件跨电脑迁移 | 未完成；21 条规则仍为 discovery-only |

隔离检查覆盖中文与长路径、空目录、多分块文件、文件命名流、密码错误、对象损坏、源锁定、取消、路径越界、目标冲突及完整范围状态。注册表类型与结构的纯数据验证、typed JSON 导出和跨视图重叠检查通过。2 项涉及实际 HKCU 写入的集成检查因沙箱拒绝创建测试分支而跳过，未请求提权；跳过不算通过。扫描检查的符号链接场景因创建链接返回 IOException 跳过。

离屏检查渲染主界面 1320×900 与最小 1040×720、备份窗口 840×760 与最小 740×610、恢复窗口 1120×850 与最小 960×680。各窗口最小尺寸下主要操作仍在可视范围；没有 WPF 数据绑定告警。

`tools/Test-ArcaCli.ps1` 使用 `artifacts/cli-smoke_<GUID>/` 隔离夹具，验证中文配置、空文件、超过 4 MiB 的多分块文件与空目录。恢复内容 SHA-256 与源一致；覆盖后旧目标字节仍在回滚材料中；再次校验包通过，源文件未改变。错误参数检查确认未写入目标。成功时脚本默认只清理精确归属的夹具；`-KeepArtifacts` 可保留包、目标与逐命令日志以供审阅。

最终直接对发行包 `Arca.Cli.exe` 再次执行完整往返，使用 `-CliExecutable` 避免构建或调用 `dotnet`，并将全局运行时查找禁用。结果通过；日志为 `artifacts/final-published-cli-checks.log`，保留夹具为 `artifacts/cli-smoke_efa3118e87744d9790d19dc499323c98/`。

发布后的 `Arca.exe --check-installation` 已实例化 WPF、演示视图、图标与规则，不显示窗口、不扫描本机，退出码为 0。`Arca.Cli.exe --help` 及 `rules` 也退出 0，规则数为 21。测试设置 `DOTNET_ROOT` 为不存在目录并禁用多级运行时查找，验证发行包使用自带运行时；尚未在第二台真实电脑验证。

桌面检查直接实例化应用自己的 WPF 视图与状态，并离屏渲染，不操作系统桌面。真实文件夹选择、保存对话框和窗口交互仍需手工端到端验收。截图生成也不能证明备份与恢复已通过应用层验证。

## v0.2 历史基线

验证日期：2026-10-21。以下数据用于追溯当时扫描原型，不代表 v0.3 的最终回归结果。

| 检查 | 结果 |
|---|---|
| Release 解决方案构建 | 通过，0 个警告、0 个错误 |
| 核心回归检查 | 22 项通过、0 项失败、1 项跳过 |
| 软件规则检查 | 21 条规则全部加载；名称与发布商正例匹配、组件负例不匹配 |
| 桌面离屏检查 | 通过：示例初始化、选择、搜索、覆盖筛选、21 条规则详情、缺失项禁选、空状态及 WPF 绑定 |
| 桌面离屏渲染 | 1260×840 与 1040×700 两种尺寸 |
| 本机只读扫描 | 130 条安装记录、178 个关联位置、19 条记录命中专用规则、0 条扫描提示 |
| 示例计划导出 | 通过；PreviewOnly，不含备份内容 |

符号链接检查因创建链接返回 IOException 跳过。178 个关联位置中，158 项存在、19 项未找到、1 项被跳过或不可访问；安装记录数不等于软件数，关联状态也不等于已备份。该阶段没有执行备份或恢复。

桌面自动化启动请求曾等待授权超时，未完成真实窗口操作验收。v0.2 的 self-contained 发布曾因 NuGet TLS 连接失败未生成；v0.3 已通过从官方 `api.nuget.org` 获取匹配 10.0.13 运行时包、使用本地包源及常规 NuGet 恢复解决，没有禁用 TLS 校验。

## 复现命令

在项目根目录执行：

```powershell
dotnet build AppPort.slnx -c Release
dotnet run --project tests/AppPort.Checks -c Release
dotnet run --project tests/Arca.Transfer.Checks -c Release
dotnet run --project tests/AppPort.Desktop.Checks -c Release
dotnet run --project src/AppPort.Cli -c Release -- rules
dotnet run --project src/AppPort.Cli -c Release -- demo --output reports/demo-plan.json
powershell -File tools/Test-ArcaCli.ps1 -KeepArtifacts
dotnet publish src/AppPort.Desktop/AppPort.Desktop.csproj -c Release -r win-x64 --self-contained true -o artifacts/Arca-win-x64
dotnet publish src/AppPort.Cli/AppPort.Cli.csproj -c Release -r win-x64 --self-contained true -o artifacts/Arca-win-x64
```

直接检查发布后的 CLI，且不使用已安装的全局运行时：

```powershell
$env:DOTNET_ROOT = Join-Path $PWD 'artifacts/nonexistent-runtime'
$env:DOTNET_MULTILEVEL_LOOKUP = '0'
powershell -File tools/Test-ArcaCli.ps1 -CliExecutable artifacts/Arca-win-x64/Arca.Cli.exe -KeepArtifacts
```

桌面与 CLI 发布到同一目录后，运行 `./tools/Package-Arca.ps1` 按发行版版本号生成 `artifacts/Arca-<版本>-win-x64.zip`，并验证归档内每个文件的 SHA-256；脚本会拒绝桌面、CLI 和核心版本混杂的包。保留完整目录内容。SDK 与 NuGet 源需能取得匹配的 win-x64 运行时包，最终用户运行发行包无需安装 SDK 或 .NET。

离屏图像位于 `artifacts/ui/`。所有用户软件仍需在独立目标环境中验证版本、登录、授权、设置、外部资料引用及典型操作后，才考虑清理源数据。
