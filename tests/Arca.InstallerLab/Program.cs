using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using AppPort.Core;

namespace Arca.InstallerLab;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.SequenceEqual(new[] { "--review" }))
        {
            try { ReleaseReview.InspectAll().GetAwaiter().GetResult(); }
            catch (Exception e) { Console.Error.WriteLine(e); Environment.ExitCode = 1; }
            return;
        }
        // This path never opens an MSI session, creates a user directory, or starts msiexec.
        if (args.SequenceEqual(new[] { "--guard-check" }))
        {
            var gate = VmGuard.Read();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "guard-check.json"), JsonSerializer.Serialize(new { Gate = gate, MsiActionsExecuted = 0, UserDirectoriesCreated = 0 }, new JsonSerializerOptions { WriteIndented = true }));
            Environment.ExitCode = gate.Allowed ? 0 : 10;
            return;
        }
        if (args.Length > 0)
        {
            try
            {
                if (args.Length != 2 || args[0] != "--github-hosted" ||
                    (args[1] != "clean" && args[1] != "upgrade"))
                    throw new ArgumentException("Expected --github-hosted clean|upgrade.");
                var result = new Acceptance(Console.WriteLine, args[1]).Run();
                Environment.ExitCode = result ? 0 : 1;
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception);
                Environment.ExitCode = 1;
            }
            return;
        }
        var app = new Application();
        var log = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 16, 0, 16), FontSize = 13 };
        var start = new Button { Content = "开始虚拟机安装验收", Height = 42, Padding = new Thickness(24, 0, 24, 0) };
        var panel = new DockPanel { Margin = new Thickness(24) };
        var title = new TextBlock { Text = "验证安装、升级、修复与卸载", FontSize = 24, FontWeight = FontWeights.SemiBold };
        var top = new StackPanel(); top.Children.Add(title); top.Children.Add(new TextBlock { Text = "仅在 VMware 来宾执行。检测到已有 Arca 安装或入口时拒绝测试；日志保留在本次 GUID 目录。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });
        DockPanel.SetDock(top, Dock.Top); panel.Children.Add(top); DockPanel.SetDock(start, Dock.Bottom); panel.Children.Add(start); panel.Children.Add(log);
        var window = new Window { Title = "Arca · Windows Installer 虚拟机验收", Width = 940, Height = 690, MinWidth = 700, MinHeight = 460, Content = panel, Background = new SolidColorBrush(Color.FromRgb(246, 249, 255)) };
        var busy = false;
        window.Closing += (_, e) => { if (busy) { e.Cancel = true; log.AppendText("\r\n测试进行中，请等待当前 Windows Installer 操作完成。\r\n"); } };
        start.Click += async (_, _) =>
        {
            start.IsEnabled = false; busy = true;
            try
            {
                var result = await Task.Run(() => new Acceptance(line => window.Dispatcher.Invoke(() => { log.AppendText(line + "\r\n"); log.ScrollToEnd(); })).Run());
                start.Content = result ? "验收通过 · 日志已保留" : "验收未通过 · 请查看实际失败阶段";
            }
            catch (Exception ex) { log.AppendText("拒绝执行 / 验收失败：" + ex + "\r\n"); start.Content = "未通过 · 请查看实际原因"; }
            finally { busy = false; }
        };
        log.Text = "流程：验证 VMware 与现有安装 → 校验可信 MSI 和内嵌文件 → 安装 1.1.0 → 移走测试安装文件后修复 → 卸载 → 检查自建资料仍保留。\r\n本工具不启动 Arca 主程序，不操作个人备份，不自动设置共享。\r\n";
        app.Run(window);
    }
}

