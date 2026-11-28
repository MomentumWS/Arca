namespace AppPort.Core;

public static class DemoData
{
    public static ScanSnapshot Create()
    {
        var code = new AppAssessment
        {
            App = new InstalledApp { Id = "demo-code", Name = "Microsoft Visual Studio Code", Version = "示例版本", Publisher = "Microsoft Corporation", InstallLocation = @"C:\Users\Demo\AppData\Local\Programs\Microsoft VS Code", Source = "示例安装记录", RegistryView = "Registry64" },
            Strategy = "计划：安装兼容版本，再恢复选定设置；仍需验证",
            RuleIds = ["microsoft.vscode@0.1.0"],
            Notes = ["这些路径与状态都是示例，没有访问本机配置。", "仅展示默认用户设置；扩展、工作区与登录状态需要另外适配。"],
            Associations =
            [
                Item("code-settings", "用户设置", @"C:\Users\Demo\AppData\Roaming\Code\User\settings.json", @"{RoamingAppData}\Code\User\settings.json", AssociationKind.File, EvidenceKind.DocumentedRule, true),
                Item("code-keys", "用户快捷键", @"C:\Users\Demo\AppData\Roaming\Code\User\keybindings.json", @"{RoamingAppData}\Code\User\keybindings.json", AssociationKind.File, EvidenceKind.DocumentedRule, true),
                Item("code-snippets", "代码片段", @"C:\Users\Demo\AppData\Roaming\Code\User\snippets", @"{RoamingAppData}\Code\User\snippets", AssociationKind.Directory, EvidenceKind.DocumentedRule, true),
                Item("code-profiles", "多配置文件目录", @"C:\Users\Demo\AppData\Roaming\Code\User\profiles", @"{RoamingAppData}\Code\User\profiles", AssociationKind.Directory, EvidenceKind.DocumentedRule, false) with { Availability = Availability.Missing }
            ]
        };
        var npp = new AppAssessment
        {
            App = new InstalledApp { Id = "demo-npp", Name = "Notepad++", Version = "示例版本", Publisher = "Notepad++ Team", Source = "示例安装记录", InstallLocation = @"C:\Program Files\Notepad++" },
            Strategy = "计划：确认配置模式，再恢复设置",
            RuleIds = ["notepadplusplus@0.1.0"],
            Notes = ["标准、便携、云设置和自定义目录模式可能使用不同配置位置。", "配置目录可能包含会话与未保存文档；应确认选择范围。"],
            Associations = [Item("npp-config", "标准用户配置目录", @"C:\Users\Demo\AppData\Roaming\Notepad++", @"{RoamingAppData}\Notepad++", AssociationKind.Directory, EvidenceKind.DocumentedRule, false)]
        };
        var zip = new AppAssessment
        {
            App = new InstalledApp { Id = "demo-zip", Name = "7-Zip（候选关联示例）", Version = "示例版本", Source = "示例安装记录" },
            Strategy = "需要专用适配；优先评估重新安装后恢复数据",
            Notes = ["同名注册表键只表示候选关联；没有读取值，也未验证迁移。"],
            Associations = [Item("zip-registry", "同名注册表候选项", @"HKCU\Software\7-Zip", @"HKCU\Software\7-Zip", AssociationKind.Registry, EvidenceKind.NameCandidate, false) with { RegistryView = "Registry64" }]
        };
        var portable = new AppAssessment
        {
            App = new InstalledApp { Id = "demo-portable", Name = "便携工具示例", Source = "用户手动添加目录（示例）", InstallLocation = @"D:\Tools\PortableDemo", ManuallyAdded = true },
            Strategy = "已添加目录；需确认便携性和外部配置",
            Notes = ["手动选择文件夹，不代表所有配置都位于该文件夹。"],
            Associations = [Item("portable-folder", "手动选择的软件目录", @"D:\Tools\PortableDemo", @"D:\Tools\PortableDemo", AssociationKind.Directory, EvidenceKind.UserAdded, true)]
        };
        return new ScanSnapshot { IsDemo = true, Scope = "演示数据：4 个软件；状态与路径均为模拟。", Applications = [code, npp, zip, portable] };
    }

    private static Association Item(string id, string label, string path, string portablePath, AssociationKind kind, EvidenceKind evidence, bool suggested) => new()
    {
        Id = id, Label = label, Path = path, PortablePath = portablePath,
        Kind = kind, EvidenceKind = evidence, Suggested = suggested,
        Availability = Availability.Present, Category = kind == AssociationKind.Registry ? "候选注册表" : "配置与数据",
        Evidence = evidence == EvidenceKind.DocumentedRule ? "演示：基于已记录位置规则；实际迁移仍需验证。" : "演示：候选关联，需由用户确认。",
        RuleId = evidence == EvidenceKind.DocumentedRule ? "demo.discovery" : "",
        RuleVersion = evidence == EvidenceKind.DocumentedRule ? "0.1.0" : ""
    };
}
