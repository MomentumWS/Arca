using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AppPort.Core;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace AppPort.Desktop;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(propertyName);
        return true;
    }

    protected void Raise([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class AssociationItem : ObservableObject
{
    private bool _isSelected;
    private string _sizeText = "";
    public AssociationItem(Association association, bool includeAll = false)
    {
        Association = association;
        _isSelected = CanSelect && (includeAll || IsRecommended);
    }

    public Association Association { get; }
    public string Label => Association.Label;
    public bool ShowStatusLabel => !CanSelect || Association.EvidenceKind == EvidenceKind.NameCandidate;
    public bool IsRecommended => Association.EvidenceKind == EvidenceKind.UserAdded ||
        (Association.Suggested && Association.EvidenceKind == EvidenceKind.DocumentedRule &&
         Association.Kind != AssociationKind.Registry && !Association.PortablePath.StartsWith("{InstallDir}", StringComparison.OrdinalIgnoreCase));
    public string CheckLabel => $"将 {Label} 纳入备份范围";
    public string Path => Association.Path;
    public bool CanSelect => Association.Availability == Availability.Present;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value && CanSelect);
    }
    public string Evidence => Association.Evidence;
    public string TypeAndEvidence =>
        $"{Association.Kind switch { AssociationKind.Directory => "目录", AssociationKind.File => "文件", _ => "注册表" }} · " +
        $"{Association.Category} · " +
        (Association.EvidenceKind switch
        {
            EvidenceKind.DocumentedRule => "规则已记录",
            EvidenceKind.NameCandidate => "推测关联 · 需确认",
            EvidenceKind.InstallationMetadata => "安装信息",
            EvidenceKind.UserAdded => "用户指定",
            _ => "待确认"
        });
    public string StatusLabel => Association.Availability switch
    {
        Availability.Present => Association.EvidenceKind == EvidenceKind.NameCandidate ? "请核对" : "可备份",
        Availability.Missing => "未找到",
        Availability.Inaccessible => "无法访问",
        _ => "已跳过"
    };
    private bool NeedsReview => Association.Availability is Availability.Inaccessible or Availability.Skipped ||
        CanSelect && Association.EvidenceKind == EvidenceKind.NameCandidate;
    public string StatusForeground => NeedsReview ? "#875415" : CanSelect ? "#2C52AD" : "#596983";
    public bool HasRule => !string.IsNullOrWhiteSpace(Association.RuleId);
    public string RuleSummary => $"规则：{Association.RuleId} / {Association.RuleVersion}" +
        (string.IsNullOrWhiteSpace(Association.RegistryView) ? "" : $" · {Association.RegistryView}");
    public bool HasPortablePath => !string.IsNullOrWhiteSpace(Association.PortablePath) &&
                                  !string.Equals(Association.Path, Association.PortablePath, StringComparison.OrdinalIgnoreCase);
    public string PortablePathLabel => $"目标路径标记：{Association.PortablePath}";
    public bool HasSize => !string.IsNullOrWhiteSpace(SizeText);
    public string SizeText
    {
        get => _sizeText;
        set
        {
            if (Set(ref _sizeText, value)) Raise(nameof(HasSize));
        }
    }
}

public sealed class AppItem : ObservableObject
{
    private bool _isSelected;
    private ImageSource _icon = AppIconLoader.Placeholder;
    private readonly Dispatcher _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
    public AppItem(AppAssessment assessment, bool includeAll = false)
    {
        Assessment = assessment;
        Associations = new ObservableCollection<AssociationItem>(
            assessment.Associations.Select(association => new AssociationItem(association, includeAll)));
        foreach (var association in Associations) association.PropertyChanged += LocationChanged;
        _ = LoadIconAsync();
    }

