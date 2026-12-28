using AppPort.Core;
using AppPort.Desktop;
using System.Reflection;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

internal static class DesktopRegressionChecks
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    public static void Run(RestoreWindow restore, MigrationPlan demoPlan)
    {
        var registryRoot = new BackupRoot
        {
            Id = "registry-fixture", ApplicationId = "fixture",
            Source = new Association { Id = "fixture", Label = "settings", Kind = AssociationKind.Registry,
                Path = @"HKCU\Software\ArcaFixture", Evidence = "UI fixture" }
        };
        var item = new RestoreMappingItem(new RestoreMapping(registryRoot.Id, @"D:\Fixture\export.json"), registryRoot, "Fixture");
        item.TargetPath = @"D:\Fixture\custom-export.json";
        item.ApplyRegistry = true;
        Require(item.TargetPath == registryRoot.Source.Path, "Registry mode starts at the original application branch");
        item.TargetPath = @"HKCU\Software\ArcaFixture\Custom";
        item.ApplyRegistry = false;
        Require(item.TargetPath == @"D:\Fixture\custom-export.json", "Switching mode preserves the edited export path");
        item.ApplyRegistry = true;
        Require(item.TargetPath == @"HKCU\Software\ArcaFixture\Custom", "Switching back preserves the edited registry path");

        var direct = new RestoreMappingItem(new(registryRoot.Id, registryRoot.Source.Path, true), registryRoot,
            "Fixture", exportPath: @"D:\Fixture\original.registry.json");
        direct.ApplyRegistry = false;
        Require(direct.TargetPath == @"D:\Fixture\original.registry.json",
            "Initially direct registry mappings fall back to a usable JSON path");
        direct.TargetPath = @"D:\Fixture\edited.registry.json";
        var regenerated = new RestoreMappingItem(new(registryRoot.Id, registryRoot.Source.Path, true), registryRoot,
            "Fixture", exportPath: @"D:\Fixture\new.registry.json");
        regenerated.KeepReviewedEdits(direct);
        Require(!regenerated.ApplyRegistry && regenerated.TargetPath == direct.TargetPath,
            "Refreshing a plan preserves a reviewed per-branch export and edited file destination");
        var extraction = new RestoreMappingItem(new(registryRoot.Id, @"D:\Fixture\extract.registry.json"), registryRoot,
            "Fixture", allowRegistry: false);
        extraction.ApplyRegistry = true;
        Require(!extraction.CanApplyRegistry && !extraction.ApplyRegistry && extraction.TargetPath.EndsWith(".json"),
            "Extraction cannot turn a sidecar into a live registry write");

        var backup = new BackupWindow(demoPlan with { Warnings = ["Fixture scan was partial"] });
        try
        {
            Require(((TextBlock)backup.FindName("RangeText")).Text.Contains("Fixture scan was partial"), "Backup preview includes scope warnings");
            ((CheckBox)backup.FindName("ClosedApplications")).IsChecked = true;
            ((TextBox)backup.FindName("PackageName")).Text = "Changed.arca";
            Require(((CheckBox)backup.FindName("ClosedApplications")).IsChecked != true, "A new backup destination resets confirmation");
            CheckQueuedProgress(backup);
            CheckQueuedProgress(restore);
        }
        finally { backup.Close(); }

        var describe = typeof(RestoreWindow).GetMethod("DescribeBundle", BindingFlags.Static | BindingFlags.NonPublic)!;
        var message = (string)describe.Invoke(null, [new BackupManifest
        {
            State = BundleState.Incomplete,
            Issues = [new("SourceUnavailable", @"D:\Fixture\missing.db", "Fixture database was locked")]
        }])!;
        Require(message.Contains("SourceUnavailable") && message.Contains("missing.db") && message.Contains("Fixture database was locked"),
            "Incomplete backup problems are visible before starting a restore");
        CheckScopeReview();
        CheckSharedRegistryTargets();
        CheckTransferButtons();
        CheckRestoreReports();
        Console.WriteLine("PASS Desktop regressions: customized mapping modes, scope notices, pre-restore problem list and stale queued progress.");
    }

    private static void CheckScopeReview()
    {
        var directory = new Association
        {
            Id = "program", Kind = AssociationKind.Directory, Label = "程序目录",
            Path = @"D:\Fixture\NoteApp", Availability = Availability.Present, Evidence = "Fixture"
        };
        var child = directory with { Id = "child", Path = directory.Path + @"\Profiles", Label = "个人资料" };
        var external = directory with { Id = "external", Path = @"D:\Fixture\NoteApp2", Label = "其他资料" };
        var application = new InstalledApp { Id = "notes", Name = "Notes", InstallLocation = directory.Path };
        var defaults = new AppItem(new AppAssessment { App = application, Associations =
        [
            directory with { EvidenceKind = EvidenceKind.InstallationMetadata },
            external with { EvidenceKind = EvidenceKind.NameCandidate, Suggested = true },
            child with { EvidenceKind = EvidenceKind.DocumentedRule, Suggested = false }
        ]});
        Require(defaults.SelectedLocationCount == 0 && !defaults.HasFullProgramSelection,
            "An installed program, a broad guess and a review-only location all start unchecked");
        var model = new AppItem(new AppAssessment { App = application, Associations = [directory, child, external] }, includeAll: true);
        model.Associations[1].IsSelected = false;
        model.Associations[2].IsSelected = false;
        Require(model.HasExcludedLocations && model.SelectedLocationCount == 1, "An explicit exclusion changes backup scope");

        var entry = new PlanApplication(application, "Fixture", false, [], [directory]);
        var plan = new MigrationPlan { IsDemo = true, Applications = [entry] };
        var full = plan with { Applications = [entry with { SelectedAssociations = [directory, child, external] }] };
        var review = new BackupWindow(plan, full, includeAll: !model.HasExcludedLocations);
        try
        {
            var scope = (CheckBox)review.FindName("FullKnownScope");
            var notice = (TextBlock)review.FindName("ScopeNotice");
            var ranges = (TextBlock)review.FindName("RangeText");
            Require(scope.IsChecked == false && notice.Text.Contains("1 个未勾选位置") && ranges.Text.Contains(child.Path) &&
                !ranges.Text.Contains(external.Path), "Review identifies only children still covered by a selected parent");
            ((CheckBox)review.FindName("ClosedApplications")).IsChecked = true;
            scope.IsChecked = true;
            Require(((CheckBox)review.FindName("ClosedApplications")).IsChecked != true &&
                ranges.Text.Contains(external.Path), "An expanded scope updates the contents and requires fresh confirmation");
        }
        finally { review.Close(); }
    }

    private static void CheckSharedRegistryTargets()
    {
        var window = new RestoreWindow([]);
        try
        {
            ((RadioButton)window.FindName("EnvironmentMode")).IsChecked = true;
            ((CheckBox)window.FindName("RestoreApplicationRegistry")).IsChecked = true;
            var app = new InstalledApp { Id = "shared", Name = "Shared settings" };
            BackupRoot Settings(string view) => new()
            {
                Id = view, ApplicationId = app.Id,
                Source = new Association { Id = view, Label = view, Kind = AssociationKind.Registry, RegistryView = view,
                    Path = @"HKCU\Software\ArcaFixture\Settings", Evidence = "Fixture" }
            };
            var manifest = new BackupManifest
            {
                State = BundleState.Incomplete, Applications = [new(app, [], [])],
                Roots = [Settings("Registry32"), Settings("Registry64")]
            };
            // Exercise the review grid only. These fixture roots have no payload and are never written.
            typeof(RestoreWindow).GetField("_manifest", PrivateInstance)!.SetValue(window, manifest);
            var map = (Button)window.FindName("MapButton");
            var build = typeof(RestoreWindow).GetMethod("BuildMappings", PrivateInstance)!;
            build.Invoke(window, null);
            var confirm = (CheckBox)window.FindName("ClosedApplications");
            var conflict = (Button)window.FindName("ReviewConflict");
            Require(!confirm.IsEnabled && conflict.Visibility == Visibility.Visible, "Overlapping registry views must be resolved before writing");
            var rows = (DataGrid)window.FindName("MappingsGrid");
            var second = rows.Items.Cast<RestoreMappingItem>().Last();
            second.ApplyRegistry = false;
            Require(confirm.IsEnabled && second.TargetPath.EndsWith(".registry.json", StringComparison.OrdinalIgnoreCase),
                "Exporting one duplicate makes the plan reviewable and uses a JSON destination");
            map.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(rows.Items.Cast<RestoreMappingItem>().Count(row => row.ApplyRegistry) == 1,
                "Updating destinations preserves the reviewed duplicate resolution");
            ((RadioButton)window.FindName("ExtractionMode")).IsChecked = true;
            map.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(rows.Items.Cast<RestoreMappingItem>().All(row => !row.ApplyRegistry && !row.CanApplyRegistry),
                "Extraction mode exports all settings even after a live registry review");
        }
        finally { window.Close(); }
    }

    private static void CheckTransferButtons()
    {
        var artifacts = Path.GetFullPath("artifacts");
        var id = Guid.NewGuid().ToString("N");
        var fixture = Path.Combine(artifacts, "desktop-transfer_" + id);
        BackupWindow? backup = null;
        RestoreWindow? restore = null;
        Directory.CreateDirectory(fixture);
        var priorContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(fixture, "source")).FullName;
            const string contents = "{\"theme\":\"中文界面流程测试\"}";
            File.WriteAllText(Path.Combine(source, "settings.json"), contents);
            var plan = new MigrationPlan { Applications = [new(new InstalledApp { Id = "desktop-fixture", Name = "Desktop fixture", InstallLocation = source },
                "Owned UI fixture", false, [], [new Association { Id = "data", Label = "Fixture data", Path = source, PortablePath = source,
                    Kind = AssociationKind.Directory, Evidence = "Owned fixture", Availability = Availability.Present }])] };
            backup = new BackupWindow(plan);
            ((TextBox)backup.FindName("ParentPath")).Text = fixture;
            ((TextBox)backup.FindName("PackageName")).Text = "Fixture.arca";
            ((CheckBox)backup.FindName("ClosedApplications")).IsChecked = true;
            var backupButton = (Button)backup.FindName("StartButton");
            Require(backupButton.IsEnabled, "Real fixture backup becomes ready after the closed-app confirmation");
            backupButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForOperation(backup);
            var package = Path.Combine(fixture, "Fixture.arca");
            Require(File.Exists(package) && !Directory.Exists(package) && ((TextBox)backup.FindName("ResultText")).Text.Contains("备份并校验完成"),
                "Backup button completes a real isolated package: " + ((TextBox)backup.FindName("ResultText")).Text);

            Require(((Button)backup.FindName("ViewBackupReport")).Visibility == Visibility.Visible &&
                ((Button)backup.FindName("ShowBackupFolder")).Visibility == Visibility.Visible,
                "A completed backup exposes its report and the actual output directory");
            restore = new RestoreWindow([]);
            ((RadioButton)restore.FindName("ExtractionMode")).IsChecked = true;
            ((TextBox)restore.FindName("TargetRoot")).Text = Path.Combine(fixture, "target");
            ((TextBox)restore.FindName("BundlePath")).Text = package;
            ((Button)restore.FindName("LoadButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForOperation(restore);
            ((CheckBox)restore.FindName("ClosedApplications")).IsChecked = true;
            var restoreButton = (Button)restore.FindName("StartButton");
            Require(((FrameworkElement)restore.FindName("IntegrationOptions")).Visibility == Visibility.Collapsed &&
                ((TabControl)restore.FindName("MappingTabs")).SelectedIndex == 1,
                "Extraction shows file destinations and hides software registration controls");
            Require(restoreButton.IsEnabled, "Verified fixture package enables the restore button: " + ((TextBox)restore.FindName("ResultText")).Text);
            restoreButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForOperation(restore);
            Require(((TextBox)restore.FindName("ResultText")).Text.StartsWith("已选内容恢复完成"),
                "Restore button completes the real fixture: " + ((TextBox)restore.FindName("ResultText")).Text);
            Require(((FrameworkElement)restore.FindName("ReportActions")).Visibility == Visibility.Visible &&
                ((Button)restore.FindName("OpenJournalButton")).IsEnabled && !restoreButton.IsEnabled,
                "Completed restore exposes its report and journal and needs a fresh confirmation before a second run");
            var restored = Directory.GetFiles(Path.Combine(fixture, "target"), "settings.json", SearchOption.AllDirectories);
            Require(restored.Length == 1 && File.ReadAllText(restored[0]) == contents && File.ReadAllText(Path.Combine(source, "settings.json")) == contents,
                "WPF button flow restores exact bytes and leaves source contents unchanged");
            restore.Close();
            var installed = plan.Applications[0].Application with { Id = "target-fixture", InstallLocation = Path.Combine(fixture, "installed-target") };
            restore = new RestoreWindow([installed]);
            ((TextBox)restore.FindName("TargetRoot")).Text = Path.Combine(fixture, "environment-journal");
            ((TextBox)restore.FindName("BundlePath")).Text = package;
            ((RadioButton)restore.FindName("EnvironmentMode")).IsChecked = true;
            ((CheckBox)restore.FindName("CreateStartMenu")).IsChecked = false;
            ((CheckBox)restore.FindName("RegisterApplications")).IsChecked = false;
            ((Button)restore.FindName("LoadButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForOperation(restore);
            var applications = (DataGrid)restore.FindName("ApplicationsGrid");
            var application = applications.Items.Cast<EnvironmentApplicationItem>().Single();
            Require(application.MatchKind == InstallationMatchKind.Installed && application.TargetInstallLocation == installed.InstallLocation && application.ScopeSummary.Contains("配置 0"),
                "Environment mode identifies the installed target and missing state scope");
            var environmentUi = Path.Combine(artifacts, "ui-environment"); Directory.CreateDirectory(environmentUi);
            Program.Render(restore, 1120, 850, Path.Combine(environmentUi, "arca-restore-loaded.png"));
            Program.Render(restore, 960, 680, Path.Combine(environmentUi, "arca-restore-loaded-minimum.png"));
            Require(applications.ActualHeight >= 70, "The smallest restore window keeps an application row visible");
            ((CheckBox)restore.FindName("ClosedApplications")).IsChecked = true;
            Require(((Button)restore.FindName("StartButton")).IsEnabled, "Environment fixture becomes ready");
            ((RadioButton)restore.FindName("ReplaceExisting")).IsChecked = true;
            Require(!((Button)restore.FindName("StartButton")).IsEnabled && ((CheckBox)restore.FindName("ClosedApplications")).IsChecked != true,
                "Changing from preservation to replacement invalidates prior consent");
            ((CheckBox)restore.FindName("ClosedApplications")).IsChecked = true;
            ((CheckBox)restore.FindName("CreateStartMenu")).IsChecked = true;
            Require(!((Button)restore.FindName("StartButton")).IsEnabled, "Enabling new start menu writes invalidates prior consent");
            ((CheckBox)restore.FindName("CreateStartMenu")).IsChecked = false;
            ((CheckBox)restore.FindName("ClosedApplications")).IsChecked = true;
            ((CheckBox)restore.FindName("RegisterApplications")).IsChecked = true;
            Require(!((Button)restore.FindName("StartButton")).IsEnabled, "Enabling program registration invalidates prior consent");
            ((CheckBox)restore.FindName("RegisterApplications")).IsChecked = false;
            ((CheckBox)restore.FindName("ClosedApplications")).IsChecked = true;
            application.TargetInstallLocation = Path.Combine(fixture, "chosen-target");
            Require(!((Button)restore.FindName("StartButton")).IsEnabled, "Editing the installation invalidates the old mapping");
            ((Button)restore.FindName("MapButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(!((Button)restore.FindName("StartButton")).IsEnabled && ((CheckBox)restore.FindName("ClosedApplications")).IsChecked != true,
                "Changed restore targets require a new explicit confirmation");
            ((CheckBox)restore.FindName("ClosedApplications")).IsChecked = true;
            Require(((Button)restore.FindName("StartButton")).IsEnabled, "Reviewed and regenerated mapping becomes ready");
            ((Button)restore.FindName("StartButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitForOperation(restore);
            Require(((TextBox)restore.FindName("ResultText")).Text.StartsWith("已选内容恢复完成") &&
                File.ReadAllText(Path.Combine(fixture, "chosen-target", "settings.json")) == contents, "Environment button flow actually uses the edited installation mapping");
            ((CheckBox)restore.FindName("CreateStartMenu")).IsChecked = true;
            ((CheckBox)restore.FindName("RegisterApplications")).IsChecked = true;
            ((CheckBox)restore.FindName("RestoreApplicationRegistry")).IsChecked = true;
            ((RadioButton)restore.FindName("ReplaceExisting")).IsChecked = true;
            ((TextBox)restore.FindName("BundlePath")).Text = Path.Combine(fixture, "another.arca");
            Require(new[] { "CreateStartMenu", "RegisterApplications", "RestoreApplicationRegistry", "ClosedApplications" }
                .All(name => ((CheckBox)restore.FindName(name)).IsChecked != true) &&
                ((RadioButton)restore.FindName("KeepExisting")).IsChecked == true &&
                ((RadioButton)restore.FindName("ExtractionMode")).IsChecked == true,
                "A different archive cannot inherit system writes, overwrite mode or confirmation");
            Console.WriteLine("PASS Desktop transfer buttons: create package, verify, generate mappings and restore exact fixture bytes.");
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(priorContext);
            var idle = (backup is null || IsIdle(backup)) && (restore is null || IsIdle(restore));
            backup?.Close(); restore?.Close();
            if (idle)
            {
                Require(Path.GetDirectoryName(fixture) == artifacts && Path.GetFileName(fixture) == "desktop-transfer_" + id,
                    "Cleanup is confined to the exact owned fixture");
                var pending = new Stack<string>(); pending.Push(fixture);
                while (pending.TryPop(out var current))
                {
                    Require(PathPolicy.IsWithin(current, fixture) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) == 0,
                        "Cleanup refuses redirected fixture content");
                    if (Directory.Exists(current)) foreach (var child in Directory.EnumerateFileSystemEntries(current)) pending.Push(child);
                }
                Directory.Delete(fixture, recursive: true);
            }
            else Console.WriteLine("Retained busy UI fixture for review: " + fixture);
        }
    }

    private static void CheckRestoreReports()
    {
        var restore = new RestoreWindow([]);
        try
        {
            ((PasswordBox)restore.FindName("BundlePassword")).Password = "fixture-password-never-export";
            ((RadioButton)restore.FindName("EnvironmentMode")).IsChecked = true;
            var result = new RestoreResult { RestoredFiles = 775, BytesRestored = 143450000, Issues =
                [new("ExistingDirectoryMetadataKept", @"D:\Fixture\settings", "Existing directory kept", TransferIssueLevel.Information),
                 new("TargetWriteAccessDenied", @"D:\Fixture\denied", "Access denied, fixture") ] };
            typeof(RestoreWindow).GetMethod("ShowRestoreReport", PrivateInstance)!.Invoke(restore, [result]);
            var report = (string)typeof(RestoreWindow).GetField("_restoreReport", PrivateInstance)!.GetValue(restore)!;
            Require(report.Contains("775") && report.Contains("D:\\Fixture\\denied") &&
                report.IndexOf("TargetWriteAccessDenied", StringComparison.Ordinal) < report.IndexOf("ExistingDirectoryMetadataKept", StringComparison.Ordinal),
                "Recovery report prioritizes concrete errors above informational directory notices");
            Require(!report.Contains("fixture-password-never-export") && report.Contains("Arca") && report.Contains("生成时间"),
                "Report contains version and time but never reads the backup password");
            Require(!((Button)restore.FindName("OpenJournalButton")).IsEnabled && ((FrameworkElement)restore.FindName("ReportActions")).Visibility == Visibility.Visible,
                "Preflight failure can export a report without implying a journal exists");
            var output = Path.GetFullPath("artifacts/ui-restore-report"); Directory.CreateDirectory(output);
            Program.Render(restore, 1120, 850, Path.Combine(output, "arca-restore-report.png"));
            Program.Render(restore, 960, 680, Path.Combine(output, "arca-restore-report-minimum.png"));
            var fullReport = new RestoreReportWindow(report);
            try
            {
                Program.Render(fullReport, 920, 650, Path.Combine(output, "arca-full-report.png"));
                Program.Render(fullReport, 620, 420, Path.Combine(output, "arca-full-report-minimum.png"));
            }
            finally { fullReport.Close(); }
            var root = (System.Windows.Media.Visual)restore.Content;
            var button = (Button)restore.FindName("StartButton");
            Require(button.TransformToAncestor(root).Transform(new Point(0, button.ActualHeight)).Y <= 680,
                "Report actions leave the recovery button visible at minimum viewport");
            var administratorNotice = (FrameworkElement)restore.FindName("AdministratorNotice");
            administratorNotice.Visibility = Visibility.Visible;
            var requirements = (TextBox)restore.FindName("ApplicationRequirements");
            requirements.Text = string.Join("\n", Enumerable.Repeat("UI fixture: official installation dependencies and missing configuration need review.", 12));
            var requirementsExpander = (Expander)LogicalTreeHelper.GetParent(requirements);
            requirementsExpander.IsExpanded = true;
            Program.Render(restore, 960, 680, Path.Combine(output, "arca-restore-report-crowded.png"));
            var confirmation = (FrameworkElement)restore.FindName("ConfirmationPanel");
            var confirmationBottom = confirmation.TransformToAncestor(root).Transform(new Point(0, confirmation.ActualHeight)).Y;
            var buttonBottom = button.TransformToAncestor(root).Transform(new Point(0, button.ActualHeight)).Y;
            Require(confirmationBottom <= 680 && buttonBottom <= 680,
                "Administrator guidance, expanded restore conditions and report keep confirmation and recovery action visible");
            var tabs = (FrameworkElement)restore.FindName("MappingTabs");
            var table = (FrameworkElement)restore.FindName("ApplicationsGrid");
            var tabBottom = tabs.TransformToAncestor(root).Transform(new Point(0, tabs.ActualHeight)).Y;
            var tableBottom = table.TransformToAncestor(root).Transform(new Point(0, table.ActualHeight)).Y;
            var conditionsTop = requirementsExpander.TransformToAncestor(root).Transform(new Point()).Y;
            var conditionsBottom = requirements.TransformToAncestor(root).Transform(new Point(0, requirements.ActualHeight)).Y;
            Require(tableBottom <= conditionsTop && conditionsBottom <= tabBottom && table.ActualHeight >= 100 && requirements.ActualHeight >= 60,
                "Crowded mapping table and expanded requirements fit inside their tab without overlap or clipping");
            var bodyScroll = (ScrollViewer)restore.FindName("BodyScroll");
            Require(bodyScroll.ScrollableHeight > 0, "Crowded content is scrollable above the fixed footer");
            bodyScroll.ScrollToBottom();
            Program.Render(restore, 960, 680, Path.Combine(output, "arca-restore-report-crowded-bottom.png"));
            Require(Math.Abs(button.TransformToAncestor(root).Transform(new Point(0, button.ActualHeight)).Y - buttonBottom) < .5,
                "Scrolling recovery details never moves the final restore button");
            Console.WriteLine("PASS Restore crowded layout: software row and expanded guidance do not overlap; scrolling preserves fixed confirmation and actions.");
            administratorNotice.Visibility = Visibility.Collapsed;
            requirementsExpander.IsExpanded = false;
            ((TextBox)restore.FindName("BundlePath")).Text = @"D:\Fixture\different.arca";
            Require(((FrameworkElement)restore.FindName("ReportActions")).Visibility == Visibility.Collapsed,
                "Choosing another backup hides actions for the previous restore report");
        }
        finally { restore.Close(); }
    }

    private static bool IsIdle(Window window) => window.GetType().GetField("_operation", PrivateInstance)!.GetValue(window) is null;
    private static void WaitForOperation(Window window)
    {
        if (IsIdle(window)) return;
        var deadline = DateTime.UtcNow.AddSeconds(20);
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) => { if (IsIdle(window) || DateTime.UtcNow >= deadline) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Require(IsIdle(window), "Timed out while processing an isolated WPF transfer operation");
    }

    private static void CheckQueuedProgress(Window window)
    {
        var field = window.GetType().GetField("_operation", PrivateInstance)!;
        var factory = window.GetType().GetMethod("CreateProgress", PrivateInstance)!;
        var text = (TextBox)window.FindName("ResultText");
        var priorContext = SynchronizationContext.Current;
        using var previous = new CancellationTokenSource();
        using var current = new CancellationTokenSource();
        try
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            field.SetValue(window, previous);
            var progress = (IProgress<TransferProgress>)factory.Invoke(window, null)!;
            progress.Report(new("Old operation", "Old path", 1, 5));
            field.SetValue(window, current);
            text.Text = "Current operation result";
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Require(text.Text == "Current operation result", "Queued progress from an earlier operation cannot overwrite current results");
            var currentProgress = (IProgress<TransferProgress>)factory.Invoke(window, null)!;
            currentProgress.Report(new("Current operation", "Current path", 2, 10));
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Require(text.Text.Contains("Current path"), "Current operation progress still updates the view");
        }
        finally
        {
            field.SetValue(window, null);
            SynchronizationContext.SetSynchronizationContext(priorContext);
        }
    }
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
