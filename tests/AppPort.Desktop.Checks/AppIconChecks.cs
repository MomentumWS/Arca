using AppPort.Core;
using AppPort.Desktop;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class AppIconChecks
{
    public static void Run()
    {
        const string variable = "ARCA_ICON_CHECK_ROOT";
        var previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, @"D:\Icon Fixture");
            foreach (var sample in new[]
            {
                ("\"D:\\Icon Fixture\\app, main.exe\", -123", @"D:\Icon Fixture\app, main.exe", -123),
                (@"%ARCA_ICON_CHECK_ROOT%\app.exe,2", @"D:\Icon Fixture\app.exe", 2),
                (@"@D:\Icon Fixture\resources.dll,-15", @"D:\Icon Fixture\resources.dll", -15),
                (@"D:\Icon Fixture\app.exe", @"D:\Icon Fixture\app.exe", 0)
            })
                Require(AppIconLoader.TryParseLocation(sample.Item1, out var path, out var index) && path == sample.Item2 && index == sample.Item3,
                    "Registered icon path or resource index was changed");
            foreach (var invalid in new[] { @"\\server\share\icon.ico", "https://example.test/app.ico", @"D:\app.exe --run",
                "\"D:\\app.exe\",bad", "\"D:\\app.exe\" /silent", @"relative\icon.ico", @"D:\settings.json", "D:\\app.exe\0" })
                Require(!AppIconLoader.TryParseLocation(invalid, out _, out _), "Icon location accepted a nonlocal resource or command: " + invalid);
        }
        finally { Environment.SetEnvironmentVariable(variable, previous); }

        var artifacts = Path.GetFullPath("artifacts");
        var id = Guid.NewGuid().ToString("N");
        var fixture = Path.Combine(artifacts, "app-icon-checks_" + id);
        Directory.CreateDirectory(fixture);
        try
        {
            var project = Path.GetFullPath(".");
            var executable = Path.Combine(project, "src", "AppPort.Desktop", "bin", "Release", "net10.0-windows", "Arca.exe");
            Require(File.Exists(executable), "Owned built executable is required for native icon extraction checks");
            var copied = Path.Combine(fixture, "Fixture App.exe");
            File.Copy(executable, copied);
            var app = new InstalledApp { Id = "icon-fixture", Name = "Fixture App", DisplayIcon = "\"" + copied + "\",0" };
            var icon = AppIconLoader.LoadAsync(app).GetAwaiter().GetResult();
            Require(icon is BitmapSource bitmap && bitmap.PixelWidth > 0 && icon.IsFrozen, "Native executable resource did not produce a frozen WPF icon");
            Require(ReferenceEquals(icon, AppIconLoader.LoadAsync(app).GetAwaiter().GetResult()), "Repeated icon requests should reuse the cached resource");

            var fallback = AppIconLoader.LoadAsync(app with { Id = "icon-fallback", Name = "Fixture App", DisplayIcon = "", InstallLocation = fixture }).GetAwaiter().GetResult();
            Require(fallback is BitmapSource && fallback.IsFrozen, "Top-level installation executable fallback failed");
            var nested = Directory.CreateDirectory(Path.Combine(fixture, "nested-only", "plugins")).FullName;
            File.Copy(executable, Path.Combine(nested, "Plugin.exe"));
            var missing = AppIconLoader.LoadAsync(app with { Id = "icon-missing", DisplayIcon = "", InstallLocation = Path.GetDirectoryName(nested)! }).GetAwaiter().GetResult();
            Require(ReferenceEquals(missing, AppIconLoader.Placeholder) && missing is DrawingImage && missing.IsFrozen,
                "Missing icons should use the vector placeholder without traversing nested data");

            var item = new AppItem(new AppAssessment { App = app });
            var owner = Dispatcher.CurrentDispatcher;
            var notifiedOnUi = false;
            item.PropertyChanged += (_, args) => { if (args.PropertyName == nameof(AppItem.Icon)) notifiedOnUi = owner.CheckAccess(); };
            PumpUntil(() => !ReferenceEquals(item.Icon, AppIconLoader.Placeholder));
            Require(item.Icon is BitmapSource && notifiedOnUi, "Asynchronous icon update did not notify the WPF owner thread");
            Console.WriteLine("PASS App icons: quoted/resource-index metadata, local resource validation, native extraction, bounded executable fallback, frozen cache and WPF notification.");
        }
        finally
        {
            Require(Path.GetDirectoryName(fixture) == artifacts && Path.GetFileName(fixture) == "app-icon-checks_" + id,
                "Cleanup must stay within this exact owned icon fixture");
            var pending = new Stack<string>(); pending.Push(fixture);
            while (pending.TryPop(out var current))
            {
                Require(PathPolicy.IsWithin(current, fixture) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) == 0,
                    "Icon fixture cleanup refuses redirected paths");
                if (Directory.Exists(current)) foreach (var child in Directory.EnumerateFileSystemEntries(current)) pending.Push(child);
            }
            Directory.Delete(fixture, recursive: true);
        }
    }

    private static void PumpUntil(Func<bool> completed)
    {
        if (completed()) return;
        var frame = new DispatcherFrame();
        var timeout = DateTime.UtcNow.AddSeconds(10);
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) => { if (completed() || DateTime.UtcNow >= timeout) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Require(completed(), "Timed out waiting for the icon view-model update");
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
