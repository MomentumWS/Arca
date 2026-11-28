namespace AppPort.Core;

public static class RestorePlanner
{
    private static readonly HashSet<string> CurrentUserTokens = new(StringComparer.OrdinalIgnoreCase)
    { "RoamingAppData", "LocalAppData", "LocalLow", "Documents", "UserProfile" };
    /// <summary>Creates reviewable targets; original absolute source paths are never reused implicitly.</summary>
    public static List<RestoreMapping> CreateMappings(BackupManifest manifest, string destinationRoot,
        bool useCurrentUserLocations = false, PathPolicy? paths = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        if (!PathPolicy.IsLocalAbsolute(destinationRoot))
            throw new ArgumentException("请选择本机的完整恢复目录。", nameof(destinationRoot));
        destinationRoot = Path.GetFullPath(destinationRoot);
        paths ??= new PathPolicy();
        var applications = manifest.Applications.ToDictionary(item => item.Application.Id, StringComparer.Ordinal);
        var result = new List<RestoreMapping>();
        foreach (var root in manifest.Roots)
        {
            var identity = InstalledAppsReader.StableId(root.Id);
            var applicationName = applications.TryGetValue(root.ApplicationId, out var application)
                ? SafeName(application.Application.Name) : "软件";
            var applicationFolder = applicationName + "-" + InstalledAppsReader.StableId(root.ApplicationId)[..8];
            if (root.Source.Kind == AssociationKind.Registry)
            {
                result.Add(new(root.Id, Path.Combine(destinationRoot, applicationFolder, "Registry", identity + ".registry.json")));
                continue;
            }
            var programRoot = application is not null && application.Application.InstallLocation.Length > 0 &&
                string.Equals(Path.TrimEndingDirectorySeparator(root.Source.Path),
                    Path.TrimEndingDirectorySeparator(application.Application.InstallLocation), StringComparison.OrdinalIgnoreCase);
            string? mapped = null;
            if (useCurrentUserLocations && !programRoot && root.Source.PortablePath.StartsWith('{'))
            {
                var close = root.Source.PortablePath.IndexOf('}');
                var token = close > 0 ? root.Source.PortablePath[1..close] : "";
                if (CurrentUserTokens.Contains(token))
                {
                    mapped = paths.Expand(root.Source.PortablePath);
                    if (mapped is not null && paths.Roots.Values.Any(value =>
                        string.Equals(Path.TrimEndingDirectorySeparator(mapped), value, StringComparison.OrdinalIgnoreCase)))
                        mapped = null;
                }
            }
            if (mapped is null)
            {
                mapped = Path.Combine(destinationRoot, applicationFolder, programRoot ? "Programs" : "Data", identity);
                if (root.Source.Kind == AssociationKind.File)
                    mapped = Path.Combine(mapped, SourceFileName(root.Source.Path));
            }
            result.Add(new(root.Id, mapped));
        }
        return result;
    }

    private static string SourceFileName(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0 || !BundleStore.SafeRelative(name))
            throw new InvalidDataException("单文件源名称无法安全恢复，请为该位置指定明确的目标文件名。");
        // Application display names may be shortened; source filenames and extensions must remain exact.
        return name;
    }

    private static string SafeName(string value)
    {
        var name = new string(value.Where(character => !char.IsControl(character) &&
            Array.IndexOf(Path.GetInvalidFileNameChars(), character) < 0).Take(48).ToArray()).Trim().TrimEnd('.', ' ');
        if (name.Length == 0 || name is "." or "..") return "data";
        var stem = name.Split('.')[0];
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem, StringComparer.OrdinalIgnoreCase))
            name = "data-" + name;
        return name;
    }
}
