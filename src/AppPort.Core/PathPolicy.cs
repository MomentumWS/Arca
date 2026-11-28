using System.Runtime.InteropServices;

namespace AppPort.Core;

public sealed class PathPolicy
{
    private readonly Dictionary<string, string> _roots;
    public IReadOnlyDictionary<string, string> Roots => _roots;

    public PathPolicy(IReadOnlyDictionary<string, string>? roots = null)
    {
        _roots = new(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in roots ?? SystemRoots())
        {
            if (!string.IsNullOrWhiteSpace(pair.Value) && Path.IsPathFullyQualified(pair.Value))
                _roots[pair.Key] = Path.TrimEndingDirectorySeparator(Path.GetFullPath(pair.Value));
        }
    }

    public string ToPortable(string path)
    {
        if (!Path.IsPathFullyQualified(path)) return path;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        foreach (var pair in _roots.OrderByDescending(p => p.Value.Length))
        {
            if (IsWithin(full, pair.Value))
                return $"{{{pair.Key}}}" + full[pair.Value.Length..];
        }
        return full;
    }

    public string? Expand(string template, string installLocation = "")
    {
        if (string.IsNullOrWhiteSpace(template) || template.Contains('\0') || !template.StartsWith('{')) return null;
        var close = template.IndexOf('}');
        if (close < 2) return null;
        var token = template[1..close];
        var root = token.Equals("InstallDir", StringComparison.OrdinalIgnoreCase)
            ? installLocation : _roots.GetValueOrDefault(token);
        if (string.IsNullOrWhiteSpace(root) || !IsLocalAbsolute(root)) return null;
        var rest = template[(close + 1)..];
        if (rest.Length > 0 && rest[0] is not ('\\' or '/')) return null;
        rest = rest.TrimStart('\\', '/');
        if (rest.Contains('{') || rest.Contains('}') || rest.Contains(':') || Path.IsPathRooted(rest))
            return null;
        try
        {
            var full = Path.GetFullPath(Path.Combine(root, rest));
            return IsWithin(full, Path.GetFullPath(root)) ? full : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    public static bool IsWithin(string path, string root)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsLocalAbsolute(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        !path.StartsWith(@"\\", StringComparison.Ordinal);

    private static Dictionary<string, string> SystemRoots() => new()
    {
        ["RoamingAppData"] = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        ["LocalAppData"] = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ["LocalLow"] = ReadKnownFolder(new Guid("A520A1A4-1780-4FF6-BD18-167343C5AF16")),
        ["Documents"] = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        ["ProgramData"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        ["UserProfile"] = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        ["ProgramFiles"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        ["ProgramFilesX86"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86)
    };

    private static string ReadKnownFolder(Guid id)
    {
        var result = SHGetKnownFolderPath(ref id, 0x4000, IntPtr.Zero, out var pointer);
        try { return result == 0 ? Marshal.PtrToStringUni(pointer) ?? "" : ""; }
        finally { if (pointer != IntPtr.Zero) Marshal.FreeCoTaskMem(pointer); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, uint flags, IntPtr token, out IntPtr path);
}

public static class FileProbe
{
    private const FileAttributes CloudFlags = (FileAttributes)(0x1000 | 0x40000 | 0x400000);

    public static (Availability Status, string Reason) Inspect(string path, bool directory)
    {
        if (!PathPolicy.IsLocalAbsolute(path)) return (Availability.Skipped, "此原型不扫描网络或非绝对路径。");
        try
        {
            // Check ancestors before accessing a child so junctions cannot redirect the scan.
            var ancestors = new Stack<string>();
            for (var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path));
                 !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                ancestors.Push(parent);
            while (ancestors.TryPop(out var parent))
            {
                var attributes = File.GetAttributes(parent);
                if ((attributes & (FileAttributes.ReparsePoint | CloudFlags)) != 0)
                    return (Availability.Skipped, "路径经过重解析点或云占位目录；未继续访问。");
            }
            var leaf = File.GetAttributes(path);
            if ((leaf & (FileAttributes.ReparsePoint | CloudFlags)) != 0)
                return (Availability.Skipped, "重解析点或云占位项；未读取内容。");
            if (((leaf & FileAttributes.Directory) != 0) != directory)
                return (Availability.Missing, "实际项目类型与规则不一致。");
            return (Availability.Present, "位置存在；未读取内容。");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return (Availability.Missing, "此位置不存在。"); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException)
        { return (Availability.Inaccessible, "无权读取此位置的元数据。"); }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        { return (Availability.Skipped, $"无法检查此位置：{ex.GetType().Name}。"); }
    }
}
