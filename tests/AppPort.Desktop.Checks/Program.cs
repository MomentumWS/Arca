using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AppPort.Desktop;
using AppPort.Core;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var bindingLog = new BindingLog();
        PresentationTraceSources.DataBindingSource.Listeners.Add(bindingLog);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        var app = new App();
        app.InitializeComponent();
        MainWindow? window = null;
        try
        {
            AppIconChecks.Run();
            window = new MainWindow(demo: true);
            var items = window.AppsView.Cast<AppItem>().ToList();
            Require(window.IsDemo && items.Count == 4, "Demo inventory");
            Require(!window.CanExport && items.All(item => !item.IsSelected), "Initial selection is empty");
            var selected = items[0];
            selected.IsSelected = true;
            Require(window.CanExport && !window.CanEstimate, "Demo selection can export but cannot inspect real files");
            Require(selected.Associations.Count(item => item.IsSelected) == 3, "Suggested existing associations are selected");
            var missing = selected.Associations.First(item => !item.CanSelect);
            missing.IsSelected = true;
            Require(!missing.IsSelected, "Unavailable association cannot be selected");
            window.SearchText = "Notepad++";
            Require(window.AppsView.Cast<AppItem>().Count() == 1 && window.CanExport && selected.IsSelected,
                "Filtering preserves export selection outside visible results");
            window.SearchText = "this-product-does-not-exist";
            Require(window.ShowListEmpty, "Search empty state");
            window.SearchText = "";
            window.SupportFilter = 1;
            Require(window.AppsView.Cast<AppItem>().Count() == 2 && window.CanExport, "Rule coverage filter preserves selections");
            window.SupportFilter = 2;
            Require(window.AppsView.Cast<AppItem>().Count() == 2 && window.CanExport && selected.IsSelected, "Unsupported filter preserves hidden selections");
            window.SupportFilter = 0;
            window.SelectedOnly = true;
            Require(window.AppsView.Cast<AppItem>().SequenceEqual([selected]), "Selection filter shows only checked software");
            window.SearchText = "Code";
            Require(window.AppsView.Cast<AppItem>().Single() == selected, "Name query composes with selection filter");
            selected.IsSelected = false;
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Require(window.ShowListEmpty && !window.CanExport, "Unchecking the last filtered item refreshes the view");
            window.SelectedOnly = false;
            window.SearchText = selected.Assessment.App.InstallLocation;
            Require(window.AppsView.Cast<AppItem>().Single() == selected, "Search finds an installation by its full path");
            window.SearchText = "";
            selected.IsSelected = true;
            window.SelectedApp = selected;
            var outputArgument = args.FirstOrDefault(argument => !argument.StartsWith("--", StringComparison.Ordinal));
            var output = outputArgument is not null ? Path.GetFullPath(outputArgument) : Path.GetFullPath("artifacts/ui");
            Directory.CreateDirectory(output);
            var welcome = new MainWindow(demo: false);
            try
            {
                Render(welcome, 980, 660, Path.Combine(output, "arca-welcome-minimum.png"));
                Require(welcome.ShowWelcome && !welcome.HasInventory && !welcome.CanBackup &&
                    ((Button)welcome.FindName("WelcomeScan")).ActualHeight >= 32 &&
                    ((Button)welcome.FindName("WelcomeRestore")).ActualHeight >= 32,
                    "Both initial actions are available without a scan");
                Render(welcome, 1280, 840, Path.Combine(output, "arca-welcome.png"));
            }
            finally { welcome.Close(); }
            Render(window, 1320, 900, Path.Combine(output, "arca-main.png"));
            Render(window, 1040, 720, Path.Combine(output, "arca-main-minimum.png"));
            selected.Associations[2].IsSelected = false;
            Render(window, 1040, 720, Path.Combine(output, "arca-two-settings.png"));
            selected.Associations[2].IsSelected = true;
            selected.ShowMissing = true;
            Require(selected.VisibleAssociations.Count() == selected.Associations.Count, "Missing locations can be inspected");
            selected.ShowMissing = false;
            Require(selected.VisibleAssociations.Count() == 3, "Missing locations collapse without affecting selected locations");
            window.SelectedApp = null;
            Require(window.ShowDetailEmpty && !window.ShowDetail, "Detail empty state");
            Render(window, 1260, 840, Path.Combine(output, "appport-empty-detail.png"));
            var catalog = new RuleCatalogWindow(new RuleCatalog().Rules);
            var catalogList = (ListBox)catalog.FindName("RuleList");
            var catalogDetails = (TextBox)catalog.FindName("RuleSources");
            var catalogSearch = (TextBox)catalog.FindName("RuleSearch");
            var locations = (ItemsControl)catalog.FindName("LocationList");
            var count = new RuleCatalog().Rules.Count;
            Require(catalogList.Items.Count == count && count == 50, "All bundled rules appear in the catalog");
            for (var index = 0; index < catalogList.Items.Count; index++)
            {
                catalogList.SelectedIndex = index;
                Require(catalogDetails.Text.Contains("https://") && locations.Items.Count > 0,
                    "Each catalog selection renders locations and official sources");
            }
            for (var length=1; length<"Blender".Length; length++)
            {
                catalogSearch.Text = "Blender"[..length];
                Render(catalog, 940, 680, Path.Combine(output, $"arca-find-{length}.png"));
            }
            catalogSearch.Text = "Blender";
            Require(catalogList.Items.Count == 1 && locations.Items.Count == 2, "Blender versioned preferences and start file");
            Render(catalog, 940, 680, Path.Combine(output, "arca-rules-blender.png"));
            catalogSearch.Text = "快捷键";
            Require(catalogList.Items.Count >= 8, "Searching a category also finds editor settings");
            catalogSearch.Text = @"Wondershare\PDFelement9";
            Require(catalogList.Items.Count == 1 && catalogDetails.Text.Contains("wondershare") &&
                locations.Items.Count >= 4, "Searching a data path shows that software's locations");
            catalogSearch.Text = "not-a-rule-in-this-build";
            Require(catalogList.Items.Count == 0 && ((ScrollViewer)catalog.FindName("RuleScroll")).Visibility == Visibility.Collapsed,
                "A search miss never leaves an unrelated rule on screen");
            catalogSearch.Clear();
            Require(catalogList.Items.Count == count && catalogList.SelectedIndex == 0, "Clearing search restores all rules");
            Render(catalog, 900, 650, Path.Combine(output, "appport-rules.png"));
            catalog.Close();
            var snapshot = DemoData.Create();
            var plan = ReportWriter.CreatePlan(snapshot, snapshot.Applications.Select(item =>
                new PlanSelection(item, item.Associations.Select(source => source.Id).ToArray())));
            var review = new BackupWindow(ReportWriter.CreatePlan(snapshot,
                [new PlanSelection(snapshot.Applications[0], selected.Associations.Where(a => a.IsSelected)
                    .Select(a => a.Association.Id).ToArray())]), includeAll: false);
            try
            {
                ((TextBox)review.FindName("ParentPath")).Text = @"E:\我的备份";
                ((TextBox)review.FindName("PackageName")).Text = "创作工具.arca";
                Render(review, 816, 686, Path.Combine(output, "arca-settings-backup.png"));
            }
            finally { review.Close(); }
            var backup = new BackupWindow(plan);
            Require(((CheckBox)backup.FindName("FullKnownScope")).IsChecked == true, "Full known backup scope is the default");
            ((CheckBox)backup.FindName("ClosedApplications")).IsChecked = true;
            Require(!((Button)backup.FindName("StartButton")).IsEnabled, "Demo cannot perform a real backup");
            ((CheckBox)backup.FindName("ClosedApplications")).IsChecked = false;
            Render(backup, 840, 760, Path.Combine(output, "arca-backup.png"));
            Render(backup, 740, 610, Path.Combine(output, "arca-backup-minimum.png"));
            RequireVisibleAction(backup, 610);
            backup.Close();
            var restore = new RestoreWindow([]);
            Require(((RadioButton)restore.FindName("ExtractionMode")).IsChecked == true &&
                new[] { "RestoreApplicationRegistry", "CreateStartMenu", "RegisterApplications", "AllowMachineRegistry" }
                    .All(name => ((CheckBox)restore.FindName(name)).IsChecked != true),
                "Extraction is the default, system writes require a separate choice");
            ((CheckBox)restore.FindName("ClosedApplications")).IsChecked = true;
            Require(!((Button)restore.FindName("StartButton")).IsEnabled, "Restore requires a verified bundle and mappings");
            Require(((RadioButton)restore.FindName("KeepExisting")).IsChecked == true, "Restore preserves existing files by default");
            ((CheckBox)restore.FindName("ClosedApplications")).IsChecked = false;
            Render(restore, 1120, 850, Path.Combine(output, "arca-restore.png"));
            Render(restore, 960, 680, Path.Combine(output, "arca-restore-minimum.png"));
            RequireVisibleAction(restore, 680);
            var restoreVisual = (Visual)restore.Content;
            var confirmation = (Border)restore.FindName("ConfirmationPanel");
            var confirmBottom = confirmation.TransformToAncestor(restoreVisual).Transform(new Point(0, confirmation.ActualHeight));
            var returnButton = (Button)restore.FindName("CancelButton");
            var startButton = (Button)restore.FindName("StartButton");
            var startPoint = startButton.TransformToAncestor(restoreVisual).Transform(new Point());
            var returnPoint = returnButton.TransformToAncestor(restoreVisual).Transform(new Point());
            Require(confirmBottom.Y < startPoint.Y && returnPoint.X + returnButton.ActualWidth < startPoint.X,
                "Restore confirmation is on its own fixed row; return and restore actions are separated");
            var verifyButton = (Button)restore.FindName("LoadButton");
            var verifyPoint = verifyButton.TransformToAncestor(restoreVisual).Transform(new Point());
            Require(verifyPoint.X < 480 && verifyPoint.Y < startPoint.Y - 200,
                "Verification belongs to the backup source area, away from the final restore action");
            ((TextBox)restore.FindName("BundlePath")).Text = @"E:\我的备份\创作工具.arca";
            ((TextBox)restore.FindName("TargetRoot")).Text = @"D:\恢复的资料";
            Render(restore, 1000, 720, Path.Combine(output, "arca-review-package.png"));
            ((RadioButton)restore.FindName("EnvironmentMode")).IsChecked = true;
            Require(((TabControl)restore.FindName("MappingTabs")).SelectedIndex == 0,
                "Choosing software recovery always opens the installation review tab");
            Render(restore, 1000, 720, Path.Combine(output, "arca-review-environment.png"));
            ((TextBox)restore.FindName("BundlePath")).Clear();
            DesktopRegressionChecks.Run(restore, plan);
            restore.Close();
            if (args.Contains("--installed-preview", StringComparer.Ordinal))
            {
                var installed = InstalledIconPreview.Create();
                try
                {
                    Render(installed, 1320, 900, Path.Combine(output, "arca-installed.png"));
                    Render(installed, 1040, 720, Path.Combine(output, "arca-installed-minimum.png"));
                    ((Expander)installed.FindName("MigrationNotes")).IsExpanded = true;
                    Render(installed, 1320, 900, Path.Combine(output, "arca-installed-notes.png"));
                }
                finally { installed.Close(); }
            }
            Require(window.Icon is not null, "Brand icon loads from the application assembly");
            Require(bindingLog.Messages.Count == 0, "No WPF binding warnings: " + string.Join(" | ", bindingLog.Messages));
            Console.WriteLine("PASS Desktop: initialization, selection, search, coverage filters, all catalog entries, backup/restore defaults, brand icon, empty states, and WPF bindings.");
            Console.WriteLine("PASS Render: main 1320x900 / 1040x720, backup 840x760, restore 1120x850; generated images in " + output);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.ToString());
            return 1;
        }
        finally
        {
            window?.Close();
            app.Shutdown();
        }
    }

    internal static void Render(Window window, int width, int height, string path)
    {
        var visual = (FrameworkElement)window.Content;
        visual.Measure(new Size(width, height));
        visual.Arrange(new Rect(0, 0, width, height));
        visual.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        if (window is MainWindow main && main.SelectedApp is { } selected)
        {
            ((ListBox)main.FindName("AppList")).ScrollIntoView(selected);
            visual.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        }
        var bitmap = new RenderTargetBitmap(width * 2, height * 2, 192, 192, PixelFormats.Pbgra32);
        var backdrop = new DrawingVisual();
        using (var drawing = backdrop.RenderOpen())
            drawing.DrawRectangle(window.Background, null, new Rect(0, 0, width, height));
        bitmap.Render(backdrop);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private static void RequireVisibleAction(Window window, int contentHeight)
    {
        var button = (Button)window.FindName("StartButton");
        var point = button.TransformToAncestor((Visual)window.Content).Transform(new Point(0, button.ActualHeight));
        Require(point.Y <= contentHeight && button.ActualHeight >= 28, "Primary action remains visible in the smallest content area");
    }

    private sealed class BindingLog : TraceListener
    {
        public List<string> Messages { get; } = [];
        public override void Write(string? message) { if (!string.IsNullOrWhiteSpace(message)) Messages.Add(message); }
        public override void WriteLine(string? message) => Write(message);
    }
}
