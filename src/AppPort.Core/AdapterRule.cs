namespace AppPort.Core;

public sealed record AdapterRule
{
    public int SchemaVersion { get; init; } = 1;
    public required string Id { get; init; }
    public required string Version { get; init; }
    public string DisplayName { get; init; } = "";
    public required string NamePattern { get; init; }
    public string PublisherPattern { get; init; } = "";
    public string Strategy { get; init; } = "重新安装匹配版本后，按适配规则恢复";
    public string Validation { get; init; } = "discovery-only";
    public List<string> Sources { get; init; } = [];
    public List<string> Notes { get; init; } = [];
    public List<RuleLocation> Locations { get; init; } = [];
}

public sealed record RuleLocation
{
    public required string Label { get; init; }
    public required string Path { get; init; }
    public AssociationKind Kind { get; init; }
    public string Category { get; init; } = "配置";
    public string RegistryView { get; init; } = "";
    public bool Suggested { get; init; }
    public string ChildNamePattern { get; init; } = "";
    public string ChildRelativePath { get; init; } = "";
}
