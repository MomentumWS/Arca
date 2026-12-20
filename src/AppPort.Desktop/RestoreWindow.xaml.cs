using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using AppPort.Core;
using Microsoft.Win32;

namespace AppPort.Desktop;

public partial class RestoreWindow : Window
{
    private readonly ObservableCollection<RestoreMappingItem> _mappings = [];
    private readonly ObservableCollection<EnvironmentApplicationItem> _applications = [];
    private IReadOnlyList<InstalledApp>? _targetInstalledApps;
    private readonly List<string> _inventoryWarnings = [];
    private bool _buildingMappings;
    private readonly PathPolicy _paths = new();
    private readonly bool _isAdministrator = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    private bool _compactLayout;
    private BackupManifest? _manifest;
    private CancellationTokenSource? _operation;
    private CoalescedTransferProgress? _progress;
    private string _mappingSignature = "";
    private string _restoreReport = "";
    private string _journalPath = "";

    public RestoreWindow(IReadOnlyList<InstalledApp>? targetInstalledApps = null)
    {
        _targetInstalledApps = targetInstalledApps;
        InitializeComponent();
        MappingsGrid.ItemsSource = _mappings;
        ApplicationsGrid.ItemsSource = _applications;
        TargetRoot.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), $"Arca-Recovery-{DateTime.Now:yyyyMMdd-HHmmss}");
    }

    private string CurrentSignature => TargetRoot.Text.Trim() + "|" + (CurrentUserLocations.IsChecked == true) + "|" +
        (EnvironmentMode.IsChecked == true) + "|" + RestoreApplicationRegistry.IsChecked + "|" + AllowMachineRegistry.IsChecked + "|" +
        string.Join("|", _applications.Select(item => item.ApplicationId + ":" + item.TargetInstallLocation.Trim()));

    private void LayoutRoot_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (HeaderCaption is null || ResultText is null) return;
        var compact = e.NewSize.Height + LayoutRoot.Margin.Top + LayoutRoot.Margin.Bottom <= 780;
        if (compact == _compactLayout) return;
        _compactLayout = compact;
        LayoutRoot.Margin = new Thickness(compact ? 18 : 24);
        HeaderCaption.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        ResultText.Height = compact ? 42 : 70;
        ModeHint.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        ConfirmationPanel.Padding = compact ? new Thickness(10, 7, 10, 7) : new Thickness(12, 10, 12, 10);
    }

    private void BodySection_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateBodyHeight();
    private void BodyScroll_Changed(object sender, ScrollChangedEventArgs e)
    {
        if (e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0) UpdateBodyHeight();
    }
    private void RequirementsChanged(object sender, RoutedEventArgs e) => UpdateBodyHeight();
    private void UpdateBodyHeight()
    {
        if (BodyLayout is null || BodyHeader is null || SourceCard is null || DestinationCard is null || RestoreOptions is null || MappingTabs is null || RequirementsExpander is null) return;
        // Keep a usable table even when optional guidance is expanded. Only the body scrolls;
        // confirmation and execution stay outside its viewport.
        MappingTabs.MinHeight = RequirementsExpander.IsExpanded ? 330 : 250;
        static double OuterHeight(FrameworkElement element) => element.ActualHeight + element.Margin.Top + element.Margin.Bottom;
        var minimum = Math.Ceiling(OuterHeight(BodyHeader) + OuterHeight(SourceCard) + OuterHeight(DestinationCard) +
            OuterHeight(RestoreOptions) + MappingTabs.MinHeight);
        if (Math.Abs(BodyLayout.MinHeight - minimum) > .5) BodyLayout.MinHeight = minimum;
    }

    private void BundleChanged(object sender, TextChangedEventArgs e) => InvalidateBundle();
    private void PasswordChanged(object sender, RoutedEventArgs e) => InvalidateBundle();
    private void InvalidateBundle()
    {
        if (MappingsGrid is null || _operation is not null) return;
        _manifest = null; _mappings.Clear(); _applications.Clear(); _mappingSignature = "";
        ClearRestoreReport();
        if (ClosedApplications is not null) ClosedApplications.IsChecked = false;
        RefreshReady();
    }

    private void DestinationChanged(object sender, TextChangedEventArgs e) { ResetConfirmation(); RefreshReady(); }
    private void DestinationOptionChanged(object sender, RoutedEventArgs e)
    {
        if (ModeHint is not null)
        {
            var environment = EnvironmentMode.IsChecked == true;
            TargetRootLabel.Text = environment ? "未匹配资料与恢复日志" : "资料提取根目录";
            ModeHint.Text = environment ? "安装目录和用户配置分别定位；未备份的配置无法补回。程序列表登记不替代官方安装。" : "仅把备份内容提取到新目录；不登记程序或创建开始菜单入口。";
            if (IntegrationOptions is not null) IntegrationOptions.IsEnabled = environment;
        }
        ResetConfirmation();
        RefreshReady();
    }
    private void ReadyChanged(object sender, RoutedEventArgs e) => RefreshReady();
    private void RestoreChoiceChanged(object sender, RoutedEventArgs e) { ResetConfirmation(); RefreshReady(); }

    private void ResetConfirmation()
    {
        if (_operation is null && ClosedApplications is not null) ClosedApplications.IsChecked = false;
    }

    private void ResultTextChanged(object sender, TextChangedEventArgs e)
    {
        if (OperationSummary is null || ResultText is null) return;
        var summary = ResultText.Text.Split('\n', 2)[0].Trim();
        OperationSummary.Text = summary.Length == 0 ? "校验与恢复记录" : summary;
        OperationSummary.ToolTip = summary;
    }

    private void RefreshReady()
    {
        if (StartButton is null || MapButton is null || CurrentUserLocations is null || TargetRoot is null || ClosedApplications is null) return;
        MapButton.IsEnabled = _manifest is not null && _operation is null;
        MatchButton.IsEnabled = _manifest is not null && _operation is null && EnvironmentMode.IsChecked == true;
        ChooseInstallButton.IsEnabled = MatchButton.IsEnabled && ApplicationsGrid.SelectedItem is EnvironmentApplicationItem;
        var requiresAdministrator = !_isAdministrator && _mappings.Any(RequiresAdministrator);
        AdministratorNotice.Visibility = requiresAdministrator ? Visibility.Visible : Visibility.Collapsed;
        StartButton.IsEnabled = _manifest is not null && _operation is null && _mappings.Count > 0 &&
            _mappingSignature == CurrentSignature && ClosedApplications.IsChecked == true &&
            !requiresAdministrator &&
            (EnvironmentMode.IsChecked != true || _applications.All(item => item.ProgramRoots == 0 || item.MatchKind != InstallationMatchKind.NeedsSelection));
        if (ReadyHint is not null)
            ReadyHint.Text = _operation is not null ? "操作进行中，可从左侧取消。" : _manifest is null ? "先在上方校验备份。" :
                requiresAdministrator ? "先处理管理员权限提示。" : _mappingSignature != CurrentSignature ? "目标已更改，请先更新恢复目标。" :
                ClosedApplications.IsChecked != true ? "请先完成上方的恢复确认。" : StartButton.IsEnabled ? "已确认，可以开始恢复。" : "请先为待处理的软件选择安装目录。";
    }

    private bool RequiresAdministrator(RestoreMappingItem item)
    {
        if (item.ApplyRegistry) return item.TargetPath.StartsWith("HKLM\\", StringComparison.OrdinalIgnoreCase) || item.TargetPath.StartsWith("HKEY_LOCAL_MACHINE\\", StringComparison.OrdinalIgnoreCase);
        try { return PathPolicy.IsLocalAbsolute(item.TargetPath) && _paths.Roots.Any(pair => pair.Key is "ProgramFiles" or "ProgramFilesX86" && PathPolicy.IsWithin(item.TargetPath, pair.Value)); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException) { return false; }
    }

    private void ChooseBundle_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择 Arca 压缩备份文件", Filter = "Arca 备份文件 (*.arca)|*.arca|所有文件 (*.*)|*.*",
                CheckFileExists = true, Multiselect = false
            };
            if (dialog.ShowDialog(this) == true) BundlePath.Text = dialog.FileName;
        }
        catch (Exception ex) { ResultText.Text = $"无法选择数据包：{ex.Message}"; }
    }

    private void ChooseLegacyBundle_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFolderDialog { Title = "选择旧版 Arca 目录包（包含 bundle.json）" };
            if (dialog.ShowDialog(this) == true) BundlePath.Text = dialog.FolderName;
        }
        catch (Exception ex) { ResultText.Text = $"无法选择旧版目录包：{ex.Message}"; }
    }

    private void ChooseTarget_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFolderDialog { Title = "选择恢复根目录" };
            if (dialog.ShowDialog(this) == true) TargetRoot.Text = dialog.FolderName;
        }
        catch (Exception ex) { ResultText.Text = $"无法选择恢复目录：{ex.Message}"; }
    }

    private CancellationToken StartOperation(string cancelLabel = "取消当前操作")
    {
        ClearRestoreReport();
        _operation = new CancellationTokenSource();
        BundlePanel.IsEnabled = false; DestinationPanel.IsEnabled = false;
        MappingTabs.IsEnabled = false; RestoreOptions.IsEnabled = false;
        KeepExisting.IsEnabled = false; ReplaceExisting.IsEnabled = false;
        AllowMachineRegistry.IsEnabled = false; ClosedApplications.IsEnabled = false;
        StartButton.IsEnabled = false; CancelButton.Content = cancelLabel;
        CancelButton.ToolTip = "请求取消当前操作；已写入内容和恢复日志会保留。";
        ReadyHint.Text = "操作进行中，可从左侧取消。";
        TransferProgressBar.Visibility = Visibility.Visible;
        return _operation.Token;
    }

    private void EndOperation()
    {
        _progress?.Dispose(); _progress = null;
        _operation?.Dispose(); _operation = null;
        BundlePanel.IsEnabled = true; DestinationPanel.IsEnabled = true;
        MappingTabs.IsEnabled = true; RestoreOptions.IsEnabled = true;
        KeepExisting.IsEnabled = true; ReplaceExisting.IsEnabled = true;
        AllowMachineRegistry.IsEnabled = true; ClosedApplications.IsEnabled = true;
        CancelButton.Content = "← 返回主界面"; CancelButton.IsEnabled = true;
        CancelButton.ToolTip = "关闭此恢复窗口，返回 Arca 主界面。";
        TransferProgressBar.Visibility = Visibility.Collapsed;
        RefreshReady();
    }

    private IProgress<TransferProgress> CreateProgress()
    {
        var operation = _operation;
        _progress?.Dispose();
        return _progress = new CoalescedTransferProgress(Dispatcher, value =>
        {
            if (operation is null || !ReferenceEquals(_operation, operation) || operation.IsCancellationRequested) return;
            ResultText.Text = $"{value.Stage}\n{value.CurrentItem}\n已处理 {value.FilesCompleted:N0} 个文件 · {SizeEstimate.FormatBytes(value.BytesCompleted)}";
        });
    }

    private static string DescribeBundle(BackupManifest manifest)
    {
        var output = new StringBuilder($"数据包校验通过：{manifest.Applications.Count} 个软件，{manifest.Files.Count:N0} 条文件与目录记录。\n");
        output.AppendLine(manifest.CaptureComplete ? "已选备份范围完整。" : "该数据包标记为不完整，只能恢复已经保存的内容。");
        foreach (var issue in manifest.Issues)
            output.AppendLine($"[{issue.Code}] {issue.Path}\n{issue.Message}");
        output.AppendLine("请检查目标路径。更换目标根目录或恢复模式后，需要重新生成映射。");
        return output.ToString();
    }

    private async void Load_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is not null) return;
        _manifest = null; _mappings.Clear(); _applications.Clear(); _mappingSignature = "";
        ResetConfirmation();
        ResultDetails.IsExpanded = false;
        var token = StartOperation("取消校验");
        try
        {
            ResultText.Text = "正在读取并校验数据包，此时不会写入恢复目标…";
            using var bundle = await BundleStore.OpenAsync(BundlePath.Text.Trim(), BundlePassword.Password.Length == 0 ? null : BundlePassword.Password, token);
            await BundleStore.VerifyAsync(bundle, CreateProgress(), token);
            token.ThrowIfCancellationRequested();
            _manifest = bundle.Manifest;
            if (_targetInstalledApps is null)
                _targetInstalledApps = await Task.Run(() => InstalledAppsReader.Read(_inventoryWarnings, token), token);
            BuildMappings();
            ResultText.Text = DescribeBundle(_manifest) + string.Join("\n", _applications.SelectMany(item => item.Requirements));
        }
        catch (OperationCanceledException) { ResultText.Text = "校验已取消，未执行恢复。"; }
        catch (Exception ex) { _manifest = null; _mappings.Clear(); ResultText.Text = $"无法校验数据包：{ex.Message}\n未执行恢复。"; ResultDetails.IsExpanded = true; }
        finally { EndOperation(); }
    }

    private void Map_Click(object sender, RoutedEventArgs e)
    {
        try { ResetConfirmation(); BuildMappings(); ResultText.Text = "已更新恢复目标。请重新核对目录与覆盖方式，再完成底部确认。"; }
        catch (Exception ex) { ResultText.Text = $"无法生成映射：{ex.Message}"; }
        RefreshReady();
    }

    private void BuildMappings()
    {
        if (_manifest is null) return;
        if (!PathPolicy.IsLocalAbsolute(TargetRoot.Text.Trim())) throw new ArgumentException("恢复根目录需要使用本地绝对路径。");
        var environment = EnvironmentMode.IsChecked == true;
        var overrides = _applications.Where(item => item.IsEdited && !string.IsNullOrWhiteSpace(item.TargetInstallLocation))
            .ToDictionary(item => item.ApplicationId, item => item.TargetInstallLocation.Trim());
        var plan = environment ? EnvironmentRestorePlanner.CreatePlan(_manifest, TargetRoot.Text.Trim(), _targetInstalledApps ?? [], installOverrides: overrides,
            restoreApplicationRegistry: RestoreApplicationRegistry.IsChecked == true, allowMachineRegistry: AllowMachineRegistry.IsChecked == true) : null;
        var mappings = plan?.Mappings ?? RestorePlanner.CreateMappings(_manifest, TargetRoot.Text.Trim(), CurrentUserLocations.IsChecked == true);
        var selected = (ApplicationsGrid.SelectedItem as EnvironmentApplicationItem)?.ApplicationId;
        _buildingMappings = true;
        try
        {
            _applications.Clear();
            foreach (var application in plan?.Applications ?? [])
            {
                var item = new EnvironmentApplicationItem(application);
                item.PropertyChanged += (_, _) => { if (!_buildingMappings) { ResetConfirmation(); RefreshReady(); } };
                _applications.Add(item);
            }
        }
        finally { _buildingMappings = false; }
        _mappings.Clear();
        foreach (var mapping in mappings)
        {
            var root = _manifest.Roots.Single(item => item.Id == mapping.RootId);
            var application = _manifest.Applications.FirstOrDefault(item => item.Application.Id == root.ApplicationId);
            var detail = plan?.Details.First(item => item.RootId == root.Id);
            var item = new RestoreMappingItem(mapping, root, application?.Application.Name ?? root.ApplicationId,
                (detail?.Reason ?? "提取到所选新目录。") + (detail?.RequiresAdministrator == true ? " 此位置通常需要管理员权限。" : ""));
            item.PropertyChanged += (_, _) => { ResetConfirmation(); RefreshReady(); };
            _mappings.Add(item);
        }
        ApplicationsGrid.SelectedItem = _applications.FirstOrDefault(item => item.ApplicationId == selected) ?? _applications.FirstOrDefault();
        InventoryStatus.Text = environment ? $"本机 {_targetInstalledApps?.Count ?? 0} 条安装记录 · {_applications.Count(item => item.MatchKind == InstallationMatchKind.NeedsSelection && item.ProgramRoots > 0)} 个目录待选择" : "资料提取模式；查看‘文件与注册表目标’。";
        if (!environment) MappingTabs.SelectedIndex = 1;
        _mappingSignature = CurrentSignature;
        RefreshReady();
    }

    private void ApplicationSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ApplicationRequirements is null) return;
        ApplicationRequirements.Text = ApplicationsGrid.SelectedItem is EnvironmentApplicationItem item
            ? string.Join("\n", item.Requirements.Concat(_inventoryWarnings)) : "选择软件查看恢复条件。";
        RefreshReady();
    }

    private void ChooseInstall_Click(object sender, RoutedEventArgs e)
    {
        if (ApplicationsGrid.SelectedItem is not EnvironmentApplicationItem item) return;
        try
        {
            var dialog = new OpenFolderDialog { Title = "选择“" + item.Name + "”的目标安装目录" };
            if (dialog.ShowDialog(this) != true) return;
            item.TargetInstallLocation = dialog.FolderName; BuildMappings();
        }
        catch (Exception exception) { ResultText.Text = "无法选择安装目录：" + exception.Message; }
    }

    private async void Match_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _manifest is null) return;
        ResetConfirmation();
        var token = StartOperation("取消匹配");
        try
        {
            _inventoryWarnings.Clear();
            _targetInstalledApps = await Task.Run(() => InstalledAppsReader.Read(_inventoryWarnings, token), token);
            foreach (var item in _applications) item.IsEdited = false;
            BuildMappings(); ResultText.Text = "已重新扫描本机安装记录；请核对版本和目标位置。";
        }
        catch (Exception exception) { ResultText.Text = "匹配未完成：" + exception.Message; }
        finally { EndOperation(); }
    }

    private void Elevate_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is not null) return;
        try
        {
            var executable = Environment.ProcessPath ?? throw new InvalidOperationException("无法确定当前程序入口。");
            if (!Path.GetFileNameWithoutExtension(executable).Equals("Arca", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请从发行包的 Arca.exe 启动，再选择管理员重开。");
            var start = new ProcessStartInfo(executable) { UseShellExecute = true, Verb = "runas" };
            if (!string.IsNullOrWhiteSpace(BundlePath.Text)) { start.ArgumentList.Add("--restore-bundle"); start.ArgumentList.Add(BundlePath.Text.Trim()); }
            using var process = Process.Start(start) ?? throw new InvalidOperationException("管理员实例未启动。");
            Application.Current.Shutdown();
        }
        catch (Exception exception) { ResultText.Text = "未以管理员身份重开：" + exception.Message; }
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _manifest is null || _mappingSignature != CurrentSignature || ClosedApplications.IsChecked != true) return;
        if (!MappingsGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !MappingsGrid.CommitEdit(DataGridEditingUnit.Row, true))
        {
            ResultText.Text = "目标路径仍有未完成的编辑，请修正后再开始恢复。";
            return;
        }
        if (!ApplicationsGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !ApplicationsGrid.CommitEdit(DataGridEditingUnit.Row, true) || _mappingSignature != CurrentSignature || !StartButton.IsEnabled)
        { ResultText.Text = "安装目录已更改，请先更新恢复目标，并为待选择的软件指定目录。"; return; }
        var token = StartOperation("停止恢复");
        try
        {
            var journal = Path.Combine(Path.GetFullPath(TargetRoot.Text.Trim()), $"Arca-RestoreJournal-{Guid.NewGuid():N}");
            var result = await new RestoreEngine().RestoreAsync(new RestoreRequest
            {
                BundleDirectory = BundlePath.Text.Trim(), Password = BundlePassword.Password.Length == 0 ? null : BundlePassword.Password,
                Mappings = _mappings.Select(item => new RestoreMapping(item.RootId, item.TargetPath.Trim(), item.ApplyRegistry)).ToList(),
                ConflictPolicy = ReplaceExisting.IsChecked == true ? RestoreConflictPolicy.ReplaceWithRollback : RestoreConflictPolicy.KeepExisting,
                AllowMachineRegistry = AllowMachineRegistry.IsChecked == true, JournalDirectory = journal, ApplicationsClosed = true,
                RemapRegistryPaths = EnvironmentMode.IsChecked == true,
                WindowsIntegration = EnvironmentMode.IsChecked == true ? new WindowsIntegrationOptions
                { CreateStartMenu = CreateStartMenu.IsChecked == true, RegisterApplications = RegisterApplications.IsChecked == true } : null
            }, CreateProgress(), token);
            ShowRestoreReport(result);
        }
        catch (OperationCanceledException) { SetRestoreReport("恢复已取消。请检查恢复日志与已写入项目；保留原数据包和覆盖前副本。", ""); }
        catch (Exception ex) { SetRestoreReport($"恢复未完成：{ex.Message}\n类型：{ex.GetType().Name} · HResult：0x{ex.HResult:X8}\n请保留数据包与恢复日志，检查目标内容后重试。", ""); }
        finally { EndOperation(); }
    }

    private void ShowRestoreReport(RestoreResult result)
    {
        var output = new StringBuilder(result.Completed ? "已选内容恢复完成。" : "恢复未完全完成，请先处理下方问题。");
        output.AppendLine().AppendLine($"已恢复 {result.RestoredFiles:N0} 个文件 · {SizeEstimate.FormatBytes(result.BytesRestored)}");
        if (EnvironmentMode.IsChecked == true)
        {
            var menus = result.Issues.Count(issue => issue.Code == "StartMenuReady");
            var registrations = result.Issues.Count(issue => issue.Code is "ApplicationRegistrationCreated" or "InstalledRegistrationKept");
            var registrationVerified = result.Issues.Count(issue => issue.Code == "ApplicationRegistrationVerified");
            var appPaths = result.Issues.Count(issue => issue.Code is "AppPathCreated" or "AppPathKept");
            var appPathsVerified = result.Issues.Count(issue => issue.Code == "AppPathVerified");
            var registryVerified = result.Issues.Count(issue => issue.Code == "RegistryRestoreVerified");
            output.AppendLine("开始菜单：" + (CreateStartMenu.IsChecked == true ? $"{menus} 个软件的入口已处理" : "未选择") +
                "；程序列表：" + (RegisterApplications.IsChecked == true ? $"{registrations} 个软件已登记或保留现有登记" : "未选择") + "。");
            if (RegisterApplications.IsChecked == true) output.AppendLine($"App Paths：{appPaths} 个程序入口已登记或核对保留。");
            if (RegisterApplications.IsChecked == true && (registrationVerified > 0 || appPathsVerified > 0))
                output.AppendLine($"写入后核对：程序列表 {registrationVerified} 项 · App Paths {appPathsVerified} 项。");
            if (RestoreApplicationRegistry.IsChecked == true && registryVerified > 0)
                output.AppendLine($"注册表写入后核对：{registryVerified} 个应用设置分支。");
        }
        output.AppendLine(string.IsNullOrWhiteSpace(result.JournalPath) ? "尚未创建恢复日志；可保存本报告查看写入前检查结果。" : $"日志：{result.JournalPath}");
        var errors = result.Issues.Where(issue => issue.Level == TransferIssueLevel.Error).ToList();
        if (errors.Count > 0)
        {
            output.AppendLine().AppendLine($"需要处理的问题（{errors.Count} 项）");
            foreach (var issue in errors) output.AppendLine($"[{issue.Code}] {issue.Path}\n{issue.Message}");
        }
        if (result.RollbackLocations.Count > 0) output.AppendLine("覆盖前副本：\n" + string.Join("\n", result.RollbackLocations));
        var notices = result.Issues.Where(issue => issue.Level != TransferIssueLevel.Error).ToList();
        if (notices.Count > 0)
        {
            output.AppendLine().AppendLine("处理记录与说明");
            foreach (var issue in notices) output.AppendLine($"[{issue.Code}] {issue.Path}\n{issue.Message}");
        }
        output.AppendLine().AppendLine(result.Completed
            ? "已选文件与入口处理完成。请实际启动软件，打开原有资料并核对设置；服务、驱动、MSI 和 COM 依赖仍需匹配版本的官方安装器。"
            : "本次恢复尚未完成。请先处理上述错误，再重试恢复；不能仅凭已复制的文件判断软件可用。");
        SetRestoreReport(output.ToString(), result.JournalPath);
    }

    private void ClearRestoreReport()
    {
        _restoreReport = ""; _journalPath = "";
        if (ReportActions is not null) ReportActions.Visibility = Visibility.Collapsed;
        if (RollbackButton is not null) RollbackButton.IsEnabled = false;
    }

    private void SetRestoreReport(string text, string journalPath)
    {
        _journalPath = journalPath;
        var version = typeof(RestoreWindow).Assembly.GetName().Version;
        _restoreReport = $"栖迁 Arca {version?.ToString(3)} · 恢复报告\n生成时间：{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\n\n" + text;
        ResultText.Text = text;
        ReportActions.Visibility = Visibility.Visible;
        OpenJournalButton.IsEnabled = !string.IsNullOrWhiteSpace(journalPath) && File.Exists(journalPath);
        RollbackButton.IsEnabled = OpenJournalButton.IsEnabled;
        ResultDetails.IsExpanded = true;
        ClosedApplications.IsChecked = false;
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        try { if (_restoreReport.Length > 0) Clipboard.SetText(_restoreReport); }
        catch (Exception ex) { MessageBox.Show(this, "无法复制报告：" + ex.Message, "恢复报告", MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    private void ViewReport_Click(object sender, RoutedEventArgs e)
    {
        if (_restoreReport.Length > 0) new RestoreReportWindow(_restoreReport) { Owner = this }.ShowDialog();
    }

    private void SaveReport_Click(object sender, RoutedEventArgs e)
    {
        if (_restoreReport.Length == 0) return;
        try
        {
            var dialog = new SaveFileDialog { Title = "保存本次恢复报告", Filter = "文本报告 (*.txt)|*.txt",
                FileName = $"Arca-RestoreReport-{DateTime.Now:yyyyMMdd-HHmmss}.txt", DefaultExt = ".txt", AddExtension = true, OverwritePrompt = true };
            if (dialog.ShowDialog(this) == true) File.WriteAllText(dialog.FileName, _restoreReport, new UTF8Encoding(true));
        }
        catch (Exception ex) { MessageBox.Show(this, "无法保存报告：" + ex.Message, "恢复报告", MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    private void OpenJournal_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_journalPath) || !File.Exists(_journalPath)) throw new IOException("本次恢复日志不存在或已被移动，可先保存文本报告。");
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            start.ArgumentList.Add(Path.GetDirectoryName(Path.GetFullPath(_journalPath))!);
            using var process = Process.Start(start);
        }
        catch (Exception ex) { MessageBox.Show(this, "无法打开日志目录：" + ex.Message, "恢复报告", MessageBoxButton.OK, MessageBoxImage.Information); }
    }

    private async void Rollback_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || string.IsNullOrWhiteSpace(_journalPath) || !File.Exists(_journalPath)) return;
        var journalPath = _journalPath;
        var token = StartOperation("正在检查并撤销本次恢复");
        try
        {
            var result = await RestoreRollback.RollbackAsync(journalPath, token);
            var output = new StringBuilder(result.Completed ? "本次恢复已撤销。" : "撤销未完全完成，请处理下列问题。");
            output.AppendLine().AppendLine($"已回滚 {result.FilesRolledBack:N0} 个项目");
            output.AppendLine($"原恢复日志：{journalPath}");
            output.AppendLine($"回滚结果：{result.JournalPath}");
            foreach (var issue in result.Issues) output.AppendLine($"[{issue.Code}] {issue.Path}\n{issue.Message}");
            output.AppendLine(result.Completed
                ? "目标文件已恢复到本次操作前的状态。请重新核对资料和软件设置。"
                : "发生冲突的目标保持原样，请根据报告逐项核对；已经成功回滚的项目已写入结果日志。");
            SetRestoreReport(output.ToString(), journalPath);
        }
        catch (OperationCanceledException) { SetRestoreReport("撤销已取消。已处理项目和结果日志会保留，请重新核对目标。", journalPath); }
        catch (Exception exception) { SetRestoreReport($"撤销未完成：{exception.Message}\n类型：{exception.GetType().Name} · HResult：0x{exception.HResult:X8}", journalPath); }
        finally { EndOperation(); }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is null) Close();
        else { _operation.Cancel(); CancelButton.IsEnabled = false; ResultText.Text = "正在取消，等待当前项目处理结束…"; }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_operation is null) { _progress?.Dispose(); _progress = null; return; }
        e.Cancel = true; _operation.Cancel(); ResultText.Text = "正在取消，结束后可关闭窗口。";
    }
}

