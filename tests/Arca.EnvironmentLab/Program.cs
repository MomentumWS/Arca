using AppPort.Core;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length != 0)
        {
            try { RunHostedAsync(args).GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.Error.WriteLine(ex); Environment.ExitCode = 1; }
            return;
        }
        var app = new Application();
        var window = new Window { Title = "Arca · 虚拟机恢复验证", Width = 820, Height = 670, Background = new SolidColorBrush(Color.FromRgb(244, 247, 253)) };
        var panel = new DockPanel { Margin = new Thickness(24) };
        var heading = new TextBlock { Text = "验证程序、用户状态和系统入口", FontSize = 23, Margin = new Thickness(0, 0, 0, 12) }; DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading);
        var button = new Button { Content = "开始隔离恢复测试", Padding = new Thickness(20, 12, 20, 12), Margin = new Thickness(0, 12, 0, 0) }; DockPanel.SetDock(button, Dock.Bottom); panel.Children.Add(button);
        var log = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(12), Text =
            "测试会在当前虚拟机用户下创建 GUID 隔离目录、测试注册表和标记为 Arca 测试的开始菜单入口。\n\n流程：备份原程序及资料 → 移走源文件并删除测试设置 → 映射新安装目录 → 恢复文件与注册表 → 重建开始菜单与程序登记 → 从快捷方式启动恢复的程序读取状态。\n\n测试不操作真实软件数据；完成后保留测试目录、数据包、日志与入口供审阅。" }; panel.Children.Add(log);
        window.Content = panel;
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            try { await RunAsync(message => { log.AppendText("\n" + message); log.ScrollToEnd(); }); button.Content = "验证通过 · 日志已保留"; }
            catch (Exception exception) { log.AppendText("\nFAIL " + exception); button.Content = "验证失败 · 请保留日志"; }
        };
        app.Run(window);
    }

    private static async Task RunAsync(Action<string> log)
    {
        var id = Guid.NewGuid().ToString("N");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = Path.Combine(local, "ArcaEnvironmentLab", id); Directory.CreateDirectory(root);
        var messages = new List<string>();
        void Record(string text) { messages.Add(text); log(text); File.WriteAllLines(Path.Combine(root, "results.txt"), messages, new UTF8Encoding(false)); }
        Record("测试目录：" + root);
        Record("环境：" + Environment.OSVersion + "；进程架构：" + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture);
        var core = typeof(RestoreEngine).Assembly;
        Record("恢复核心：" + core.GetName().Version + "；SHA-256：" + Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(core.Location))));
        try
        {
            var bundle = Path.Combine(root, "State.arca");
            await CaptureAsync(id, root, bundle, Record);
            await RestoreAsync(id, root, bundle, ProbeHash(), Record);
        }
        catch (Exception exception)
        {
            Record("FAIL " + exception);
            throw;
        }
    }

    private static string FileHash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string ProbeHash() => FileHash(Path.Combine(AppContext.BaseDirectory, "Arca.StateProbe.exe"));

    private static async Task RunHostedAsync(string[] args)
    {
        if (!HostedWindows.IsArcaRunner || args.Length != 1 || args[0] is not ("--github-capture" or "--github-restore"))
            throw new InvalidOperationException("Expected a migration check on GitHub-hosted Windows in MomentumWS/Arca.");
        var capture = args[0] == "--github-capture";
        string Required(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
            ? value : throw new InvalidOperationException("Missing workflow value: " + name);
        var id = capture ? Guid.NewGuid().ToString("N") : Guid.ParseExact(Required("ARCA_FIXTURE_ID"), "N").ToString("N");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var root = Path.Combine(capture ? Required("RUNNER_TEMP") : local, "ArcaEnvironmentLab", id);
        var transfer = Path.Combine(Required("GITHUB_WORKSPACE"), "artifacts", "migration");
        var bundle = Path.Combine(transfer, "State.arca");
        Require(!Path.Exists(root), "Fixture directory is not fresh.");
        using (var existing = Registry.CurrentUser.OpenSubKey(@"Software\ArcaEnvironmentLab\" + id))
            Require(existing is null, "A fixture registry key already exists.");
        Directory.CreateDirectory(root);
        if (capture)
        {
            Directory.CreateDirectory(transfer);
            await CaptureAsync(id, root, bundle, Console.WriteLine, separateHost: true);
            await File.AppendAllLinesAsync(Required("GITHUB_OUTPUT"),
                ["fixture_id=" + id, "source_runner=" + Required("RUNNER_NAME"),
                 "bundle_sha256=" + FileHash(bundle), "probe_sha256=" + ProbeHash()]);
            Console.WriteLine("PASS Exported only the isolated migration archive.");
            return;
        }
        // Windows hosted images can share a computer name. Match runner identity and check source state absence.
        Require(!Required("ARCA_SOURCE_RUNNER").Equals(Required("RUNNER_NAME"), StringComparison.OrdinalIgnoreCase),
            "Expected a fresh Windows host.");
        Require(FileHash(bundle) == Required("ARCA_BUNDLE_SHA256"), "Unexpected fixture archive.");
        Console.WriteLine("PASS Separate Windows host, fresh target and matching source archive SHA-256.");
        await RestoreAsync(id, root, bundle, Required("ARCA_PROBE_SHA256"), Console.WriteLine);
    }

    private static async Task CaptureAsync(string id, string root, string bundle, Action<string> Record, bool separateHost = false)
    {
        var source = Path.Combine(root, "OriginalProgram"); var data = Path.Combine(root, "OriginalUserState");
        Directory.CreateDirectory(Path.Combine(source, "bin")); Directory.CreateDirectory(data); Directory.CreateDirectory(Path.Combine(data, "空目录"));
        var exeName = "ArcaStateProbe-" + id + ".exe";
        var sourceExe = Path.Combine(source, "bin", exeName);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "Arca.StateProbe.exe"), sourceExe, false);
        await File.WriteAllTextAsync(Path.Combine(data, "state.txt"), "Arca fixture state: 中文\n", new UTF8Encoding(false));
        var registry = @"Software\ArcaEnvironmentLab\" + id + @"\State";
        using (var key = Registry.CurrentUser.CreateSubKey(registry)) { key.SetValue("Layout", "保留的窗口布局"); key.SetValue("Zoom", 125, RegistryValueKind.DWord); key.SetValue("DataFolder", data); }
        var application = new InstalledApp { Id = "arca-state-" + id, Name = "Arca 恢复验证 " + id[..8], Version = "1.0", Publisher = "Arca Tests",
            InstallLocation = source, DisplayIcon = sourceExe, RegistryView = "Registry64", Source = "隔离测试" };
        var associations = new List<Association>
        {
            new() { Id = "program", Label = "程序", Path = source, Kind = AssociationKind.Directory, Category = "程序目录", Evidence = "fixture", Availability = Availability.Present },
            new() { Id = "state", Label = "用户状态", Path = data, PortablePath = @"{LocalAppData}\ArcaEnvironmentLab\" + id + @"\Restored User State", Kind = AssociationKind.Directory, Evidence = "fixture", Availability = Availability.Present },
            new() { Id = "registry", Label = "设置", Path = @"HKCU\" + registry, Kind = AssociationKind.Registry, Evidence = "fixture", Availability = Availability.Present, RegistryView = "Registry64" }
        };
        var profile = Path.Combine(data, "state.txt");
        var sourceArguments = "--profile=" + (profile.Any(char.IsWhiteSpace) ? '"' + profile + '"' : profile);
        var sourceLinkName = "Arca source fixture " + id;
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        Require(Directory.Exists(programs), "当前用户开始菜单目录不存在。");
        var sourceLink = Path.Combine(programs, sourceLinkName + ".lnk");
        var preparedLink = Path.Combine(root, "source-shortcut-prepared.lnk");
        ShellLinkStore.Write(preparedLink, sourceExe, sourceArguments, source, "Arca GUID 隔离恢复测试");
        // Move without overwrite: only this run's new shortcut is exposed to the real capture scan.
        File.Move(preparedLink, sourceLink, false);
        BackupManifest manifest;
        try
        {
            manifest = await new BackupEngine().BackupAsync(new BackupRequest { DestinationDirectory = bundle, ApplicationsClosed = true, CreateArchive = true,
                Plan = new MigrationPlan { Applications = [new(application, "fixture", false, [], associations)] } });
        }
        finally
        {
            // Preserve this exact GUID-owned link even on backup failure; never move unrelated menu entries.
            Require(Path.GetDirectoryName(sourceLink) == programs && Path.GetFileNameWithoutExtension(sourceLink) == sourceLinkName &&
                sourceLinkName.EndsWith(id, StringComparison.Ordinal) && (File.GetAttributes(sourceLink) & FileAttributes.ReparsePoint) == 0,
                "源快捷方式身份不符。");
            File.Move(sourceLink, Path.Combine(root, "source-shortcut-retained.lnk"), false);
        }
        Require(manifest.CaptureComplete, string.Join("; ", manifest.Issues.Select(issue => issue.Code + ":" + issue.Message)));
        var capturedEntry = manifest.Applications.Single().EntryPoints.Single();
        Require(capturedEntry.Name == sourceLinkName && capturedEntry.RelativeExecutable == Path.Combine("bin", exeName) &&
            capturedEntry.RelativeWorkingDirectory == "." && capturedEntry.Arguments == sourceArguments,
            "没有完整采集真实开始菜单入口、安装根工作目录和资料参数。");
        Record("PASS 真实开始菜单入口已采集：bin 内程序、安装根工作目录和 --profile 资料参数；源入口移入测试目录保留。");
        Record("PASS 单个压缩包保存了程序、Unicode 资料、空目录和带类型的注册表设置。");
        // Leave the source files and HKCU state intact on the ephemeral capture machine.
        // The restore job must independently observe their absence before writing anything.
        if (separateHost) return;
        // Exact GUID-owned paths are moved within the same isolated root; original data stays reviewable.
        CheckOwned(source, root, id); CheckOwned(data, root, id);
        Directory.Move(source, Path.Combine(root, "OriginalProgram-retained")); Directory.Move(data, Path.Combine(root, "OriginalUserState-retained"));
        if (registry != @"Software\ArcaEnvironmentLab\" + id + @"\State") throw new IOException("测试注册表身份不符。");
        Registry.CurrentUser.DeleteSubKeyTree(registry, false);
    }

    private static async Task RestoreAsync(string id, string root, string bundle, string expectedProbeHash, Action<string> Record)
    {
        BackupManifest manifest;
        using (var opened = await BundleStore.OpenAsync(bundle))
        {
            Require(opened.IsArchive && opened.Manifest.CaptureComplete, "测试备份必须是已完成的单文件包。");
            await BundleStore.VerifyAsync(opened);
            manifest = opened.Manifest;
        }
        var application = manifest.Applications.Single().Application;
        var exeName = "ArcaStateProbe-" + id + ".exe";
        var data = manifest.Roots.Single(r => r.Source.Id == "state").Source.Path;
        Require(application.Id == "arca-state-" + id && manifest.Roots.Count == 3 &&
            !Path.Exists(application.InstallLocation) && !Path.Exists(data), "源程序或源数据仍可访问，无法验证异机恢复。");
        var target = Path.Combine(root, "NewInstall");
        var plan = EnvironmentRestorePlanner.CreatePlan(manifest, Path.Combine(root, "Unmapped"), [], installOverrides: new Dictionary<string, string> { [application.Id] = target });
        var expectedMappings = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { target, Path.Combine(root, "Restored User State"), @"HKCU\Software\ArcaEnvironmentLab\" + id + @"\State" };
        Require(plan.Mappings.Count == 3 && expectedMappings.SetEquals(plan.Mappings.Select(m => m.TargetPath)) &&
            plan.Mappings.Single(m => m.ApplyRegistry).TargetPath.StartsWith(@"HKCU\", StringComparison.Ordinal),
            "安装目录、用户数据或注册表没有准确映射到测试范围。");
        var integration = WindowsIntegration.CreatePlan(manifest, plan.Mappings).Single();
        var entry = integration.Shortcuts.Single();
        Require(entry.Target == Path.Combine(target, "bin", exeName) && entry.Sha256.Equals(expectedProbeHash, StringComparison.OrdinalIgnoreCase),
            "入口没有映射到新安装位置，或程序与源端编译的独立探针不一致。");
        using (var existing = Registry.CurrentUser.OpenSubKey(integration.RegistrationKey))
        using (var existingPath = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exeName))
            Require(existing is null && existingPath is null, "目标系统中已存在测试程序记录。");
        var restored = await new RestoreEngine().RestoreAsync(new RestoreRequest { BundleDirectory = bundle, Mappings = plan.Mappings, ApplicationsClosed = true,
            JournalDirectory = Path.Combine(root, "Journal"), RemapRegistryPaths = true, WindowsIntegration = new() { CreateStartMenu = true, RegisterApplications = true } });
        Record("恢复日志：" + restored.JournalPath);
        Require(restored.Completed, string.Join("; ", restored.Issues.Select(issue => issue.Code + ":" + issue.Message)));
        Record("PASS 源路径不存在时，程序映射到新安装目录；用户状态与注册表恢复。");
        Require(Directory.Exists(Path.Combine(root, "Restored User State", "空目录")), "空目录丢失。");
        using (var registration = Registry.CurrentUser.OpenSubKey(integration.RegistrationKey))
            Require(registration?.GetValue("InstallLocation") as string == target && (int?)registration.GetValue("NoRemove") == 1, "程序列表登记不正确。");
        Record("PASS Windows 程序列表登记指向新目录，并标记为由栖迁恢复。");
        using (var appPath = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exeName))
            Require(appPath?.GetValue("") as string == Path.Combine(target, "bin", exeName), "App Paths 入口没有指向新程序。");
        Record("PASS App Paths 入口指向新安装目录。");
        var integrationJournal = Path.Combine(Path.GetDirectoryName(restored.JournalPath)!, "windows-integration.json");
        using var parsed = JsonDocument.Parse(await File.ReadAllTextAsync(integrationJournal));
        var shortcutPath = parsed.RootElement.EnumerateArray().First(entry => entry.GetProperty("kind").GetString() == "Shortcut").GetProperty("target").GetString()!;
        Require(PathPolicy.IsWithin(shortcutPath, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "栖迁恢复")) &&
            FileHash(entry.Target) == expectedProbeHash, "开始菜单或已恢复程序与隔离测试不匹配。");
        var link = ShellLinkStore.Read(shortcutPath);
        Require(link.Target == Path.Combine(target, "bin", exeName), "开始菜单目标仍是旧路径。");
        Require(link.WorkingDirectory == target && link.Arguments.Contains(Path.Combine(root, "Restored User State", "state.txt"), StringComparison.Ordinal) &&
            !link.Arguments.Contains(data, StringComparison.Ordinal), "开始菜单工作目录或参数没有映射到新位置。");
        Record("PASS 开始菜单目标为 bin 内程序，工作目录仍为新安装根，资料参数指向含空格的新路径。");
        using var process = Process.Start(new ProcessStartInfo(shortcutPath) { UseShellExecute = true });
        var report = Path.Combine(root, "probe-result.txt"); var deadline = DateTime.UtcNow.AddSeconds(20);
        string probeResult = "未生成完整探针报告";
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                // The native probe creates the file with exclusive sharing before writing it.
                // Wait for its completed report instead of treating creation as completion.
                var text = await File.ReadAllTextAsync(report);
                if (text.StartsWith("PASS", StringComparison.Ordinal) || text.StartsWith("FAIL", StringComparison.Ordinal))
                { probeResult = text; break; }
            }
            catch (IOException) { }
            await Task.Delay(200);
        }
        Require(probeResult.StartsWith("PASS", StringComparison.Ordinal), "恢复的程序未能从开始菜单启动并读到状态：" + probeResult);
        Record("PASS 实际从开始菜单启动：工作目录为新安装根；--profile 被解析为单个参数并读到含空格路径的 Unicode 文件；注册表布局、缩放和资料路径正确。");
        Record("ALL PASS。此结果验证隔离程序恢复链路；真实 PDFelement、MSI、服务和打印组件仍须分别验收。\n日志：" + restored.JournalPath);
    }
    private static void CheckOwned(string path, string root, string id)
    {
        if (Path.GetFileName(root) != id || !PathPolicy.IsWithin(path, root) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("测试路径不属于本次 GUID。");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
