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
    private bool _mappedSoftwareMode;
    private readonly PathPolicy _paths = new();
    private readonly bool _isAdministrator = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    private bool _compactLayout;
    private BackupManifest? _manifest;
    private CancellationTokenSource? _operation;
    private CoalescedTransferProgress? _progress;
    private string _mappingSignature = "";
    private string _restoreReport = "";
    private string _journalPath = "";
    private bool _hasPrograms;
    private bool _hasRegistry;
    private bool _hasMachineRegistry;
    private string _verifiedSummary = "";
    private string _verificationError = "";
    private RestoreMappingItem? _registryConflict;

    public RestoreWindow(IReadOnlyList<InstalledApp>? targetInstalledApps = null)
    {
        _targetInstalledApps = targetInstalledApps;
        InitializeComponent();
        App.FitToWorkArea(this);
        MappingsGrid.ItemsSource = _mappings;
        ApplicationsGrid.ItemsSource = _applications;
        TargetRoot.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), $"Arca-Recovery-{DateTime.Now:yyyyMMdd-HHmmss}");
    }

    private bool SoftwareMode => EnvironmentMode.IsChecked == true;
    private bool WriteAppSettings => SoftwareMode && RestoreApplicationRegistry.IsChecked == true;
    private bool WriteMachineSettings => WriteAppSettings && AllowMachineRegistry.IsChecked == true;

    private string CurrentSignature => TargetRoot.Text.Trim() + "|" +
        SoftwareMode + "|" + WriteAppSettings + "|" + WriteMachineSettings + "|" +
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
        MappingTabs.MinHeight = !SoftwareMode ? 170 : RequirementsExpander.IsExpanded ? 340 : 260;
        static double OuterHeight(FrameworkElement element) => element.ActualHeight + element.Margin.Top + element.Margin.Bottom;
        var minimum = Math.Ceiling(OuterHeight(BodyHeader) + OuterHeight(SourceCard) + OuterHeight(DestinationCard) +
            OuterHeight(RestoreOptions) + (MappingTabs.Visibility == Visibility.Visible ? MappingTabs.MinHeight : 160));
        if (Math.Abs(BodyLayout.MinHeight - minimum) > .5) BodyLayout.MinHeight = minimum;
    }

    private void BundleChanged(object sender, TextChangedEventArgs e)
    {
        if (_operation is not null) return;
        if (ExtractionMode is not null) ExtractionMode.IsChecked = true;
        BundlePassword?.Clear();
        InvalidateBundle();
    }

    private void PasswordChanged(object sender, RoutedEventArgs e) => InvalidateBundle();

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Effects = _operation is null && BackupDrop.GetPath(e) is not null ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (_operation is not null || BackupDrop.GetPath(e) is not { } path) return;
        BundlePath.Text = path;
        BodyScroll.ScrollToTop();
        LoadButton.Focus();
    }

    private void InvalidateBundle()
    {
        if (MappingsGrid is null || _operation is not null) return;
        _manifest = null;
        // Opt-in choices and an overwrite request are valid only for the reviewed archive.
        CreateStartMenu.IsChecked = false;
        RegisterApplications.IsChecked = false;
        RestoreApplicationRegistry.IsChecked = false;
        AllowMachineRegistry.IsChecked = false;
        KeepExisting.IsChecked = true;
        _verifiedSummary = "";
        _verificationError = "";
        _mappedSoftwareMode = false;
        _hasPrograms = _hasRegistry = _hasMachineRegistry = false;
        _mappingSignature = "";
        _mappings.Clear();
        _applications.Clear();
        ClearRestoreReport();
        ResetConfirmation();
        ResultDetails.IsExpanded = false;
        ResultText.Text = string.IsNullOrWhiteSpace(BundlePath.Text)
            ? "请选择备份文件。" : "请校验当前备份，再确认恢复位置。";
        RefreshReady();
    }

    private void DestinationChanged(object sender, TextChangedEventArgs e)
    {
        ResetConfirmation();
        RefreshReady();
    }

    private void DestinationOptionChanged(object sender, RoutedEventArgs e)
    {
        if (ModeHint is null || StartButton is null) return;
        if (!WriteAppSettings) AllowMachineRegistry.IsChecked = false;
        if (sender == EnvironmentMode && SoftwareMode) MappingTabs.SelectedIndex = 0;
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
        if (StartButton is null || ReadyHint is null || _buildingMappings) return;
        var idle = _operation is null;
        var verified = _manifest is not null;
        var showMappings = verified || _restoreReport.Length > 0;
        var environment = SoftwareMode;
        var current = verified && _mappingSignature == CurrentSignature;
        var pending = environment && _applications.Any(item =>
            item.ProgramRoots > 0 && item.MatchKind == InstallationMatchKind.NeedsSelection);
        var requiresAdministrator = current && !_isAdministrator && _mappings.Any(RequiresAdministrator);
        var selectedSource = !string.IsNullOrWhiteSpace(BundlePath.Text);

        LoadButton.IsEnabled = idle && selectedSource;
        BeforeVerification.Visibility = showMappings ? Visibility.Collapsed : Visibility.Visible;
        DestinationCard.Visibility = showMappings || selectedSource ? Visibility.Visible : Visibility.Collapsed;
        var failed = _verificationError.Length > 0;
        BeforeTitle.Text = failed ? "未能载入备份" : selectedSource ? "准备校验备份" : "选择一个备份文件";
        BeforeHint.Text = failed ? _verificationError : selectedSource
            ? "有密码时请先填写，再点击“校验备份”。" : "将单个 .arca 文件拖入窗口，或点击上方的选择按钮。";
        BeforeHint.SetResourceReference(TextBlock.ForegroundProperty, failed ? "ProblemInk" : "Muted");
        BeforeHint.ToolTip = failed ? _verificationError : null;
        if (idle)
        {
            PackageStatus.Text = verified ? _verifiedSummary : failed ? "载入失败" : selectedSource ? "等待校验" : "等待选择备份";
            PackageStatus.SetResourceReference(TextBlock.ForegroundProperty, failed ? "ProblemInk" :
                _manifest is { CaptureComplete: false } ? "WarningInk" : "AccentInk");
        }
        TargetRootLabel.Text = environment ? "日志与未匹配资料" : "文件提取目录";
        ModeHint.Text = environment
            ? "按位置恢复。请先安装需要授权或系统组件的软件。"
            : "文件保存到所选目录，注册表导出为 JSON。";
        ConfirmationText.Text = environment
            ? "我有权恢复这些内容，已关闭相关软件并核对写入位置和覆盖方式。"
            : "我有权提取这些文件，已核对目录和覆盖方式。";
        StartButton.Content = environment ? "开始恢复" : "开始提取";
        MappingTabs.Visibility = showMappings ? Visibility.Visible : Visibility.Collapsed;
        WriteOptions.Visibility = showMappings ? Visibility.Visible : Visibility.Collapsed;
        ApplicationsTab.Visibility = environment ? Visibility.Visible : Visibility.Collapsed;
        if (!environment) MappingTabs.SelectedIndex = 1;
        else if (MappingTabs.SelectedIndex < 0 || !_mappedSoftwareMode) MappingTabs.SelectedIndex = 0;
        MapButton.IsEnabled = verified && idle;
        MatchButton.IsEnabled = verified && idle && environment;
        ChooseInstallButton.IsEnabled = MatchButton.IsEnabled && ApplicationsGrid.SelectedItem is EnvironmentApplicationItem { ProgramRoots: > 0 };
        MappingsGrid.IsEnabled = current;
        CreateStartMenu.Visibility = RegisterApplications.Visibility = _hasPrograms ? Visibility.Visible : Visibility.Collapsed;
        RestoreApplicationRegistry.Visibility = _hasRegistry ? Visibility.Visible : Visibility.Collapsed;
        AllowMachineRegistry.Visibility = _hasMachineRegistry ? Visibility.Visible : Visibility.Collapsed;
        IntegrationOptions.Visibility = environment && (_hasPrograms || _hasRegistry) ? Visibility.Visible : Visibility.Collapsed;
        RestoreApplicationRegistry.IsEnabled = _hasRegistry;
        AllowMachineRegistry.IsEnabled = idle && WriteAppSettings && _hasMachineRegistry;
        AdministratorNotice.Visibility = requiresAdministrator ? Visibility.Visible : Visibility.Collapsed;

        var registryCount = _mappings.Count(item => item.IsRegistry);
        var writeCount = _mappings.Count(item => item.ApplyRegistry);
        RegistrySummary.Text = !current || registryCount == 0 ? "" : $"写入 {writeCount} 项 · 导出 {registryCount - writeCount} 项";
        var hasInvalidTarget = current && _mappings.Any(item => !ValidDestination(item));
        _registryConflict = current && !hasInvalidTarget && writeCount > 1 ? FindRegistryConflict() : null;
        ReviewConflict.Visibility = _registryConflict is null ? Visibility.Collapsed : Visibility.Visible;
        var reason = !idle ? "正在处理，可从左侧取消。" :
            !verified ? "请先校验备份。" :
            !current ? "目标已更改，请点击“更新恢复目标”。" :
            _mappings.Count == 0 ? "备份中没有可恢复的位置。" :
            pending ? "请给待选择的软件指定安装目录。" :
            hasInvalidTarget ? (environment ? "请检查文件与注册表目标。" : "所有文件必须放在提取目录内。") :
            _registryConflict is not null ? "注册表位置重叠，请定位重复设置并取消其中一项的写入。" :
            requiresAdministrator ? "请更改目标或以管理员身份重开。" : "";
        ClosedApplications.IsEnabled = reason.Length == 0;
        StartButton.IsEnabled = reason.Length == 0 && ClosedApplications.IsChecked == true;
        ReadyHint.Text = reason.Length > 0 ? reason :
            ClosedApplications.IsChecked != true ? "核对上方内容后，请勾选确认。" :
            environment ? "可以开始恢复。" : "可以开始提取。";
        UpdateBodyHeight();
    }

    private RestoreMappingItem? FindRegistryConflict()
    {
        var selected = new Dictionary<string, RestoreMappingItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in _mappings.Where(mapping => mapping.ApplyRegistry))
        {
            // HKCU application settings can refer to one shared branch in both views.
            string identity;
            try { identity = RegistryDataStore.CanonicalTargetIdentity(item.TargetPath.Trim(), item.RegistryView); }
            catch (ArgumentException) { return item; }
            if (!selected.TryAdd(identity, item)) return item;
        }
        foreach (var (identity, item) in selected)
        {
            for (var split = identity.LastIndexOf('\\'); split > 0; split = identity.LastIndexOf('\\', split - 1))
                if (selected.ContainsKey(identity[..split])) return item;
        }
        return null;
    }

    private void ReviewConflict_Click(object sender, RoutedEventArgs e)
    {
        if (_registryConflict is not { } item) return;
        MappingTabs.SelectedIndex = 1;
        MappingsGrid.SelectedItem = item;
        MappingsGrid.ScrollIntoView(item);
        MappingsGrid.BringIntoView();
        ResultText.Text = $"“{item.Label}”的写入位置与其他选项重叠。取消该行的“写入设置”即可改为导出 JSON。\n{item.TargetPath}";
    }

    private bool ValidDestination(RestoreMappingItem item)
    {
        var path = item.TargetPath.Trim();
        try
        {
            if (item.ApplyRegistry)
            {
                if (!WriteAppSettings || !item.CanApplyRegistry) return false;
                RegistryDataStore.ValidatePath(path, WriteMachineSettings);
                return true;
            }
            return PathPolicy.IsLocalAbsolute(path) && (SoftwareMode || PathPolicy.IsWithin(path, TargetRoot.Text.Trim()));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsMachineBranch(string path) =>
        path.StartsWith("HKLM\\", StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith("HKEY_LOCAL_MACHINE\\", StringComparison.OrdinalIgnoreCase);

    private bool RequiresAdministrator(RestoreMappingItem item)
    {
        if (item.ApplyRegistry) return IsMachineBranch(item.TargetPath.Trim());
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
        StartButton.IsEnabled = false;
        CancelButton.Content = cancelLabel;
        PackageStatus.Text = "正在处理…";
        PackageStatus.SetResourceReference(TextBlock.ForegroundProperty, "AccentInk");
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
        CancelButton.Content = "返回主界面"; CancelButton.IsEnabled = true;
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
            PackageStatus.Text = $"{value.Stage} · {value.FilesCompleted:N0} 项 · {SizeEstimate.FormatBytes(value.BytesCompleted)}";
            ResultText.Text = $"{value.Stage}\n{value.CurrentItem}\n已处理 {value.FilesCompleted:N0} 项 · {SizeEstimate.FormatBytes(value.BytesCompleted)}";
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
        InvalidateBundle();
        ResultDetails.IsExpanded = false;
        var token = StartOperation("取消校验");
        BeforeTitle.Text = "正在校验备份";
        BeforeHint.Text = "正在读取清单并核对备份中的文件。";
        try
        {
            ResultText.Text = "正在读取并校验数据包，此时不会写入恢复目标…";
            using var bundle = await BundleStore.OpenAsync(BundlePath.Text.Trim(), BundlePassword.Password.Length == 0 ? null : BundlePassword.Password, token);
            await BundleStore.VerifyAsync(bundle, CreateProgress(), token);
            token.ThrowIfCancellationRequested();
            if (SoftwareMode && _targetInstalledApps is null)
            {
                _inventoryWarnings.Clear();
                _targetInstalledApps = await Task.Run(() => InstalledAppsReader.Read(_inventoryWarnings, token), token);
            }
            token.ThrowIfCancellationRequested();
            _manifest = bundle.Manifest;
            var state = _manifest.CaptureComplete ? "校验通过" : "备份不完整";
            _verifiedSummary = $"{state} · {_manifest.Applications.Count:N0} 个软件 · {_manifest.Roots.Count:N0} 个位置";
            BuildMappings();
            ResultText.Text = DescribeBundle(_manifest) + string.Join("\n", _applications.SelectMany(item => item.Requirements).Distinct());
            ResultDetails.IsExpanded = !_manifest.CaptureComplete;
        }
        catch (OperationCanceledException) { ResultText.Text = "校验已取消，未执行恢复。"; }
        catch (Exception ex)
        {
            _manifest = null;
            _applications.Clear();
            _mappings.Clear();
            _mappingSignature = "";
            _verificationError = ex.Message;
            ResultText.Text = $"载入备份时遇到问题。{ex.Message}";
            ResultDetails.IsExpanded = true;
        }
        finally { EndOperation(); }
    }

    private void Map_Click(object sender, RoutedEventArgs e)
    {
        if (SoftwareMode && _targetInstalledApps is null && _manifest is not null)
        {
            Match_Click(sender, e);
            return;
        }
        try { ResetConfirmation(); BuildMappings(); ResultText.Text = "已更新恢复目标，请核对目录和覆盖方式。"; }
        catch (Exception ex) { ResultText.Text = $"无法生成映射：{ex.Message}"; }
        RefreshReady();
    }

    private void BuildMappings()
    {
        if (_manifest is null) return;
        if (!PathPolicy.IsLocalAbsolute(TargetRoot.Text.Trim())) throw new ArgumentException("恢复根目录需要使用本地绝对路径。");
        var environment = SoftwareMode;
        var rootPath = TargetRoot.Text.Trim();
        var overrides = _applications.Where(item => item.IsEdited && !string.IsNullOrWhiteSpace(item.TargetInstallLocation))
            .ToDictionary(item => item.ApplicationId, item => item.TargetInstallLocation.Trim());
        var plan = environment ? EnvironmentRestorePlanner.CreatePlan(_manifest, rootPath, _targetInstalledApps ?? [],
            installOverrides: overrides, restoreApplicationRegistry: WriteAppSettings, allowMachineRegistry: WriteMachineSettings) : null;
        var exports = RestorePlanner.CreateMappings(_manifest, rootPath);
        var exportPaths = exports.ToDictionary(mapping => mapping.RootId, mapping => mapping.TargetPath);
        var roots = _manifest.Roots.ToDictionary(root => root.Id);
        var apps = _manifest.Applications.ToDictionary(item => item.Application.Id);
        var details = plan?.Details.ToDictionary(item => item.RootId);
        var selected = (ApplicationsGrid.SelectedItem as EnvironmentApplicationItem)?.ApplicationId;
        var previousLocations = _mappings.ToDictionary(item => item.RootId);
        var reuseEdits = environment && _mappedSoftwareMode;
        var nextMappings = new List<RestoreMappingItem>();

        foreach (var mapping in plan?.Mappings ?? exports)
        {
            var root = roots[mapping.RootId];
            var detail = details?.GetValueOrDefault(root.Id);
            var label = apps[root.ApplicationId].Application.Name;
            var reason = detail?.Reason ?? "提取到所选目录。";
            if (detail?.RequiresAdministrator == true) reason += " 此位置通常需要管理员权限。";
            var item = new RestoreMappingItem(mapping, root, label, reason, exportPaths[root.Id],
                allowRegistry: environment && WriteAppSettings && mapping.ApplyRegistry);
            if (reuseEdits && previousLocations.TryGetValue(mapping.RootId, out var previous))
                item.KeepReviewedEdits(previous);
            item.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is nameof(RestoreMappingItem.ApplyRegistry) or nameof(RestoreMappingItem.TargetPath))
                {
                    ResetConfirmation();
                    RefreshReady();
                }
            };
            nextMappings.Add(item);
        }

        _buildingMappings = true;
        try
        {
            _applications.Clear();
            foreach (var application in plan?.Applications ?? [])
            {
                var entry = new EnvironmentApplicationItem(application);
                entry.PropertyChanged += (_, _) => { if (!_buildingMappings) { ResetConfirmation(); RefreshReady(); } };
                _applications.Add(entry);
            }
            _mappings.Clear();
            foreach (var item in nextMappings) _mappings.Add(item);
            _hasPrograms = _applications.Any(item => item.ProgramRoots > 0);
            _hasRegistry = _mappings.Any(item => item.IsRegistry);
            _hasMachineRegistry = _mappings.Any(item => item.IsRegistry && IsMachineBranch(item.SourcePath));
            ApplicationsGrid.SelectedItem = _applications.FirstOrDefault(item => item.ApplicationId == selected) ?? _applications.FirstOrDefault();
            var pending = _applications.Count(item => item.MatchKind == InstallationMatchKind.NeedsSelection && item.ProgramRoots > 0);
            InventoryStatus.Text = pending > 0 ? $"请为 {pending} 个软件选择安装目录" :
                $"已匹配 {_applications.Count(item => item.MatchKind == InstallationMatchKind.Installed)} 个本机安装 · 共 {_applications.Count} 个软件";
            if (environment != _mappedSoftwareMode || !environment) MappingTabs.SelectedIndex = environment ? 0 : 1;
            _mappedSoftwareMode = environment;
            _mappingSignature = CurrentSignature;
        }
        finally { _buildingMappings = false; }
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
        if (_mappings.Any(item => !ValidDestination(item)))
        {
            ResultText.Text = "请核对文件与注册表目标。提取的文件需保存在所选目录内。";
            ResultDetails.IsExpanded = true;
            ResetConfirmation();
            return;
        }
        var token = StartOperation(SoftwareMode ? "停止恢复" : "停止提取");
        try
        {
            var journal = Path.Combine(Path.GetFullPath(TargetRoot.Text.Trim()), $"Arca-RestoreJournal-{Guid.NewGuid():N}");
            var result = await new RestoreEngine().RestoreAsync(new RestoreRequest
            {
                BundleDirectory = BundlePath.Text.Trim(), Password = BundlePassword.Password.Length == 0 ? null : BundlePassword.Password,
                Mappings = _mappings.Select(item => new RestoreMapping(item.RootId, item.TargetPath.Trim(), item.ApplyRegistry)).ToList(),
                ConflictPolicy = ReplaceExisting.IsChecked == true ? RestoreConflictPolicy.ReplaceWithRollback : RestoreConflictPolicy.KeepExisting,
                AllowMachineRegistry = WriteMachineSettings, JournalDirectory = journal, ApplicationsClosed = true,
                RemapRegistryPaths = EnvironmentMode.IsChecked == true,
                WindowsIntegration = SoftwareMode && _hasPrograms ? new WindowsIntegrationOptions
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
        if (!SoftwareMode) output.AppendLine().Append($"提取目录：{TargetRoot.Text.Trim()}");
        output.AppendLine().AppendLine($"已恢复 {result.RestoredFiles:N0} 个文件 · {SizeEstimate.FormatBytes(result.BytesRestored)}");
        if (SoftwareMode)
        {
            var menus = result.Issues.Count(issue => issue.Code == "StartMenuReady");
            var registrations = result.Issues.Count(issue => issue.Code is "ApplicationRegistrationCreated" or "InstalledRegistrationKept");
            var registrationVerified = result.Issues.Count(issue => issue.Code == "ApplicationRegistrationVerified");
            var appPaths = result.Issues.Count(issue => issue.Code is "AppPathCreated" or "AppPathKept");
            var appPathsVerified = result.Issues.Count(issue => issue.Code == "AppPathVerified");
            var registryVerified = result.Issues.Count(issue => issue.Code == "RegistryRestoreVerified");
            output.AppendLine("开始菜单：" + (_hasPrograms && CreateStartMenu.IsChecked == true ? $"{menus} 个软件的入口已处理" : "未选择") +
                "；程序列表：" + (_hasPrograms && RegisterApplications.IsChecked == true ? $"{registrations} 个软件已登记或保留现有登记" : "未选择") + "。");
            if (_hasPrograms && RegisterApplications.IsChecked == true) output.AppendLine($"App Paths：{appPaths} 个程序入口已登记或核对保留。");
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
        if (!result.Completed)
            output.AppendLine().AppendLine("请先处理上述问题，再重试未完成的内容。");
        else if (!SoftwareMode)
            output.AppendLine().AppendLine("请在提取目录中核对文件。注册表快照已按所选范围导出为 JSON。");
        else
            output.AppendLine().AppendLine("请打开原有资料并核对设置。依赖服务、驱动、MSI 或 COM 的软件仍需使用官方安装器。");
        SetRestoreReport(output.ToString(), result.JournalPath, success: result.Completed,
            allowUndo: result.RestoredFiles > 0 || result.Issues.Any(issue => issue.Code == "RegistryRestoreVerified"));
        ResultHeadline.Text = result.Completed
            ? $"{(SoftwareMode ? "恢复" : "提取")}完成 · 写入 {result.RestoredFiles:N0} 个文件"
            : $"{errors.Count:N0} 个问题待处理 · 写入 {result.RestoredFiles:N0} 个文件";
    }

    private void ClearRestoreReport()
    {
        _restoreReport = ""; _journalPath = "";
        if (ReportActions is not null) ReportActions.Visibility = Visibility.Collapsed;
        if (RollbackButton is not null) RollbackButton.IsEnabled = false;
    }

    private void SetRestoreReport(string text, string journalPath, bool success = false, bool allowUndo = false)
    {
        _journalPath = journalPath;
        var version = typeof(RestoreWindow).Assembly.GetName().Version;
        _restoreReport = $"栖迁 Arca {version?.ToString(3)} · 恢复报告\n生成时间：{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\n\n" + text;
        ResultText.Text = text;
        ReportActions.Visibility = Visibility.Visible;
        OpenJournalButton.IsEnabled = !string.IsNullOrWhiteSpace(journalPath) && File.Exists(journalPath);
        RollbackButton.IsEnabled = allowUndo && OpenJournalButton.IsEnabled;
        ResultHeadline.Text = text.Split('\n', 2)[0].Trim();
        ResultHeadline.SetResourceReference(TextBlock.ForegroundProperty, success ? "AccentInk" : "ProblemInk");
        ResultText.ScrollToHome();
        ResultDetails.IsExpanded = true;
        ClosedApplications.IsChecked = false;
        RefreshReady();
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
        if (!RollbackButton.IsEnabled) return;
        var journalPath = _journalPath;
        const string message = "请先关闭相关软件。撤销会移除本次新建的文件，并尝试恢复覆盖前的文件与应用设置。\n\n" +
            "已修改的内容会保留。开始菜单、程序列表和 App Paths 登记仍会保留。\n\n确定撤销本次文件和设置更改吗？";
        if (MessageBox.Show(this, message, "撤销文件与设置", MessageBoxButton.YesNo,
            MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        var allowMachineRegistry = WriteMachineSettings;
        var token = StartOperation("停止撤销");
        try
        {
            var result = await Task.Run(() => RestoreRollback.RollbackAsync(journalPath, token, allowMachineRegistry), token);
            var output = new StringBuilder(result.Completed ? "已处理本次文件和设置撤销。" : "撤销未完全完成，请处理下列问题。");
            output.AppendLine().AppendLine($"已回滚 {result.FilesRolledBack:N0} 个项目");
            output.AppendLine($"原恢复日志：{journalPath}");
            output.AppendLine($"回滚结果：{result.JournalPath}");
            foreach (var issue in result.Issues) output.AppendLine($"[{issue.Code}] {issue.Path}\n{issue.Message}");
            output.AppendLine(result.Completed
                ? "请核对文件和应用设置，开始菜单与程序登记需要单独检查。"
                : "发生冲突的目标保持原样，请根据报告逐项核对；已经成功回滚的项目已写入结果日志。");
            SetRestoreReport(output.ToString(), journalPath, success: result.Completed);
        }
        catch (OperationCanceledException) { SetRestoreReport("撤销已取消。部分项目可能已经撤销，请核对目标和原恢复日志。", journalPath); }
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
    private readonly string _originalTarget;
    private readonly string _initialExport;
    private readonly string _initialRegistry;
    private readonly string _reason;
    private string _exportPath;
    private string _registryPath;
    private bool _applyRegistry;
    private bool _modeEdited;

    public RestoreMappingItem(RestoreMapping mapping, BackupRoot root, string applicationName, string mappingReason = "",
        string? exportPath = null, bool allowRegistry = true)
    {
        RootId = root.Id;
        Label = applicationName + " · " + root.Source.Label;
        SourcePath = root.Source.Path;
        IsRegistry = root.Source.Kind == AssociationKind.Registry;
        RegistryView = root.Source.RegistryView;
        CanApplyRegistry = IsRegistry && allowRegistry;
        _originalTarget = mapping.TargetPath;
        _initialExport = mapping.ApplyRegistry ? exportPath ?? "" : mapping.TargetPath;
        _initialRegistry = mapping.ApplyRegistry ? mapping.TargetPath : root.Source.Path;
        _exportPath = _initialExport;
        _registryPath = _initialRegistry;
        _applyRegistry = CanApplyRegistry && mapping.ApplyRegistry;
        _reason = mappingReason;
    }

    public string RootId { get; }
    public string Label { get; }
    public string SourcePath { get; }
    public bool IsRegistry { get; }
    public string RegistryView { get; }
    public bool CanApplyRegistry { get; }
    public string MappingReason => CanApplyRegistry
        ? ApplyRegistry ? "写入应用注册表，保留原有值类型。" : "导出 JSON 文件，供核对设置。"
        : _reason;
    public string TargetPath
    {
        get => _applyRegistry ? _registryPath : _exportPath;
        set
        {
            if (_applyRegistry) Set(ref _registryPath, value);
            else Set(ref _exportPath, value);
        }
    }

    public bool ApplyRegistry
    {
        get => _applyRegistry;
        set
        {
            if (!CanApplyRegistry || _applyRegistry == value) return;
            _modeEdited = true;
            Set(ref _applyRegistry, value);
            Raise(nameof(TargetPath));
            Raise(nameof(MappingReason));
        }
    }

    // Keep individually reviewed settings on a refresh. A new install root takes
    // precedence over file destinations derived from the previous installation.
    public void KeepReviewedEdits(RestoreMappingItem previous)
    {
        if (RootId != previous.RootId || IsRegistry != previous.IsRegistry) return;
        if (!IsRegistry && !string.Equals(_originalTarget, previous._originalTarget, StringComparison.OrdinalIgnoreCase)) return;
        if (previous._exportPath != previous._initialExport) _exportPath = previous._exportPath;
        if (CanApplyRegistry && previous._registryPath != previous._initialRegistry) _registryPath = previous._registryPath;
        if (CanApplyRegistry && previous._modeEdited) ApplyRegistry = previous.ApplyRegistry;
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
    public string MatchLabel => plan.ProgramRoots == 0 ? "仅配置与资料" : plan.MatchKind switch
    { InstallationMatchKind.Installed => "已匹配本机安装", InstallationMatchKind.Manual => "已手动指定", InstallationMatchKind.StandardLocation => "建议安装位置", _ => "需要选择目录" };
    public string ScopeSummary => $"程序 {plan.ProgramRoots} · 配置 {plan.ConfigurationRoots} · 注册表 {plan.RegistryRoots}" +
        (plan.ProgramRoots > 0 && plan.ConfigurationRoots == 0 && plan.RegistryRoots == 0 ? " · 仅程序目录" : "");
    public List<string> Requirements => plan.Requirements;
    public bool IsEdited { get; set; } = plan.MatchKind == InstallationMatchKind.Manual;
    public string TargetInstallLocation
    {
        get => _targetInstallLocation;
        set { IsEdited = true; Set(ref _targetInstallLocation, value); }
    }
}