public sealed class RestoreMappingItem : ObservableObject
{
    private string _targetPath;
    private bool _applyRegistry;
    private string _exportPath;
    private string _registryPath;
    public RestoreMappingItem(RestoreMapping mapping, BackupRoot root, string applicationName, string mappingReason = "")
    {
        MappingReason = mappingReason;
        RootId = root.Id; Label = applicationName + " · " + root.Source.Label; SourcePath = root.Source.Path;
        _targetPath = mapping.TargetPath; _exportPath = mapping.TargetPath; _registryPath = root.Source.Path;
        _applyRegistry = mapping.ApplyRegistry; CanApplyRegistry = root.Source.Kind == AssociationKind.Registry;
    }
    public string RootId { get; }
    public string MappingReason { get; }
    public string Label { get; }
    public string SourcePath { get; }
    public bool CanApplyRegistry { get; }
    public string TargetPath { get => _targetPath; set => Set(ref _targetPath, value); }
    public bool ApplyRegistry
    {
        get => _applyRegistry;
        set
        {
            if (!CanApplyRegistry || _applyRegistry == value) return;
            if (_applyRegistry) _registryPath = TargetPath;
            else _exportPath = TargetPath;
            Set(ref _applyRegistry, value);
            TargetPath = value ? _registryPath : _exportPath;
        }
    }
}

