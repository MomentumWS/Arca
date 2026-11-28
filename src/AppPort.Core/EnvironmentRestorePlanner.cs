using System.Text.RegularExpressions;

namespace AppPort.Core;

public enum InstallationMatchKind { Manual, Installed, StandardLocation, NeedsSelection }
public sealed record EnvironmentApplicationPlan
{
    public required string ApplicationId { get; init; }
    public required string Name { get; init; }
    public string SourceInstallLocation { get; init; } = "";
    public string TargetInstallLocation { get; init; } = "";
    public InstallationMatchKind MatchKind { get; init; }
    public string MatchReason { get; init; } = "";
    public bool TargetInstalled { get; init; }
    public int ProgramRoots { get; init; }
    public int ConfigurationRoots { get; init; }
    public int RegistryRoots { get; init; }
    public List<string> Requirements { get; init; } = [];
}
public sealed record EnvironmentMappingDetail(string RootId, string Reason, bool IsFallback = false, bool RequiresAdministrator = false);
public sealed record EnvironmentRestorePlan(List<RestoreMapping> Mappings, List<EnvironmentApplicationPlan> Applications,
    List<EnvironmentMappingDetail> Details, List<TransferIssue> Issues);

public static class EnvironmentRestorePlanner
{
    private static readonly HashSet<string> DataTokens = new(StringComparer.OrdinalIgnoreCase)
    { "RoamingAppData", "LocalAppData", "LocalLow", "Documents", "UserProfile", "ProgramData" };