internal sealed record Gate(bool Allowed, string Manufacturer, string Product, bool FirmwareContainsVmware, string Reason);
internal static class VmGuard
{
    internal static Gate Read()
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var bios = machine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
            var manufacturer = Convert.ToString(bios?.GetValue("SystemManufacturer")) ?? "";
            var product = Convert.ToString(bios?.GetValue("SystemProductName")) ?? "";
            var firmware = Native.FirmwareContainsVmware();
            var allowed = manufacturer.Contains("VMware", StringComparison.OrdinalIgnoreCase) && product.Contains("VMware", StringComparison.OrdinalIgnoreCase) && firmware;
            return new(allowed, manufacturer, product, firmware, allowed ? "VMware BIOS 与原始 SMBIOS 均已确认。" : "拒绝：必须同时满足 VMware BIOS 厂商、产品与原始 SMBIOS 标识。");
        }
        catch (Exception ex) { return new(false, "", "", false, "拒绝：无法可靠确认 VMware 来宾：" + ex.Message); }
    }
}

internal sealed class Acceptance(Action<string> display, string? hostedScenario = null)
{
    internal const string UpgradeCode = "{CEB73FFE-649E-AEC1-EB4E-1F66D31C4132}";
    private const string ReleasedHash = "A919015E8DEC11856A202C6079287DE930B2F5A0F2E27F69AE88C270B23FC235";
    private const string OldHash = "84A65A0E593C197B0F2CFA4C05771C97601FB154BBAA78ADFB995A3409EEC5A8";
    private readonly List<string> lines = [];

    private Gate CheckEnvironment()
    {
        if (hostedScenario is null) return VmGuard.Read();
        var hosted = HostedWindows.IsArcaRunner;
        return new(hosted, "", "", false, hosted ? "GitHub-hosted Windows x64: " + hostedScenario :
            "This check requires a GitHub-hosted Windows runner in MomentumWS/Arca.");
    }
    private readonly List<string> attempted = [];
    private readonly List<object> operations = [];
    private string root = "", install = "", stage = "门禁", outcome = "Running";
    private bool inFlight;
    private readonly string link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Arca", "栖迁 Arca.lnk");

