using System.Security;
using System.Security.Cryptography;
using System.Text.Json;

namespace AppPort.Core;

public sealed record RollbackResult(bool Completed, int FilesRolledBack, List<TransferIssue> Issues, string JournalPath);

/// <summary>Safely reverses file changes recorded by one Arca restore run.</summary>
public static class RestoreRollback
{
    public static async Task<RollbackResult> RollbackAsync(string journalPath, CancellationToken cancellationToken = default)
    {
        journalPath = Path.GetFullPath(journalPath);
        if (!PathPolicy.IsLocalAbsolute(journalPath) || !Path.GetFileName(journalPath).Equals("restore-journal.json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 Arca 恢复目录中的 restore-journal.json。", nameof(journalPath));
        if (!File.Exists(journalPath)) throw new FileNotFoundException("恢复日志不存在。", journalPath);
        if ((File.GetAttributes(journalPath) & FileAttributes.ReparsePoint) != 0) throw new IOException("恢复日志位于链接位置，已停止回滚。");

        var journal = JsonSerializer.Deserialize<RollbackJournal>(await File.ReadAllTextAsync(journalPath, cancellationToken), RuleCatalog.JsonOptions)
            ?? throw new InvalidDataException("恢复日志为空或格式无效。");
        var issues = new List<TransferIssue>();
        var rolledBack = 0;
        foreach (var entry in journal.Entries.AsEnumerable().Reverse())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!entry.Status.Equals("Applied", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (entry.Kind.Equals("File", StringComparison.OrdinalIgnoreCase))
                {
                    await RollbackFileAsync(entry, Path.GetDirectoryName(journalPath)!, cancellationToken);
                    rolledBack++;
                }
                else if (entry.Kind.Equals("Registry", StringComparison.OrdinalIgnoreCase))
                {
                    RollbackRegistry(entry, Path.GetDirectoryName(journalPath)!, cancellationToken);
                    rolledBack++;
                }
                else
                    issues.Add(new("RollbackUnsupportedEntry", entry.Target, "日志包含当前版本无法安全回滚的项目类型。"));
            }
            catch (RollbackConflictException exception)
            { issues.Add(new("RollbackConflict", entry.Target, exception.Message)); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or SecurityException)
            { issues.Add(new("RollbackFailed", entry.Target, $"{exception.GetType().Name}：{exception.Message}\n{exception.StackTrace}")); }
        }

        var completed = issues.All(issue => issue.Level != TransferIssueLevel.Error);
        var resultPath = Path.Combine(Path.GetDirectoryName(journalPath)!, "rollback-result.json");
        var result = new { Completed = completed, FilesRolledBack = rolledBack, FinishedAt = DateTimeOffset.Now, Issues = issues };
        await RestoreEngine.SaveJsonAsync(resultPath, result, cancellationToken);
        return new(completed, rolledBack, issues, resultPath);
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
            File.SetAttributes(entry.Target, FileAttributes.Normal);
            // Removing the verified current file also removes its ADS cleanly. Recreate the
            // previous file and then restore the previous streams from the snapshot copy.
            File.Delete(entry.Target);
            File.Copy(entry.PreviousCopy, entry.Target, false);
            foreach (var stream in EnumeratePreviousStreams(entry.PreviousCopy))
                await CopyFileAsync(entry.PreviousCopy + stream.Name, entry.Target + stream.Name, token);
        }
        else
        {
            var streams = AlternateDataStreams.Enumerate(entry.Target);
            foreach (var stream in streams)
                try { File.Delete(entry.Target + stream.Name); } catch (FileNotFoundException) { }
            File.Delete(entry.Target);
        }
    }

    private static void RollbackRegistry(RollbackEntry entry, string journalDirectory, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(entry.AppliedCopy) || !File.Exists(entry.AppliedCopy))
            throw new IOException("注册表前后快照不完整，无法安全回滚。");
        ValidateOwnedArtifact(entry.AppliedCopy, journalDirectory);
        var applied = JsonSerializer.Deserialize<RegistrySnapshot>(File.ReadAllText(entry.AppliedCopy), RuleCatalog.JsonOptions)
            ?? throw new InvalidDataException("恢复后的注册表快照无效。");
        var current = RegistryDataStore.Capture(entry.Target, entry.RegistryView ?? "", token);
        if (!Equivalent(current, applied)) throw new RollbackConflictException("目标注册表已被修改，保留当前设置。");
        if (!entry.PreviousExisted)
        {
            RegistryDataStore.DeleteBranch(entry.Target, entry.RegistryView ?? "", entry.Target.StartsWith("HKLM\\", StringComparison.OrdinalIgnoreCase), token);
            return;
        }
        if (string.IsNullOrWhiteSpace(entry.PreviousCopy) || !File.Exists(entry.PreviousCopy))
            throw new IOException("覆盖前注册表快照不存在，无法恢复原设置。");
        ValidateOwnedArtifact(entry.PreviousCopy, journalDirectory);
        var previous = JsonSerializer.Deserialize<RegistrySnapshot>(File.ReadAllText(entry.PreviousCopy), RuleCatalog.JsonOptions)
            ?? throw new InvalidDataException("覆盖前注册表快照无效。");
        RegistryDataStore.Apply(previous, entry.Target, entry.RegistryView ?? "", allowMachineRegistry: false, token);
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

    private static List<RollbackStream> EnumeratePreviousStreams(string path) =>
        AlternateDataStreams.Enumerate(path).Select(stream => new RollbackStream(stream.Name, stream.Length)).ToList();

    private static async Task CopyFileAsync(string source, string target, CancellationToken token)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        await using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true);
        await input.CopyToAsync(output, token);
        await output.FlushAsync(token);
    }

    private static bool Equivalent(RegistrySnapshot first, RegistrySnapshot second) =>
        JsonSerializer.Serialize(first, RuleCatalog.JsonOptions) == JsonSerializer.Serialize(second, RuleCatalog.JsonOptions);

    private static void ValidateTarget(string path)
    {
        if (!PathPolicy.IsLocalAbsolute(path) || path.Contains('\0')) throw new InvalidDataException("回滚目标路径无效。");
        var full = Path.GetFullPath(path);
        if (Path.GetPathRoot(full) == full || PathPolicy.IsWithin(full, Environment.GetFolderPath(Environment.SpecialFolder.Windows)))
            throw new InvalidDataException("回滚目标不能是盘符根目录或 Windows 系统目录。");
        if ((File.Exists(full) || Directory.Exists(full)) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("回滚目标是链接位置，已停止操作。");
    }

    private static void ValidateOwnedArtifact(string path, string expectedParent)
    {
        var full = Path.GetFullPath(path);
        var parent = Path.GetFullPath(expectedParent);
        if (!PathPolicy.IsWithin(full, parent) || (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("恢复副本路径不安全。");
    }

    private sealed class RollbackJournal { public List<RollbackEntry> Entries { get; init; } = []; }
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
