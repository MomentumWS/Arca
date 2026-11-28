using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AppPort.Core;

namespace AppPort.Desktop;

public sealed class RuleCatalogWindow : Window
{
    public RuleCatalogWindow(IReadOnlyList<AdapterRule> rules)
    {
        Style = (Style)FindResource(typeof(Window));
        Title = "软件位置规则 · 栖迁 Arca";
        Width = 900; Height = 650; MinWidth = 720; MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = new SolidColorBrush(Color.FromRgb(243, 246, 250));
        var layout = new Grid { Margin = new Thickness(22), Background = Background };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var title = new TextBlock
        {
            Text = $"已收录 {rules.Count} 条位置发现规则。选择软件查看范围与官方来源。\n这些规则尚未完成迁移与恢复验证。",
            Margin = new Thickness(0, 0, 0, 18), FontSize = 14, TextWrapping = TextWrapping.Wrap
        };
        layout.Children.Add(title);
        var content = new Grid();
        Grid.SetRow(content, 1);
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var list = new ListBox { DisplayMemberPath = nameof(CatalogItem.Name) };
        var details = new TextBox
        {
            IsReadOnly = true, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(14),
            Background = Brushes.White, BorderBrush = new SolidColorBrush(Color.FromRgb(223, 231, 239))
        };
        var items = rules.Select(rule => new CatalogItem(rule.DisplayName.Length > 0 ? rule.DisplayName : rule.Id, rule))
            .OrderBy(item => item.Name).ToList();
        list.ItemsSource = items;
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedItem is not CatalogItem selected) return;
            var rule = selected.Rule;
            var locations = rule.Locations.Select(location =>
                $"• {location.Label}\n  {location.Path}" +
                (location.ChildNamePattern.Length == 0 ? "" : $"\n  一级配置目录匹配：{location.ChildNamePattern}") +
                (location.ChildRelativePath.Length == 0 ? "" : $"\n  子目录内位置：{location.ChildRelativePath}") +
                (location.RegistryView.Length == 0 ? "" : $" · {location.RegistryView}") +
                $"\n  {(location.Suggested ? "位置存在时建议纳入" : "需逐项确认，默认不勾选")}");
            details.Text = $"{selected.Name}\n{rule.Id} @ {rule.Version}\n\n{rule.Strategy}\n\n" +
                string.Join("\n\n", locations) + "\n\n注意事项\n" + string.Join("\n", rule.Notes) +
                "\n\n官方来源\n" + string.Join("\n", rule.Sources);
        };
        list.SelectedIndex = items.Count > 0 ? 0 : -1;
        content.Children.Add(list);
        Grid.SetColumn(details, 2); content.Children.Add(details);
        layout.Children.Add(content);
        Content = layout;
    }

    private sealed record CatalogItem(string Name, AdapterRule Rule);
}