public sealed class EnvironmentApplicationItem(EnvironmentApplicationPlan plan) : ObservableObject
{
    private string _targetInstallLocation = plan.TargetInstallLocation;
    public string ApplicationId => plan.ApplicationId;
    public string Name => plan.Name;
    public int ProgramRoots => plan.ProgramRoots;
    public InstallationMatchKind MatchKind => plan.MatchKind;
    public string MatchReason => plan.MatchReason;
    public string MatchLabel => plan.MatchKind switch
    { InstallationMatchKind.Installed => "已匹配本机安装", InstallationMatchKind.Manual => "已手动指定", InstallationMatchKind.StandardLocation => "建议安装位置", _ => "需要选择目录" };
    public string ScopeSummary => $"程序 {plan.ProgramRoots} · 配置 {plan.ConfigurationRoots} · 注册表 {plan.RegistryRoots}" +
        (plan.ProgramRoots > 0 && plan.ConfigurationRoots == 0 && plan.RegistryRoots == 0 ? " · 仅程序目录" : "");
    public List<string> Requirements => plan.Requirements;
    public bool IsEdited { get; set; }
    public string TargetInstallLocation
    {
        get => _targetInstallLocation;
        set { IsEdited = true; Set(ref _targetInstallLocation, value); }
    }
}
