using System.Text;
using System.Text.RegularExpressions;

namespace AppPort.Core;

public sealed class CandidateFinder
{
    private static readonly HashSet<string> CommonNames = new(StringComparer.OrdinalIgnoreCase)
    { "microsoft", "windows", "software", "programs", "tools", "update", "updater", "setup", "common", "data", "documents" };
    private readonly List<(string Path, string Name, string Parent)> _directories = [];
    private readonly PathPolicy _paths;
    private readonly List<string> _warnings;
    private readonly Dictionary<string, List<string>> _vendorDirectories = new(StringComparer.OrdinalIgnoreCase);

    public CandidateFinder(PathPolicy paths, List<string> warnings, CancellationToken cancellationToken)
    {
        _paths = paths;
        _warnings = warnings;
        foreach (var rootName in new[] { "RoamingAppData", "LocalAppData", "LocalLow", "Documents", "ProgramData" })
        {
            if (!paths.Roots.TryGetValue(rootName, out var root)) continue;
            if (FileProbe.Inspect(root, true).Status != Availability.Present)
            {
                warnings.Add($"{rootName} 未枚举：不存在、无权限、网络位置或重解析点。");
                continue;
            }
            try
            {
                var count = 0;
                foreach (var folder in Directory.EnumerateDirectories(root))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++count > 2000) { warnings.Add($"{rootName} 候选枚举达到 2000 项上限。"); break; }
                    _directories.Add((folder, Path.GetFileName(folder), rootName));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { warnings.Add($"{rootName} 候选枚举不完整：{ex.GetType().Name}。"); }
        }
    }

    public IEnumerable<Association> Find(InstalledApp app, CancellationToken cancellationToken)
    {
        var name = Normalize(app.Name);
        if (name.Length < 4 || CommonNames.Contains(name)) yield break;
        var vendor = NormalizePublisher(app.Publisher);
        foreach (var item in _directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Normalize(item.Name).Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                if (vendor.Length < 3 || Normalize(item.Name) != vendor) continue;
                var shortName = name.StartsWith(vendor, StringComparison.OrdinalIgnoreCase) ? name[vendor.Length..] : "";
                foreach (var child in VendorChildren(item.Path, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var childName = Normalize(Path.GetFileName(child));
                    if (childName != name && (shortName.Length < 4 || CommonNames.Contains(shortName) || childName != shortName)) continue;
                    yield return Create(child, $"{item.Parent} 下的发布者关联目录",
                        "上级目录名与去除公司后缀的发布者名一致，子目录名与软件名一致；归属尚未确认。");
                }
                continue;
            }
            var probe = FileProbe.Inspect(item.Path, true);
            yield return new Association
            {
                Id = InstalledAppsReader.StableId($"candidate|{item.Path}"),
                Label = $"{item.Parent} 下的同名目录",
                Path = item.Path, PortablePath = _paths.ToPortable(item.Path),
                Kind = AssociationKind.Directory, EvidenceKind = EvidenceKind.NameCandidate,
                Evidence = $"一级目录名与去除版本后缀的软件名一致；归属尚未确认。{probe.Reason}",
                Availability = probe.Status, Suggested = false, Category = "候选数据"
            };
        }
    }

    private Association Create(string path, string label, string evidence)
    {
        var probe = FileProbe.Inspect(path, true);
        return new Association
        {
            Id = InstalledAppsReader.StableId($"candidate|{path}"), Label = label, Path = path,
            PortablePath = _paths.ToPortable(path), Kind = AssociationKind.Directory,
            EvidenceKind = EvidenceKind.NameCandidate, Evidence = evidence + probe.Reason,
            Availability = probe.Status, Suggested = false, Category = "候选数据"
        };
    }

    private List<string> VendorChildren(string parent, CancellationToken cancellationToken)
    {
        if (_vendorDirectories.TryGetValue(parent, out var cached)) return cached;
        var children = new List<string>();
        _vendorDirectories[parent] = children;
        if (FileProbe.Inspect(parent, true).Status != Availability.Present) return children;
        try
        {
            foreach (var child in Directory.EnumerateDirectories(parent))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (children.Count >= 200)
                {
                    _warnings.Add($"发布者目录 {Path.GetFileName(parent)} 的候选枚举达到 200 项上限。");
                    break;
                }
                children.Add(child);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { _warnings.Add($"发布者目录 {Path.GetFileName(parent)} 枚举不完整：{ex.GetType().Name}。"); }
        return children;
    }

    public static string NormalizePublisher(string publisher)
    {
        var normalized = Normalize(publisher);
        foreach (var suffix in new[] { "systemsincorporated", "corporation", "incorporated", "有限责任公司", "股份有限公司", "有限公司", "company", "coltd", "limited", "gmbh", "corp", "inc", "ltd", "llc", "sro" })
            if (normalized.EndsWith(suffix, StringComparison.Ordinal) && normalized.Length > suffix.Length)
                normalized = normalized[..^suffix.Length];
        return normalized;
    }

    public static string Normalize(string name)
    {
        name = Regex.Replace(name, @"\s*\((?:x64|x86|64-bit(?: x64)?|32-bit(?: x86)?|User|Machine)\)\s*$", "",
            RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        name = Regex.Replace(name, @"\s+v?\d+(?:\.\d+)*(?:\s.*)?$", "",
            RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(100));
        var builder = new StringBuilder();
        foreach (var character in name)
            if (char.IsLetterOrDigit(character) || character == '+') builder.Append(char.ToLowerInvariant(character));
        return builder.ToString();
    }
}
