using Microsoft.Win32;
using System.Security;
using System.Text.RegularExpressions;

namespace AppPort.Core;

/// <summary>Expands explicit locations and one bounded level of profile/version directories.</summary>
public sealed class RuleLocationResolver(PathPolicy paths, int maxChildEntries = 2000, int maxMatches = 256)
{
    public IReadOnlyList<Association> Resolve(InstalledApp app, AdapterRule rule, RuleLocation location,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsValidChildRule(location))
            return [Create(rule, location, location.Path, location.Path, Availability.Skipped, "子目录规则无效；没有枚举目录。")];
        var path = location.Kind == AssociationKind.Registry ? location.Path : paths.Expand(location.Path, app.InstallLocation);
        if (path is null)
            return [Create(rule, location, location.Path, location.Path, Availability.Skipped, "无法解析路径变量，或路径超出了对应目录。")];
        if (location.ChildNamePattern.Length == 0)
        {
            var probe = location.Kind == AssociationKind.Registry
                ? ProbeRegistry(path, location.RegistryView)
                : FileProbe.Inspect(path, location.Kind == AssociationKind.Directory);
            return [Create(rule, location, path, location.Path, probe.Status, probe.Reason)];
        }
        if (maxChildEntries < 1 || maxMatches < 1)
            return [Create(rule, location, path, location.Path, Availability.Skipped, "子目录规则无效；没有枚举目录。")];
        var parentProbe = FileProbe.Inspect(path, true);
        if (parentProbe.Status != Availability.Present)
            return [Create(rule, location, path, location.Path, parentProbe.Status, "配置父目录无法枚举。" + parentProbe.Reason)];
        var results = new List<Association>();
        var pattern = new Regex(@"\A(?:" + location.ChildNamePattern + @")\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
            TimeSpan.FromMilliseconds(100));
        var entries = 0;
        var matches = 0;
        try
        {
            foreach (var child in Directory.EnumerateDirectories(path))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++entries > maxChildEntries)
                {
                    AddDiagnostic("配置子目录枚举达到数量上限；结果可能不完整。", Availability.Skipped);
                    break;
                }
                var name = Path.GetFileName(child);
                if (!pattern.IsMatch(name)) continue;
                if (++matches > maxMatches)
                {
                    AddDiagnostic("匹配配置目录达到数量上限；结果可能不完整。", Availability.Skipped);
                    break;
                }
                var resolved = Path.GetFullPath(Path.Combine(child, location.ChildRelativePath));
                if (!PathPolicy.IsWithin(resolved, child))
                {
                    AddDiagnostic("子目录路径超出边界，已跳过。", Availability.Skipped);
                    continue;
                }
                var probe = FileProbe.Inspect(resolved, location.Kind == AssociationKind.Directory);
                var portable = location.Path.TrimEnd('\\', '/') + "\\" + name +
                    (location.ChildRelativePath.Length == 0 ? "" : "\\" + location.ChildRelativePath.Replace('/', '\\'));
                results.Add(Create(rule, location, resolved, portable, probe.Status,
                    $"匹配配置目录 {name}。{probe.Reason}") with { Label = $"{location.Label} · {name}" });
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or RegexMatchTimeoutException)
        { AddDiagnostic($"子目录检查不完整：{ex.GetType().Name}。", Availability.Skipped); }
        if (results.Count == 0) AddDiagnostic("未发现匹配的配置子目录。", Availability.Missing);
        return results;

        void AddDiagnostic(string reason, Availability availability)
        {
            // Keep a non-selectable diagnostic distinct from the existing parent directory.
            var unresolved = Path.Combine(path, "[未解析配置目录]", location.ChildRelativePath);
            results.Add(Create(rule, location, unresolved, location.Path, availability, reason));
        }
    }

    public static bool IsValidChildRule(RuleLocation location)
    {
        if (location.ChildNamePattern is null || location.ChildRelativePath is null) return false;
        if (location.ChildNamePattern.Length == 0) return location.ChildRelativePath.Length == 0;
        if (location.Kind == AssociationKind.Registry || !location.ChildNamePattern.StartsWith('^') ||
            !location.ChildNamePattern.EndsWith('$')) return false;
        try { _ = new Regex(location.ChildNamePattern, RegexOptions.None, TimeSpan.FromMilliseconds(100)); }
        catch (ArgumentException) { return false; }
        var relative = location.ChildRelativePath;
        return !Path.IsPathRooted(relative) && !relative.Contains(':') &&
            (relative.Length == 0 || relative.Split(['\\', '/']).All(segment =>
                segment.Length > 0 && segment is not ("." or "..") && segment.IndexOfAny(Path.GetInvalidFileNameChars()) < 0));
    }

    private static Association Create(AdapterRule rule, RuleLocation location, string path, string portable,
        Availability availability, string reason) => new()
    {
        Id = InstalledAppsReader.StableId($"{rule.Id}|{path}|{location.RegistryView}"),
        Label = location.Label, Path = path, PortablePath = portable,
        Kind = location.Kind, EvidenceKind = EvidenceKind.DocumentedRule,
        Evidence = $"位置规则 {rule.Id}@{rule.Version}；{reason}" +
            (rule.Sources.Count > 0 ? $" 参考：{string.Join("；", rule.Sources)}" : ""),
        Availability = availability, RegistryView = location.RegistryView,
        RuleId = rule.Id, RuleVersion = rule.Version, Category = location.Category,
        Suggested = location.Suggested && availability == Availability.Present
    };

    private static (Availability Status, string Reason) ProbeRegistry(string path, string viewText)
    {
        var parts = path.Split('\\', 2);
        if (parts.Length != 2 || path.Contains('\0') || parts[0] is not ("HKCU" or "HKLM") ||
            !Enum.TryParse<RegistryView>(viewText, out var view) || view is not (RegistryView.Registry32 or RegistryView.Registry64))
            return (Availability.Skipped, "注册表规则必须指定 HKCU/HKLM 和 Registry32/Registry64 视图。");
        try
        {
            using var root = RegistryKey.OpenBaseKey(parts[0] == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(parts[1], writable: false);
            return key is null ? (Availability.Missing, "注册表键不存在。") : (Availability.Present, "注册表键存在；未读取值。");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        { return (Availability.Inaccessible, $"注册表键无法检查：{ex.GetType().Name}。"); }
    }
}
