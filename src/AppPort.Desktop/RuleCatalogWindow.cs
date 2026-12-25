using System.Windows;
using System.Windows.Controls;
using AppPort.Core;

namespace AppPort.Desktop;

public sealed partial class RuleCatalogWindow : Window
{
    private readonly List<CatalogItem> _items;

    public RuleCatalogWindow(IReadOnlyList<AdapterRule> rules, string? preferredId = null)
    {
        _items = rules.Select(rule => new CatalogItem(rule.DisplayName.Length > 0 ? rule.DisplayName : rule.Id, rule))
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        InitializeComponent();
        App.FitToWorkArea(this);
        Filter(preferredId);
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (RuleList is not null) Filter((RuleList.SelectedItem as CatalogItem)?.Rule.Id);
    }

    private void ClearFilter_Click(object sender, RoutedEventArgs e)
    {
        RuleSearch.Clear();
        RuleSearch.Focus();
    }

    private void Filter(string? preferredId)
    {
        var query = RuleSearch.Text.Trim();
        var matches = _items.Where(item => item.Matches(query)).ToList();
        ClearFilter.Visibility = RuleSearch.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        ResultCount.Text = $"{matches.Count} / {_items.Count}";
        RuleList.ItemsSource = matches;
        var selected = matches.FirstOrDefault(item => item.Rule.Id == preferredId) ?? matches.FirstOrDefault();
        RuleList.SelectedItem = selected;
        if (selected is not null) RuleList.ScrollIntoView(selected);
        NoResults.Visibility = selected is null ? Visibility.Visible : Visibility.Collapsed;
        RuleScroll.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RuleChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RuleList.SelectedItem is not CatalogItem item) return;
        var rule = item.Rule;
        RuleTitle.Text = item.Name;
        RuleDescription.Text = rule.Strategy;
        RuleVersion.Text = $"{rule.Id} · 规则版本 {rule.Version}";
        LocationHeading.Text = $"可查找的位置 · {rule.Locations.Count}";
        LocationList.ItemsSource = rule.Locations.Select(location => new
        {
            location.Label,
            Path = location.Path + (location.ChildNamePattern.Length == 0 ? "" : "\n子目录匹配  " + location.ChildNamePattern) +
                (location.ChildRelativePath.Length == 0 ? "" : "\n相对路径  " + location.ChildRelativePath),
            Details = string.Join("  ·  ", new[] { location.Category, location.RegistryView,
                location.Suggested ? "建议保留" : "请按需核对" }.Where(text => text.Length > 0))
        }).ToList();
        RuleNotes.Text = string.Join("\n\n", rule.Notes);
        RuleSources.Text = string.Join("\n\n", rule.Sources);
        RuleScroll.ScrollToTop();
    }

    private sealed record CatalogItem(string Name, AdapterRule Rule)
    {
        public bool Matches(string query)
        {
            bool Contains(string value) => value.Contains(query, StringComparison.OrdinalIgnoreCase);
            return query.Length == 0 || Contains(Name) || Contains(Rule.Id) ||
                Rule.Locations.Any(location => Contains(location.Label) || Contains(location.Path) ||
                    Contains(location.Category) || Contains(location.ChildRelativePath));
        }
    }
}
