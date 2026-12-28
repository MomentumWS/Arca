using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;
using System.Text.Unicode;
using System.Text.RegularExpressions;

namespace AppPort.Core;

public sealed class RuleCatalog
{
    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly Dictionary<AdapterRule, (Regex Name, Regex? Publisher)> _matchers = [];
    public List<AdapterRule> Rules { get; } = [];
    public List<string> Warnings { get; } = [];

    public RuleCatalog(string? directory = null)
    {
        directory ??= Path.Combine(AppContext.BaseDirectory, "adapters");
        if (!Directory.Exists(directory))
        {
            Warnings.Add("未找到 adapters 规则目录；仍可发现安装信息和名称候选项。");
            return;
        }
        string[] ruleFiles;
        try { ruleFiles = Directory.GetFiles(directory, "*.json"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Warnings.Add($"无法枚举规则目录：{ex.GetType().Name}；将仅发现安装信息和名称候选项。");
            return;
        }
        foreach (var file in ruleFiles.Order())
        {
            try
            {
                if (new FileInfo(file).Length > 256 * 1024) throw new InvalidDataException("规则超过 256 KB");
                var rule = JsonSerializer.Deserialize<AdapterRule>(File.ReadAllText(file), JsonOptions)
                    ?? throw new InvalidDataException("规则为空");
                if (rule.SchemaVersion != 1 || rule.Validation != "discovery-only" ||
                    string.IsNullOrWhiteSpace(rule.Id) || string.IsNullOrWhiteSpace(rule.Version) ||
                    rule.Locations is null || rule.Notes is null || rule.Sources is null ||
                    rule.DisplayName is null || rule.Strategy is null ||
                    string.IsNullOrWhiteSpace(rule.NamePattern) || rule.PublisherPattern is null ||
                    rule.Locations.Any(l => l is null || string.IsNullOrWhiteSpace(l.Path) ||
                        string.IsNullOrWhiteSpace(l.Label) || l.Path.Contains('\0') || l.RegistryView is null ||
                        l.Category is null || !Enum.IsDefined(l.Kind) ||
                        !RuleLocationResolver.IsValidChildRule(l)))
                    throw new InvalidDataException("规则版本或字段不合法");
                var name = MakeRegex(rule.NamePattern);
                var publisher = rule.PublisherPattern.Length > 0 ? MakeRegex(rule.PublisherPattern) : null;
                if (Rules.Any(r => r.Id == rule.Id)) throw new InvalidDataException("规则 ID 重复");
                _matchers.Add(rule, (name, publisher));
                Rules.Add(rule);
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            { Warnings.Add($"规则 {Path.GetFileName(file)} 未加载：{ex.Message}"); }
        }
    }

    public IEnumerable<AdapterRule> Match(InstalledApp app)
    {
        foreach (var rule in Rules)
        {
            bool matches;
            try
            {
                if (!_matchers.TryGetValue(rule, out var matcher))
                {
                    matcher = (MakeRegex(rule.NamePattern), rule.PublisherPattern.Length > 0 ? MakeRegex(rule.PublisherPattern) : null);
                    _matchers.Add(rule, matcher);
                }
                matches = matcher.Name.IsMatch(app.Name) && (matcher.Publisher?.IsMatch(app.Publisher) ?? true);
            }
            catch (RegexMatchTimeoutException) { matches = false; }
            if (matches) yield return rule;
        }
    }

    private static Regex MakeRegex(string pattern) =>
        new(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
}
