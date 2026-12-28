using System.ComponentModel;
using System.IO;
using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using AppPort.Core;
using Microsoft.Win32;

namespace AppPort.Desktop;

public partial class BackupWindow : Window
{
    private readonly MigrationPlan _selectedPlan;
    private readonly MigrationPlan _fullKnownPlan;
    private CancellationTokenSource? _operation;
    private CoalescedTransferProgress? _progress;
    private bool _finished;
    private string? _savedPackage;
    private string? _report;

    public BackupWindow(MigrationPlan plan, MigrationPlan? fullKnownPlan = null, bool includeAll = true)
    {
        InitializeComponent();
        App.FitToWorkArea(this);
        _selectedPlan = plan;
        _fullKnownPlan = fullKnownPlan ?? plan;
        FullKnownScope.IsChecked = includeAll;
        FullKnownScope.IsEnabled = fullKnownPlan is not null && fullKnownPlan.Applications.All(app =>
            app.SelectedAssociations.Any(item => item.Kind == AssociationKind.Directory &&
                item.Path.Equals(app.Application.InstallLocation, StringComparison.OrdinalIgnoreCase)));
        ParentPath.Text = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        PackageName.Text = $"Arca-{DateTime.Now:yyyyMMdd-HHmmss}.arca";
        UpdateScopePreview();
        UpdateReady();
        if (plan.IsDemo) ResultText.Text = "示例清单不能执行真实备份。请先扫描本机或添加真实软件目录。";
    }

    private MigrationPlan ActivePlan => FullKnownScope.IsChecked == true ? _fullKnownPlan : _selectedPlan;

    private void ScopeChanged(object sender, RoutedEventArgs e)
    {
        if (_selectedPlan is null || SummaryText is null || RangeText is null) return;
        UpdateScopePreview();
        SettingsChanged(sender, e);
    }

    private void UpdateScopePreview()
    {
        var plan = ActivePlan;
        var all = FullKnownScope.IsChecked == true;
        var locations = plan.Applications.Sum(app => app.SelectedAssociations.Count);
        var programs = 0;
        var registry = 0;
        var inaccessible = 0;
        var missingPrograms = 0;
        var programOnly = 0;
        var candidates = 0;
        var ranges = new StringBuilder();
        List<string> covered = all ? [] : FindCoveredLocations(_selectedPlan, _fullKnownPlan);
        foreach (var app in plan.Applications)
        {
            var items = app.SelectedAssociations;
            var hasProgram = items.Any(source => source.Kind == AssociationKind.Directory &&
                Path.TrimEndingDirectorySeparator(source.Path).Equals(
                    Path.TrimEndingDirectorySeparator(app.Application.InstallLocation), StringComparison.OrdinalIgnoreCase));
            if (!hasProgram) missingPrograms++;
            var onlyProgram = hasProgram && items.All(item => EnvironmentRestorePlanner.IsProgramSource(app.Application, item));
            if (onlyProgram) programOnly++;
            var scope = onlyProgram ? "仅程序目录" : hasProgram ? "含程序和数据" : "未选完整程序目录";
            ranges.AppendLine($"{app.Application.Name}  ·  {items.Count} 个位置  ·  {scope}");
            foreach (var source in items)
            {
                if (source.Kind == AssociationKind.Registry) registry++;
                else if (EnvironmentRestorePlanner.IsProgramSource(app.Application, source)) programs++;
                if (source.Availability is Availability.Inaccessible or Availability.Skipped) inaccessible++;
                if (source.EvidenceKind == EvidenceKind.NameCandidate) candidates++;
                ranges.AppendLine($"  {source.Label}  ·  {source.Path}");
            }
            ranges.AppendLine();
        }

        SummaryText.Text = $"{plan.Applications.Count:N0} 个软件  ·  {locations:N0} 个位置  ·  " +
            (all ? "全部已发现内容" : "仅主界面勾选的位置");
        ProgramCount.Text = programs.ToString("N0");
        RegistryCount.Text = registry.ToString("N0");
        DataCount.Text = (locations - programs - registry).ToString("N0");
        var notices = new List<string>();
        if (covered.Count > 0)
        {
            notices.Add($"{covered.Count} 个未勾选位置位于已选目录内，备份仍会包含这些内容");
            ranges.AppendLine("以下位置包含在上级目录内。需要排除时，请返回并取消上级目录，改选所需子目录。");
            foreach (var path in covered) ranges.AppendLine("  " + path);
            ranges.AppendLine();
        }
        if (missingPrograms > 0)
            notices.Add(all ? $"{missingPrograms} 个软件缺少完整程序目录，备份将标记为不完整" :
                $"有 {missingPrograms} 个软件仅保存所选资料，请在新电脑安装对应软件");
        if (programs > 0) notices.Add("包含程序位置，请核对软件许可和设备限制");
        if (programOnly > 0)
            notices.Add($"{programOnly} 个软件只选了程序目录，请核对是否需要补充配置和资料");
        if (inaccessible > 0) notices.Add($"{inaccessible} 个位置暂时无法读取");
        if (candidates > 0) notices.Add($"{candidates} 个位置根据名称推测，请核对");
        var extra = locations - _selectedPlan.Applications.Sum(app => app.SelectedAssociations.Count);
        if (all && extra > 0) notices.Insert(0, $"比主界面勾选范围多 {extra} 个位置");
        ScopeNotice.Text = notices.Count == 0 ? "已选目录会包含其子目录和文件。" : string.Join("。", notices) + "。";
        ScopeNotice.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, notices.Count == 0 ? "Muted" : "WarningInk");

