using AppPort.Core;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

internal static class EnvironmentRestoreChecks
{
    public static async Task RunAsync(TransferChecks tests, OwnedFixture fixture)
    {
        var paths = new PathPolicy(new Dictionary<string, string>
        {
            ["ProgramFiles"] = fixture.PathFor("environment", "New Program Files"),
            ["ProgramData"] = fixture.PathFor("environment", "Shared"),
            ["RoamingAppData"] = fixture.PathFor("environment", "New User", "Roaming"),
            ["UserProfile"] = fixture.PathFor("environment", "New User")
        });
        var app = new InstalledApp { Id = "environment-app", Name = "Example Tool 2.5 (x64)", Version = "2.5", Publisher = "Example", RegistryView = "Registry64",
            InstallLocation = @"C:\Program Files\Example\Tool", DisplayIcon = "\"C:\\Program Files\\Example\\Tool\\tool.exe\",0", Source = "手动目录" };
        var empty = new StoredContent(0, Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant(), []);
        var manifest = new BackupManifest
        {
            State = BundleState.Complete, Applications = [new(app, [], [])],
            Roots = [Root("program", app.InstallLocation, @"{ProgramFiles}\Example\Tool"), Root("config", @"C:\Users\Old\AppData\Roaming\Example\Tool", @"{RoamingAppData}\Example\Tool")],
            Files = [DirectoryEntry("program"), new() { RootId = "program", RelativePath = "tool.exe", Content = empty }, DirectoryEntry("config")]
        };
        var extraction = fixture.PathFor("environment", "Unmapped");
        tests.Run("Environment: maps program and state to different target known folders", () =>
        {
            var plan = EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [], paths);
            Require(plan.Applications[0].MatchKind == InstallationMatchKind.StandardLocation, "未提出目标程序目录。");
            Require(plan.Mappings[0].TargetPath == paths.Expand(@"{ProgramFiles}\Example\Tool"), "程序仍被提取到恢复根目录。");
            Require(plan.Mappings[1].TargetPath == paths.Expand(@"{RoamingAppData}\Example\Tool"), "没有映射到新用户名。");
        });
        tests.Run("Environment: matches installed product at another drive and detects incompatible versions", () =>
        {
            var target = app with { Id = "target", InstallLocation = fixture.PathFor("environment", "Installed"), Source = "不同来源" };
            var plan = EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [target], paths);
            Require(plan.Applications[0].MatchKind == InstallationMatchKind.Installed && plan.Mappings[0].TargetPath == target.InstallLocation, "未匹配异盘安装位置。");
            foreach (var incompatible in new[] { target with { Name = "Example Tool 3.0 (x64)", Version = "3.0" }, target with { RegistryView = "Registry32" }, target with { Publisher = "Other" } })
                Require(EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [incompatible], paths).Applications[0].MatchKind == InstallationMatchKind.NeedsSelection, "错误复用不兼容安装。");
            Require(EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [target, target with { Id = "other", InstallLocation = target.InstallLocation + "2" }], paths).Applications[0].MatchKind == InstallationMatchKind.NeedsSelection,
                "多个安装目录被静默选中。");
        });
        tests.Run("Environment: manual source labels cannot match unrelated apps; manual mapping remains reviewable", () =>
        {
            var unrelated = app with { Name = "Another Tool", Id = "unrelated", InstallLocation = fixture.PathFor("environment", "Other") };
            Require(EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [unrelated], paths).Applications[0].MatchKind == InstallationMatchKind.StandardLocation, "共享手动来源导致误匹配。");
            var selected = fixture.PathFor("environment", "Chosen");
            var plan = EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [], paths, new Dictionary<string, string> { [app.Id] = selected });
            Require(plan.Mappings[0].TargetPath == selected && plan.Applications[0].MatchKind == InstallationMatchKind.Manual, "手动目录未生效。");
            Throws(() => EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [], paths, new Dictionary<string, string> { [app.Id] = paths.Roots["ProgramFiles"] }));
        });
        tests.Run("Environment: program-only packages expose missing state and broad data stays in extraction", () =>
        {
            var onlyProgram = manifest with { Roots = [manifest.Roots[0]], Files = manifest.Files.Where(file => file.RootId == "program").ToList() };
            Require(EnvironmentRestorePlanner.CreatePlan(onlyProgram, extraction, [], paths).Applications[0].Requirements.Any(text => text.Contains("只有程序目录")), "旧包缺少状态未提示。");
            var broad = manifest with { Roots = [manifest.Roots[0], Root("config", @"C:\Users\Old\AppData", @"{UserProfile}\AppData")] };
            Require(EnvironmentRestorePlanner.CreatePlan(broad, extraction, [], paths).Details.Single(detail => detail.RootId == "config").IsFallback, "通用用户容器被自动覆盖。");
        });
        tests.Run("Environment: app registry settings selected separately from restricted machine/system entries", () =>
        {
            var source = manifest with { State = BundleState.Incomplete,
                Roots = [Root("user-reg", @"HKCU\Software\Example\Tool", "", AssociationKind.Registry), Root("machine-reg", @"HKLM\Software\Example\Tool", "", AssociationKind.Registry),
                         Root("system-reg", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "", AssociationKind.Registry)], Files = [] };
            var plan = EnvironmentRestorePlanner.CreatePlan(source, extraction, [], paths);
            Require(plan.Mappings.Single(mapping => mapping.RootId == "user-reg").ApplyRegistry && plan.Mappings.Where(mapping => mapping.RootId != "user-reg").All(mapping => !mapping.ApplyRegistry), "应用与系统注册表恢复范围错误。");
            Require(EnvironmentRestorePlanner.CreatePlan(source, extraction, [], paths, allowMachineRegistry: true).Mappings.Single(mapping => mapping.RootId == "machine-reg").ApplyRegistry, "显式允许的机器设置未映射。");
        });
        tests.Run("Windows integration: old package icon maps only to captured executables; links preserve arguments", () =>
        {
            var mapping = EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [], paths).Mappings;
            var plan = WindowsIntegration.CreatePlan(manifest, mapping);
            Require(plan.Single().Shortcuts.Single().Target == Path.Combine(mapping[0].TargetPath, "tool.exe"), "旧包程序图标未识别为准确入口。");
            var enriched = manifest with { Applications = [new(app, [], []) { EntryPoints = [new("Example", "tool.exe", "--profile \"" + app.InstallLocation + "\\profile\"", ".")] }] };
            Require(WindowsIntegration.CreatePlan(enriched, mapping).Single().Shortcuts[0].Arguments.Contains(mapping[0].TargetPath), "快捷方式参数保留了旧安装路径。");
            var invalid = manifest with { Applications = [new(app, [], []) { EntryPoints = [new("Injected", @"..\other.exe")] }] };
            Throws(() => WindowsIntegration.CreatePlan(invalid, mapping));
            var uncaptured = manifest with { Applications = [new(app, [], []) { EntryPoints = [new("Absent", "missing.exe")] }] };
            Throws(() => WindowsIntegration.CreatePlan(uncaptured, mapping));
        });
        tests.Run("Windows integration: safe uninstall metadata and App Paths entry metadata survive the backup plan", () =>
        {
            List<RegistryValueData> metadata = [new RegistryValueData("Comments", "String", JsonSerializer.Serialize("源软件说明")),
                new RegistryValueData("URLInfoAbout", "String", JsonSerializer.Serialize("https://example.invalid/tool"))];
            var enriched = manifest with
            {
                Applications = [new(app with { RegistrationValues = metadata }, [], [])
                { EntryPoints = [new("App Paths entry", "tool.exe", "", "")] }]
            };
            var mapping = EnvironmentRestorePlanner.CreatePlan(enriched, extraction, [], paths).Mappings;
            var plan = WindowsIntegration.CreatePlan(enriched, mapping).Single();
            Require(plan.RegistrationValues.Count == 2 && plan.RegistrationValues[0].Name == "Comments" &&
                plan.Shortcuts.Single().Target == Path.Combine(mapping[0].TargetPath, "tool.exe"),
                "安全登记元数据或 App Paths 程序入口没有进入恢复计划。");
        });
        await tests.RunAsync("Windows integration: a changed existing shortcut fails retry instead of reporting preserved success", async () =>
        {
            var directory = fixture.DirectoryFor("environment", "integration-retry");
            var executable = Path.Combine(directory, "fixture.exe");
            await File.WriteAllTextAsync(executable, "test bytes only; never executed");
            var expected = new WindowsShortcutEntry("原始软件入口", executable, "--profile \"中文 用户\"", directory,
                Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(executable))));
            var entry = new WindowsApplicationEntry("retry-fixture", "真实软件名称", "1", "Fixture", directory, [expected], "unused");
            var menus = fixture.DirectoryFor("environment", "isolated-menu-root");
            var firstIssues = new List<TransferIssue>();
            await WindowsIntegration.ApplyAsync([entry], new() { CreateStartMenu = true },
                fixture.DirectoryFor("environment", "integration-first-journal"), firstIssues, CancellationToken.None, menus);
            Require(firstIssues.All(issue => issue.Level != TransferIssueLevel.Error), "隔离入口首次创建失败。");
            var shortcut = Directory.EnumerateFiles(menus, "*.lnk", SearchOption.AllDirectories).Single();
            Require(Path.GetFileName(shortcut).StartsWith("原始软件入口-", StringComparison.Ordinal), "入口名称附加了无关的 Arca 前缀。");
            var secondIssues = new List<TransferIssue>();
            await WindowsIntegration.ApplyAsync([entry], new() { CreateStartMenu = true },
                fixture.DirectoryFor("environment", "integration-second-journal"), secondIssues, CancellationToken.None, menus);
            Require(secondIssues.Any(issue => issue.Code == "StartMenuEntryKept") && secondIssues.All(issue => issue.Level != TransferIssueLevel.Error),
                "一致的现有快捷方式未通过复用检查。");
            ShellLinkStore.Write(shortcut, executable, "--different-profile", directory, "changed isolated fixture");
            var changedBytes = await File.ReadAllBytesAsync(shortcut);
            var finalIssues = new List<TransferIssue>();
            await WindowsIntegration.ApplyAsync([entry], new() { CreateStartMenu = true },
                fixture.DirectoryFor("environment", "integration-conflict-journal"), finalIssues, CancellationToken.None, menus);
            Require(finalIssues.Any(issue => issue.Code == "WindowsIntegrationFailed" && issue.Path == shortcut) &&
                finalIssues.All(issue => issue.Code is not ("StartMenuReady" or "WindowsIntegrationCreated" or "StartMenuEntryKept")),
                "不一致的快捷方式仍被当成入口保留成功。");
            var retainedBytes = await File.ReadAllBytesAsync(shortcut);
            Require(changedBytes.SequenceEqual(retainedBytes), "冲突检查覆盖了已存在的快捷方式。");
            Require(WindowsIntegration.ExistingShortcutProblem(shortcut, expected) is not null, "参数不一致未检测到。");
            ShellLinkStore.Write(shortcut, executable, expected.Arguments, fixture.DirectoryFor("environment", "other-working-directory"), "different cwd");
            Require(WindowsIntegration.ExistingShortcutProblem(shortcut, expected) is not null, "工作目录不一致未检测到。");
        });
        tests.Run("Windows integration: interrupted registrations and conflicting App Paths cannot be accepted as complete", () =>
        {
            var directory = fixture.PathFor("environment", "registration-only-fixture");
            var executable = Path.Combine(directory, "fixture.exe");
            var shortcut = new WindowsShortcutEntry("Fixture", executable, "", directory, empty.Sha256);
            var application = new WindowsApplicationEntry("registration-fixture", "程序登记测试", "1.2", "Fixture", directory, [shortcut], "unused");
            var values = new Dictionary<string, object?>
            {
                ["DisplayName"] = application.Name + "（由栖迁恢复）"
            };
            Require(WindowsIntegration.ExistingRegistrationProblem(application, name => values.GetValueOrDefault(name)) is not null,
                "中断后只有 DisplayName 的半成品登记被视为成功。");
            values["ArcaOriginalName"] = application.Name; values["DisplayVersion"] = application.Version; values["Publisher"] = application.Publisher;
            values["InstallLocation"] = directory; values["DisplayIcon"] = executable;
            values["NoRemove"] = 1; values["NoModify"] = 1; values["NoRepair"] = 1;
            Require(WindowsIntegration.ExistingRegistrationProblem(application, name => values.GetValueOrDefault(name)) is null,
                "完整一致的自建登记未通过核对。");
            foreach (var name in values.Keys.ToList())
            {
                var retained = values[name];
                values.Remove(name);
                Require(WindowsIntegration.ExistingRegistrationProblem(application, field => values.GetValueOrDefault(field)) is not null,
                    "缺少必要字段的半成品登记未检测到：" + name);
                values[name] = retained;
            }
            values["InstallLocation"] = directory + "-other";
            Require(WindowsIntegration.ExistingRegistrationProblem(application, name => values.GetValueOrDefault(name)) is not null,
                "程序登记指向名称相似的其他目录仍被视为成功。");
            var appPaths = new Dictionary<string, object?> { [""] = executable };
            Require(WindowsIntegration.ExistingAppPathProblem(shortcut, name => appPaths.GetValueOrDefault(name)) is null,
                "没有可选 Path 的有效 App Paths 登记被误报失败。");
            appPaths[""] = Path.Combine(directory + "-other", "fixture.exe");
            Require(WindowsIntegration.ExistingAppPathProblem(shortcut, name => appPaths.GetValueOrDefault(name)) is not null,
                "同名 EXE 的其他 App Paths 入口被当成正确登记。");
            appPaths.Remove("");
            Require(WindowsIntegration.ExistingAppPathProblem(shortcut, name => appPaths.GetValueOrDefault(name)) is not null,
                "缺失默认程序目标的 App Paths 半成品仍被当成成功。");
        });
        tests.Run("Windows integration: existing App Paths preserves optional directory lists and expandable environment values", () =>
        {
            var directory = fixture.PathFor("environment", "app-paths-environment");
            var shortcut = new WindowsShortcutEntry("Fixture", Path.Combine(directory, "fixture.exe"), "", directory, empty.Sha256);
            var values = new Dictionary<string, object?> { [""] = shortcut.Target };
            Require(WindowsIntegration.ExistingAppPathProblem(shortcut, name => values.GetValueOrDefault(name)) is null,
                "App Paths 的 Path 省略时应保留有效默认程序目标。");
            foreach (var path in new[] { "", directory, directory + @";D:\Vendor\Shared Libraries", @"%ProgramFiles%\Vendor\Shared;%LOCALAPPDATA%\Vendor\Helpers" })
            {
                values["Path"] = path;
                Require(WindowsIntegration.ExistingAppPathProblem(shortcut, name => values.GetValueOrDefault(name)) is null &&
                    Equals(values["Path"], path), "有效的多目录/展开字符串 PATH 设置被拒绝或被修改。");
            }
            values["Path"] = 123;
            Require(WindowsIntegration.ExistingAppPathProblem(shortcut, name => values.GetValueOrDefault(name)) is not null,
                "非字符串的可选 Path 未给出错误。");
        });
        tests.Run("Windows integration: nested executables preserve an explicit installation-root working directory", () =>
        {
            var mapping = EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [], paths).Mappings;
            var nested = manifest with
            {
                Applications = [new(app, [], []) { EntryPoints =
                    [new("Root working directory", @"bin\tool.exe", "", "."), new("Default working directory", @"bin\tool.exe")] }],
                Files = [DirectoryEntry("program"), new() { RootId = "program", RelativePath = @"bin\tool.exe", Content = empty }, DirectoryEntry("config")]
            };
            var shortcuts = WindowsIntegration.CreatePlan(nested, mapping).Single().Shortcuts;
            Require(shortcuts[0].WorkingDirectory == mapping[0].TargetPath, "明确指定安装根的工作目录被错误改为 exe 子目录。");
            Require(shortcuts[1].WorkingDirectory == Path.Combine(mapping[0].TargetPath, "bin"), "未指定工作目录时没有保留 exe 目录默认值。");
        });
        tests.Run("Windows integration: shortcut arguments relocate captured profiles with strict boundaries", () =>
        {
            var mapping = EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [], paths).Mappings;
            var sourceConfig = manifest.Roots[1].Source.Path;
            var arguments = "--profile=\"" + sourceConfig + "\\中文 用户\\state.json\" --program \"" + app.InstallLocation + "\\tool.exe\"" +
                " --other=\"" + sourceConfig + "Backup\\state.json\" --space=\"" + sourceConfig + " Backup\\state.json\" --literal=backup:" + sourceConfig + " --uncaptured=\"D:\\Other\\profile\"";
            var enriched = manifest with { Applications = [new(app, [], []) { EntryPoints = [new("Example", "tool.exe", arguments)] }] };
            var rewritten = WindowsIntegration.CreatePlan(enriched, mapping).Single().Shortcuts.Single().Arguments;
            var expected = "--profile=\"" + mapping[1].TargetPath + "\\中文 用户\\state.json\" --program \"" + mapping[0].TargetPath + "\\tool.exe\"" +
                " --other=\"" + sourceConfig + "Backup\\state.json\" --space=\"" + sourceConfig + " Backup\\state.json\" --literal=backup:" + sourceConfig + " --uncaptured=\"D:\\Other\\profile\"";
            Require(ParseArguments(rewritten).SequenceEqual(ParseArguments(expected)), "带中文、空格的配置参数没有准确迁移，或同前缀无关参数被串改。");
            var onlyProgram = WindowsIntegration.CreatePlan(enriched, [mapping[0]]).Single().Shortcuts.Single().Arguments;
            Require(onlyProgram.Contains("--profile=\"" + sourceConfig + "\\中文 用户\\state.json\""), "未选择恢复的配置路径被改写。");
        });
        tests.Run("Windows integration: argument mapping chooses the longest captured prefix and never rewrites replacements", () =>
        {
            var mapping = EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [], paths).Mappings;
            var sourceConfig = manifest.Roots[1].Source.Path;
            var profileSource = sourceConfig + @"\Profiles\中文";
            var profileTarget = fixture.PathFor("environment", "独立配置");
            var programTarget = sourceConfig + @"\New Install";
            var enriched = manifest with
            {
                Applications = [new(app, [], []) { EntryPoints = [new("Example", "tool.exe", "\"" + app.InstallLocation + "\\tool.exe\" --profile=\"" + profileSource.ToLowerInvariant() + "\\state.json\"")] }],
                Roots = [.. manifest.Roots, Root("profile", profileSource, @"{RoamingAppData}\Example\Tool\Profiles\中文")],
                Files = [.. manifest.Files, DirectoryEntry("profile")]
            };
            var selected = new List<RestoreMapping> { new("program", programTarget), mapping[1], new("profile", profileTarget) };
            var rewritten = WindowsIntegration.CreatePlan(enriched, selected).Single().Shortcuts.Single().Arguments;
            Require(ParseArguments(rewritten).SequenceEqual(new[] { programTarget + "\\tool.exe", "--profile=" + profileTarget + "\\state.json" }),
                "没有优先映射最长来源前缀，或新目标被再次按来源路径改写。");
        });
        tests.Run("Windows integration: unquoted paths remain single arguments after moving to spaced targets", () =>
        {
            var mapping = EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [], paths).Mappings;
            var source = manifest.Roots[1].Source.Path;
            var arguments = "\t--profile=" + source + "\\state.json  " + source + "\\\t--unchanged=original";
            var enriched = manifest with { Applications = [new(app, [], []) { EntryPoints = [new("Example", "tool.exe", arguments)] }] };
            var rewritten = WindowsIntegration.CreatePlan(enriched, mapping).Single().Shortcuts.Single().Arguments;
            Require(ParseArguments(rewritten).SequenceEqual(new[] { "--profile=" + mapping[1].TargetPath + "\\state.json", mapping[1].TargetPath + "\\", "--unchanged=original" }),
                "含空格目标被拆为额外参数，或目录末尾反斜杠转义了闭合引号。");
            Require(rewritten.StartsWith('\t') && rewritten.Contains("  ") && rewritten.EndsWith("\t--unchanged=original"), "参数之间的原始空白未保留。");
        });
        tests.Run("Windows integration: literal quotes, backslashes and untouched tokens retain Windows semantics", () =>
        {
            var mapping = EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [], paths).Mappings;
            var source = manifest.Roots[1].Source.Path;
            foreach (var untouched in new[] { "\"\"", "--note=\"a\\\"b\"", "\"a\\\\\"", "\"a\\\\\\\"b\"", "--note=\"a\"\"b\"", "'literal single quotes'", "--profile='" + source + "'" })
            {
                var arguments = untouched + "\t  --profile=\"" + source + "\\\\\"";
                var enriched = manifest with { Applications = [new(app, [], []) { EntryPoints = [new("Example", "tool.exe", arguments)] }] };
                var rewritten = WindowsIntegration.CreatePlan(enriched, mapping).Single().Shortcuts.Single().Arguments;
                var expected = ParseArguments(arguments);
                var profileIndex = Array.IndexOf(expected, "--profile=" + source + "\\");
                if (profileIndex < 0)
                {
                    // Some quote sequences absorb the following text into the note.
                    // That embedded text is not an independent path argument.
                    Require(rewritten == arguments, "被 Windows 解析为普通说明文本的路径引用被错误迁移。");
                    continue;
                }
                expected[profileIndex] = "--profile=" + mapping[1].TargetPath + "\\";
                Require(ParseArguments(rewritten).SequenceEqual(expected), "双引号或反斜杠改变了参数含义：" + untouched +
                    "；原参数=" + JsonSerializer.Serialize(ParseArguments(arguments)) + "；预期=" + JsonSerializer.Serialize(expected) +
                    "；实际=" + JsonSerializer.Serialize(ParseArguments(rewritten)));
                Require(rewritten.StartsWith(untouched + "\t  ", StringComparison.Ordinal), "未迁移的 token 未逐字保留：" + untouched);
            }
        });
        tests.Run("Windows shell link: create/read an isolated Unicode shortcut without executing it", () =>
        {
            var directory = fixture.DirectoryFor("environment", "快捷方式");
            var link = Path.Combine(directory, "工具.lnk"); var executable = Path.Combine(directory, "工具.exe");
            File.WriteAllBytes(executable, [1, 2, 3]);
            ShellLinkStore.Write(link, executable, "--fixture \"中文 空格\"", directory, "隔离验证");
            var read = ShellLinkStore.Read(link);
            Require(read.Target == executable && read.Arguments == "--fixture \"中文 空格\"" && read.WorkingDirectory == directory, "快捷方式目标、参数或工作目录不一致。");
        });
        tests.Run("Registry paths: remap captured prefixes in typed strings while preserving binaries and unrelated paths", () =>
        {
            var mapping = EnvironmentRestorePlanner.CreatePlan(manifest, extraction, [], paths).Mappings;
            var snapshot = new RegistrySnapshot { RootPath = @"HKCU\Software\Example\Tool", View = "Registry64", Keys = [new("", [
                new("Install", "String", JsonSerializer.Serialize(app.InstallLocation + @"\tool.exe")),
                new("Other", "String", JsonSerializer.Serialize(app.InstallLocation + @"Backup\file")),
                new("Multiple", "MultiString", JsonSerializer.Serialize(new[] { manifest.Roots[1].Source.Path + @"\settings.json", @"D:\Uncaptured\original" })),
                new("Raw", "Binary", JsonSerializer.Serialize(Convert.ToBase64String([1, 2, 3])))])] };
            var relocated = RegistryPathMapper.Remap(snapshot, app.Id, manifest, mapping, out var count);
            Require(count == 2 && relocated.Keys[0].Values[0].Kind == "String" && JsonSerializer.Deserialize<string>(relocated.Keys[0].Values[0].DataJson) == Path.Combine(mapping[0].TargetPath, "tool.exe"), "未按目标调整字符串路径。");
            Require(relocated.Keys[0].Values[1] == snapshot.Keys[0].Values[1] && relocated.Keys[0].Values[3] == snapshot.Keys[0].Values[3], "修改了同前缀的无关路径或二进制状态。");
            Require(snapshot.Keys[0].Values[0] != relocated.Keys[0].Values[0], "原快照没有保持不变。");
        });
        await tests.RunAsync("Restore: identical existing bytes and ADS are verified and retained successfully", async () =>
        {
            var source = fixture.DirectoryFor("environment", "identical-source"); File.WriteAllText(Path.Combine(source, "settings.json"), "{\"value\":\"保留状态\"}");
            var bundle = fixture.PathFor("environment", "identical.arca");
            var saved = await new BackupEngine().BackupAsync(new BackupRequest { DestinationDirectory = bundle, ApplicationsClosed = true, CreateArchive = true,
                Plan = new MigrationPlan { Applications = [new(app with { InstallLocation = source }, "fixture", false, [], [new Association { Id = "data", Label = "data", Path = source,
                    Kind = AssociationKind.Directory, Availability = Availability.Present, Evidence = "fixture" }])] } });
            var mappings = RestorePlanner.CreateMappings(saved, fixture.PathFor("environment", "identical-target"));
            var request = new RestoreRequest { BundleDirectory = bundle, Mappings = mappings, ApplicationsClosed = true, JournalDirectory = fixture.PathFor("environment", "identical-journal") };
            Require((await new RestoreEngine().RestoreAsync(request)).Completed, "首次恢复失败。");
            var second = await new RestoreEngine().RestoreAsync(request);
            Require(second.Completed && second.Issues.Any(issue => issue.Code == "ExistingFileVerified"), "相同文件被报告为冲突。");
            File.WriteAllText(Path.Combine(mappings[0].TargetPath, "settings.json"), "changed");
            var conflict = await new RestoreEngine().RestoreAsync(request);
            Require(!conflict.Completed && File.ReadAllText(Path.Combine(mappings[0].TargetPath, "settings.json")) == "changed", "不同的目标文件未保留或误报成功。");
        });

        BackupRoot Root(string id, string path, string portable, AssociationKind kind = AssociationKind.Directory) => new()
        { Id = id, ApplicationId = app.Id, Source = new Association { Id = id, Label = id, Path = path, PortablePath = portable, Kind = kind, Evidence = "fixture" } };
    }
    private static BackupFile DirectoryEntry(string root) => new() { RootId = root, RelativePath = "", IsDirectory = true };
    private static string[] ParseArguments(string arguments)
    {
        var pointer = CommandLineToArgvW("fixture.exe " + arguments, out var count);
        if (pointer == IntPtr.Zero) throw new InvalidOperationException("Windows 参数解析失败。");
        try
        {
            return Enumerable.Range(1, count - 1).Select(index => Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, index * IntPtr.Size))!).ToArray();
        }
        finally { LocalFree(pointer); }
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string commandLine, out int argumentCount);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private static void Throws(Action action)
    {
        try { action(); } catch (Exception exception) when (exception is ArgumentException or InvalidDataException) { return; }
        throw new InvalidOperationException("不安全或未捕获的入口应被拒绝。");
    }
}
