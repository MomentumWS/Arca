namespace AppPort.Core;

public enum AssociationKind { File, Directory, Registry }
public enum EvidenceKind { DocumentedRule, NameCandidate, InstallationMetadata, UserAdded }
public enum Availability { Present, Missing, Inaccessible, Skipped }

public sealed record InstalledApp
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string InstallLocation { get; init; } = "";
    public string DisplayIcon { get; init; } = "";
    public string Source { get; init; } = "";
    public string RegistryView { get; init; } = "";
    public bool ManuallyAdded { get; init; }
    /// <summary>Safe display metadata captured from the source uninstall record. Executable maintenance commands are excluded.</summary>
    public List<RegistryValueData> RegistrationValues { get; init; } = [];
}

public sealed record Association
{
    public required string Id { get; init; }
    public required string Label { get; init; }
    public required string Path { get; init; }
    public string PortablePath { get; init; } = "";
    public AssociationKind Kind { get; init; }
    public EvidenceKind EvidenceKind { get; init; }
    public required string Evidence { get; init; }
    public Availability Availability { get; init; }
    public string RegistryView { get; init; } = "";
    public string RuleId { get; init; } = "";
    public string RuleVersion { get; init; } = "";
    public string Category { get; init; } = "";
    public bool Suggested { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsRecommended => Availability == Availability.Present &&
        (EvidenceKind == EvidenceKind.UserAdded ||
        (Suggested && EvidenceKind == EvidenceKind.DocumentedRule && Kind != AssociationKind.Registry &&
         !PortablePath.StartsWith("{InstallDir}", StringComparison.OrdinalIgnoreCase)));
}

public sealed record AppAssessment
{
    public required InstalledApp App { get; init; }
    public string Strategy { get; init; } = "需要适配后确定迁移方式";
    public List<string> RuleIds { get; init; } = [];
    public List<Association> Associations { get; init; } = [];
    public List<string> Notes { get; init; } = [];
    public bool MigrationVerified => false;
}

public sealed record ScanSnapshot
{
    public string SchemaVersion { get; init; } = "1.0";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    public bool IsDemo { get; init; }
    public string Scope { get; init; } = "当前用户与本机 Win32 卸载记录；不含完整商店应用、其他用户和全盘便携软件。";
    public List<AppAssessment> Applications { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
}

public sealed record ScanProgress(string Message, int Completed, int Total);

public sealed record SizeEstimate(long Bytes, long Files, int Skipped, bool Complete, string Note)
{
    public string Display => $"{(Complete ? "" : "至少 ")}{FormatBytes(Bytes)} · {Files:N0} 个文件";
    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.##} MB",
        >= 1L << 10 => $"{bytes / (double)(1L << 10):0.##} KB",
        _ => $"{bytes} B"
    };
}

public sealed record PlanSelection(AppAssessment Assessment, IReadOnlyCollection<string> AssociationIds);

public sealed record PlanApplication(
    InstalledApp Application, string Strategy, bool MigrationVerified,
    List<string> Notes, List<Association> SelectedAssociations)
{
    public List<string> RuleIds { get; init; } = [];
}

public sealed record MigrationPlan
{
    public string SchemaVersion { get; init; } = "1.0";
    public string Kind { get; init; } = "AppPort.PreviewOnly";
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset ScannedAt { get; init; }
    public bool IsDemo { get; init; }
    public bool ContainsBackedUpData => false;
    public bool CanRestore => false;
    public string Notice => "仅为迁移计划；不包含软件、文件内容、注册表值或备份数据，不能用于恢复。";
    public List<PlanApplication> Applications { get; init; } = [];
    public List<string> Warnings { get; init; } = [];
}
