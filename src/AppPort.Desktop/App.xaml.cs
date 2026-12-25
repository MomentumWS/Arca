using System.Windows;
using AppPort.Core;

namespace AppPort.Desktop;

public partial class App : Application
{
    internal static void FitToWorkArea(Window window)
    {
        // Avoid opening a centered dialog with its actions below the taskbar.
        // Keep the requested size on larger displays and allow later resizing.
        var area = SystemParameters.WorkArea;
        if (area.IsEmpty || area.Width <= 0 || area.Height <= 0) return;
        window.Width = Math.Clamp(window.Width, window.MinWidth, Math.Max(window.MinWidth, area.Width - 24));
        window.Height = Math.Clamp(window.Height, window.MinHeight, Math.Max(window.MinHeight, area.Height - 24));
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (e.Args.Contains("--check-installation", StringComparer.OrdinalIgnoreCase))
        {
            // Exercise the published WPF runtime, resources and bundled rules without opening a window or scanning user data.
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            try
            {
                var check = new MainWindow(demo: true);
                check.Measure(new Size(1320, 900));
                check.Arrange(new Rect(0, 0, 1320, 900));
                var catalog = new RuleCatalog();
                if (check.Icon is null || catalog.Rules.Count == 0 || catalog.Warnings.Count > 0)
                    throw new InvalidOperationException("发行包图标或位置规则加载失败。");
                check.Close();
                Shutdown(0);
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception.Message);
                Shutdown(1);
            }
            return;
        }
        var window = new MainWindow(e.Args.Any(argument =>
            string.Equals(argument, "--demo", StringComparison.OrdinalIgnoreCase)));
        MainWindow = window;
        window.Show();
        var restoreIndex = Array.IndexOf(e.Args, "--restore-bundle");
        if (restoreIndex >= 0 && restoreIndex + 1 < e.Args.Length)
        {
            var restore = new RestoreWindow { Owner = window };
            restore.BundlePath.Text = e.Args[restoreIndex + 1];
            restore.ShowDialog();
        }
    }
}