    internal bool Run()
    {
        var gate = CheckEnvironment();
        Log(gate.Reason);
        if (!gate.Allowed) throw new InvalidOperationException(gate.Reason); // Before all directory creation / MSI operations.
        if (Native.Related(UpgradeCode).Count != 0) throw new InvalidOperationException("拒绝：已存在 Arca Windows Installer 产品，不对现有产品进行任何安装、修复或卸载。");
        using (var ownKey = Registry.CurrentUser.OpenSubKey(@"Software\Arca\Installer"))
        using (var components = ownKey?.OpenSubKey("Components"))
            if (ownKey?.GetValue("InstallDir") is not null || (components?.ValueCount ?? 0) != 0) throw new InvalidOperationException("拒绝：检测到已有 Arca 安装器登记，需人工核对。");
        if (File.Exists(link) || Directory.Exists(link)) throw new InvalidOperationException("拒绝：已有 Arca 开始菜单入口，不能覆盖。");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        root = Path.Combine(local, "ArcaInstallerLab", Guid.NewGuid().ToString("N"));
        AssertTree(root, local);
        Directory.CreateDirectory(root);
        install = Path.Combine(root, "Installed Program");
        Log("本次日志与证据目录：" + root);
        try
        {
            stage = "校验与准备 MSI";
            var version = "1.1.0";
            var hash = ReleasedHash;
            var packages = Path.Combine(AppContext.BaseDirectory, "packages");
            if (hostedScenario is not null)
            {
                packages = Path.Combine(Environment.GetEnvironmentVariable("GITHUB_WORKSPACE")!, "artifacts", "releases");
                version = typeof(Acceptance).Assembly.GetName().Version!.ToString(3);
                hash = File.ReadAllText(Path.Combine(packages, $"Arca-{version}-win-x64-Setup.sha256")).Split(' ')[0];
            }
            var current = Package.Load(Path.Combine(packages, $"Arca-{version}-win-x64-Setup.msi"), version, hash,
                Path.Combine(root, "cache-new"), Log);
            Package? previous = null;
            if (hostedScenario == "upgrade")
            {
                var baseline = Path.Combine(Environment.GetEnvironmentVariable("RUNNER_TEMP")!, "Arca-1.1.0-win-x64-Setup.msi");
                previous = Package.Load(baseline, "1.1.0", ReleasedHash, Path.Combine(root, "cache-old"), Log);
            }
            else if (hostedScenario is null)
            {
                var oldPath = Path.Combine(packages, "Arca-0.5.2-win-x64-Setup.msi");
                if (File.Exists(oldPath)) previous = Package.Load(oldPath, "0.5.2", OldHash, Path.Combine(root, "cache-old"), Log);
            }
            var sentinel = Path.Combine(install, "ArcaInstallerLab-user-data-" + Path.GetFileName(root) + ".txt");
            const string sentinelText = "Arca 自建资料保留测试：中文状态与数据。\r\n";
            if (previous is not null)
            {
                stage = "安装 " + previous.Version;
                attempted.Add(previous.ProductCode);
                ExecuteMsi("install-old", "/i", previous.Path, selectFolder: true);
                VerifyInstalled(previous);
                File.WriteAllText(sentinel, sentinelText, new UTF8Encoding(false));
                Pass($"{previous.Version} 安装：文件、当前用户程序登记、安装目录与开始菜单均匹配。");
            }
            stage = previous is null ? "安装 " + version : "升级至 " + version;
            attempted.Add(current.ProductCode);
            // On upgrade, AppSearch must find the previously chosen non-default folder.
            ExecuteMsi("install-new", "/i", current.Path, selectFolder: previous is null);
            VerifyInstalled(current);
            var related = Native.Related(UpgradeCode);
            if (related.Count != 1 || related[0] != current.ProductCode) throw new InvalidDataException("升级后产品登记不唯一，或旧产品未移除。");
            if (previous is not null)
            {
                VerifyRemoved(previous.ProductCode);
                if (File.ReadAllText(sentinel) != sentinelText) throw new InvalidDataException("升级改变了自建资料。");
                Pass($"从 {previous.Version} 升级后保留自选安装目录和自建资料，旧产品记录已清除。");
            }
            else File.WriteAllText(sentinel, sentinelText, new UTF8Encoding(false));
            Pass($"{version} 安装及全部 {current.Files.Count} 个文件校验通过。");

            stage = "修复测试";
            var target = current.Files.Single(f => f.Relative == @"app\Arca.dll");
            var original = Path.Combine(install, target.Relative);
            if (Hash(original) != target.Sha256) throw new InvalidDataException("修复样本与可信 MSI 不符。");
            var retained = Path.Combine(root, "retained-Arca.dll");
            File.Move(original, retained); // Only a previously hash-verified file in this GUID test installation.
            if (File.Exists(original)) throw new IOException("测试文件未成功移走。");
            ExecuteMsi("repair", "/famus", current.ProductCode);
            VerifyInstalled(current);
            if (File.ReadAllText(sentinel) != sentinelText) throw new InvalidDataException("修复改变了自建资料。");
            Pass("原生 MSI 修复通过：移走的 Arca.dll 已恢复，全部文件哈希及自建资料正确。");

            if (hostedScenario is not null)
            {
                stage = "安装后启动自检";
                var info = new ProcessStartInfo(Path.Combine(install, "Arca.exe"), "--check-installation")
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = root
                };
                using var app = Process.Start(info) ?? throw new IOException("无法启动本次安装的程序。");
                if (!app.WaitForExit(TimeSpan.FromMinutes(1)) || app.ExitCode != 0)
                    throw new IOException("本次安装的程序启动自检未完成或未通过。");
                Pass("从含空格的安装目录启动修复后的 Arca，WPF、图标与软件规则自检通过。");
            }

            stage = "卸载测试";
            AssertOwnedProduct(current.ProductCode);
            ExecuteMsi("uninstall", "/x", current.ProductCode);
            VerifyRemoved(current.ProductCode);
            if (Native.Related(UpgradeCode).Count != 0) throw new InvalidDataException("卸载后 Windows Installer 产品登记仍存在。");
            if (File.Exists(link)) throw new InvalidDataException("卸载后开始菜单入口仍存在。");
            foreach (var file in current.Files) if (File.Exists(Path.Combine(install, file.Relative))) throw new InvalidDataException("卸载后安装文件仍存在：" + file.Relative);
            using (var own = Registry.CurrentUser.OpenSubKey(@"Software\Arca\Installer"))
            using (var components = own?.OpenSubKey("Components"))
                if (own?.GetValue("InstallDir") is not null || (components?.ValueCount ?? 0) != 0) throw new InvalidDataException("卸载后安装器登记值仍存在。");
            if (!File.Exists(sentinel) || File.ReadAllText(sentinel) != sentinelText) throw new InvalidDataException("卸载未保留自建资料，不能判为通过。");
            Pass("卸载通过：程序登记、开始菜单和安装文件均移除；自建资料仍保留。");
            File.Delete(sentinel); // Remove only this tool's exact known-content test fixture after verification.
            stage = "清理自建测试残留";
            if (!RemoveEmptyInstallTree(install)) throw new IOException("测试安装目录存在未预期文件，已保留，请人工核对；不递归删除这些资料。");
            outcome = "PASS";
        }
        catch (Exception ex)
        {
            outcome = "FAIL";
            Log("FAIL 阶段：" + stage + "；" + ex);
            if (!inFlight)
            {
                foreach (var code in attempted.Distinct().Reverse())
                {
                    try
                    {
                        if (Native.ProductInfo(code, "ProductName") is null) continue;
                        AssertOwnedProduct(code);
                        ExecuteMsi("failure-cleanup-" + code.Trim('{', '}'), "/x", code);
                        Log("仅卸载本次 GUID 目录的测试产品：" + code);
                    }
                    catch (Exception cleanup) { Log("清理未完成，需人工查看本次证据目录：" + cleanup.Message); }
                }
            }
            else Log("msiexec 尚未确认结束；保留现场，不启动并发卸载。请等待现有操作结束后查看日志。");
        }
        finally
        {
            if (!inFlight)
                foreach (var cache in new[] { "cache-old", "cache-new" })
                    try { RemoveOwnedTree(Path.Combine(root, cache)); } catch (Exception ex) { outcome = "FAIL"; Log("临时缓存清理未完成：" + ex.Message); }
            Save();
            Log("结果：" + outcome + "；报告：" + Path.Combine(root, "report.json"));
        }
        if (outcome == "PASS") Pass("ALL PASS。此结果只覆盖 Arca 安装器生命周期，不证明其他软件跨机恢复效果。");
        return outcome == "PASS";
    }

    private void VerifyInstalled(Package package)
    {
        AssertOwnedProduct(package.ProductCode);
        if (Native.ProductInfo(package.ProductCode, "VersionString") != package.Version) throw new InvalidDataException("Windows Installer 登记版本不匹配。");
        var context = Native.ProductContext(package.ProductCode);
        var assignment = Native.ProductInfo(package.ProductCode, "AssignmentType");
        using var own = Registry.CurrentUser.OpenSubKey(@"Software\Arca\Installer");
        var hkcu = Same(Convert.ToString(own?.GetValue("InstallDir")) ?? "", install);
        Log($"MSI context={context}, assignment={assignment}, HKCU InstallDir={hkcu}, Start menu={File.Exists(link)}.");
        if (context is not (1 or 2) || assignment != "0" || !hkcu)
            throw new InvalidDataException("Windows Installer 未按当前用户范围安装或用户目录登记错误。");
        // ARP is a display record. Its registry hive alone cannot establish the MSI installation context.
        using var userRecord = Registry.CurrentUser.OpenSubKey(ArpKey(package.ProductCode));
        using var machineRecord = Registry.LocalMachine.OpenSubKey(ArpKey(package.ProductCode));
        var arp = userRecord ?? machineRecord;
        if (arp is null || (userRecord is not null && machineRecord is not null) ||
            Convert.ToString(arp.GetValue("DisplayName")) != "栖迁 Arca" ||
            Convert.ToString(arp.GetValue("DisplayVersion")) != package.Version ||
            Convert.ToString(arp.GetValue("Publisher")) != "MomentumWS" ||
            !Same(Convert.ToString(arp.GetValue("InstallLocation")) ?? "", install) ||
            Convert.ToInt32(arp.GetValue("SystemComponent") ?? 0) != 0 ||
            Convert.ToInt32(arp.GetValue("WindowsInstaller") ?? 0) != 1)
            throw new InvalidDataException("程序列表记录缺失、重复或与本次安装不匹配。");
        Log($"PASS Windows 程序列表：{(userRecord is null ? "HKLM" : "HKCU")}，显示名、版本、发布者、安装位置及 MSI 标记正确。");
        foreach (var f in package.Files)
        {
            var actual = Path.Combine(install, f.Relative); AssertTree(actual, root);
            if (!File.Exists(actual) || new FileInfo(actual).Length != f.Length || Hash(actual) != f.Sha256) throw new InvalidDataException("安装完整性失败：" + f.Relative);
        }
        if (!File.Exists(link)) throw new InvalidDataException("开始菜单入口缺失。");
        var shortcut = ShellLinkStore.Read(link);
        if (!Same(shortcut.Target, Path.Combine(install, "Arca.exe")) || !Same(shortcut.WorkingDirectory, install)) throw new InvalidDataException("开始菜单目标或工作目录错误。");
    }
    private static string ArpKey(string code) => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\" + code;
    private static void VerifyRemoved(string code)
    {
        using var user = Registry.CurrentUser.OpenSubKey(ArpKey(code));
        using var machine = Registry.LocalMachine.OpenSubKey(ArpKey(code));
        if (Native.ProductContext(code) != 0 || Native.ProductInfo(code, "ProductName") is not null ||
            user is not null || machine is not null)
            throw new InvalidDataException("已移除产品的 MSI 或程序列表记录仍存在：" + code);
    }
    private void AssertOwnedProduct(string code)
    {
        if (!attempted.Contains(code) || !Same(Native.ProductInfo(code, "InstallLocation") ?? "", install)) throw new InvalidDataException("拒绝操作：产品安装位置不属于本次 GUID 测试目录：" + code);
        AssertTree(install, root);
    }
    private void ExecuteMsi(string label, string action, string packageOrProduct, bool selectFolder = false)
    {
        if (!CheckEnvironment().Allowed) throw new InvalidOperationException("验收环境检查失败。");
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = false, CreateNoWindow = true };
        // Windows Installer parses PROPERTY="value with spaces" itself. ArgumentList would
        // surround the entire assignment with quotes, which opens the usage dialog on Windows.
        var logPath = Path.Combine(root, label + ".log");
        if (action is not ("/i" or "/x" or "/famus") || packageOrProduct.Contains('"') ||
            install.Contains('"') || logPath.Contains('"')) throw new ArgumentException("无效的 Windows Installer 参数。");
        info.Arguments = $"{action} \"{packageOrProduct}\" /qn /norestart /l*v! \"{logPath}\"" +
            (selectFolder ? $" INSTALLDIR=\"{install}\"" : "");
        Log("执行阶段：" + stage + "；MSI 日志：" + label + ".log");
        using var process = Process.Start(info) ?? throw new IOException("无法启动系统 msiexec。");
        inFlight = true;
        var timeout = hostedScenario is null ? TimeSpan.FromMinutes(10) : TimeSpan.FromMinutes(2);
        if (!process.WaitForExit(timeout))
            throw new TimeoutException($"msiexec {timeout.TotalMinutes} 分钟未结束，日志已创建={File.Exists(logPath)}。不继续其他修改。");
        inFlight = false;
        operations.Add(new { Stage = stage, Label = label, ExitCode = process.ExitCode }); Save();
        if (process.ExitCode != 0) throw new IOException("msiexec 返回 " + process.ExitCode + "；阶段 " + stage + "。3010/1641 也不能在未重启验收前判为通过。");
    }
    private void RemoveOwnedTree(string path)
    {
        if (!Directory.Exists(path)) return;
        AssertTree(path, root);
        foreach (var entry in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories)) AssertTree(entry, root);
        Directory.Delete(path, true);
    }
    private bool RemoveEmptyInstallTree(string path)
    {
        if (!Directory.Exists(path)) return true;
        AssertTree(path, root);
        var empty = true;
        foreach (var entry in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.TopDirectoryOnly))
        {
            AssertTree(entry, root);
            if (Directory.Exists(entry)) empty &= RemoveEmptyInstallTree(entry);
            else { empty = false; Log("保留测试安装目录中的非预期文件：" + entry); }
        }
        if (empty) Directory.Delete(path, false); // Never recursively delete the installation directory.
        return empty;
    }
    internal static void AssertTree(string path, string parent)
    {
        var full = Path.GetFullPath(path); var boundary = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar);
        if (!full.StartsWith(boundary + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new IOException("路径逃出本次范围：" + full);
        for (var current = full; current.Length >= boundary.Length; current = Path.GetDirectoryName(current) ?? "")
        {
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new IOException("拒绝重解析点：" + current);
            if (Same(current, boundary)) break;
        }
    }
    internal static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }
    private static bool Same(string a, string b) => a.Length != 0 && b.Length != 0 && Path.GetFullPath(a).TrimEnd('\\').Equals(Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    private void Pass(string text) => Log("PASS " + text);
    private void Log(string text) { lines.Add(text); display(text); Save(); }
    private void Save()
    {
        if (root.Length == 0) return;
        var report = JsonSerializer.Serialize(new { Outcome = outcome, Stage = stage, Root = root, InstallDirectory = install, InstallerStillRunning = inFlight, Operations = operations, Lines = lines }, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(Path.Combine(root, "report.json.tmp"), report, new UTF8Encoding(false));
        File.Move(Path.Combine(root, "report.json.tmp"), Path.Combine(root, "report.json"), true);
        File.WriteAllLines(Path.Combine(root, "results.txt"), lines, new UTF8Encoding(false));
    }
}

internal sealed record Payload(string Id, string Relative, long Length, string Sha256);
internal sealed record Package(string Path, string Version, string ProductCode, List<Payload> Files)
{
    internal static Package Load(string path, string version, string expectedHash, string cache, Action<string> log)
    {
        if (Acceptance.Hash(path) != expectedHash) throw new InvalidDataException("MSI SHA256 不匹配，拒绝运行：" + path);
        Directory.CreateDirectory(cache);
        using var db = new MsiDatabase(path);
        var properties = db.Rows("SELECT `Property`,`Value` FROM `Property`", 2).ToDictionary(r => r[0], r => r[1]);
        if (properties["UpgradeCode"] != Acceptance.UpgradeCode || properties["ProductName"] != "栖迁 Arca" || properties["ProductVersion"] != version || properties.ContainsKey("ALLUSERS")) throw new InvalidDataException("MSI 产品或安装范围不匹配。");
        var dirs = db.Rows("SELECT `Directory`,`Directory_Parent`,`DefaultDir` FROM `Directory`", 3).ToDictionary(r => r[0]);
        var components = db.Rows("SELECT `Component`,`Directory_`,`Attributes` FROM `Component`", 3).ToDictionary(r => r[0]);
        var media = db.Rows("SELECT `Cabinet` FROM `Media`", 1);
        if (media.Count != 1 || media[0][0] != "#payload.cab") throw new InvalidDataException("测试仅支持可信单内嵌 CAB 包。");
        string Name(string raw) { var name = raw.Contains('|') ? raw.Split('|')[1] : raw; if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(['\\', '/', ':']) >= 0) throw new InvalidDataException("MSI 名称越界。"); return name; }
        string DirectoryPath(string key)
        {
            var segments = new List<string>(); var seen = new HashSet<string>();
            while (key != "INSTALLDIR") { if (!seen.Add(key) || !dirs.TryGetValue(key, out var d)) throw new InvalidDataException("MSI 目录树越界或循环。"); segments.Add(Name(d[2])); key = d[1]; }
            segments.Reverse(); return string.Join('\\', segments);
        }
        var rows = db.Rows("SELECT `File`,`Component_`,`FileName`,`FileSize` FROM `File`", 4);
        if (rows.Count == 0 || rows.Count != components.Count - 1)
            throw new InvalidDataException("MSI 安装文件数与组件数不匹配。");
        var cab = System.IO.Path.Combine(cache, "payload.cab"); db.Extract("payload.cab", cab);
        var extracted = System.IO.Path.Combine(cache, "expanded"); Directory.CreateDirectory(extracted);
        var expand = new ProcessStartInfo(System.IO.Path.Combine(Environment.SystemDirectory, "expand.exe")) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in new[] { cab, "-F:*", extracted }) expand.ArgumentList.Add(arg);
        using (var process = Process.Start(expand) ?? throw new IOException("无法启动系统 CAB 解压工具。")) { var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync(); process.WaitForExit(); Task.WaitAll(stdout, stderr); if (process.ExitCode != 0) throw new IOException("CAB 解压失败：" + stderr.Result); }
        var files = new List<Payload>(); var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(row[0], "^F[0-9]{6}$") || components[row[1]][2] != "260") throw new InvalidDataException("MSI 文件标识或组件范围不匹配。");
            var relative = System.IO.Path.Combine(DirectoryPath(components[row[1]][1]), Name(row[2]));
            if (!destinations.Add(relative)) throw new InvalidDataException("MSI 存在重复目标文件。");
            var source = System.IO.Path.Combine(extracted, row[0]); Acceptance.AssertTree(source, cache);
            var length = long.Parse(row[3], System.Globalization.CultureInfo.InvariantCulture);
            if (new FileInfo(source).Length != length) throw new InvalidDataException("内嵌文件长度错误：" + relative);
            files.Add(new(row[0], relative, length, Acceptance.Hash(source)));
        }
        if (Directory.EnumerateFiles(extracted).Count() != files.Count) throw new InvalidDataException("CAB 有未登记文件。");
        if (!destinations.Contains("Arca.exe") || !destinations.Contains("Arca.Cli.exe") ||
            !destinations.Contains(@"app\Arca.dll") || !destinations.Contains(@"app\AppPort.Core.dll"))
            throw new InvalidDataException("MSI 缺少桌面程序、命令行或核心文件。");
        log($"PASS MSI {version}：SHA-256、{files.Count} 项数据库元数据及内嵌内容已校验。");
        return new(path, version, properties["ProductCode"], files);
    }
}

