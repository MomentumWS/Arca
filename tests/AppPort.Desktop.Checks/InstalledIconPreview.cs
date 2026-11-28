using AppPort.Core;
using AppPort.Desktop;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

/// <summary>Opt-in read-only preview; normal offline checks never invoke this helper.</summary>
internal static class InstalledIconPreview
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    public static MainWindow Create()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var snapshot = new InventoryScanner().ScanAsync(cancellationToken: cancellation.Token).GetAwaiter().GetResult();
        var window = new MainWindow(demo: false);
        try
        {
            typeof(MainWindow).GetMethod("LoadSnapshot", PrivateInstance)!.Invoke(window, [snapshot]);
            var items = window.AppsView.Cast<AppItem>().ToList();
            var candidates = items.Where(item => item.Associations.Count > 0).OrderBy(Preference).ThenBy(item => item.Name).ToList();
            var selected = candidates.FirstOrDefault();
            PumpForIcons(() => items.Count(item => item.Icon is BitmapSource) >= Math.Min(5, items.Count) &&
                (selected is null || selected.Icon is BitmapSource));
            selected = selected?.Icon is BitmapSource ? selected : candidates.FirstOrDefault(item => item.Icon is BitmapSource) ?? selected;
            if (selected is not null)
            {
                selected.IsSelected = true;
                window.SelectedApp = selected;
            }
            typeof(MainWindow).GetMethod("SetStatus", PrivateInstance)!.Invoke(window,
                ["图标与布局预览：读取本机安装记录，未执行备份或恢复。", false]);
            window.Measure(new Size(1320, 900));
            window.Arrange(new Rect(0, 0, 1320, 900));
            window.UpdateLayout();
            if (selected is not null) ((ListBox)window.FindName("AppList")).ScrollIntoView(selected);
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Console.WriteLine($"Installed icon preview: {items.Count} installation records; {items.Count(item => item.Icon is BitmapSource)} native resource icons loaded; no backup or restore executed.");
            return window;
        }
        catch { window.Close(); throw; }
    }

    private static int Preference(AppItem item)
    {
        var names = new[] { "7-Zip", "Visual Studio Code", "Notepad++", "Google Chrome", "Microsoft Edge" };
        for (var index = 0; index < names.Length; index++)
            if (item.Name.Contains(names[index], StringComparison.OrdinalIgnoreCase)) return index;
        return names.Length;
    }

    private static void PumpForIcons(Func<bool> ready)
    {
        if (ready()) return;
        var deadline = DateTime.UtcNow.AddSeconds(8);
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(25) };
        timer.Tick += (_, _) => { if (ready() || DateTime.UtcNow >= deadline) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
    }
}
