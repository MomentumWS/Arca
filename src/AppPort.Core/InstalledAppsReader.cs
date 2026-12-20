using Microsoft.Win32;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AppPort.Core;

public static class InstalledAppsReader
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledApp> Read(List<string> warnings, CancellationToken cancellationToken)
    {
        var apps = new List<InstalledApp>();
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in Environment.Is64BitOperatingSystem
            ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry32 })
        {
            cancellationToken.ThrowIfCancellationRequested();
            var hiveLabel = hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM";
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(UninstallKey, writable: false);
                if (uninstall is null) continue;
                var keys = uninstall.GetSubKeyNames();
                if (keys.Length > 10000) warnings.Add($"{hiveLabel}/{view} 超过 10000 条记录，只扫描前 10000 条。");
                foreach (var key in keys.Take(10000))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        using var entry = uninstall.OpenSubKey(key, writable: false);
                        if (entry is null) continue;
                        var name = ReadText(entry, "DisplayName");
                        if (name.Length == 0 || Convert.ToString(entry.GetValue("SystemComponent")) == "1") continue;
                        if (key.StartsWith("ArcaRestore_", StringComparison.Ordinal) && ReadText(entry, "ArcaOriginalName") is { Length: > 0 } originalName)
                            name = originalName;
                        var location = CleanInstallPath(ReadText(entry, "InstallLocation"));
                        var displayIcon = ReadText(entry, "DisplayIcon");
                        var registrationValues = CaptureSafeRegistrationValues(entry);
                        // DisplayIcon is only metadata. Never execute uninstall strings or application code.
                        if (location.Length == 0)
                            location = InstallDirectoryFromIcon(displayIcon);
                        apps.Add(new InstalledApp
                        {
                            Id = StableId($"{hiveLabel}|{view}|{key}"),
                            Name = name,
                            Version = ReadText(entry, "DisplayVersion"),
                            Publisher = ReadText(entry, "Publisher"),
                            InstallLocation = location,
                            DisplayIcon = displayIcon,
                            Source = $@"{hiveLabel}\{UninstallKey}\{key}",
                            RegistryView = view.ToString(),
                            RegistrationValues = registrationValues
                        });
                    }
                    catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
                    { warnings.Add($"{hiveLabel}/{view} 有一条卸载记录无法读取：{ex.GetType().Name}。"); }
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
            { warnings.Add($"{hiveLabel}/{view} 读取不完整：{ex.GetType().Name}。"); }
        }
        return Deduplicate(apps);
    }

    public static List<InstalledApp> Deduplicate(IEnumerable<InstalledApp> apps) =>
        // Preserve views/scopes: identical display names do not prove identical installations.
        apps.GroupBy(a => string.Join("\u001f", a.Source, a.RegistryView, a.Name, a.Version, a.Publisher, a.InstallLocation),
                StringComparer.OrdinalIgnoreCase)
            .Select(group => group.OrderBy(a => a.RegistryView, StringComparer.Ordinal).First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(a => a.Version).ToList();

    public static string StableId(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)))[..20].ToLowerInvariant();

    private static string ReadText(RegistryKey key, string name) =>
        (key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? "").Trim();

    private static List<RegistryValueData> CaptureSafeRegistrationValues(RegistryKey key)
    {
        var names = new[] { "Comments", "URLInfoAbout", "HelpLink", "Readme", "Contact", "InstallDate", "Language", "EstimatedSize" };
        var values = new List<RegistryValueData>();
        foreach (var name in names)
        {
            try
            {
                if (!key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                var kind = key.GetValueKind(name);
                var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (value is null || kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString or RegistryValueKind.DWord or RegistryValueKind.QWord)) continue;
                values.Add(new(name, kind.ToString(), System.Text.Json.JsonSerializer.Serialize(value, value.GetType())));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
            { }
        }
        return values;
    }

    private static string CleanInstallPath(string value)
    {
        try
        {
            value = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            return PathPolicy.IsLocalAbsolute(value) ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)) : "";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return ""; }
    }

    public static string InstallDirectoryFromIcon(string value)
    {
        try
        {
            var path = Regex.Replace(value.Trim(), @",\s*-?\d+\s*$", "", RegexOptions.None, TimeSpan.FromMilliseconds(100)).Trim('"');
            path = Environment.ExpandEnvironmentVariables(path);
            if (!PathPolicy.IsLocalAbsolute(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return "";
            // An icon in a system folder is not evidence of an application installation.
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (windows.Length > 0 && PathPolicy.IsWithin(path, windows)) return "";
            return Path.GetDirectoryName(Path.GetFullPath(path)) ?? "";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return ""; }
    }
}
