namespace AppPort.Core;

public enum BundleState { InProgress, Incomplete, Complete }
public enum TransferIssueLevel { Information, Error }
public enum RestoreConflictPolicy { KeepExisting, ReplaceWithRollback }

public sealed record TransferIssue(string Code, string Path, string Message, TransferIssueLevel Level = TransferIssueLevel.Error);
public sealed record TransferProgress(string Stage, string CurrentItem, long FilesCompleted, long BytesCompleted);
public sealed record BlobChunk(string Sha256, int Length);
public sealed record StoredContent(long Length, string Sha256, List<BlobChunk> Chunks);
public sealed record BackupStream(string Name, StoredContent Content);

public sealed record BackupFile
{
    public required string RootId { get; init; }
    public required string RelativePath { get; init; }
    public bool IsDirectory { get; init; }
    public DateTime LastWriteTimeUtc { get; init; }
    public FileAttributes Attributes { get; init; }
    public StoredContent? Content { get; init; }
    public List<BackupStream> AlternateStreams { get; init; } = [];
}

public sealed record BackupRoot
{
    public required string Id { get; init; }
    public required string ApplicationId { get; init; }
    public required Association Source { get; init; }
    public StoredContent? RegistryContent { get; set; }
}

public sealed record BackupApplication(InstalledApp Application, List<string> RuleIds, List<string> Notes)
{
    public List<ApplicationEntryPoint> EntryPoints { get; init; } = [];
}
public sealed record ApplicationEntryPoint(string Name, string RelativeExecutable, string Arguments = "", string RelativeWorkingDirectory = "");
public sealed record WindowsIntegrationOptions
{
    public bool CreateStartMenu { get; init; }
    public bool RegisterApplications { get; init; }
}

public sealed record BackupManifest
{
    public string Format { get; init; } = "Arca.Bundle";
    public int Version { get; init; } = 1;
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    public BundleState State { get; set; } = BundleState.InProgress;
    public bool CaptureComplete => State == BundleState.Complete;
    public bool ApplicationVerified => false;
    public string Scope { get; init; } = "已选软件的已发现及手动补充内容；尚未验证全部外部引用、依赖、授权及机器绑定数据。";
    public string Consistency { get; init; } = "用户确认软件已关闭；不是应用 VSS 快照或数据库在线备份。";
    public List<BackupApplication> Applications { get; init; } = [];
    public List<BackupRoot> Roots { get; init; } = [];
    public List<BackupFile> Files { get; init; } = [];
    public List<TransferIssue> Issues { get; init; } = [];
}

public sealed record BackupRequest
{
    public required string DestinationDirectory { get; init; }
    public required MigrationPlan Plan { get; init; }
    public string? Password { get; init; }
    public bool ApplicationsClosed { get; init; }
    public bool RequireFullKnownScope { get; init; }
    // Legacy callers can still create directory bundles; desktop and CLI choose the single-file container.
    public bool CreateArchive { get; init; }
}

public sealed record RestoreMapping(string RootId, string TargetPath, bool ApplyRegistry = false);

public sealed record RestoreRequest
{
    public required string BundleDirectory { get; init; }
    public string? Password { get; init; }
    public required List<RestoreMapping> Mappings { get; init; }
    public RestoreConflictPolicy ConflictPolicy { get; init; } = RestoreConflictPolicy.KeepExisting;
    public bool AllowMachineRegistry { get; init; }
    public required string JournalDirectory { get; init; }
    public bool ApplicationsClosed { get; init; }
    public WindowsIntegrationOptions? WindowsIntegration { get; init; }
    public bool RemapRegistryPaths { get; init; }
}

public sealed record RestoreResult
{
    public bool Completed { get; init; }
    public long RestoredFiles { get; init; }
    public long BytesRestored { get; init; }
    public List<TransferIssue> Issues { get; init; } = [];
    public List<string> RollbackLocations { get; init; } = [];
    public string JournalPath { get; init; } = "";
}

public sealed record RegistryValueData(string Name, string Kind, string DataJson);
public sealed record RegistryKeyData(string RelativePath, List<RegistryValueData> Values);
public sealed record RegistrySnapshot
{
    public required string RootPath { get; init; }
    public required string View { get; init; }
    public List<RegistryKeyData> Keys { get; init; } = [];
    public List<TransferIssue> Issues { get; init; } = [];
}

public sealed record AlternateStreamInfo(string Name, long Length);
