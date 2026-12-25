using System.Security;
using System.Security.Cryptography;
using System.Text.Json;

namespace AppPort.Core;

public sealed record RollbackResult(bool Completed, int FilesRolledBack, List<TransferIssue> Issues, string JournalPath);

/// <summary>Safely reverses file changes recorded by one Arca restore run.</summary>
public static class RestoreRollback
{
    public static Task<RollbackResult> RollbackAsync(string journalPath, CancellationToken cancellationToken = default,
        bool allowMachineRegistry = false) =>
        RunAsync(journalPath, extractionOnly: false, allowMachineRegistry, cancellationToken);

    /// <summary>CLI rollback is restricted to files beneath its original extraction directory.</summary>
    public static Task<RollbackResult> RollbackExtractionAsync(string journalPath, CancellationToken cancellationToken = default) =>
        RunAsync(journalPath, extractionOnly: true, allowMachineRegistry: false, cancellationToken);

    private static async Task<RollbackResult> RunAsync(string journalPath, bool extractionOnly, bool allowMachineRegistry, CancellationToken cancellationToken)
    {
        journalPath = Path.GetFullPath(journalPath);
        if (!PathPolicy.IsLocalAbsolute(journalPath) || !Path.GetFileName(journalPath).Equals("restore-journal.json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 Arca 恢复目录中的 restore-journal.json。", nameof(journalPath));
        if (!File.Exists(journalPath)) throw new FileNotFoundException("恢复日志不存在。", journalPath);
        RestoreEngine.EnsureSafePath(journalPath, bundleDirectory: null);

        var journal = JsonSerializer.Deserialize<RollbackJournal>(await File.ReadAllTextAsync(journalPath, cancellationToken), RuleCatalog.JsonOptions)
            ?? throw new InvalidDataException("恢复日志为空或格式无效。");
        if (journal.Entries is null || journal.Entries.Any(entry => entry is null || string.IsNullOrWhiteSpace(entry.Kind) || string.IsNullOrWhiteSpace(entry.Status)))
            throw new InvalidDataException("恢复日志的记录格式无效。");
        if (extractionOnly) ValidateExtraction(journalPath, journal);
        var issues = new List<TransferIssue>();
        var rolledBack = 0;
        foreach (var entry in journal.Entries.AsEnumerable().Reverse())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!entry.Status.Equals("Applied", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new("RollbackUnconfirmed", entry.Target, "恢复日志未确认这项写入是否完成，未改动目标，请手动核对。"));
                continue;
            }
            try
            {
                if (entry.Kind.Equals("File", StringComparison.OrdinalIgnoreCase))
                {
                    await RollbackFileAsync(entry, Path.GetDirectoryName(journalPath)!, cancellationToken);
                    rolledBack++;
                }
                else if (entry.Kind.Equals("Registry", StringComparison.OrdinalIgnoreCase))
                {
                    RollbackRegistry(entry, Path.GetDirectoryName(journalPath)!, allowMachineRegistry, cancellationToken);
                    rolledBack++;
                }
                else
                    issues.Add(new("RollbackUnsupportedEntry", entry.Target, "日志包含当前版本无法安全回滚的项目类型。"));
            }
            catch (RollbackConflictException exception)
            { issues.Add(new("RollbackConflict", entry.Target, exception.Message)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or SecurityException or ArgumentException or JsonException)
            { issues.Add(new("RollbackFailed", entry.Target, $"{exception.GetType().Name}：{exception.Message}\n{exception.StackTrace}")); }
        }

        var completed = issues.All(issue => issue.Level != TransferIssueLevel.Error);
        var resultPath = Path.Combine(Path.GetDirectoryName(journalPath)!, "rollback-result.json");
        var result = new { Completed = completed, FilesRolledBack = rolledBack, FinishedAt = DateTimeOffset.Now, Issues = issues };
        RestoreEngine.EnsureSafePath(resultPath, bundleDirectory: null);
        await RestoreEngine.SaveJsonAsync(resultPath, result, cancellationToken);
        return new(completed, rolledBack, issues, resultPath);
    }