internal static class ReleaseReview
{
    private static readonly System.Net.Http.HttpClient Client = new() { Timeout = TimeSpan.FromMinutes(3) };

    internal static async Task InspectAll()
    {
        if (!HostedWindows.IsArcaRunner) throw new InvalidOperationException();
        foreach (var release in new[]
        {
            ("1.0.0", "bd44a02933f4af1d6e62372f034025f50d8ec06cc299be93a3aa207a2cce1bb6", "4c408bfacb1a9dd75d98267c6b49405487e38a133861e384ce9a00a60887d2d7"),
            ("1.1.0", "c2b22cfbe5c020ee1d8ae7306a803ecbb55bf8034bacee0b927b8b8577b8f011", "a919015e8dec11856a202c6079287de930b2f5a0f2e27f69ae88c270b23fc235"),
            ("1.2.0", "c650bca30c1477ce4c3533fd29771f89ef70edae62c370e218cb69ab56627802", "e49a308631fed67d5a9a874f3ba0b00ad49a9a7f01c3a4e2d7b779ce8d1b5787")
        }) await Inspect(release.Item1, release.Item2, release.Item3);
    }

    private static async Task Inspect(string version, string zipHash, string msiHash)
    {
        var folder = Directory.CreateTempSubdirectory("arca-inspection-").FullName;
        var prefix = $"Arca-{version}-win-x64";
        var url = "https://github.com/MomentumWS/Arca/releases/download/v" + version + "/";
        async Task<string> Download(string name, string hash)
        {
            var path = Path.Combine(folder, name);
            await File.WriteAllBytesAsync(path, await Client.GetByteArrayAsync(url + name));
            var receipt = (await Client.GetStringAsync(url + Path.GetFileNameWithoutExtension(name) + ".sha256")).Trim();
            if (!hash.Equals(Acceptance.Hash(path), StringComparison.OrdinalIgnoreCase) ||
                !receipt.Equals(hash + "  " + name, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(name);
            return path;
        }
        using var archive = System.IO.Compression.ZipFile.OpenRead(await Download(prefix + ".zip", zipHash));
        var msi = Package.Load(await Download(prefix + "-Setup.msi", msiHash), version, msiHash.ToUpperInvariant(), folder, Console.WriteLine);
        using var db = new MsiDatabase(msi.Path);
        foreach (var row in db.Rows("SELECT `Type`,`Source`,`Target` FROM `CustomAction`", 3))
            Console.WriteLine($"MSI action {version} {string.Join(" ", row)}");
        var manifest = msi.Files.ToDictionary(item => item.Relative.Replace('\\','/'), item => item.Sha256);
        static string Digest(System.IO.Compression.ZipArchiveEntry entry)
        {
            using var stream = entry.Open();
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        var files = archive.Entries.Where(e => !e.FullName.EndsWith('/')).ToDictionary(e =>
            e.FullName.StartsWith(prefix + "/", StringComparison.Ordinal) ? e.FullName[(prefix.Length+1)..] : throw new InvalidDataException(e.FullName), Digest);
        var diff = manifest.Keys.Union(files.Keys).Where(name => manifest.GetValueOrDefault(name) != files.GetValueOrDefault(name)).ToArray();
        Console.WriteLine($"Review {version} MSI={manifest.Count} ZIP={files.Count} differences={diff.Length} {string.Join(", ",diff.Take(30))}");
        string Read(string name)
        {
            using var input = new StreamReader(archive.GetEntry(prefix + "/" + name)!.Open());
            return input.ReadToEnd();
        }
        Console.WriteLine($"Source link {version} = {Read("README.md").Contains("https://github.com/MomentumWS/Arca/tree/v" + version)} GPL={Read("LICENSE").Contains("Version 3, 29 June 2007")} rules={files.Keys.Count(n=>n.StartsWith("app/adapters/"))}");
        Console.WriteLine($"Notices {version} {string.Join(", ", files.Keys.Where(n=>n.StartsWith("licenses/")))}");
        Console.WriteLine($"Programs {version} {string.Join(", ", files.Keys.Where(n=>n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))}");
        using var config = JsonDocument.Parse(Read("app/Arca.runtimeconfig.json"));
        var runtime = config.RootElement.GetProperty("runtimeOptions").GetProperty("includedFrameworks")[0].GetProperty("version").GetString()!;
        var runtimeHashes = new HashSet<string>();
        foreach (var name in new[] { "microsoft.netcore.app.runtime.win-x64", "microsoft.windowsdesktop.app.runtime.win-x64" })
        {
            using var data = await Client.GetStreamAsync($"https://api.nuget.org/v3-flatcontainer/{name}/{runtime}/{name}.{runtime}.nupkg");
            using var pack = new System.IO.Compression.ZipArchive(data);
            var licenses = pack.Entries.Where(e => e.FullName.Contains("license", StringComparison.OrdinalIgnoreCase) || e.FullName.Contains("notice", StringComparison.OrdinalIgnoreCase));
            foreach (var entry in licenses) Console.WriteLine($"License {name} {runtime} {entry.FullName} included={files.ContainsValue(Digest(entry))}");
            foreach (var entry in pack.Entries.Where(e => e.FullName.StartsWith("runtimes/"))) runtimeHashes.Add(Digest(entry));
        }
        var binaries = files.Where(e=>e.Key.EndsWith(".dll",StringComparison.OrdinalIgnoreCase) || e.Key.EndsWith(".exe",StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"Binary review {version} {runtime} matched={binaries.Count(e => runtimeHashes.Contains(e.Value))} remaining={string.Join(", ",binaries.Where(e=>!runtimeHashes.Contains(e.Value)).Select(e=>e.Key))}");
        Console.WriteLine($"Other files {version} {string.Join(", ",files.Keys.Where(n=>!n.EndsWith(".dll") && !n.EndsWith(".exe") && !n.StartsWith("app/adapters/") && !n.StartsWith("licenses/")))}");
    }
}
