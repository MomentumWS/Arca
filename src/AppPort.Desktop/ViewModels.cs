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
    public AssociationItem(Association association)
    {
        Association = association;
        _isSelected = association.Suggested && CanSelect;
    }

    public Association Association { get; }
    public string Label => Association.Label;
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
        Availability.Present => "位置存在",
        Availability.Missing => "未找到",
        Availability.Inaccessible => "无法访问",
        _ => "已跳过"
    };
    public string StatusBackground => CanSelect ? "#EAF1FF" : "#F1F3F6";
    public string StatusForeground => CanSelect ? "#4263B7" : "#5D6B85";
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
    public AppItem(AppAssessment assessment)
    {
        Assessment = assessment;
        Associations = new ObservableCollection<AssociationItem>(
            assessment.Associations.Select(association => new AssociationItem(association)));
        foreach (var association in Associations)
            association.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(AssociationItem.IsSelected))
                {
                    Raise(nameof(AssociationSummary));
                    SelectionChanged?.Invoke(this, EventArgs.Empty);
                }
            };
        _ = LoadIconAsync();
    }

    public event EventHandler? SelectionChanged;
    public AppAssessment Assessment { get; private set; }
    public ObservableCollection<AssociationItem> Associations { get; }
    public string Name => Assessment.App.Name;
    public ImageSource Icon => _icon;
    public string Monogram => Name.Trim().FirstOrDefault().ToString().ToUpperInvariant();
    public string CheckLabel => $"选择软件 {Name}";
    public string Subtitle => string.Join(" · ", new[] { Assessment.App.Version, Assessment.App.Publisher }
        .Where(value => !string.IsNullOrWhiteSpace(value))) is { Length: > 0 } subtitle ? subtitle : "版本或发布者未提供";
    public string SourceDetails => Assessment.App.Source;
    public string DetailSubtitle => $"{Subtitle} · " +
        (Assessment.App.Source.StartsWith("HKCU", StringComparison.Ordinal) ? "当前用户安装" :
            Assessment.App.Source.StartsWith("HKLM", StringComparison.Ordinal) ? "本机安装" : "手动或示例记录") +
        (string.IsNullOrWhiteSpace(Assessment.App.RegistryView) ? "" : $" · {Assessment.App.RegistryView}");
    public string InstallLocation => string.IsNullOrWhiteSpace(Assessment.App.InstallLocation)
        ? "安装目录未提供" : $"安装位置：{Assessment.App.InstallLocation}";
    public string Strategy => Assessment.Strategy;
    public List<string> Notes => Assessment.Notes;
    public bool HasNoAssociations => Associations.Count == 0;
    public string AssociationSummary =>
        $"{Associations.Count} 个关联位置 · {Associations.Count(association => association.IsSelected)} 项已选";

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
        if (Associations.Any(item => string.Equals(item.Association.Path, association.Path, StringComparison.OrdinalIgnoreCase))) return;
        Assessment = Assessment with { Associations = [.. Assessment.Associations, association] };
        var item = new AssociationItem(association) { IsSelected = association.Availability == Availability.Present };
        item.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AssociationItem.IsSelected))
            {
                Raise(nameof(AssociationSummary));
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            }
        };
        Associations.Add(item);
        Raise(nameof(AssociationSummary));
        Raise(nameof(HasNoAssociations));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}