    // Validate the entire CLI journal first, so an out-of-scope entry cannot cause a partial rollback.
    private static void ValidateExtraction(string path, RollbackJournal journal)
    {
        var run = Directory.GetParent(path)!;
        const string prefix = "arca-restore-";
        if (run.Parent?.Name != "Arca-RestoreJournal" || run.Parent.Parent is not { } destination ||
            !run.Name.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(run.Name[prefix.Length..], "N", out _) ||
            !BundleStore.SafeId(journal.BundleId))
            throw new InvalidDataException("请选择原提取目录内的 Arca 命令行恢复日志。");
        RestoreEngine.EnsureSafePath(destination.FullName, bundleDirectory: null);
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in journal.Entries)
        {
            if (entry.Kind != "File" || entry.Status is not ("Applied" or "Prepared") ||
                !PathPolicy.IsLocalAbsolute(entry.Target) || !PathPolicy.IsWithin(entry.Target, destination.FullName) ||
                PathPolicy.IsWithin(entry.Target, run.Parent.FullName) || !targets.Add(Path.GetFullPath(entry.Target)))
                throw new InvalidDataException("命令行只能撤销本次提取目录内的文件，不能处理外部路径或注册表。");
            var relative = Path.GetRelativePath(destination.FullName, entry.Target);
            var parts = relative.Split(Path.DirectorySeparatorChar);
            if (!BundleStore.SafeRelative(relative) || parts.Length < 3 || parts[0].Length < 10 ||
                parts[0][^9] != '-' || !parts[0][^8..].All(char.IsAsciiHexDigit) ||
                parts[1] is not ("Programs" or "Data" or "Registry") ||
                entry.AppliedLength < 0 || !BundleStore.IsHash(entry.AppliedSha256) || entry.AppliedStreams is null ||
                entry.AppliedStreams.Any(s => s is null || !AlternateDataStreams.IsValidName(s.Name) || s.Length < 0 || !BundleStore.IsHash(s.Sha256)) ||
                entry.AppliedStreams.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != entry.AppliedStreams.Count)
                throw new InvalidDataException("日志中的目标或内容指纹与提取格式不匹配。");
            ValidateTarget(entry.Target);
            if (!entry.PreviousExisted) continue;
            var copy = entry.PreviousCopy;
            if (string.IsNullOrEmpty(copy) || !PathPolicy.IsLocalAbsolute(copy) ||
                !string.Equals(Path.GetDirectoryName(Path.GetFullPath(copy)), Path.Combine(run.FullName, "files"), StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(copy) != ".previous" || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(copy), "N", out _))
                throw new InvalidDataException("旧副本不属于本次提取日志。");
            ValidateOwnedArtifact(copy, run.FullName);
        }
    }

    private static async Task RollbackFileAsync(RollbackEntry entry, string journalDirectory, CancellationToken token)
    {
        ValidateTarget(entry.Target);
        if (!File.Exists(entry.Target)) throw new RollbackConflictException("目标文件已不存在，无法确认它是否仍是本次恢复写入的内容。");
        if (entry.AppliedLength < 0 || string.IsNullOrWhiteSpace(entry.AppliedSha256))
            throw new InvalidDataException("旧版恢复日志没有保存本次写入内容的指纹，无法安全判断目标是否被用户修改。");
        if (!await MatchesAppliedAsync(entry, token)) throw new RollbackConflictException("目标文件已被修改，保留现状，未覆盖用户当前内容。");

        if (entry.PreviousExisted)
        {
            if (string.IsNullOrWhiteSpace(entry.PreviousCopy) || !File.Exists(entry.PreviousCopy))
                throw new IOException("覆盖前副本不存在，无法恢复原文件。");
            ValidateOwnedArtifact(entry.PreviousCopy, journalDirectory);
            // Finish the complete prior file (including named streams) beside the target before replacing it.
            var staged = Path.Combine(Path.GetDirectoryName(entry.Target)!, ".arca-undo-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await RestoreEngine.CopyPreviousFileAsync(entry.PreviousCopy, staged, token);
                ValidateTarget(entry.Target);
                if (!await MatchesAppliedAsync(entry, token))
                    throw new RollbackConflictException("准备撤销期间目标已改变，已保留当前内容。");
                token.ThrowIfCancellationRequested();
                File.Move(staged, entry.Target, overwrite: true);
            }
            finally { if (File.Exists(staged)) File.Delete(staged); }
        }
        else
        {
            // Removing the file also removes its streams. A failed deletion must leave the streams intact.
            token.ThrowIfCancellationRequested();
            File.Delete(entry.Target);
        }
    }

    private static void RollbackRegistry(RollbackEntry entry, string journalDirectory, bool allowMachineRegistry, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(entry.AppliedCopy) || !File.Exists(entry.AppliedCopy))
            throw new IOException("注册表前后快照不完整，无法安全回滚。");
        ValidateOwnedArtifact(entry.AppliedCopy, journalDirectory);
        var applied = JsonSerializer.Deserialize<RegistrySnapshot>(File.ReadAllText(entry.AppliedCopy), RuleCatalog.JsonOptions)
            ?? throw new InvalidDataException("恢复后的注册表快照无效。");
        var view = entry.RegistryView ?? "";
        RegistryDataStore.ValidatePath(entry.Target, allowMachineRegistry);
        RegistryDataStore.ValidateSnapshot(applied, entry.Target, view, allowMachineRegistry);
        var current = RegistryDataStore.Capture(entry.Target, view, token);
        if (!RegistryDataStore.SameState(applied, current))
            throw new RollbackConflictException("目标注册表已被修改，保留当前设置。");
        if (string.IsNullOrWhiteSpace(entry.PreviousCopy) || !File.Exists(entry.PreviousCopy))
            throw new IOException("覆盖前注册表快照不存在，无法恢复原设置。");
        ValidateOwnedArtifact(entry.PreviousCopy, journalDirectory);
        var previous = JsonSerializer.Deserialize<RegistrySnapshot>(File.ReadAllText(entry.PreviousCopy), RuleCatalog.JsonOptions)
            ?? throw new InvalidDataException("覆盖前注册表快照无效。");
        if (entry.PreviousExisted == RegistryDataStore.IsMissing(previous))
            throw new InvalidDataException("原注册表快照与日志记录不一致。");
        RegistryDataStore.UndoMerge(previous, applied, allowMachineRegistry, token);
    }

    private static async Task<bool> MatchesAppliedAsync(RollbackEntry entry, CancellationToken token)
    {
        await using var input = new FileStream(entry.Target, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
        if (input.Length != entry.AppliedLength) return false;
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(input, token));
        if (!hash.Equals(entry.AppliedSha256, StringComparison.OrdinalIgnoreCase)) return false;
        var streams = AlternateDataStreams.Enumerate(entry.Target);
        if (streams.Count != entry.AppliedStreams.Count) return false;
        foreach (var expected in entry.AppliedStreams)
        {
            var actual = streams.FirstOrDefault(stream => stream.Name.Equals(expected.Name, StringComparison.OrdinalIgnoreCase));
            if (actual is null || actual.Length != expected.Length) return false;
            await using var stream = new FileStream(entry.Target + actual.Name, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            var streamHash = Convert.ToHexString(await SHA256.HashDataAsync(stream, token));
            if (!streamHash.Equals(expected.Sha256, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static void ValidateTarget(string path) =>
        RestoreEngine.EnsureSafePath(path, bundleDirectory: null);

    private static void ValidateOwnedArtifact(string path, string expectedParent)
    {
        if (!PathPolicy.IsLocalAbsolute(path) || !PathPolicy.IsWithin(path, expectedParent))
            throw new IOException("恢复副本路径不安全。");
        RestoreEngine.EnsureSafePath(path, bundleDirectory: null);
        if (!File.Exists(path)) throw new IOException("日志中的旧副本不存在。");
    }

    private sealed class RollbackJournal
    {
        public string BundleId { get; init; } = "";
        public List<RollbackEntry> Entries { get; init; } = [];
    }
    private sealed class RollbackEntry
    {
        public string Kind { get; init; } = "";
        public string Target { get; init; } = "";
        public string? PreviousCopy { get; init; }
        public bool PreviousExisted { get; init; }
        public string? AppliedCopy { get; init; }
        public long AppliedLength { get; init; }
        public string AppliedSha256 { get; init; } = "";
        public List<RollbackStream> AppliedStreams { get; init; } = [];
        public string? RegistryView { get; init; }
        public string Status { get; init; } = "";
    }
    private sealed record RollbackStream(string Name, long Length, string Sha256 = "");
    private sealed class RollbackConflictException(string message) : Exception(message);
}
