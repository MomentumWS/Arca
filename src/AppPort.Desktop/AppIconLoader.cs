using AppPort.Core;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AppPort.Desktop;

/// <summary>Reads registered icon resources without invoking applications or Shell extensions.</summary>
public static class AppIconLoader
{
    private static readonly SemaphoreSlim Workers = new(3);
    private static readonly ConcurrentDictionary<string, Lazy<Task<ImageSource>>> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ResourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    { ".exe", ".dll", ".ico", ".icl", ".cpl", ".scr", ".ocx" };
    private static readonly string[] ExcludedExecutables = ["unins", "uninstall", "setup", "update", "updater", "crash", "helper", "maintenancetool", "vc_redist"];
    public static ImageSource Placeholder { get; } = CreatePlaceholder();

    public static Task<ImageSource> LoadAsync(InstalledApp app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var key = string.Join("\u001f", app.DisplayIcon, app.InstallLocation, app.Name);
        if (Cache.Count >= 512 && !Cache.ContainsKey(key)) return LoadCoreAsync(app);
        return Cache.GetOrAdd(key, _ => new Lazy<Task<ImageSource>>(() => LoadCoreAsync(app))).Value;
    }

    public static bool TryParseLocation(string? value, out string path, out int resourceIndex)
    {
        path = ""; resourceIndex = 0;
        if (string.IsNullOrWhiteSpace(value) || value.Length > 32768 || value.Any(char.IsControl)) return false;
        try
        {
            var text = value.Trim();
            if (text.StartsWith('@')) text = text[1..].TrimStart();
            string candidate;
            if (text.StartsWith('"'))
            {
                var closing = text.IndexOf('"', 1);
                if (closing < 0) return false;
                candidate = text[1..closing];
                var tail = text[(closing + 1)..].Trim();
                if (tail.Length > 0 && (!tail.StartsWith(',') || !int.TryParse(tail[1..].Trim(), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out resourceIndex))) return false;
            }
            else
            {
                candidate = text;
                var comma = text.LastIndexOf(',');
                if (comma >= 0 && int.TryParse(text[(comma + 1)..].Trim(), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var index))
                { candidate = text[..comma].TrimEnd(); resourceIndex = index; }
            }
            candidate = Environment.ExpandEnvironmentVariables(candidate);
            if (!PathPolicy.IsLocalAbsolute(candidate) || candidate.Contains('"') ||
                !ResourceExtensions.Contains(Path.GetExtension(candidate))) return false;
            path = Path.GetFullPath(candidate);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        { path = ""; resourceIndex = 0; return false; }
    }

    private static async Task<ImageSource> LoadCoreAsync(InstalledApp app)
    {
        await Workers.WaitAsync().ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                if (TryParseLocation(app.DisplayIcon, out var path, out var index))
                {
                    var registered = ReadResource(path, index);
                    if (registered is not null) return registered;
                }
                foreach (var executable in FindExecutables(app))
                {
                    var image = ReadResource(executable, 0);
                    if (image is not null) return image;
                }
                return Placeholder;
            }).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException or
            ArgumentException or NotSupportedException or ExternalException or InvalidOperationException)
        { return Placeholder; }
        finally { Workers.Release(); }
    }

    private static IEnumerable<string> FindExecutables(InstalledApp app)
    {
        if (!PathPolicy.IsLocalAbsolute(app.InstallLocation) || FileProbe.Inspect(app.InstallLocation, true).Status != Availability.Present) return [];
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(app.InstallLocation));
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (directory == Path.GetPathRoot(directory) || new PathPolicy().Roots.Values.Any(root => root.Equals(directory, StringComparison.OrdinalIgnoreCase)) ||
            windows.Length > 0 && PathPolicy.IsWithin(directory, windows)) return [];
        var product = CandidateFinder.Normalize(app.Name);
        // Bound both enumeration and extraction; do not walk plugins, caches or user data.
        return Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly).Take(128)
            .Where(file => Path.GetExtension(file).Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                !ExcludedExecutables.Any(prefix => Path.GetFileNameWithoutExtension(file).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(file => MatchRank(file, product)).ThenBy(file => file, StringComparer.OrdinalIgnoreCase).Take(6).ToArray();
    }

    private static int MatchRank(string path, string product)
    {
        var name = CandidateFinder.Normalize(Path.GetFileNameWithoutExtension(path));
        return name == product ? 0 : name.Length >= 3 && product.EndsWith(name, StringComparison.OrdinalIgnoreCase) ? 1 : 2;
    }

    private static ImageSource? ReadResource(string path, int index)
    {
        if (FileProbe.Inspect(path, false).Status != Availability.Present) return null;
        IntPtr large = IntPtr.Zero, small = IntPtr.Zero;
        try
        {
            // Sizes and negative resource IDs follow SHDefExtractIconW; it reads icon resources only.
            // https://learn.microsoft.com/windows/win32/api/shlobj_core/nf-shlobj_core-shdefextracticonw
            if (SHDefExtractIconW(path, index, 0, out large, out small, 96u | (32u << 16)) != 0) return null;
            var handle = large != IntPtr.Zero ? large : small;
            if (handle == IntPtr.Zero) return null;
            var bitmap = Imaging.CreateBitmapSourceFromHIcon(handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            bitmap.Freeze();
            return bitmap;
        }
        finally
        {
            if (large != IntPtr.Zero) _ = DestroyIcon(large);
            if (small != IntPtr.Zero && small != large) _ = DestroyIcon(small);
        }
    }

    private static ImageSource CreatePlaceholder()
    {
        var group = new DrawingGroup();
        using (var drawing = group.Open())
        {
            drawing.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(232, 239, 253)), null, new Rect(0, 0, 48, 48), 11, 11);
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(119, 143, 187)), 1.8);
            drawing.DrawRoundedRectangle(null, pen, new Rect(12, 13, 24, 22), 3, 3);
            drawing.DrawLine(pen, new Point(12, 19), new Point(36, 19));
            drawing.DrawLine(pen, new Point(17, 16), new Point(19, 16));
        }
        group.Freeze();
        var image = new DrawingImage(group); image.Freeze(); return image;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHDefExtractIconW(string file, int index, uint flags, out IntPtr large, out IntPtr small, uint size);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);
}