    public event EventHandler? SelectionChanged;
    public AppAssessment Assessment { get; private set; }
    public ObservableCollection<AssociationItem> Associations { get; }
    public string Name => Assessment.App.Name;
    public ImageSource Icon => _icon;
    public string CheckLabel => $"选择软件 {Name}";
    public string Subtitle => string.Join(" · ", new[] { Assessment.App.Version, Assessment.App.Publisher }
        .Where(value => !string.IsNullOrWhiteSpace(value))) is { Length: > 0 } subtitle ? subtitle : "版本或发布者未提供";
    public string SourceDetails => Assessment.App.Source;
    public string DetailSubtitle => Assessment.App.Source == "从规则查找设置" ? "按规则查找的设置与资料" :
        Assessment.App.Source.StartsWith("示例", StringComparison.Ordinal) ? Subtitle : $"{Subtitle} · " +
        (Assessment.App.Source.StartsWith("HKCU", StringComparison.Ordinal) ? "当前用户安装" :
            Assessment.App.Source.StartsWith("HKLM", StringComparison.Ordinal) ? "本机安装" : "手动或示例记录") +
        (Assessment.App.RegistryView switch { "Registry64" => " · 64 位视图", "Registry32" => " · 32 位视图", _ => "" });
    public bool HasInstallPath => !string.IsNullOrWhiteSpace(Assessment.App.InstallLocation);
    public string InstallLocation => string.IsNullOrWhiteSpace(Assessment.App.InstallLocation)
        ? "安装目录未提供" : $"安装位置：{Assessment.App.InstallLocation}";
    public string Strategy => Assessment.Strategy;
    public List<string> Notes => Assessment.Notes;
    public bool HasNoAssociations => Associations.Count == 0;
    public bool HasMissing => HasAvailable && Associations.Any(item => item.Association.Availability == Availability.Missing);
    public IEnumerable<AssociationItem> VisibleAssociations => ShowMissing || !HasAvailable
        ? Associations : Associations.Where(item => item.Association.Availability != Availability.Missing);
    public bool HasAvailable => Associations.Any(item => item.CanSelect);
    private bool _showMissing;
    public bool ShowMissing
    {
        get => _showMissing;
        set
        {
            if (Set(ref _showMissing, value)) Raise(nameof(VisibleAssociations));
        }
    }
    public string MissingLabel => $"显示未找到的位置（{Associations.Count(item => item.Association.Availability == Availability.Missing)}）";
    public bool HasExcludedLocations => Associations.Any(location => location.CanSelect && !location.IsSelected);
    public bool HasFullProgramSelection =>
        !HasExcludedLocations && Associations.All(item => item.Association.Availability is Availability.Present or Availability.Missing) &&
        Associations.Any(item => item.IsSelected && item.Association.Kind == AssociationKind.Directory &&
            item.Path.Equals(Assessment.App.InstallLocation, StringComparison.OrdinalIgnoreCase));
    public int SelectedLocationCount => Associations.Count(location => location.IsSelected);
    public int AttentionCount => Associations.Count(location =>
        location.Association.Availability is Availability.Inaccessible or Availability.Skipped ||
        location.CanSelect && location.Association.EvidenceKind == EvidenceKind.NameCandidate);
    public string AssociationSummary => $"已勾选 {SelectedLocationCount} / {Associations.Count} 个位置";
    public string ListSummary => SelectedLocationCount == 0 ? "请选择要保存的位置" : $"已选 {SelectedLocationCount} 个位置";
    public string ScopeSummary
    {
        get
        {
            var selected = Associations.Where(location => location.IsSelected).Select(location => location.Association).ToList();
            var program = selected.Count(source => EnvironmentRestorePlanner.IsProgramSource(Assessment.App, source));
            var registry = selected.Count(source => source.Kind == AssociationKind.Registry);
            return $"程序 {program}   ·   资料 {selected.Count - program - registry}   ·   注册表 {registry}";
        }
    }

    private void LocationChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(AssociationItem.IsSelected)) return;
        if (sender is AssociationItem { IsSelected: true }) IsSelected = true;
        NotifyScopeChanged();
    }

    private void NotifyScopeChanged()
    {
        Raise(nameof(AssociationSummary));
        Raise(nameof(ListSummary));
        Raise(nameof(ScopeSummary));
        Raise(nameof(HasExcludedLocations));
        Raise(nameof(SelectedLocationCount));
        Raise(nameof(AttentionCount));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task LoadIconAsync()
    {
        var icon = await AppIconLoader.LoadAsync(Assessment.App).ConfigureAwait(false);
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
        try
        {
            await _dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(_icon, icon)) { _icon = icon; Raise(nameof(Icon)); }
            });
        }
        catch (TaskCanceledException) { }
        catch (InvalidOperationException) when (_dispatcher.HasShutdownStarted) { }
    }
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (Set(ref _isSelected, value)) SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void AddAssociation(Association association)
    {
        var existing = Associations.FirstOrDefault(item => item.Association.Kind == association.Kind &&
            string.Equals(item.Path, association.Path, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.IsSelected = true;
            return;
        }
        Assessment = Assessment with { Associations = [.. Assessment.Associations, association] };
        var item = new AssociationItem(association, includeAll: true);
        item.PropertyChanged += LocationChanged;
        Associations.Add(item);
        Raise(nameof(HasNoAssociations));
        Raise(nameof(HasAvailable));
        Raise(nameof(HasMissing));
        Raise(nameof(VisibleAssociations));
        NotifyScopeChanged();
    }
}