        foreach (var warning in plan.Warnings.Where(w => !string.IsNullOrWhiteSpace(w)).Distinct())
            ranges.AppendLine("• " + warning);
        RangeText.Text = ranges.ToString().TrimEnd();
    }

    private static List<string> FindCoveredLocations(MigrationPlan selected, MigrationPlan all)
    {
        var selectedItems = selected.Applications.SelectMany(app => app.SelectedAssociations)
            .Where(source => source.Kind != AssociationKind.Registry).ToList();
        var included = selectedItems.Select(item => Path.TrimEndingDirectorySeparator(item.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var folders = selectedItems.Where(item => item.Kind == AssociationKind.Directory)
            .Select(item => Path.TrimEndingDirectorySeparator(item.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var location in all.Applications.SelectMany(app => app.SelectedAssociations))
        {
            if (location.Kind == AssociationKind.Registry || location.Availability != Availability.Present ||
                included.Contains(Path.TrimEndingDirectorySeparator(location.Path))) continue;
            for (var parent = Path.GetDirectoryName(location.Path); parent is not null; parent = Path.GetDirectoryName(parent))
            {
                if (!folders.Contains(parent)) continue;
                covered.Add(location.Path);
                break;
            }
        }
        return covered.ToList();
    }

    private void SettingsChanged(object sender, RoutedEventArgs e)
    {
        if (_selectedPlan is null || _operation is not null || _finished || ClosedApplications is null) return;
        ClosedApplications.IsChecked = false;
        if (_report is not null)
        {
            _report = null;
            _savedPackage = null;
            ShowBackupFolder.Visibility = ViewBackupReport.Visibility = Visibility.Collapsed;
            ShowFeedback("准备备份", "设置已更改，请重新核对保存位置与备份范围。");
        }
        UpdateReady();
    }

    private void InputsChanged(object sender, RoutedEventArgs e) => UpdateReady();

    private void UpdateReady()
    {
        if (StartButton is null || _selectedPlan is null) return;
        using var password = BundlePassword.SecurePassword;
        EncryptionHint.Text = password.Length == 0
            ? "当前备份未加密。设置密码可同时保护清单和文件。"
            : "将加密清单和文件。恢复时需要此密码，请妥善保管。";
        var hint = _operation is not null ? "正在处理，可从左侧取消。" :
            _finished ? "已保存并校验备份。" :
            ActivePlan.IsDemo ? "示例数据仅供预览。" :
            ActivePlan.Applications.Count == 0 || ActivePlan.Applications.Any(app => app.SelectedAssociations.Count == 0)
                ? "请为每个软件选择至少一个位置。" :
            !PathPolicy.IsLocalAbsolute(ParentPath.Text.Trim()) ? "请选择完整的保存目录。" :
            string.IsNullOrWhiteSpace(PackageName.Text) ? "请填写备份文件名。" :
            ClosedApplications.IsChecked != true ? "请核对范围并勾选确认。" : "";
        ReadyHint.Text = hint.Length == 0 ? "已准备好创建备份。" : hint;
        StartButton.IsEnabled = hint.Length == 0;
    }

    private void ShowFeedback(string title, string details, bool problem = false)
    {
        FeedbackTitle.Text = title;
        FeedbackTitle.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, problem ? "ProblemInk" : "AccentInk");
        Feedback.SetResourceReference(System.Windows.Controls.Border.BackgroundProperty, problem ? "ProblemTint" : "Tint");
        ResultText.Text = details;
        ResultText.ScrollToHome();
    }

    private void ShowResult(string title, string details, bool problem, string? package = null)
    {
        ShowFeedback(title, details, problem);
        _savedPackage = package;
        _report = $"栖迁 Arca {typeof(BackupWindow).Assembly.GetName().Version?.ToString(3)} · 备份报告\n" +
            $"生成时间：{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\n\n{details}";
        ViewBackupReport.Visibility = Visibility.Visible;
        ShowBackupFolder.Visibility = package is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ViewBackupReport_Click(object sender, RoutedEventArgs e)
    {
        if (_report is not null) new RestoreReportWindow(_report, isBackup: true) { Owner = this }.ShowDialog();
    }

    private void ShowBackupFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (string.IsNullOrEmpty(_savedPackage) || !File.Exists(_savedPackage))
                throw new IOException("备份已被移动，请根据报告核对原保存位置。");
            var start = new ProcessStartInfo("explorer.exe") { UseShellExecute = true };
            start.ArgumentList.Add(Path.GetDirectoryName(_savedPackage)!);
            using var process = Process.Start(start);
        }
        catch (Exception exception)
        {
            MessageBox.Show(this, exception.Message, "无法打开目录", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ChooseParent_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFolderDialog { Title = "选择备份存放目录" };
            if (dialog.ShowDialog(this) == true) ParentPath.Text = dialog.FolderName;
        }
        catch (Exception ex) { ResultText.Text = $"无法选择目录：{ex.Message}"; }
    }

    private IProgress<TransferProgress> CreateProgress()
    {
        var operation = _operation;
        _progress?.Dispose();
        return _progress = new CoalescedTransferProgress(Dispatcher, value =>
        {
            // Reports queued by a previous operation must not overwrite a newer result.
            if (operation is null || !ReferenceEquals(_operation, operation) || operation.IsCancellationRequested) return;
            FeedbackTitle.Text = value.Stage;
            ResultText.Text = $"{value.CurrentItem}\n已处理 {value.FilesCompleted:N0} 项 · {SizeEstimate.FormatBytes(value.BytesCompleted)}";
        });
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _finished || ClosedApplications.IsChecked != true || ActivePlan.IsDemo || !StartButton.IsEnabled) return;
        try
        {
            var name = PackageName.Text.Trim();
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("请输入不含路径分隔符的数据包名称。");
            if (!name.EndsWith(".arca", StringComparison.OrdinalIgnoreCase)) name += ".arca";
            if (!PathPolicy.IsLocalAbsolute(ParentPath.Text.Trim())) throw new ArgumentException("请选择本地绝对路径作为存放目录。");
            var destination = Path.GetFullPath(Path.Combine(ParentPath.Text.Trim(), name));
            if (Directory.Exists(destination) || File.Exists(destination)) throw new ArgumentException("同名数据包已存在，请更换名称以保留原备份。");
            _operation = new CancellationTokenSource();
            PackageName.Text = name;
            ViewBackupReport.Visibility = ShowBackupFolder.Visibility = Visibility.Collapsed;
            ShowFeedback("正在备份", "准备读取已选位置…");
            UpdateReady();
            InputPanel.IsEnabled = false; ClosedApplications.IsEnabled = false; StartButton.IsEnabled = false;
            CancelButton.Content = "取消备份"; TransferProgressBar.Visibility = Visibility.Visible;
            var progress = CreateProgress();
            var result = await new BackupEngine().BackupAsync(new BackupRequest
            {
                Plan = ActivePlan, DestinationDirectory = destination, CreateArchive = true,
                Password = BundlePassword.Password.Length == 0 ? null : BundlePassword.Password,
                ApplicationsClosed = true, RequireFullKnownScope = FullKnownScope.IsChecked == true
            }, progress, _operation.Token);
            var output = new StringBuilder(result.CaptureComplete
                ? (FullKnownScope.IsChecked == true ? "全部已发现范围备份并校验完成。" : "手动勾选范围备份并校验完成。")
                : "备份不完整，请处理下列问题后重新备份。");
            output.AppendLine().AppendLine($"压缩备份文件：{destination}");
            if (File.Exists(destination)) output.AppendLine($"文件大小：{SizeEstimate.FormatBytes(new FileInfo(destination).Length)}");
            var errors = result.Issues.Count(issue => issue.Level == TransferIssueLevel.Error);
            output.AppendLine($"文件与目录记录：{result.Files.Count:N0} · 错误：{errors:N0} · 提示：{result.Issues.Count - errors:N0}");
            var entryPoints = result.Applications.Sum(application => application.EntryPoints.Count);
            var registrationValues = result.Applications.Sum(application => application.Application.RegistrationValues.Count);
            output.AppendLine($"软件入口：{entryPoints:N0} 条（开始菜单、桌面快捷方式或 App Paths）· 安全登记元数据：{registrationValues:N0} 项");
            var roots = result.Roots.ToLookup(root => root.ApplicationId);
            foreach (var backup in result.Applications)
            {
                var application = backup.Application;
                var sources = roots[application.Id].Select(root => root.Source).ToList();
                var programs = sources.Count(source => EnvironmentRestorePlanner.IsProgramSource(application, source));
                var registry = sources.Count(source => source.Kind == AssociationKind.Registry);
                var data = sources.Count - programs - registry;
                output.AppendLine($"• {application.Name}  ·  程序 {programs}  ·  资料 {data}  ·  注册表 {registry}  ·  入口 {backup.EntryPoints.Count}");
                if (programs > 0 && data == 0 && registry == 0)
                    output.AppendLine("  仅有程序目录，请另行核对安装目录外的用户资料和设置。");
                if (programs > 0 && backup.EntryPoints.Count == 0)
                    output.AppendLine("  未记录可用启动入口。恢复后可能需要用官方安装器重建入口。");
            }
            foreach (var issue in result.Issues.OrderByDescending(issue => issue.Level == TransferIssueLevel.Error))
                output.AppendLine($"[{issue.Code}] {issue.Path}\n{issue.Message}");
            output.AppendLine("请保留源电脑数据，直到目标电脑已恢复并验证资料完整、软件操作正常。");
            _finished = result.CaptureComplete;
            ShowResult(_finished ? "备份并校验完成" : $"备份不完整，发现 {errors:N0} 个错误",
                output.ToString(), !_finished, destination);
        }
        catch (OperationCanceledException exception)
        {
            ShowResult("备份已取消", exception.Message, true);
        }
        catch (Exception exception)
        {
            ShowResult("备份未完成", exception.Message, true);
        }
        finally
        {
            _progress?.Dispose(); _progress = null;
            _operation?.Dispose(); _operation = null;
            InputPanel.IsEnabled = !_finished;
            ClosedApplications.IsChecked = false;
            ClosedApplications.Visibility = _finished ? Visibility.Collapsed : Visibility.Visible;
            ClosedApplications.IsEnabled = true;
            CancelButton.Content = _finished ? "完成" : "返回";
            CancelButton.IsEnabled = true;
            StartButton.Visibility = _finished ? Visibility.Collapsed : Visibility.Visible;
            TransferProgressBar.Visibility = Visibility.Collapsed;
            UpdateReady();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is null) Close();
        else { _operation.Cancel(); CancelButton.IsEnabled = false; ResultText.Text = "正在取消，等待当前文件处理结束…"; }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_operation is null) { _progress?.Dispose(); _progress = null; return; }
        e.Cancel = true; _operation.Cancel();
        ResultText.Text = "正在取消，结束后可关闭窗口。";
    }
}

/// <summary>Keep a large backup from posting one UI work item for every file.</summary>
internal sealed class CoalescedTransferProgress : IProgress<TransferProgress>, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly Action<TransferProgress> _update;
    private readonly DispatcherTimer _timer;
    private TransferProgress? _latest;
    private int _firstQueued;
    private int _disposed;

    public CoalescedTransferProgress(Dispatcher dispatcher, Action<TransferProgress> update)
    {
        _dispatcher = dispatcher;
        _update = update;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
        _timer.Tick += Tick;
        _timer.Start();
    }

    public void Report(TransferProgress value)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        Interlocked.Exchange(ref _latest, value);
        if (Interlocked.CompareExchange(ref _firstQueued, 1, 0) == 0)
            _dispatcher.InvokeAsync(Flush, DispatcherPriority.Background);
    }

    private void Tick(object? sender, EventArgs e) => Flush();

    private void Flush()
    {
        var latest = Interlocked.Exchange(ref _latest, null);
        if (Volatile.Read(ref _disposed) == 0 && latest is not null) _update(latest);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
        _timer.Stop();
        _timer.Tick -= Tick;
        Interlocked.Exchange(ref _latest, null);
    }
}
