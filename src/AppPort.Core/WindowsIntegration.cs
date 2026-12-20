using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppPort.Core;

public sealed record WindowsApplicationEntry(string ApplicationId, string Name, string Version, string Publisher,
    string InstallDirectory, List<WindowsShortcutEntry> Shortcuts, string RegistrationKey,
    List<RegistryValueData> RegistrationValues = null!);
public sealed record WindowsShortcutEntry(string Name, string Target, string Arguments, string WorkingDirectory, string Sha256);

public static class WindowsIntegration
{
    private const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\";
    private const string AppPaths = @"Software\Microsoft\Windows\CurrentVersion\App Paths\";

    public static void Capture(BackupManifest manifest, CancellationToken token)
    {
        if (!manifest.Files.Any(file => !file.IsDirectory && file.RelativePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))) return;
        var shortcuts = new List<(string Name, ShellLinkStore.Link Link)>();
        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms,
            Environment.SpecialFolder.Desktop, Environment.SpecialFolder.CommonDesktopDirectory })
        {
            var start = Environment.GetFolderPath(folder);
            if (!Directory.Exists(start)) continue;
            var pending = new Stack<string>(); pending.Push(start); var count = 0;
            while (pending.TryPop(out var directory) && count < 8000)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if (FileProbe.Inspect(directory, true).Status != Availability.Present) continue;
                    foreach (var item in Directory.EnumerateFileSystemEntries(directory))
                    {
                        if (++count > 8000) break;
                        if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) continue;
                        if (Directory.Exists(item)) { pending.Push(item); continue; }
                        if (!item.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || FileProbe.Inspect(item, false).Status != Availability.Present) continue;
                        try { shortcuts.Add((Path.GetFileNameWithoutExtension(item), ShellLinkStore.Read(item))); }
                        catch (Exception exception) when (exception is COMException or IOException or UnauthorizedAccessException) { }
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                { manifest.Issues.Add(new("StartMenuCapturePartial", directory, "部分开始菜单入口未读取：" + exception.Message, TransferIssueLevel.Information)); }
            }
            if (count >= 8000) manifest.Issues.Add(new("StartMenuCaptureLimit", start, "开始菜单枚举达到 8000 项预算；未枚举的入口需要手动重建。", TransferIssueLevel.Information));
        }
        for (var index = 0; index < manifest.Applications.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var backup = manifest.Applications[index]; var app = backup.Application;
            if (!PathPolicy.IsLocalAbsolute(app.InstallLocation)) continue;
            var files = ProgramFiles(manifest, app);
            var entries = new List<ApplicationEntryPoint>();
            foreach (var shortcut in shortcuts)
            {
                var executable = shortcut.Link.Target;
                if (!PathPolicy.IsLocalAbsolute(executable) || !PathPolicy.IsWithin(executable, app.InstallLocation) ||
                    !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                var relative = Path.GetRelativePath(app.InstallLocation, executable);
                if (!files.ContainsKey(relative) || entries.Count >= 64) continue;
                var working = shortcut.Link.WorkingDirectory;
                if (!string.IsNullOrWhiteSpace(working) &&
                    !(PathPolicy.IsLocalAbsolute(working) && PathPolicy.IsWithin(working, app.InstallLocation)))
                    manifest.Issues.Add(new("StartMenuWorkingDirectoryUnmapped", working,
                        $"入口“{shortcut.Name}”的工作目录位于安装目录之外，当前格式未保存此工作目录；恢复后将使用程序入口所在目录，请启动前核对。", TransferIssueLevel.Information));
                entries.Add(new(shortcut.Name, relative, shortcut.Link.Arguments,
                    PathPolicy.IsLocalAbsolute(working) && PathPolicy.IsWithin(working, app.InstallLocation)
                        ? Path.GetRelativePath(app.InstallLocation, working) : ""));
            }
            CaptureAppPaths(app, files, entries, token);
            if (entries.Count == 0) entries.AddRange(EntryPoints(manifest, backup));
            manifest.Applications[index] = backup with { EntryPoints = entries.Select(entry => entry with { Name = new string(entry.Name.Take(256).ToArray()) }).Distinct().ToList() };
        }
    }

    private static void CaptureAppPaths(InstalledApp app, Dictionary<string, (BackupRoot Root, BackupFile File)> files,
        List<ApplicationEntryPoint> entries, CancellationToken token)
    {
        foreach (var pair in files)
        {
            token.ThrowIfCancellationRequested();
            if (!pair.Key.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            var executable = Path.Combine(app.InstallLocation, pair.Key);
            var name = Path.GetFileName(executable);
            foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry32 })
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var key = root.OpenSubKey(AppPaths + name, writable: false);
                    var registered = key?.GetValue(null, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (registered is null || !SamePath(registered, executable)) continue;
                    entries.Add(new(Path.GetFileNameWithoutExtension(name), pair.Key, "", Path.GetDirectoryName(pair.Key) ?? ""));
                    break;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                { }
            }
        }
    }

    public static List<ApplicationEntryPoint> EntryPoints(BackupManifest manifest, BackupApplication application)
    {
        if (application.EntryPoints.Count > 0) return application.EntryPoints;
        var app = application.Application;
        var icon = Regex.Replace(app.DisplayIcon.Trim(), @",\s*-?\d+\s*$", "", RegexOptions.None, TimeSpan.FromMilliseconds(100)).Trim('"');
        if (!PathPolicy.IsLocalAbsolute(app.InstallLocation) || !PathPolicy.IsLocalAbsolute(icon) || !PathPolicy.IsWithin(icon, app.InstallLocation) ||
            !icon.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return [];
        var relative = Path.GetRelativePath(app.InstallLocation, icon);
        return ProgramFiles(manifest, app).ContainsKey(relative) ? [new(app.Name, relative)] : [];
    }

    public static List<WindowsApplicationEntry> CreatePlan(BackupManifest manifest, IReadOnlyList<RestoreMapping> mappings)
    {
        BundleStore.ValidateManifest(manifest);
        var mapped = mappings.ToDictionary(mapping => mapping.RootId, StringComparer.Ordinal);
        var result = new List<WindowsApplicationEntry>();
        foreach (var application in manifest.Applications)
        {
            var app = application.Application; var files = ProgramFiles(manifest, app);
            var entries = new List<WindowsShortcutEntry>(); string? installation = null;
            foreach (var entry in EntryPoints(manifest, application))
            {
                if (!files.TryGetValue(entry.RelativeExecutable, out var captured) || !mapped.TryGetValue(captured.Root.Id, out var mapping))
                    throw new InvalidDataException("开始菜单入口未包含在已选择的程序文件中。");
                var target = captured.File.RelativePath.Length == 0 ? mapping.TargetPath : Path.Combine(mapping.TargetPath, captured.File.RelativePath);
                if (!PathPolicy.IsLocalAbsolute(target)) throw new InvalidDataException("程序入口的目标路径无效。");
                target = Path.GetFullPath(target);
                var depth = entry.RelativeExecutable.Split(['\\', '/']).Length;
                var install = target;
                for (var index = 0; index < depth; index++) install = Path.GetDirectoryName(install) ?? throw new InvalidDataException("程序入口映射无效。");
                if (installation is not null && !installation.Equals(install, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("同一软件的入口映射到了不同安装目录，请重新生成映射。");
                installation = install;
                var working = entry.RelativeWorkingDirectory.Length == 0
                    ? Path.GetDirectoryName(target)!
                    : Path.GetFullPath(Path.Combine(install, entry.RelativeWorkingDirectory));
                if (!PathPolicy.IsWithin(working, install)) throw new InvalidDataException("快捷方式工作目录超出安装目录。");
                var arguments = ShortcutArgumentMapper.Remap(entry.Arguments, app.Id, manifest, mappings);
                entries.Add(new(entry.Name, target, arguments, working, captured.File.Content!.Sha256));
            }
            if (installation is not null && entries.Count > 0)
                result.Add(new(app.Id, app.Name, app.Version, app.Publisher, installation, entries,
                    Uninstall + "ArcaRestore_" + InstalledAppsReader.StableId(app.Id + "|" + installation), app.RegistrationValues ?? []));
            else if (manifest.Roots.Any(root => root.ApplicationId == app.Id && EnvironmentRestorePlanner.IsProgramSource(app, root.Source)))
                result.Add(new(app.Id, app.Name, app.Version, app.Publisher, "", [], "", app.RegistrationValues ?? []));
        }
        return result;
    }

    internal static async Task ApplyAsync(List<WindowsApplicationEntry> plan, WindowsIntegrationOptions options,
        string runDirectory, List<TransferIssue> issues, CancellationToken token, string? startMenuPrograms = null)
    {
        var journal = new List<IntegrationOperation>();
        var journalPath = Path.Combine(runDirectory, "windows-integration.json");
        var inventoryWarnings = new List<string>();
        var installed = options.RegisterApplications ? InstalledAppsReader.Read(inventoryWarnings, token) : [];
        foreach (var warning in inventoryWarnings)
            issues.Add(new("RegistrationInventoryPartial", "", warning, TransferIssueLevel.Information));
        Task Save() => RestoreEngine.SaveJsonAsync(journalPath, journal, CancellationToken.None);
        foreach (var application in plan)
        {
            var stage = "校验已恢复的程序入口";
            var activePath = application.InstallDirectory;
            var priorIssueCount = issues.Count;
            token.ThrowIfCancellationRequested();
            if (application.Shortcuts.Count == 0)
            {
                issues.Add(new("WindowsIntegrationUnavailable", application.Name, "包中没有可确认的程序入口，未创建该软件的开始菜单或程序登记。请使用官方安装器重建入口，或从源系统重新备份。"));
                continue;
            }
            try
            {
                // A kept or externally changed executable cannot silently acquire a restored entry.
                foreach (var shortcut in application.Shortcuts)
                {
                    activePath = shortcut.Target;
                    CheckPath(shortcut.Target);
                    await using var input = new FileStream(shortcut.Target, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (!Convert.ToHexString(await SHA256.HashDataAsync(input, token)).Equals(shortcut.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("程序入口与备份内容不符，未重建该软件的入口或登记。");
                }
                if (options.CreateStartMenu)
                try
                {
                    var directory = Path.Combine(startMenuPrograms ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs), "栖迁恢复", SafeName(application.Name) + "-" + InstalledAppsReader.StableId(application.ApplicationId)[..8]);
                    stage = "创建开始菜单目录"; activePath = directory;
                    CheckPath(directory); Directory.CreateDirectory(directory);
                    foreach (var shortcut in application.Shortcuts)
                    {
                        token.ThrowIfCancellationRequested();
                        var path = Path.Combine(directory, SafeName(shortcut.Name) + "-" + InstalledAppsReader.StableId(shortcut.Target + shortcut.Arguments)[..8] + ".lnk");
                        stage = "创建开始菜单快捷方式"; activePath = path;
                        CheckPath(path);
                        if (File.Exists(path))
                        {
                            var problem = ExistingShortcutProblem(path, shortcut);
                            if (problem is not null) throw new IOException(problem + " 已保留现有入口，未覆盖；请核对此路径后处理冲突。");
                            issues.Add(new("StartMenuEntryKept", path, "现有入口的程序路径、参数和工作目录已核对一致，已保留。", TransferIssueLevel.Information));
                            continue;
                        }
                        var operation = new IntegrationOperation("Shortcut", path, "Prepared"); journal.Add(operation); await Save();
                        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".lnk");
                        try
                        {
                            ShellLinkStore.Write(temporary, shortcut.Target, shortcut.Arguments, shortcut.WorkingDirectory, application.Name + " · 栖迁恢复");
                            File.Move(temporary, path, false);
                        }
                        finally { if (File.Exists(temporary)) File.Delete(temporary); }
                        operation.Status = "Created"; await Save();
                    }
                    issues.Add(new("StartMenuReady", directory, $"“{application.Name}”的开始菜单入口已创建或保留。", TransferIssueLevel.Information));
                }
                catch (Exception exception) when (IsIntegrationFailure(exception))
                { AddFailure(exception); }
                if (options.RegisterApplications)
                {
                    stage = "登记 Windows 程序列表"; activePath = @"HKCU\" + application.RegistrationKey;
                    // Preserve all existing registrations. Never clone MSI product codes, services,
                    // COM classes or source uninstall commands into a new Windows installation.
                    using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Default);
                    try
                    {
                        using var existing = root.OpenSubKey(application.RegistrationKey);
                        var matchingInstalled = installed.FirstOrDefault(app => app.Name.Equals(application.Name, StringComparison.OrdinalIgnoreCase) &&
                            app.Version.Equals(application.Version, StringComparison.OrdinalIgnoreCase) &&
                            app.Publisher.Equals(application.Publisher, StringComparison.OrdinalIgnoreCase) &&
                            PathPolicy.IsLocalAbsolute(app.InstallLocation) && Path.GetFullPath(app.InstallLocation).TrimEnd('\\').Equals(application.InstallDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
                        if (existing is null && matchingInstalled is null)
                        {
                            var operation = new IntegrationOperation("HKCU", application.RegistrationKey, "Prepared"); journal.Add(operation); await Save();
                            using var key = root.CreateSubKey(application.RegistrationKey);
                            key.SetValue("DisplayName", application.Name + "（由栖迁恢复）"); key.SetValue("DisplayVersion", application.Version);
                            key.SetValue("ArcaOriginalName", application.Name);
                            key.SetValue("Publisher", application.Publisher); key.SetValue("InstallLocation", application.InstallDirectory);
                            key.SetValue("DisplayIcon", application.Shortcuts[0].Target); key.SetValue("Comments", "栖迁恢复的程序文件与入口；维护、修复及卸载组件需匹配版本的官方安装器。");
                            key.SetValue("NoRemove", 1, RegistryValueKind.DWord); key.SetValue("NoModify", 1, RegistryValueKind.DWord); key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                            foreach (var value in application.RegistrationValues ?? [])
                            {
                                try { SetSafeRegistrationValue(key, value); }
                                catch (Exception exception) when (exception is ArgumentException or InvalidDataException or FormatException or OverflowException)
                                { issues.Add(new("RegistrationMetadataSkipped", "HKCU\\" + application.RegistrationKey + "\\" + value.Name, "源登记的显示元数据无法安全恢复：" + exception.Message, TransferIssueLevel.Information)); }
                            }
                            key.Flush();
                            var registrationProblem = ExistingRegistrationProblem(application,
                                name => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                            if (registrationProblem is not null) throw new IOException("程序列表写入后校验失败：" + registrationProblem);
                            issues.Add(new("ApplicationRegistrationVerified", @"HKCU\" + application.RegistrationKey,
                                "已回读程序列表登记，安装位置、图标、版本和维护字段均与恢复目标一致。", TransferIssueLevel.Information));
                            operation.Status = "Created"; await Save();
                            issues.Add(new("ApplicationRegistrationCreated", @"HKCU\" + application.RegistrationKey,
                                $"已将“{application.Name}”登记到当前用户的 Windows 程序列表；可刷新“程序和功能”查看。维护与卸载仍需匹配版本的官方安装器。", TransferIssueLevel.Information));
                        }
                        else
                        {
                            if (existing is not null)
                            {
                                var problem = ExistingRegistrationProblem(application, name => existing.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                                if (problem is not null) throw new IOException(problem + " 现有登记可能来自中断的恢复或已被修改，已保留原值；不能将其视为登记成功。");
                            }
                            issues.Add(new("InstalledRegistrationKept", existing is not null ? @"HKCU\" + application.RegistrationKey : matchingInstalled!.Source,
                                "已核对现有程序列表登记，没有创建重复记录。", TransferIssueLevel.Information));
                        }
                    }
                    catch (Exception exception) when (IsIntegrationFailure(exception))
                    { AddFailure(exception); }
                    foreach (var shortcut in application.Shortcuts.DistinctBy(shortcut => Path.GetFileName(shortcut.Target), StringComparer.OrdinalIgnoreCase))
                    try
                    {
                        var path = AppPaths + Path.GetFileName(shortcut.Target);
                        stage = "登记 App Paths 程序入口"; activePath = @"HKCU\" + path;
                        using var prior = root.OpenSubKey(path);
                        if (prior is not null)
                        {
                            var problem = ExistingAppPathProblem(shortcut, name => prior.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                            if (problem is not null) throw new IOException(problem + " 已保留现有 App Paths 登记，未覆盖；请核对同名程序入口。");
                            issues.Add(new("AppPathKept", @"HKCU\" + path, "现有 App Paths 默认程序路径已核对一致，已保留既有环境设置。", TransferIssueLevel.Information));
                            continue;
                        }
                        var operation = new IntegrationOperation("HKCU", path, "Prepared"); journal.Add(operation); await Save();
                        using var key = root.CreateSubKey(path); key.SetValue("", shortcut.Target); key.SetValue("Path", Path.GetDirectoryName(shortcut.Target)!);
                        key.Flush();
                        var appPathProblem = ExistingAppPathProblem(shortcut,
                            name => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames));
                        if (appPathProblem is not null) throw new IOException("App Paths 写入后校验失败：" + appPathProblem);
                        issues.Add(new("AppPathVerified", @"HKCU\" + path,
                            "已回读 App Paths 默认程序路径，入口与恢复后的 EXE 一致。", TransferIssueLevel.Information));
                        operation.Status = "Created"; await Save();
                        issues.Add(new("AppPathCreated", @"HKCU\" + path,
                            $"已登记“{application.Name}”的 App Paths 程序入口，指向 {shortcut.Target}。", TransferIssueLevel.Information));
                    }
                    catch (Exception exception) when (IsIntegrationFailure(exception))
                    { AddFailure(exception); }
                }
                if (!issues.Skip(priorIssueCount).Any(issue => issue.Level == TransferIssueLevel.Error))
                    issues.Add(new("WindowsIntegrationCreated", application.Name, "已处理所选开始菜单与程序登记；实际运行尚待验证。", TransferIssueLevel.Information));
            }
            catch (Exception exception) when (IsIntegrationFailure(exception))
            { AddFailure(exception); }

            void AddFailure(Exception exception) => issues.Add(new("WindowsIntegrationFailed", activePath,
                $"“{application.Name}”在“{stage}”阶段失败。{exception.GetType().Name} (0x{exception.HResult:X8})：{exception.Message}。已创建的入口会保留；若已开始写入，操作状态记录在 {journalPath}。"));
        }
        if (plan.Count == 0) issues.Add(new("WindowsIntegrationUnavailable", "", "包内未发现可确认的程序入口，未创建开始菜单或程序登记。请重新备份包含入口的程序目录，或通过官方安装器建立入口。"));
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }

    internal static string? ExistingShortcutProblem(string path, WindowsShortcutEntry shortcut)
    {
        var existing = ShellLinkStore.Read(path);
        if (!SamePath(existing.Target, shortcut.Target)) return "现有开始菜单入口指向不同的程序路径。";
        if (!existing.Arguments.Equals(shortcut.Arguments, StringComparison.Ordinal)) return "现有开始菜单入口使用不同的启动参数。";
        if (!SamePath(existing.WorkingDirectory, shortcut.WorkingDirectory)) return "现有开始菜单入口使用不同的工作目录。";
        return null;
    }

    internal static string? ExistingRegistrationProblem(WindowsApplicationEntry application, Func<string, object?> read)
    {
        foreach (var (name, expected) in new (string, string)[]
        {
            ("DisplayName", application.Name + "（由栖迁恢复）"), ("ArcaOriginalName", application.Name),
            ("DisplayVersion", application.Version), ("Publisher", application.Publisher)
        })
            if (read(name) is not string value || !value.Equals(expected, StringComparison.OrdinalIgnoreCase))
                return "现有程序列表登记缺少必要字段或内容不符：" + name + "。";
        if (read("InstallLocation") is not string install || !SamePath(install, application.InstallDirectory))
            return "现有程序列表登记的 InstallLocation 缺失或指向不同位置。";
        if (read("DisplayIcon") is not string icon || !SamePath(icon, application.Shortcuts[0].Target))
            return "现有程序列表登记的 DisplayIcon 缺失或指向不同程序。";
        foreach (var name in new[] { "NoRemove", "NoModify", "NoRepair" })
            if (read(name) is not int value || value != 1) return "现有程序列表登记缺少预期的维护标志：" + name + "。";
        return null;
    }

    internal static string? ExistingAppPathProblem(WindowsShortcutEntry shortcut, Func<string, object?> read)
    {
        if (read("") is not string target || !SamePath(target, shortcut.Target)) return "现有 App Paths 的程序路径缺失或指向不同的程序。";
        // Path is an optional per-process PATH extension, not a working directory.
        // Preserve its directory list or REG_EXPAND_SZ text without interpreting or rewriting it.
        if (read("Path") is { } additionalPath && additionalPath is not string)
            return "现有 App Paths 的可选 Path 不是字符串，无法确认环境设置。";
        return null;
    }

    private static void SetSafeRegistrationValue(RegistryKey key, RegistryValueData value)
    {
        if (value.Name is not ("Comments" or "URLInfoAbout" or "HelpLink" or "Readme" or "Contact" or "InstallDate" or "Language" or "EstimatedSize"))
            return;
        var kind = Enum.Parse<RegistryValueKind>(value.Kind, ignoreCase: true);
        object data = kind switch
        {
            RegistryValueKind.String or RegistryValueKind.ExpandString => JsonSerializer.Deserialize<string>(value.DataJson) ?? "",
            RegistryValueKind.DWord => JsonSerializer.Deserialize<int>(value.DataJson),
            RegistryValueKind.QWord => JsonSerializer.Deserialize<long>(value.DataJson),
            _ => throw new InvalidDataException("不支持的显示元数据类型。")
        };
        key.SetValue(value.Name, data, kind);
    }

    private static bool SamePath(string first, string second) => PathPolicy.IsLocalAbsolute(first) && PathPolicy.IsLocalAbsolute(second) &&
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase);
    private static bool IsIntegrationFailure(Exception exception) => exception is IOException or UnauthorizedAccessException or
        System.Security.SecurityException or COMException or ArgumentException or NotSupportedException;

    private static Dictionary<string, (BackupRoot Root, BackupFile File)> ProgramFiles(BackupManifest manifest, InstalledApp app)
    {
        var files = new Dictionary<string, (BackupRoot, BackupFile)>(StringComparer.OrdinalIgnoreCase);
        if (!PathPolicy.IsLocalAbsolute(app.InstallLocation)) return files;
        foreach (var root in manifest.Roots.Where(root => root.ApplicationId == app.Id && root.Source.Kind != AssociationKind.Registry &&
                     PathPolicy.IsLocalAbsolute(root.Source.Path) && PathPolicy.IsWithin(root.Source.Path, app.InstallLocation)))
        foreach (var file in manifest.Files.Where(file => file.RootId == root.Id && !file.IsDirectory))
        {
            var source = file.RelativePath.Length == 0 ? root.Source.Path : Path.Combine(root.Source.Path, file.RelativePath);
            files.TryAdd(Path.GetRelativePath(app.InstallLocation, source), (root, file));
        }
        return files;
    }
    private static string SafeName(string name)
    {
        var safe = new string(name.Where(character => !char.IsControl(character) && !Path.GetInvalidFileNameChars().Contains(character)).Take(64).ToArray()).Trim().TrimEnd('.', ' ');
        return safe.Length == 0 ? "软件" : safe;
    }
    private static void CheckPath(string path)
    {
        if (!PathPolicy.IsLocalAbsolute(path)) throw new IOException("系统集成路径必须是本地绝对路径。");
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Offline | (FileAttributes)0x40000 | (FileAttributes)0x400000)) != 0)
                throw new IOException("系统集成路径经过链接或云占位目录。");
    }
    private sealed record IntegrationOperation(string Kind, string Target, string InitialStatus)
    { public string Status { get; set; } = InitialStatus; }
    [DllImport("shell32.dll")] private static extern void SHChangeNotify(uint eventId, uint flags, IntPtr item1, IntPtr item2);
}