    public static EnvironmentRestorePlan CreatePlan(BackupManifest manifest, string destinationRoot,
        IEnumerable<InstalledApp> targetInstalledApps, PathPolicy? paths = null,
        IReadOnlyDictionary<string, string>? installOverrides = null, bool restoreApplicationRegistry = true, bool allowMachineRegistry = false)
    {
        BundleStore.ValidateManifest(manifest);
        paths ??= new PathPolicy();
        var targets = targetInstalledApps.ToList();
        var fallback = RestorePlanner.CreateMappings(manifest, destinationRoot).ToDictionary(mapping => mapping.RootId);
        var mappings = new List<RestoreMapping>();
        var applications = new List<EnvironmentApplicationPlan>();
        var details = new List<EnvironmentMappingDetail>();
        var issues = new List<TransferIssue>();
        foreach (var application in manifest.Applications)
        {
            var app = application.Application;
            var roots = manifest.Roots.Where(root => root.ApplicationId == app.Id).ToList();
            var programs = roots.Where(root => IsProgramSource(app, root.Source)).ToList();
            var requirements = new List<string>();
            var named = targets.Where(candidate => ProductIdentity(candidate.Name) == ProductIdentity(app.Name) ||
                (app.Source.Contains(@"\CurrentVersion\Uninstall\", StringComparison.OrdinalIgnoreCase) &&
                 candidate.Source.Equals(app.Source, StringComparison.OrdinalIgnoreCase))).ToList();
            var compatible = named.Where(candidate => Compatible(app, candidate) && SafeInstallPath(candidate.InstallLocation, paths)).ToList();
            string target = "", reason;
            var kind = InstallationMatchKind.NeedsSelection;
            var installed = false;
            if (installOverrides is not null && installOverrides.TryGetValue(app.Id, out var selected) && !string.IsNullOrWhiteSpace(selected))
            {
                if (!SafeInstallPath(selected, paths)) throw new ArgumentException("安装目录必须是具体软件的本地绝对路径，不能使用盘符、用户或系统通用根目录。");
                target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(selected));
                kind = InstallationMatchKind.Manual; reason = "使用你指定的安装目录；请核对软件版本及现有内容。";
                installed = compatible.Any(candidate => SamePath(candidate.InstallLocation, target));
            }
            else if (compatible.Count == 1)
            {
                target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(compatible[0].InstallLocation));
                kind = InstallationMatchKind.Installed; installed = true;
                reason = "已匹配本机产品名称、发布者、版本及注册表视图。";
                if (app.Version.Length == 0 || compatible[0].Version.Length == 0) requirements.Add("版本信息不完整，请在恢复前确认目标版本能读取这些配置。");
            }
            else if (named.Count > 0)
                reason = compatible.Count > 1 ? "匹配到多个安装记录，请明确选择目录。" : "本机同名软件的版本、发布者、架构或目录不符，请选择安装目录。";
            else
            {
                target = StandardInstallPath(app.InstallLocation, roots, paths) ?? "";
                if (target.Length > 0) { kind = InstallationMatchKind.StandardLocation; reason = "未发现已安装记录，按目标系统的程序目录提出安装位置。"; }
                else reason = "无法确定目标安装位置，请为此软件选择目录。";
            }
            if (!installed && programs.Count > 0) requirements.Add("尚未确认官方安装：复制程序不能自动部署 MSI、服务、驱动、COM 或打印组件；这些组件须用匹配版本安装器重建。");
            var dataCount = roots.Count(root => root.Source.Kind != AssociationKind.Registry && !IsProgramSource(app, root.Source));
            var registryCount = roots.Count(root => root.Source.Kind == AssociationKind.Registry);
            if (dataCount == 0 && registryCount == 0)
                requirements.Add("这个包只有程序目录，没有单独保存用户配置、共享数据或注册表状态；无法补回未备份的内容，请从仍可用的源系统重新备份。");
            if (programs.Count == 0) requirements.Add("包中没有程序目录，需要先安装目标软件，再恢复配置与资料。");
            if (registryCount > 0) requirements.Add("仅恢复允许范围内的应用注册表设置；未允许的机器级分支保留为 JSON，不等于已生效。");
            requirements.Add("登录和机器绑定授权可能需要重新建立；完成后须实际启动软件、打开资料并核对设置。");
            foreach (var root in roots)
            {
                string? mapped = null;
                string mappingReason;
                var admin = false;
                var applyRegistry = false;
                if (root.Source.Kind == AssociationKind.Registry)
                {
                    mappingReason = "导出带类型的注册表数据；尚未启用直接写入。";
                    if (restoreApplicationRegistry)
                    {
                        try
                        {
                            RegistryDataStore.ValidatePath(root.Source.Path, allowMachineRegistry);
                            mapped = root.Source.Path; applyRegistry = true;
                            mappingReason = "恢复此软件的应用注册表设置，保留原有数据类型和注册表视图。";
                            admin = root.Source.Path.StartsWith("HKLM\\", StringComparison.OrdinalIgnoreCase) || root.Source.Path.StartsWith("HKEY_LOCAL_MACHINE\\", StringComparison.OrdinalIgnoreCase);
                        }
                        catch (Exception exception) when (exception is ArgumentException or UnauthorizedAccessException or InvalidDataException)
                        { mappingReason += " " + exception.Message; }
                    }
                }
                else if (IsProgramSource(app, root.Source))
                {
                    mappingReason = target.Length > 0 ? reason : "未选择安装目录，暂列于提取区；软件恢复模式不能据此开始。";
                    if (target.Length > 0)
                    {
                        var relative = RelativeProgramPath(app, root.Source);
                        mapped = relative.Length == 0 ? target : Path.Combine(target, relative);
                        if (!PathPolicy.IsWithin(mapped, target)) throw new InvalidDataException("程序目录映射越界。");
                        admin = IsMachineLocation(mapped, paths);
                    }
                }
                else
                {
                    mapped = CurrentDataPath(root.Source, paths);
                    mappingReason = mapped is null ? "未识别当前系统的对应位置，保留在提取区供手动审阅。" : "映射到目标系统当前用户或软件专属共享数据目录。";
                    admin = mapped is not null && IsMachineLocation(mapped, paths);
                }
                var result = mapped is null ? fallback[root.Id] : new RestoreMapping(root.Id, applyRegistry ? mapped : Path.GetFullPath(mapped), applyRegistry);
                mappings.Add(result);
                var unresolved = root.Source.Kind != AssociationKind.Registry && mapped is null;
                details.Add(new(root.Id, mappingReason, unresolved, admin));
                if (unresolved) issues.Add(new("UnmappedLocation", root.Source.Path, mappingReason, TransferIssueLevel.Information));
            }
            applications.Add(new EnvironmentApplicationPlan
            {
                ApplicationId = app.Id, Name = app.Name, SourceInstallLocation = app.InstallLocation,
                TargetInstallLocation = target, MatchKind = kind, MatchReason = reason, TargetInstalled = installed,
                ProgramRoots = programs.Count, ConfigurationRoots = dataCount, RegistryRoots = registryCount, Requirements = requirements
            });
        }
        return new(mappings, applications, details, issues);
    }

    public static bool IsProgramSource(InstalledApp app, Association source) => source.Kind != AssociationKind.Registry &&
        ((PathPolicy.IsLocalAbsolute(app.InstallLocation) && PathPolicy.IsLocalAbsolute(source.Path) && PathPolicy.IsWithin(source.Path, app.InstallLocation)) ||
         source.PortablePath.StartsWith("{InstallDir}", StringComparison.OrdinalIgnoreCase) || source.Category == "程序目录");

    private static string RelativeProgramPath(InstalledApp app, Association source)
    {
        if (PathPolicy.IsLocalAbsolute(app.InstallLocation) && PathPolicy.IsWithin(source.Path, app.InstallLocation))
        {
            var relative = Path.GetRelativePath(app.InstallLocation, source.Path);
            return relative == "." ? "" : relative;
        }
        if (source.PortablePath.StartsWith("{InstallDir}", StringComparison.OrdinalIgnoreCase))
        {
            var relative = source.PortablePath[12..].TrimStart('\\', '/');
            if (!BundleStore.SafeRelative(relative)) throw new InvalidDataException("程序相对位置无效。");
            return relative;
        }
        return "";
    }

    private static bool Compatible(InstalledApp source, InstalledApp target) =>
        (source.Publisher.Length == 0 || target.Publisher.Length == 0 || Normalize(source.Publisher) == Normalize(target.Publisher)) &&
        (source.RegistryView.Length == 0 || target.RegistryView.Length == 0 || source.RegistryView.Equals(target.RegistryView, StringComparison.OrdinalIgnoreCase)) &&
        (source.Version.Length == 0 || target.Version.Length == 0 || Normalize(source.Version) == Normalize(target.Version));

    private static string ProductIdentity(string value)
    {
        for (var index = 0; index < 3; index++) value = Regex.Replace(value,
            @"\s*\((?:Version\s+)?\d+(?:\.\d+)*\)\s*$|\s*\((?:x64|x86|arm64)\)\s*$|\s+\d+(?:\.\d+)+\s*$",
            "", RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        return Normalize(value);
    }
    private static string Normalize(string value) => string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();
    private static bool SamePath(string left, string right) => PathPolicy.IsLocalAbsolute(left) && PathPolicy.IsLocalAbsolute(right) &&
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);
    private static bool SafeInstallPath(string path, PathPolicy paths) => PathPolicy.IsLocalAbsolute(path) &&
        Path.GetPathRoot(Path.GetFullPath(path)) != Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) &&
        !paths.Roots.Values.Any(root => SamePath(path, root)) &&
        (Environment.GetFolderPath(Environment.SpecialFolder.Windows) is not { Length: > 0 } windows || !PathPolicy.IsWithin(path, windows));

    private static string? StandardInstallPath(string original, List<BackupRoot> roots, PathPolicy paths)
    {
        foreach (var root in roots)
        foreach (var token in new[] { "ProgramFilesX86", "ProgramFiles" })
        {
            var prefix = "{" + token + "}";
            if (SamePath(root.Source.Path, original) && root.Source.PortablePath.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
            {
                var expanded = paths.Expand(root.Source.PortablePath);
                if (expanded is not null && SafeInstallPath(expanded, paths)) return expanded;
            }
        }
        if (!PathPolicy.IsLocalAbsolute(original)) return null;
        foreach (var pair in new[] { ("\\Program Files (x86)\\", "ProgramFilesX86"), ("\\Program Files\\", "ProgramFiles") })
        {
            var suffix = original[Path.GetPathRoot(original)!.Length..];
            var prefix = pair.Item1.TrimStart('\\');
            if (!suffix.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var expanded = paths.Expand("{" + pair.Item2 + "}\\" + suffix[prefix.Length..]);
            if (expanded is not null && SafeInstallPath(expanded, paths)) return expanded;
        }
        return null;
    }

    private static string? CurrentDataPath(Association source, PathPolicy paths)
    {
        var text = source.PortablePath;
        var end = text.IndexOf('}');
        if (!text.StartsWith('{') || end < 2 || !DataTokens.Contains(text[1..end])) return null;
        var relative = text[(end + 1)..].TrimStart('\\', '/');
        if (text[1..end].Equals("UserProfile", StringComparison.OrdinalIgnoreCase) &&
            new[] { "AppData", "Documents", "Desktop", "Downloads" }.Any(name => relative.Equals(name, StringComparison.OrdinalIgnoreCase))) return null;
        if (relative.Equals("Microsoft", StringComparison.OrdinalIgnoreCase)) return null;
        var mapped = paths.Expand(text);
        if (mapped is null || paths.Roots.Values.Any(root => SamePath(mapped, root))) return null;
        return mapped;
    }
    private static bool IsMachineLocation(string path, PathPolicy paths) => paths.Roots.Any(pair =>
        pair.Key is "ProgramFiles" or "ProgramFilesX86" or "ProgramData" && PathPolicy.IsWithin(path, pair.Value));
}
