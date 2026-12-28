using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Input;
using AppPort.Core;
using Microsoft.Win32;

namespace AppPort.Desktop;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    private readonly ObservableCollection<AppItem> _apps = [];
    private readonly InventoryScanner _scanner = new();
    private ScanSnapshot _snapshot = new();
    private CancellationTokenSource? _operation;
    private AppItem? _selectedApp;
    private string _searchText = "";
    private string _statusMessage = "";
    private bool _isBusy;
    private bool _selectedOnly;
    private bool _selectionRefreshPending;
    private bool _statusIsError;
    private bool _closed;
    private double _progressPercent;
    private bool _isIndeterminate;
    private int _operationVersion;
    private int _supportFilter;
    private WindowState _restoreState = WindowState.Normal;

    public MainWindow(bool demo)
    {
        InitializeComponent();
        App.FitToWorkArea(this);
        AppsView = CollectionViewSource.GetDefaultView(_apps);
        AppsView.Filter = item => item is AppItem app &&
            (!SelectedOnly || app.IsSelected) &&
            (SupportFilter == 0 || (SupportFilter == 1) == (app.Assessment.RuleIds.Count > 0)) &&
            (string.IsNullOrWhiteSpace(SearchText) ||
             $"{app.Name} {app.Assessment.App.Publisher} {app.Assessment.App.Version} {app.Assessment.App.InstallLocation}"
                 .Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase));
        DataContext = this;
        if (demo)
        {
            LoadSnapshot(DemoData.Create());
            SetStatus("示例模式仅供预览，扫描本机后即可备份。");
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ICollectionView AppsView { get; }
    public bool IsBusy => _isBusy;
    public bool CanInteract => !_isBusy;
    public bool IsDemo => _snapshot.IsDemo;
    public bool HasInventory => _apps.Count > 0;
    public bool ShowWelcome => !HasInventory;
    public bool ShowWelcomeCancel => ShowWelcome && IsBusy;
    public bool ShowStatus => HasInventory || IsBusy || StatusMessage.Length > 0;
    public bool HasSearch => SearchText.Length > 0;
    public bool SelectedOnly
    {
        get => _selectedOnly;
        set
        {
            if (value == _selectedOnly) return;
            _selectedOnly = value;
            Raise(nameof(SelectedOnly));
            RefreshList();
        }
    }
    public bool CanExport => !_isBusy && _apps.Any(app => app.IsSelected);
    public bool CanBackup => CanExport && !IsDemo &&
        _apps.Where(app => app.IsSelected).All(app => app.SelectedLocationCount > 0);
    public string BackupHint => IsDemo ? "示例数据仅供预览" :
        !CanExport ? "先勾选要备份的软件" :
        !CanBackup ? "有软件尚未勾选可用位置，请补充资料或取消选择该软件" :
        "确认保存位置与所选内容";
    public bool CanAddAssociation => CanInteract && SelectedApp is not null && !IsDemo;
    public bool CanEstimate => CanExport && !IsDemo &&
        _apps.Any(app => app.IsSelected && app.Associations.Any(association =>
            association.IsSelected && association.Association.Kind != AssociationKind.Registry));
    public string EstimateHint => IsDemo
        ? "示例模式不读取演示路径。扫描本机或添加真实目录后可估算体积。"
        : "估算全部已勾选软件中的已选文件与目录；注册表项不计体积";
    public string InventorySummary => $"共 {_apps.Count:N0} 个软件";
    public string CatalogSummary => $"软件规则  {_scanner.Rules.Count}";
    public string CoverageSummary => $"{_apps.Count(app => app.Assessment.RuleIds.Count > 0):N0} 个有专用规则";
    public string SelectionSummary
    {
        get
        {
            var selected = _apps.Where(app => app.IsSelected).ToList();
            var empty = selected.Count(app => app.SelectedLocationCount == 0);
            var counts = $"已选 {selected.Count:N0} 个软件 · {selected.Sum(app => app.SelectedLocationCount):N0} 个位置";
            return empty > 0 ? counts + $" · {empty} 个软件待补充位置" : counts;
        }
    }
    public string VisibleSummary => $"{AppsView.Cast<AppItem>().Count():N0} / {_apps.Count:N0}";
    public bool ShowListEmpty => AppsView.IsEmpty;
    public string EmptyListMessage => SelectedOnly && !_apps.Any(app => app.IsSelected)
        ? "还没有勾选软件" : "没有符合条件的软件";
    public bool ShowDetail => SelectedApp is not null;
    public bool ShowDetailEmpty => !ShowDetail;
    public string StatusMessage => _statusMessage;
    public string StatusBrush => _statusIsError ? "#AE3C3C" : "#526B9D";
    public string ScopeText => _snapshot.Scope + (_snapshot.Warnings.Count == 0 ? "" :
        $"  提示：{string.Join("；", _snapshot.Warnings)}");
    public double ProgressPercent => _progressPercent;
    public bool IsIndeterminate => _isIndeterminate;

    public int SupportFilter
    {
        get => _supportFilter;
        set
        {
            if (value is < 0 or > 2 || value == _supportFilter) return;
            _supportFilter = value;
            Raise(nameof(SupportFilter));
            RefreshList();
        }
    }

    private async void Rules_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var ruleId = SelectedApp?.Assessment.RuleIds.FirstOrDefault()?.Split('@')[0];
            var dialog = new RuleCatalogWindow(_scanner.Rules, ruleId, CanInteract && !IsDemo) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.ChosenRuleId is not { } id || !CanInteract || IsDemo) return;
            var matches = _apps.Where(app => app.Assessment.RuleIds.Any(value =>
                value.StartsWith(id + "@", StringComparison.Ordinal))).ToList();
            if (matches.Count > 0)
            {
                Reveal(matches[0]);
                SetStatus(matches.Count == 1 ? "已定位清单中的软件，请核对要保存的位置。" :
                    $"有 {matches.Count} 个版本使用此规则，已定位第一个。请核对版本和安装目录。");
                return;
            }
            var token = BeginOperation("正在查找这款软件的设置…");
            try
            {
                var assessment = await Task.Run(() => _scanner.InspectSettings(id, token), token);
                token.ThrowIfCancellationRequested();
                if (_closed) return;
                if (assessment.Associations.Count == 0)
                {
                    SetStatus("此规则需要安装目录，请先手动添加目录或扫描本机。");
                    return;
                }
                AddAssessment(assessment, "仅按选择的软件规则查找，未扫描安装清单。");
                SetStatus(assessment.Associations.Any(item => item.Availability == Availability.Present)
                    ? "已找到设置。核对位置后勾选软件，或直接选择要保存的项目。"
                    : "常用位置没有可用资料。可通过右侧的文件夹或文件按钮手动补充。");
            }
            catch (OperationCanceledException) { SetStatus("查找已取消。"); }
            finally { EndOperation(); }
        }
        catch (Exception exception) { SetStatus($"无法查找软件设置：{exception.Message}", true); }
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

    private void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source) source.AddHook(WindowMessage);
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        // Keep caption double-click and system-menu actions in sync with the custom window buttons.
        if (message == 0x00A3 && wParam == 2) // WM_NCLBUTTONDBLCLK, HTCAPTION
        {
            ToggleMaximize();
            handled = true;
        }
        else if (message == 0x0112) // WM_SYSCOMMAND
        {
            switch ((int)wParam & 0xFFF0)
            {
                case 0xF020: WindowState = WindowState.Minimized; handled = true; break;
                case 0xF030: WindowState = WindowState.Maximized; handled = true; break;
                case 0xF120: WindowState = WindowState == WindowState.Minimized ? _restoreState : WindowState.Normal; handled = true; break;
                case 0xF060: Close(); handled = true; break;
            }
        }
        return 0;
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState != WindowState.Minimized) _restoreState = WindowState;
        UpdateChromeInset(System.Windows.Media.VisualTreeHelper.GetDpi(this));
        if (MaximizeGlyph is null) return;
        MaximizeGlyph.Data = System.Windows.Media.Geometry.Parse(WindowState == WindowState.Maximized
            ? "M 2.5,0.5 H 9.5 V 7.5 M 0.5,2.5 H 7.5 V 9.5 H 0.5 Z"
            : "M 0.5,0.5 H 9.5 V 9.5 H 0.5 Z");
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        UpdateChromeInset(newDpi);
    }

    private void UpdateChromeInset(DpiScale dpi)
    {
        if (MainRoot is null) return;
        if (WindowState != WindowState.Maximized) { MainRoot.Margin = new Thickness(0); return; }
        // Windows maximizes the invisible resize frame beyond the work area; keep controls inside it.
        var horizontalDpi = (uint)Math.Round(96 * dpi.DpiScaleX);
        var verticalDpi = (uint)Math.Round(96 * dpi.DpiScaleY);
        var horizontal = (GetSystemMetricsForDpi(32, horizontalDpi) + GetSystemMetricsForDpi(92, horizontalDpi)) / dpi.DpiScaleX;
        var vertical = (GetSystemMetricsForDpi(33, verticalDpi) + GetSystemMetricsForDpi(92, verticalDpi)) / dpi.DpiScaleY;
        MainRoot.Margin = new Thickness(horizontal, vertical, horizontal, vertical);
    }

    public AppItem? SelectedApp
    {
        get => _selectedApp;
        set
        {
            if (_selectedApp == value) return;
            _selectedApp = value;
            AssociationScroll.ScrollToTop();
            MigrationNotes.IsExpanded = false;
            Raise(nameof(SelectedApp));
            Raise(nameof(ShowDetail));
            Raise(nameof(ShowDetailEmpty));
            Raise(nameof(CanAddAssociation));
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (_searchText == value) return;
            _searchText = value;
            Raise(nameof(SearchText));
            Raise(nameof(HasSearch));
            RefreshList();
        }
    }

    private void RefreshList()
    {
        var current = SelectedApp;
        AppsView.Refresh();
        SelectedApp = current is not null && AppsView.Contains(current) ? current : AppsView.Cast<AppItem>().FirstOrDefault();
        RaiseListState();
    }

    private void OnAppSelectionChanged(object? sender, EventArgs e)
    {
        RaiseSelectionState();
        if (!SelectedOnly || _selectionRefreshPending) return;
        // Let the checkbox finish updating before removing its row from the live view.
        _selectionRefreshPending = true;
        Dispatcher.InvokeAsync(() =>
        {
            _selectionRefreshPending = false;
            if (!_closed && SelectedOnly) RefreshList();
        });
    }

    private void IncludeApp_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.CheckBox { DataContext: AppItem { IsSelected: true } app })
            SelectedApp = app;
    }

    private void ResetFilters_Click(object sender, RoutedEventArgs e)
    {
        SearchText = "";
        SupportFilter = 0;
        SelectedOnly = false;
    }

    private void ClearSearch_Click(object sender, RoutedEventArgs e)
    {
        SearchText = "";
        SearchInput.Focus();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!HasInventory || !CanInteract) return;
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchInput.Focus();
            SearchInput.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && SearchInput.IsKeyboardFocusWithin && HasSearch)
        {
            SearchText = "";
            e.Handled = true;
        }
    }

    private void Raise(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void RaiseListState()
    {
        Raise(nameof(HasInventory));
        Raise(nameof(ShowWelcome));
        Raise(nameof(ShowWelcomeCancel));
        Raise(nameof(ShowStatus));
        Raise(nameof(InventorySummary));
        Raise(nameof(CoverageSummary));
        Raise(nameof(VisibleSummary));
        Raise(nameof(ShowListEmpty));
        Raise(nameof(EmptyListMessage));
        RaiseSelectionState();
    }

    private void RaiseSelectionState()
    {
        Raise(nameof(SelectionSummary));
        Raise(nameof(EmptyListMessage));
        Raise(nameof(BackupHint));
        Raise(nameof(CanExport));
        Raise(nameof(CanEstimate));
        Raise(nameof(CanBackup));
    }

    private void LoadSnapshot(ScanSnapshot snapshot)
    {
        _snapshot = snapshot;
        SelectedOnly = false;
        SelectedApp = null;
        _apps.Clear();
        foreach (var assessment in snapshot.Applications)
        {
            var item = new AppItem(assessment);
            item.SelectionChanged += OnAppSelectionChanged;
            _apps.Add(item);
        }
        SearchText = "";
        SupportFilter = 0;
        AppsView.Refresh();
        SelectedApp = _apps.FirstOrDefault();
        Raise(nameof(IsDemo));
        Raise(nameof(EstimateHint));
        Raise(nameof(ScopeText));
        RaiseListState();
    }

    private CancellationToken BeginOperation(string message)
    {
        _operationVersion++;
        _operation = new CancellationTokenSource();
        _isBusy = true;
        _isIndeterminate = true;
        _progressPercent = 0;
        SetStatus(message);
        Raise(nameof(IsBusy));
        Raise(nameof(ShowWelcomeCancel));
        Raise(nameof(ShowStatus));
        Raise(nameof(CanInteract));
        Raise(nameof(CanAddAssociation));
        Raise(nameof(IsIndeterminate));
        Raise(nameof(ProgressPercent));
        RaiseSelectionState();
        return _operation.Token;
    }

    private void EndOperation()
    {
        _operation?.Dispose();
        _operation = null;
        _isBusy = false;
        if (_closed) return;
        Raise(nameof(IsBusy));
        Raise(nameof(ShowWelcomeCancel));
        Raise(nameof(ShowStatus));
        Raise(nameof(CanInteract));
        Raise(nameof(CanAddAssociation));
        RaiseSelectionState();
    }

    private void SetStatus(string message, bool error = false)
    {
        if (_closed) return;
        _statusMessage = message;
        _statusIsError = error;
        Raise(nameof(StatusMessage));
        Raise(nameof(StatusBrush));
        Raise(nameof(ShowStatus));
    }

    private void UpdateProgress(string message, int completed, int total)
    {
        if (_closed || !_isBusy || _operation is null || _operation.IsCancellationRequested) return;
        SetStatus(message);
        _isIndeterminate = total <= 0;
        _progressPercent = total <= 0 ? 0 : Math.Clamp(completed * 100d / total, 0, 100);
        Raise(nameof(IsIndeterminate));
        Raise(nameof(ProgressPercent));
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        var token = BeginOperation("正在读取软件清单与关联位置…");
        var operationVersion = _operationVersion;
        try
        {
            var progress = new Progress<ScanProgress>(value =>
            {
                // Progress<T> posts asynchronously; stale reports must not replace a final
                // message or a newer operation's status.
                if (operationVersion == _operationVersion)
                    UpdateProgress(value.Message, value.Completed, value.Total);
            });
            var snapshot = await _scanner.ScanAsync(progress, token);
            token.ThrowIfCancellationRequested();
            if (_closed) return;
            LoadSnapshot(snapshot);
            SetStatus("先选择软件，再核对资料。安装目录需按授权单独勾选。" +
                      (snapshot.Warnings.Count > 0 ? $" 有 {snapshot.Warnings.Count} 条扫描提示，见下方范围说明。" : ""));
        }
        catch (OperationCanceledException) { SetStatus("扫描已取消，保留上一次结果。"); }
        catch (Exception exception) { SetStatus($"扫描失败：{exception.Message}。已有结果已保留。", true); }
        finally { EndOperation(); }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        _operation?.Cancel();
        SetStatus("正在取消，请等待当前检查结束…");
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (IsBusy) return;
        var picker = new OpenFolderDialog { Title = "选择软件所在目录", Multiselect = false };
        try
        {
            if (picker.ShowDialog(this) != true) return;
        }
        catch (Exception exception)
        {
            SetStatus($"无法打开目录选择窗口：{exception.Message}", true);
            return;
        }
        var path = picker.FolderName;
        if (!IsDemo && _apps.Any(app => string.Equals(app.Assessment.App.InstallLocation.TrimEnd('\\'), path.TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase)))
        {
            SetStatus("这个目录已在软件清单中。");
            return;
        }
        var token = BeginOperation("正在检查手动添加的软件目录…");
        try
        {
            var assessment = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return _scanner.InspectManualFolder(path);
            }, token);
            token.ThrowIfCancellationRequested();
            if (_closed) return;
            AddAssessment(assessment, "仅手动添加的软件目录，未扫描本机。", select: true);
            SetStatus("已添加程序目录。请核对其中的内容和迁移授权，另行选择外部资料。");
        }
        catch (OperationCanceledException) { SetStatus("添加已取消。"); }
        catch (Exception exception) { SetStatus($"无法添加目录：{exception.Message}", true); }
        finally { EndOperation(); }
    }

    private void Reveal(AppItem item)
    {
        SelectedOnly = false;
        SearchText = "";
        SupportFilter = 0;
        AppsView.Refresh();
        SelectedApp = item;
        RaiseListState();
        AppList.ScrollIntoView(item);
    }

    private void AddAssessment(AppAssessment assessment, string initialScope, bool select = false)
    {
        if (IsDemo || _apps.Count == 0)
            LoadSnapshot(new ScanSnapshot { Scope = initialScope });
        var item = new AppItem(assessment) { IsSelected = select };
        item.SelectionChanged += OnAppSelectionChanged;
        _apps.Add(item);
        _snapshot = _snapshot with { Applications = [.. _snapshot.Applications, assessment] };
        Reveal(item);
    }

    private async void Estimate_Click(object sender, RoutedEventArgs e)
    {
        if (!CanEstimate) return;
        var targets = _apps.Where(app => app.IsSelected)
            .SelectMany(app => app.Associations)
            .Where(association => association.IsSelected && association.Association.Kind != AssociationKind.Registry)
            .ToList();
        var token = BeginOperation("正在估算已选关联的体积…");
        var completed = 0;
        var incomplete = 0;
        try
        {
            var cache = new Dictionary<string, SizeEstimate>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets)
            {
                token.ThrowIfCancellationRequested();
                if (!cache.TryGetValue(target.Path, out var estimate))
                {
                    estimate = await Task.Run(() => SizeEstimator.Measure(target.Path, token), token);
                    cache[target.Path] = estimate;
                }
                token.ThrowIfCancellationRequested();
                if (_closed) return;
                target.SizeText = estimate.Display +
                    (string.IsNullOrWhiteSpace(estimate.Note) ? "" : $" · {estimate.Note}");
                if (!estimate.Complete) incomplete++;
                UpdateProgress($"已估算 {++completed} / {targets.Count} 个关联位置", completed, targets.Count);
            }
            // Paths may be nested or share content, so do not present a misleading aggregate size.
            SetStatus($"体积估算完成，结果显示在各关联项下。共 {completed} 项" +
                      (incomplete > 0 ? $"，其中 {incomplete} 项未完全读取。" : "。") +
                      "存在嵌套或共享目录时不可直接相加；注册表不计体积。");
        }
        catch (OperationCanceledException) { SetStatus("体积估算已取消，已完成项目的结果已保留。"); }
        catch (Exception exception) { SetStatus($"体积估算失败：{exception.Message}。已完成结果已保留。", true); }
        finally { EndOperation(); }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (!CanExport) return;
        var dialog = new SaveFileDialog
        {
            Title = "导出迁移计划（不包含备份数据）",
            Filter = "JSON 迁移计划 (*.json)|*.json",
            DefaultExt = ".json",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"Arca-{(IsDemo ? "示例-" : "")}迁移计划-{DateTime.Now:yyyyMMdd-HHmm}.json"
        };
        try
        {
            if (dialog.ShowDialog(this) != true) return;
        }
        catch (Exception exception)
        {
            SetStatus($"无法打开保存窗口：{exception.Message}", true);
            return;
        }
        var token = BeginOperation("正在导出迁移计划…");
        try
        {
            var selections = _apps.Where(app => app.IsSelected)
                .Select(app => new PlanSelection(app.Assessment, app.Associations
                    .Where(association => association.IsSelected && association.CanSelect)
                    .Select(association => association.Association.Id).ToArray())).ToArray();
            var plan = ReportWriter.CreatePlan(_snapshot, selections);
            await ReportWriter.SavePlanAsync(dialog.FileName, plan, token);
            SetStatus($"已导出 {plan.Applications.Count} 个软件的{(IsDemo ? "示例" : "")}计划：{dialog.FileName}。" +
                      "此文件不包含备份数据，不能恢复。");
        }
        catch (OperationCanceledException) { SetStatus("计划导出已取消。"); }
        catch (Exception exception) { SetStatus($"导出失败：{exception.Message}", true); }
        finally { EndOperation(); }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _closed = true;
        _operation?.Cancel();
    }

    private MigrationPlan BuildSelectedPlan()
    {
        var plan = ReportWriter.CreatePlan(_snapshot, _apps.Where(app => app.IsSelected)
            .Select(app => new PlanSelection(app.Assessment, app.Associations.Where(item => item.IsSelected && item.CanSelect)
                .Select(item => item.Association.Id).ToArray())));
        return plan with
        {
            // Plan-only export notices would incorrectly describe a real .arca backup as empty.
            Warnings = [.. _snapshot.Warnings, _snapshot.Scope],
            Applications = plan.Applications.Select(application =>
            {
                var item = _apps.Single(app => app.Assessment.App.Id == application.Application.Id);
                var unselected = item.Associations.Count(association => association.CanSelect && !association.IsSelected);
                var inaccessible = item.Associations.Count(association => association.Association.Availability is Availability.Inaccessible or Availability.Skipped);
                var missing = item.Associations.Count(association => association.Association.Availability == Availability.Missing);
                var scope = $"备份范围：已选 {application.SelectedAssociations.Count} 项；另有 {unselected} 项可访问内容未选择，{inaccessible} 个位置无法访问或已跳过，{missing} 个规则位置不存在。";
                return application with { Notes = [scope, .. application.Notes] };
            }).ToList()
        };
    }

    private void Backup_Click(object sender, RoutedEventArgs e)
    {
        if (!CanBackup) return;
        try
        {
            var selectedPlan = BuildSelectedPlan();
            var fullKnownPlan = selectedPlan with
            {
                Applications = selectedPlan.Applications.Select(application =>
                {
                    var assessment = _apps.Single(app => app.Assessment.App.Id == application.Application.Id).Assessment;
                    var sources = assessment.Associations.Where(association => association.Availability != Availability.Missing).ToList();
                    var unavailable = sources.Count(association => association.Availability is Availability.Inaccessible or Availability.Skipped);
                    var scope = $"备份范围：全部 {sources.Count} 个已发现位置；其中 {unavailable} 个无法访问或已跳过的位置仍会纳入，读取失败将使备份不完整。";
                    return application with
                    {
                        SelectedAssociations = sources,
                        Notes = [scope, .. application.Notes.Where(note => !note.StartsWith("备份范围：", StringComparison.Ordinal))]
                    };
                }).ToList()
            };
            var includeAll = _apps.Where(app => app.IsSelected).All(app => app.HasFullProgramSelection);
            new BackupWindow(selectedPlan, fullKnownPlan, includeAll) { Owner = this }.ShowDialog();
        }
        catch (Exception exception) { SetStatus($"无法创建备份：{exception.Message}", true); }
    }

    private void Restore_Click(object sender, RoutedEventArgs e) => OpenRestore();

    private void OpenRestore(string? path = null)
    {
        if (IsBusy) return;
        try
        {
            var window = new RestoreWindow { Owner = this };
            if (path is not null) window.BundlePath.Text = path;
            window.ShowDialog();
        }
        catch (Exception exception) { SetStatus($"无法打开恢复窗口。{exception.Message}", true); }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        var accepted = !IsBusy && BackupDrop.GetPath(e) is not null;
        e.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.Visibility = accepted ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void Window_DragLeave(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (IsBusy || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        e.Handled = true;
        if (BackupDrop.GetPath(e) is { } path)
        {
            // Release Explorer's drag session before opening the modal verification window.
            Dispatcher.InvokeAsync(() => { if (!_closed) OpenRestore(path); });
        }
        else SetStatus("请拖入一个本地 .arca 备份文件。", true);
    }

    private void SelectContents_Click(object sender, RoutedEventArgs e)
    {
        if (!CanInteract || SelectedApp is null) return;
        SelectedApp.IsSelected = true;
        foreach (var item in SelectedApp.Associations) item.IsSelected = item.CanSelect;
        SetStatus("已全选可用位置。请检查程序授权、账号设置及私人资料。");
    }

    private void SuggestedContents_Click(object sender, RoutedEventArgs e)
    {
        if (!CanInteract || SelectedApp is not { } app) return;
        if (!app.Associations.Any(item => item.CanSelect && item.IsRecommended))
        {
            SetStatus("这款软件没有可用的建议位置，请手动核对需要保存的内容。");
            return;
        }
        foreach (var item in app.Associations) item.IsSelected = item.CanSelect && item.IsRecommended;
        app.IsSelected = true;
        SetStatus("已按建议勾选资料。程序目录和其他位置可按授权单独勾选。");
    }

    private void AddDataFolder_Click(object sender, RoutedEventArgs e) => AddAssociation(folder: true);
    private void AddDataFile_Click(object sender, RoutedEventArgs e) => AddAssociation(folder: false);

    private void AddAssociation(bool folder)
    {
        if (!CanAddAssociation || SelectedApp is null) return;
        try
        {
            string path;
            if (folder)
            {
                var dialog = new OpenFolderDialog { Title = "补充此软件的数据目录" };
                if (dialog.ShowDialog(this) != true) return;
                path = dialog.FolderName;
            }
            else
            {
                var dialog = new OpenFileDialog { Title = "补充此软件的数据文件", CheckFileExists = true };
                if (dialog.ShowDialog(this) != true) return;
                path = dialog.FileName;
            }
            var probe = FileProbe.Inspect(path, folder);
            if (probe.Status != Availability.Present) { SetStatus(probe.Reason, true); return; }
            SelectedApp.AddAssociation(new Association
            {
                Id = InstalledAppsReader.StableId($"user-data|{path.ToUpperInvariant()}"),
                Label = $"补充数据：{Path.GetFileName(path)}", Path = path, PortablePath = new PathPolicy().ToPortable(path),
                Kind = folder ? AssociationKind.Directory : AssociationKind.File, Availability = probe.Status,
                EvidenceKind = EvidenceKind.UserAdded, Evidence = "用户为此软件指定的数据位置。", Category = "补充用户数据", Suggested = true
            });
            var updated = SelectedApp.Assessment;
            _snapshot = _snapshot with { Applications = _snapshot.Applications.Select(app => app.App.Id == updated.App.Id ? updated : app).ToList() };
            SelectedApp.IsSelected = true;
            RaiseListState();
            SetStatus("已补充并选择数据位置。备份将保留内容；目标电脑可在恢复时重新映射路径。");
        }
        catch (Exception exception) { SetStatus($"无法补充数据：{exception.Message}", true); }
    }
}
