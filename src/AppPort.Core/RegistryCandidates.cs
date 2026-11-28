using Microsoft.Win32;
using System.Security;

namespace AppPort.Core;

internal sealed class RegistryCandidates
{
    private readonly List<(string Name, string Path, string View)> _keys = [];

    public RegistryCandidates(List<string> warnings, CancellationToken cancellationToken)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in Environment.Is64BitOperatingSystem
            ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var software = root.OpenSubKey("Software", writable: false);
                var names = software?.GetSubKeyNames() ?? [];
                if (names.Length > 3000) warnings.Add($"{hive}/{view}/Software 候选枚举达到 3000 项上限。");
                foreach (var name in names.Take(3000))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _keys.Add((name, $@"{(hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM")}\Software\{name}", view.ToString()));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
            { warnings.Add($"{hive}/{view}/Software 候选枚举不完整：{ex.GetType().Name}。"); }
        }
    }

    public IEnumerable<Association> Find(InstalledApp app)
    {
        var name = CandidateFinder.Normalize(app.Name);
        if (name.Length < 4 || name is "microsoft" or "windows" or "software" or "tools" or "update") yield break;
        foreach (var key in _keys.Where(k => CandidateFinder.Normalize(k.Name) == name))
            yield return new Association
            {
                Id = InstalledAppsReader.StableId($"registry|{key.Path}|{key.View}"),
                Label = "同名注册表候选项", Path = key.Path, PortablePath = key.Path,
                RegistryView = key.View, Kind = AssociationKind.Registry, EvidenceKind = EvidenceKind.NameCandidate,
                Evidence = "Software 下一级键名与去除版本后缀的软件名一致；只记录键路径，未读取值。归属和迁移必要性待确认。",
                Availability = Availability.Present, Category = "候选注册表", Suggested = false
            };
    }
}
