# 软件位置发现清单

栖迁 Arca v0.5 规则库包含 22 条软件规则，用于识别配置、数据和注册表位置。下表中的“支持”指位置发现能力；所有规则的验证标识均为 `discovery-only`，尚未针对这些真实软件完成跨电脑迁移验收。通用备份与恢复引擎已实现，但不自动提升软件规则的验证等级。

## 如何理解发现结果

- **命中软件规则**：安装记录符合规则的名称与发布商条件，不表示所有文件已经找到。
- **位置存在**：该目录、文件或注册表键可以检查；不表示内容已经备份或能在另一台电脑上直接使用。
- **默认建议**：只有规则标记为建议、且实际位置存在的关联项才默认勾选。桌面软件条目本身仍需用户选择；名称候选项默认不勾选。创建备份时默认的“全部已发现范围”会纳入更多已发现位置，请重新核对范围；也可改用手动勾选范围。
- **版本或多配置文件目录**：仅在指定父目录内匹配一级子目录，再检查规则指定的位置。旧版本、闲置配置文件可能同时保留，仍需确认当前生效位置及恢复目标。
- **32/64 位注册表视图**：它们是需要检查的位置模板，不等于两个独立配置。在共享位置，两种视图可能指向相同设置；扫描只检查键是否存在，备份时读取带类型设置。v0.5 软件恢复模式默认选择允许的应用用户设置，机器级分支另需允许；CLI 和资料提取模式默认导出 JSON。

规则会列出默认位置和已知限制。自定义目录、命令行参数、企业策略、其他用户配置、商店版本及便携模式可能改变实际位置，不能因为默认位置缺失就认定没有用户数据。具体匹配条件、路径模板和参考来源见每行的规则文件。

## PDF 工具

