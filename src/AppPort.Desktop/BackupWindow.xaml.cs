using System.ComponentModel;
using System.IO;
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

    public BackupWindow(MigrationPlan plan, MigrationPlan? fullKnownPlan = null)
    {
        InitializeComponent();
        _selectedPlan = plan;
        _fullKnownPlan = fullKnownPlan ?? plan;
        ParentPath.Text = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        PackageName.Text = $"Arca-{DateTime.Now:yyyyMMdd-HHmmss}.arca";
        UpdateScopePreview();
        if (plan.IsDemo) ResultText.Text = "示例清单不能执行真实备份。请先扫描本机或添加真实软件目录。";
    }

    private MigrationPlan ActivePlan => FullKnownScope.IsChecked == true ? _fullKnownPlan : _selectedPlan;

    private void ScopeChanged(object sender, RoutedEventArgs e)
    {
        if (_selectedPlan is null || SummaryText is null || RangeText is null) return;
        UpdateScopePreview();
        InputsChanged(sender, e);
    }

    private void UpdateScopePreview()
    {
        var plan = ActivePlan;
        SummaryText.Text = $"{plan.Applications.Count} 个软件 · {plan.Applications.Sum(app => app.SelectedAssociations.Count)} 个位置 · {(FullKnownScope.IsChecked == true ? "全部已发现范围" : "手动勾选范围")}";
        var ranges = plan.Applications.Select(app =>
        {
            var hasProgram = app.Application.InstallLocation.Length > 0 && app.SelectedAssociations.Any(item =>
                item.Kind == AssociationKind.Directory && string.Equals(Path.TrimEndingDirectorySeparator(item.Path),
                    Path.TrimEndingDirectorySeparator(app.Application.InstallLocation), StringComparison.OrdinalIgnoreCase));
            var scope = app.Notes.FirstOrDefault(note => note.StartsWith("备份范围：", StringComparison.Ordinal));
            return $"• {app.Application.Name}：{app.SelectedAssociations.Count} 项，{(hasProgram ? "包含程序目录" : "程序目录未选择")}" +
                (scope is null ? "" : "\n  " + scope);
        });
        RangeText.Text = string.Join("\n", ranges);
        var warnings = plan.Warnings.Where(warning => !string.IsNullOrWhiteSpace(warning)).Distinct().ToList();
        if (warnings.Count > 0) RangeText.Text += "\n\n扫描与范围提示：\n" + string.Join("\n", warnings.Select(warning => "• " + warning));
    }

    private void InputsChanged(object sender, RoutedEventArgs e)
    {
        if (StartButton is not null && _selectedPlan is not null)
            StartButton.IsEnabled = _operation is null && !_finished && ClosedApplications.IsChecked == true &&
                !ActivePlan.IsDemo && ActivePlan.Applications.Any(application => application.SelectedAssociations.Count > 0);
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
            ResultText.Text = $"{value.Stage}\n{value.CurrentItem}\n已处理 {value.FilesCompleted:N0} 个文件 · {SizeEstimate.FormatBytes(value.BytesCompleted)}";
        });
    }

    private async void Start_Click(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _finished || ClosedApplications.IsChecked != true || ActivePlan.IsDemo) return;
        try
        {
            var name = PackageName.Text.Trim();
            if (string.IsNullOrWhiteSpace(name) || name is "." or ".." || name != Path.GetFileName(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("请输入不含路径分隔符的数据包名称。");
            if (!name.EndsWith(".arca", StringComparison.OrdinalIgnoreCase)) name += ".arca";
            PackageName.Text = name;
            if (!PathPolicy.IsLocalAbsolute(ParentPath.Text.Trim())) throw new ArgumentException("请选择本地绝对路径作为存放目录。");
            var destination = Path.GetFullPath(Path.Combine(ParentPath.Text.Trim(), name));
            if (Directory.Exists(destination) || File.Exists(destination)) throw new ArgumentException("同名数据包已存在，请更换名称以保留原备份。");
            _operation = new CancellationTokenSource();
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
            output.AppendLine($"文件与目录记录：{result.Files.Count:N0} · 问题：{result.Issues.Count:N0}");
            var entryPoints = result.Applications.Sum(application => application.EntryPoints.Count);
            var registrationValues = result.Applications.Sum(application => application.Application.RegistrationValues.Count);
            output.AppendLine($"软件入口：{entryPoints:N0} 条（开始菜单、桌面快捷方式或 App Paths）· 安全登记元数据：{registrationValues:N0} 项");
            foreach (var issue in result.Issues) output.AppendLine($"[{issue.Code}] {issue.Path}\n{issue.Message}");
            output.AppendLine("请保留源电脑数据，直到目标电脑已恢复并验证资料完整、软件操作正常。");
            ResultText.Text = output.ToString();
            _finished = result.CaptureComplete;
        }
        catch (OperationCanceledException exception) { ResultText.Text = $"备份已取消。源数据保持原样。\n{exception.Message}\n请保留问题记录并使用新名称重新备份。"; }
        catch (Exception ex) { ResultText.Text = $"备份未完成：{ex.Message}\n请保留源数据，处理问题后使用新的数据包名称重试。"; }
        finally
        {
            _progress?.Dispose(); _progress = null;
            _operation?.Dispose(); _operation = null;
            InputPanel.IsEnabled = true; ClosedApplications.IsEnabled = true; CancelButton.Content = "关闭"; CancelButton.IsEnabled = true;
            TransferProgressBar.Visibility = Visibility.Collapsed;
            InputsChanged(this, new RoutedEventArgs());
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