| 软件与规则 ID | 发现范围 | 默认建议 | 主要限制 | 规则与官方依据 |
|---|---|---|---|---|
| PDFelement 9 · `wondershare.pdfelement-9` | Roaming 与 ProgramData 下的 Wondershare/PDFelement9，产品专属 HKLM 32/64 位分支 | 两个数据目录建议，注册表不建议 | 严格匹配第 9 版，不混入 11；程序目录旧包没有保存的设置不能补回。打印组件、Office/Shell 集成及授权需匹配的官方安装与登录 | [规则](../adapters/wondershare-pdfelement.json)；[官方日志位置](https://support.wondershare.com/how-tos/pdfelement/get-pdfelement-log-files-windows.html)、[激活](https://support.wondershare.com/how-tos/pdfelement/how-to-activate-pdflement.html) |

官方文档确认了第 9 版的 Roaming 根目录；共享目录与两个产品注册表视图来自本机只读元数据核对，尚非官方完整迁移方案。不要从日志路径的确认推断所有设置均已定位。

## 开发与编辑工具

| 软件与规则 ID | 发现范围 | 默认建议 | 主要限制 | 规则与官方依据 |
|---|---|---|---|---|
| Visual Studio Code · `microsoft.vscode` | 默认用户设置、快捷键、代码片段、多配置文件目录 | 设置、快捷键与代码片段建议；多配置文件目录不建议 | 不覆盖 Insiders、便携版、自定义用户数据目录、工作区、工程和扩展状态 | [规则](../adapters/vscode.json)；[设置](https://code.visualstudio.com/docs/configure/settings)、[命令行](https://code.visualstudio.com/docs/configure/command-line) |
| Notepad++ · `notepadplusplus` | 标准用户配置目录、程序目录中的配置及快捷键 | 否 | 需区分标准、便携、云设置和自定义设置目录；可能含会话与未保存文档 | [规则](../adapters/notepadplusplus.json)；[配置文件说明](https://npp-user-manual.org/docs/config-files/) |
| Visual Studio 2026 · `microsoft.visual-studio-2026` | 18.0 实例目录下的 Settings 设置备份目录 | 否 | 不判定当前实例；需通过官方向导恢复设置，编译工具、工作负载、SDK 和扩展须重新部署；未猜测统一 JSON 设置的文件位置 | [规则](../adapters/visual-studio-2026.json)；[IDE 个性化](https://learn.microsoft.com/en-us/visualstudio/ide/personalizing-the-visual-studio-ide?view=visualstudio)、[设置说明](https://learn.microsoft.com/en-us/visualstudio/ide/visual-studio-settings?view=visualstudio)、[2026 发布说明](https://learn.microsoft.com/en-us/visualstudio/releases/2026/release-notes) |
| Git for Windows · `git.windows` | 用户全局配置、默认 XDG 全局配置、ProgramData 下的全机配置 | 否 | 自定义 HOME、环境变量和 include 路径未解析；不包含仓库、私钥或凭据存储 | [规则](../adapters/git.json)；[初始配置](https://git-scm.com/book/en/v2/Getting-Started-First-Time-Git-Setup)、[配置参考](https://git-scm.com/docs/git-config) |
| Android Studio · `google.android-studio` | 按稳定版版本号保存的默认 IDE 配置目录 | 否 | 不含 Preview、RC、Canary、自定义配置路径、SDK、NDK、JDK、模拟器、工程或签名密钥 | [规则](../adapters/android-studio.json)；[官方排障与目录说明](https://developer.android.com/studio/troubleshoot) |
| IntelliJ IDEA · `jetbrains.intellij-idea` | IntelliJIdea、IdeaIC 按版本保存的默认配置目录 | 否 | 不能判断当前使用版本；可能含插件、账号和 scratch 内容，不含项目、JDK 和系统缓存 | [规则](../adapters/intellij-idea.json)；[IDE 目录说明](https://www.jetbrains.com/help/idea/directories-used-by-the-ide-to-store-settings-caches-plugins-and-logs.html) |

## 浏览器

| 软件与规则 ID | 发现范围 | 默认建议 | 主要限制 | 规则与官方依据 |
|---|---|---|---|---|
| Google Chrome · `google.chrome` | 稳定版默认 Default、Profile 数字目录中的传统书签文件和偏好 | 传统书签文件建议；偏好不建议 | 自定义数据目录及其他渠道未覆盖；传统书签文件可能不完整，优先使用浏览器导出或同步，不列出密码和 Cookie | [规则](../adapters/google-chrome.json)；[用户数据目录](https://chromium.googlesource.com/chromium/src/+/HEAD/docs/user_data_dir.md)、[常量声明](https://chromium.googlesource.com/chromium/src/+/HEAD/chrome/common/chrome_constants.h)、[历史文件名定义](https://chromiumcodereview.appspot.com/10917003/diff/1/chrome/common/chrome_constants.cc)、[书签存储源码](https://chromium.googlesource.com/chromium/src/+/HEAD/components/bookmarks/browser/bookmark_storage.cc) |
| Microsoft Edge · `microsoft.edge` | 稳定版默认配置文件目录中的收藏夹和偏好文件候选 | 否 | 文件名参考 Chromium 布局，仍需验证具体 Edge 版本；不含策略重定向和其他渠道，不保证登录状态 | [规则](../adapters/microsoft-edge.json)；[用户数据目录](https://learn.microsoft.com/en-us/deployedge/edge-learnmore-create-user-directory-vars)、[Chromium 常量](https://chromium.googlesource.com/chromium/src/+/HEAD/chrome/common/chrome_constants.h)、[历史文件名定义](https://chromiumcodereview.appspot.com/10917003/diff/1/chrome/common/chrome_constants.cc) |
| Mozilla Firefox · `mozilla.firefox` | 默认 Profiles 目录、各配置文件的偏好及书签备份 | 否 | 不读取 profiles.ini，不判定当前配置文件；自定义位置、MSIX 与其他渠道需另行确认，整目录可能包含登录和历史数据 | [规则](../adapters/mozilla-firefox.json)；[配置文件说明](https://support.mozilla.org/en-US/kb/profiles-where-firefox-stores-user-data) |

浏览器书签、账号同步状态和登录数据应分别评估。列出书签文件位置不代表完整保存了账户数据；跨电脑恢复时应优先采用浏览器提供的导出、导入与同步流程。

## 实用工具

| 软件与规则 ID | 发现范围 | 默认建议 | 主要限制 | 规则与官方依据 |
|---|---|---|---|---|
| 7-Zip · `igor-pavlov.7zip` | 用户设置注册表，检查 32/64 位视图 | 否 | 可能含文件夹历史、旧路径和外部编辑器设置；Shell 集成与文件关联应由安装程序处理 | [规则](../adapters/7zip.json)；[官方注册表源码](https://raw.githubusercontent.com/ip7z/7zip/main/CPP/7zip/UI/FileManager/RegistryUtils.cpp) |
| Bandizip · `bandisoft.bandizip` | 用户设置注册表，检查 32/64 位视图 | 否 | 官方设置导出可能包含密码管理器内容；备份所选注册表也可能包含敏感值，应使用密码保护；不迁移授权，不保证商店版或便携版 | [规则](../adapters/bandizip.json)；[注册表帮助](https://kr.bandisoft.com/bandizip/help/kr.breadzip/)、[设置导出](https://www.bandisoft.com/bandizip/help/how-to-export-bandizip-settings/)、[密码管理器](https://en.bandisoft.com/bandizip/help/how-to-use-password-manager/) |
| Everything · `voidtools.everything` | 漫游用户目录或程序目录中的 INI | 否 | 配置模式、自定义文件名与命名实例需确认；不收集索引数据库，目标电脑应重新索引 | [规则](../adapters/everything.json)；[INI 说明](https://www.voidtools.com/en-us/support/everything/ini/) |
| IrfanView · `irfan-skiljan.irfanview` | 用户目录、程序目录中的 32/64 位 INI | 否 | 不解析 INI_Folder 重定向；跨架构时可能需调整文件名，图像、插件及语言资源单独处理 | [规则](../adapters/irfanview.json)；[官方 FAQ](https://www.irfanview.com/faq.htm) |
| WinSCP · `martin-prikryl.winscp` | 用户注册表配置及程序目录、用户目录中的 INI | 否 | 可能含保存的站点和登录相关信息；扫描不读配置正文，备份会读取所选内容，应使用密码保护；不解析自定义 /ini 路径，不自动收集外部私钥 | [规则](../adapters/winscp.json)；[配置存储与迁移说明](https://winscp.net/eng/docs/config) |

## 创作与媒体软件

| 软件与规则 ID | 发现范围 | 默认建议 | 主要限制 | 规则与官方依据 |
|---|---|---|---|---|
| Adobe After Effects · `adobe.after-effects` | 按版本保存的偏好与工作区，以及 After Effects 文档目录 | 否 | 可能保留旧版本；文档目录需筛选，工程素材、字体、插件与授权独立处理 | [规则](../adapters/adobe-after-effects.json)；[偏好说明](https://helpx.adobe.com/after-effects/desktop/get-started/preferences-and-settings/preferences.html) |
| Adobe Illustrator · `adobe.illustrator` | 按版本保存的用户偏好目录 | 否 | 需确认版本和语言，目录可能含文档恢复数据；链接素材、字体及插件不在覆盖范围内 | [规则](../adapters/adobe-illustrator.json)；[偏好文件说明](https://helpx.adobe.com/illustrator/kb/troubleshoot-preference-issues.html) |
| Adobe Lightroom Classic · `adobe.lightroom-classic` | 用户偏好、模板和预设，以及共享 CameraRaw XMP 预设 | 否 | 不含 Lightroom 云端版；自定义目录库、照片与随目录库存储的预设需单独确认，共享预设不一定只属于此软件 | [规则](../adapters/adobe-lightroom-classic.json)；[官方文件位置说明](https://helpx.adobe.com/lightroom-classic/desktop/kb/preference-file-and-other-file-locations.html) |
| Autodesk AutoCAD · `autodesk.autocad` | 按年份保存的漫游、本地用户目录及配置注册表 | 否 | 需继续区分发行号和语言、筛除缓存；不包含 LT 或行业工具集，图纸及外部参照须另行核对 | [规则](../adapters/autodesk-autocad.json)；[官方用户设置位置说明](https://help.autodesk.com/cloudhelp/2024/ENU/AutoCAD-Customization/files/GUID-A2E64790-517F-4FBC-8C8A-FD078C4F25AF.htm) |
| OBS Studio · `obs.studio` | 场景集合、推流与录制配置、全局和用户设置 | 否 | 配置可能含直播密钥；便携、自定义路径及场景引用的素材、字体和插件需单独确认 | [规则](../adapters/obs-studio.json)；[应用配置源码](https://github.com/obsproject/obs-studio/blob/master/frontend/OBSApp.cpp)、[Windows 路径源码](https://github.com/obsproject/obs-studio/blob/master/libobs/util/platform-windows.c) |
| VLC media player · `videolan.vlc` | 默认用户配置与历史目录 | 否 | 需筛选播放历史、媒体路径和旧设备设置；不含媒体文件、自定义配置或便携配置 | [规则](../adapters/vlc.json)；[Windows 配置说明](https://docs.videolan.me/vlc-user/en/support/faq/faqwindows.html) |

创作软件的用户偏好、项目文件与素材库属于不同迁移对象。发现偏好目录后，还应单独确认外部引用、插件版本、数据库一致性、字体和授权条件，不能据此认定工作资料已经完整收集。

## 游戏客户端

| 软件与规则 ID | 发现范围 | 默认建议 | 主要限制 | 规则与官方依据 |
|---|---|---|---|---|
| Steam · `valve.steam` | 当前安装目录下的游戏库与客户端用户数据 | 否 | 目录可能很大且含多个账号或游戏；额外磁盘游戏库、自定义存档、云同步、授权和运行依赖需单独核查 | [规则](../adapters/steam.json)；[官方移动安装说明](https://help.steampowered.com/en/faqs/view/4BD4-4528-6B2E-8327) |

## 当前边界与后续候选

规则库之外的软件仍可显示安装记录及名称候选，用户也可以添加专用目录或数据文件并执行内容备份；这些结果需要进一步适配和确认。规则匹配没有覆盖全部商店应用、其他用户配置或所有便携软件。“全部已发现”仍不能自动收齐配置内部引用的工程、素材、数据库、额外游戏库和其他自定义位置。

微信、QQ 等聊天客户端，以及复杂数据库软件暂未加入专用规则。后续应先核实当前版本的官方备份、导出和迁移流程，再设计数据库一致性、加密、账号及设备绑定的处理方式。不能根据一个同名目录就承诺聊天记录或数据库能够恢复。Audition、DaVinci Resolve 等也是后续候选，需补足可靠路径依据和版本验证后再扩展。

v0.3 已提供通用内容收集、完整性校验、目标映射及冲突保全。下一阶段应针对少量软件，在干净目标电脑上完成官方部署、配置恢复及典型操作验证，并记录经过验证的具体版本。源程序原有加密、依赖、授权和配置内部旧路径仍需专门处理，允许重新登录不能代替这些数据的恢复验收。
