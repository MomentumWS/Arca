using System.Security;
using System.Security.Cryptography;
using System.Text.Json;

namespace AppPort.Core;

public sealed class RestoreEngine
{
    private const FileAttributes UnsafeAttributes = FileAttributes.ReparsePoint | FileAttributes.Offline |
        (FileAttributes)0x40000 | (FileAttributes)0x400000;
    private const FileAttributes PortableAttributes = FileAttributes.ReadOnly | FileAttributes.Hidden |
        FileAttributes.System | FileAttributes.Archive | FileAttributes.NotContentIndexed;

    public Task<RestoreResult> RestoreAsync(RestoreRequest request, IProgress<TransferProgress>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => RestoreCoreAsync(request, progress, cancellationToken), CancellationToken.None);

    private static async Task<RestoreResult> RestoreCoreAsync(RestoreRequest request, IProgress<TransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!request.ApplicationsClosed) throw new InvalidOperationException("请先关闭涉及的软件，再确认开始恢复。");
        if (!Enum.IsDefined(request.ConflictPolicy)) throw new ArgumentException("未知的覆盖策略。");
        using var bundle = await BundleStore.OpenAsync(request.BundleDirectory, request.Password, cancellationToken);
        await BundleStore.VerifyAsync(bundle, progress, cancellationToken);
        if (bundle.Manifest.State == BundleState.InProgress)
            throw new InvalidDataException("备份包尚未结束，不能开始恢复。");
        var plan = await PrepareAsync(bundle, request, cancellationToken);
        var integrationRequested = request.WindowsIntegration is { } options && (options.CreateStartMenu || options.RegisterApplications);
        var integration = integrationRequested ? WindowsIntegration.CreatePlan(bundle.Manifest, request.Mappings) : [];
        cancellationToken.ThrowIfCancellationRequested();

        var accessIssues = RestoreAccessInspector.Inspect(bundle.Manifest, request.Mappings, request.JournalDirectory, request.ConflictPolicy);
        if (accessIssues.Count > 0)
        {
            accessIssues.Add(new("RestorePreflightFailed", request.JournalDirectory,
                "写入前检查未通过，尚未恢复文件、注册表或系统入口。请处理所列具体位置后重试；备份包内容保留。"));
            return new RestoreResult { Completed = false, Issues = accessIssues };
        }

        var issues = new List<TransferIssue>(bundle.Manifest.Issues);
        issues.AddRange(plan.Issues);
        if (bundle.Manifest.State != BundleState.Complete)
            issues.Add(new("SourceIncomplete", bundle.Directory, "源备份不完整；本次仅恢复已校验的数据，不能视为完整恢复。"));
        if (plan.UnselectedRoots > 0)
            issues.Add(new("UnselectedRoots", bundle.Directory, $"有 {plan.UnselectedRoots} 个备份位置未选择恢复。"));
        foreach (var registry in plan.Registry)
            issues.AddRange(registry.Snapshot.Issues);
        var journalRoot = Path.GetFullPath(request.JournalDirectory);
        var runDirectory = Path.Combine(journalRoot, "arca-restore-" + Guid.NewGuid().ToString("N"));
        var journalPath = Path.Combine(runDirectory, "restore-journal.json");
        EnsureSafePath(journalRoot, bundle.Directory);
        var journal = new RestoreJournal
        {
            BundleId = bundle.Manifest.Id, CreatedAt = DateTimeOffset.Now, Issues = issues,
            ConflictPolicy = request.ConflictPolicy.ToString()
        };
        var rollbacks = new List<string>();
        var createdDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long files = 0, bytes = 0;
        var stage = "创建恢复日志";
        var activePath = journalPath;
        try
        {
            Directory.CreateDirectory(runDirectory);
            EnsureSafePath(runDirectory, bundle.Directory);
            await SaveJournalAsync(journalPath, journal, CancellationToken.None);
            foreach (var directory in plan.Files.Where(item => item.Entry.IsDirectory).OrderBy(item => Depth(item.Target)))
            {
                stage = "创建恢复目录"; activePath = directory.Target;
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    EnsureSafePath(directory.Target, bundle.Directory);
                    var existed = Directory.Exists(directory.Target);
                    Directory.CreateDirectory(directory.Target);
                    if (!existed) createdDirectories.Add(directory.Target);
                    else issues.Add(new("ExistingDirectoryMetadataKept", directory.Target,
                        "目录已存在，保留原有目录属性；合并内容时不套用备份目录的时间与属性。", TransferIssueLevel.Information));
                }
                catch (Exception ex) when (IsFileFailure(ex))
                { issues.Add(new("DirectoryRestoreFailed", directory.Target, ex.Message)); }
            }
            foreach (var file in plan.Files.Where(item => !item.Entry.IsDirectory))
            {
                stage = "恢复文件"; activePath = file.Target;
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new("恢复文件", file.Target, files, bytes));
                if (File.Exists(file.Target) && request.ConflictPolicy == RestoreConflictPolicy.KeepExisting)
                {
                    try
                    {
                        if (await MatchesExistingAsync(file, cancellationToken))
                            issues.Add(new("ExistingFileVerified", file.Target, "现有文件及数据流与备份内容一致，已校验并保留。", TransferIssueLevel.Information));
                        else issues.Add(new("ExistingFileKept", file.Target, "目标文件已存在且内容不同，按保留策略跳过；备份数据仍在原包内。"));
                    }
                    catch (Exception ex) when (IsFileFailure(ex)) { issues.Add(new("ExistingFileCheckFailed", file.Target, ex.Message)); }
                    continue;
                }
                try
                {
                    await CommitFileAsync(file, bundle, request, runDirectory, journalPath, journal, rollbacks, cancellationToken);
                    files++;
                    bytes = checked(bytes + file.Entry.Content!.Length + file.Entry.AlternateStreams.Sum(stream => stream.Content.Length));
                }
                catch (Exception ex) when (IsFileFailure(ex))
                { issues.Add(new("FileRestoreFailed", file.Target, ex.Message)); }
                stage = "保存文件恢复日志"; activePath = journalPath;
                await SaveJournalAsync(journalPath, journal, CancellationToken.None);
            }
            foreach (var registry in plan.Registry)
            {
                stage = registry.Mapping.ApplyRegistry ? "恢复注册表" : "导出注册表数据"; activePath = registry.Mapping.TargetPath;
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new(registry.Mapping.ApplyRegistry ? "恢复注册表" : "导出注册表数据", registry.Mapping.TargetPath, files, bytes));
                try
                {
                    if (!registry.Mapping.ApplyRegistry)
                    {
                        if (File.Exists(registry.Mapping.TargetPath) && request.ConflictPolicy == RestoreConflictPolicy.KeepExisting)
                        {
                            issues.Add(new("ExistingFileKept", registry.Mapping.TargetPath, "注册表导出文件已存在，按保留策略跳过。"));
                            continue;
                        }
                        var entry = new BackupFile
                        {
                            RootId = registry.Root.Id, RelativePath = "", Content = registry.Root.RegistryContent,
                            LastWriteTimeUtc = bundle.Manifest.CreatedAt.UtcDateTime, Attributes = FileAttributes.Normal
                        };
                        await CommitFileAsync(new PreparedFile(entry, registry.Mapping.TargetPath), bundle, request,
                            runDirectory, journalPath, journal, rollbacks, cancellationToken);
                        files++;
                        bytes = checked(bytes + registry.Root.RegistryContent!.Length);
                    }
                    else
                    {
                        var previous = registry.Previous!;
                        if (request.ConflictPolicy == RestoreConflictPolicy.KeepExisting && previous.Keys.Count > 0)
                        {
                            issues.Add(new("ExistingRegistryKept", registry.Mapping.TargetPath, "目标注册表键已存在，按保留策略跳过；未覆盖现有设置。"));
                            continue;
                        }
                        var backupPath = Path.Combine(runDirectory, "registry-" + InstalledAppsReader.StableId(registry.Root.Id) + ".json");
                        await SaveJsonAsync(backupPath, previous, cancellationToken);
                        rollbacks.Add(backupPath);
                        var journalEntry = new JournalEntry
                        {
                            Kind = "Registry", Target = registry.Mapping.TargetPath, PreviousCopy = backupPath,
                            PreviousExisted = !RegistryDataStore.IsMissing(previous),
                            Status = "Prepared", RegistryView = registry.Root.Source.RegistryView
                        };
                        journal.Entries.Add(journalEntry);
                        await SaveJournalAsync(journalPath, journal, CancellationToken.None);
                        var beforeWrite = RegistryDataStore.Capture(registry.Mapping.TargetPath, registry.Root.Source.RegistryView, cancellationToken);
                        if (!RegistryDataStore.SameState(previous, beforeWrite))
                            throw new IOException("预检后目标注册表已改变，未写入此位置。请关闭相关软件并重新核对。");
                        RegistryDataStore.Apply(registry.Snapshot, registry.Mapping.TargetPath, registry.Root.Source.RegistryView,
                            request.AllowMachineRegistry, cancellationToken);
                        var readBack = RegistryDataStore.ReadVerified(registry.Snapshot, registry.Mapping.TargetPath, registry.Root.Source.RegistryView,
                            request.AllowMachineRegistry, cancellationToken);
                        var applied = RegistryDataStore.ExpectedMerge(previous, registry.Snapshot);
                        if (!RegistryDataStore.SameState(applied, readBack))
                            throw new IOException("写入后注册表与预计合并结果不符，请检查是否有其他程序正在修改设置。");
                        issues.Add(new("RegistryRestoreVerified", registry.Mapping.TargetPath,
                            "已回读应用注册表设置，键和值的类型与数据均与恢复目标一致。", TransferIssueLevel.Information));
                        var appliedPath = Path.Combine(runDirectory, "registry-applied-" + InstalledAppsReader.StableId(registry.Root.Id) + ".json");
                        await SaveJsonAsync(appliedPath, applied, cancellationToken);
                        journalEntry.AppliedCopy = appliedPath;
                        journalEntry.Status = "Applied";
                    }
                }
                catch (Exception ex) when (IsFileFailure(ex))
                { issues.Add(new("RegistryRestoreFailed", registry.Mapping.TargetPath, ex.Message)); }
                stage = "保存注册表恢复日志"; activePath = journalPath;
                await SaveJournalAsync(journalPath, journal, CancellationToken.None);
            }
            // Apply source metadata only to directories created by this run; merging into an
            // existing directory must not silently hide it or replace its prior attributes.
            foreach (var directory in plan.Files.Where(item => item.Entry.IsDirectory).OrderByDescending(item => Depth(item.Target)))
            {
                stage = "恢复目录属性"; activePath = directory.Target;
                cancellationToken.ThrowIfCancellationRequested();
                if (createdDirectories.Contains(directory.Target) && Directory.Exists(directory.Target))
                    ApplyMetadata(directory.Entry, directory.Target, issues);
            }
            if (integrationRequested)
            {
                stage = "登记开始菜单和程序入口"; activePath = Path.Combine(runDirectory, "windows-integration.json");
                var eligible = EligibleIntegrationApplications(bundle.Manifest, request.Mappings, integration, issues);
                foreach (var skipped in integration.Except(eligible))
                    issues.Add(new("WindowsIntegrationSkipped", skipped.Name,
                        "该软件有未恢复的位置或恢复错误，未创建其开始菜单和程序登记。请先处理该软件的具体错误后重试。"));
                if (eligible.Count > 0 || integration.Count == 0)
                    await WindowsIntegration.ApplyAsync(eligible, request.WindowsIntegration!, runDirectory, issues, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        { issues.Add(new("Canceled", runDirectory, "恢复已取消；已恢复的数据、旧数据副本和日志均已保留。")); }
        catch (Exception ex)
        { issues.Add(new("RestoreInterrupted", activePath,
            $"恢复在“{stage}”阶段中断。位置：{activePath}。{ex.GetType().Name} (0x{ex.HResult:X8})：{ex.Message}。已写入内容与已保存的回退数据保留。")); }
        journal.FinishedAt = DateTimeOffset.Now;
        journal.Completed = issues.All(issue => issue.Level != TransferIssueLevel.Error);
        journal.RestoredFiles = files;
        journal.BytesRestored = bytes;
        try { await SaveJournalAsync(journalPath, journal, CancellationToken.None); }
        catch (Exception ex) when (IsFileFailure(ex))
        {
            journal.Completed = false;
            issues.Add(new("RestoreJournalWriteFailed", journalPath,
                $"未能保存最终恢复日志，恢复不能标记为完成。{ex.GetType().Name} (0x{ex.HResult:X8})：{ex.Message}。请保留备份与此错误信息。"));
        }
        progress?.Report(new(journal.Completed ? "已选内容恢复完成" : "恢复结束，仍有待处理事项", journalPath, files, bytes));
        return new RestoreResult
        {
            Completed = journal.Completed, RestoredFiles = files, BytesRestored = bytes,
            Issues = issues, RollbackLocations = rollbacks, JournalPath = journalPath
        };
    }

    internal static List<WindowsApplicationEntry> EligibleIntegrationApplications(BackupManifest manifest,
        IReadOnlyList<RestoreMapping> mappings, List<WindowsApplicationEntry> integration, IReadOnlyList<TransferIssue> issues)
    {
        var selected = mappings.ToDictionary(mapping => mapping.RootId, StringComparer.Ordinal);
        var errors = issues.Where(issue => issue.Level == TransferIssueLevel.Error).ToList();
        return integration.Where(application =>
        {
            var applicationRoots = manifest.Roots.Where(root => root.ApplicationId == application.ApplicationId).ToList();
            if (applicationRoots.Any(root => !selected.ContainsKey(root.Id))) return false;
            foreach (var error in errors)
            {
                if (error.Code == "UnselectedRoots") continue; // Checked per application immediately above.
                if (error.Code == "SourceIncomplete")
                {
                    // Only a source error belonging to a known application can be isolated.
                    if (!manifest.Issues.Any(issue => issue.Level == TransferIssueLevel.Error)) return false;
                    continue;
                }
                var affected = manifest.Roots.Where(root => Contains(error.Path, root.Source.Path) ||
                    selected.TryGetValue(root.Id, out var target) && Contains(error.Path, target.TargetPath)).ToList();
                // Unknown/global failures must remain fail-closed, including journal errors.
                if (affected.Count == 0 || affected.Any(root => root.ApplicationId == application.ApplicationId)) return false;
            }
            return true;
        }).ToList();

        static bool Contains(string path, string root) => root.Length > 0 &&
            (path.Equals(root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith(root.TrimEnd('\\', '/') + "\\", StringComparison.OrdinalIgnoreCase) ||
             path.StartsWith(root.TrimEnd('\\', '/') + "/", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<PreparedPlan> PrepareAsync(OpenedBundle bundle, RestoreRequest request, CancellationToken token)
    {
        var manifest = bundle.Manifest;
        if (manifest.Roots is null || manifest.Files is null || manifest.Issues is null || request.Mappings is null)
            throw new InvalidDataException("备份清单或恢复映射不完整。");
        var roots = manifest.Roots.ToDictionary(root => root.Id, StringComparer.Ordinal);
        var mappings = new Dictionary<string, RestoreMapping>(StringComparer.Ordinal);
        var registryIdentities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mapping in request.Mappings)
        {
            token.ThrowIfCancellationRequested();
            if (mapping is null || !roots.ContainsKey(mapping.RootId) || !mappings.TryAdd(mapping.RootId, mapping))
                throw new InvalidDataException("恢复映射包含未知或重复的位置标识。");
            var root = roots[mapping.RootId];
            if (mapping.ApplyRegistry)
            {
                if (root.Source.Kind != AssociationKind.Registry) throw new InvalidDataException("文件位置不能映射为注册表。");
                RegistryDataStore.ValidatePath(mapping.TargetPath, request.AllowMachineRegistry);
                if (!registryIdentities.Add(RegistryDataStore.CanonicalTargetIdentity(mapping.TargetPath, root.Source.RegistryView)))
                    throw new InvalidDataException("多个注册表恢复位置指向相同的应用子树；请分别恢复或调整目标映射。");
            }
            else EnsureSafePath(mapping.TargetPath, bundle.Directory);
        }
        if (mappings.Count == 0) throw new ArgumentException("请选择至少一个恢复位置。");
        foreach (var identity in registryIdentities)
        {
            for (var separator = identity.LastIndexOf('\\'); separator >= 0; separator = identity.LastIndexOf('\\', separator - 1))
            {
                if (registryIdentities.Contains(identity[..separator]))
                    throw new InvalidDataException("多个注册表恢复位置指向重叠的应用子树；请分别恢复或调整目标映射。");
                if (separator == 0) break;
            }
        }
        EnsureSafePath(request.JournalDirectory, bundle.Directory);
        var journalFull = Path.GetFullPath(request.JournalDirectory);
        foreach (var mapping in mappings.Values.Where(mapping => !mapping.ApplyRegistry))
        {
            var target = Path.GetFullPath(mapping.TargetPath);
            if (PathPolicy.IsWithin(journalFull, target) || PathPolicy.IsWithin(target, journalFull))
                throw new InvalidDataException("日志目录不能与任何恢复位置重叠。");
        }
        var prepared = new PreparedPlan { UnselectedRoots = roots.Count - mappings.Count };
        var targets = new Dictionary<string, PreparedFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            if (!roots.TryGetValue(file.RootId, out var root)) throw new InvalidDataException("文件引用了未知位置。");
            if (!mappings.TryGetValue(file.RootId, out var mapping)) continue;
            if (root.Source.Kind == AssociationKind.Registry) throw new InvalidDataException("注册表位置不能包含普通文件条目。");
            ValidateRelativePath(file.RelativePath);
            if (root.Source.Kind == AssociationKind.File && (file.RelativePath.Length > 0 || file.IsDirectory))
                throw new InvalidDataException("单文件位置包含不正确的子条目。");
            if (file.AlternateStreams is null || file.AlternateStreams.Any(stream => stream is null || !AlternateDataStreams.IsValidName(stream.Name)))
                throw new InvalidDataException("存在不合法的备用数据流名称。");
            if (file.AlternateStreams.Select(stream => stream.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != file.AlternateStreams.Count)
                throw new InvalidDataException("同一文件存在重复的备用数据流。");
            if (file.IsDirectory && (file.Content is not null || file.AlternateStreams.Count > 0) || !file.IsDirectory && file.Content is null)
                throw new InvalidDataException("文件内容与条目类型不一致。");
            var targetRoot = Path.GetFullPath(mapping.TargetPath);
            var target = file.RelativePath.Length == 0 ? targetRoot : Path.GetFullPath(Path.Combine(targetRoot, file.RelativePath));
            if (!PathPolicy.IsWithin(target, targetRoot)) throw new InvalidDataException("文件路径超出恢复目标。");
            EnsureSafePath(target, bundle.Directory);
            if (file.IsDirectory && File.Exists(target) || !file.IsDirectory && Directory.Exists(target))
                throw new IOException($"目标类型冲突：{target}");
            var item = new PreparedFile(file, target);
            if (targets.TryGetValue(target, out var prior))
            {
                if (!Equivalent(prior.Entry, file)) throw new InvalidDataException($"不同内容将写入同一个目标：{target}");
                continue;
            }
            targets.Add(target, item);
        }
        foreach (var item in targets.Values)
        {
            for (var parent = Path.GetDirectoryName(item.Target); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                if (targets.TryGetValue(parent, out var ancestor) && !ancestor.Entry.IsDirectory)
                    throw new InvalidDataException($"恢复目标同时被当作文件和上级目录：{parent}");
        }
        prepared.Files.AddRange(targets.Values);
        var registryTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in manifest.Roots.Where(root => root.Source.Kind == AssociationKind.Registry && mappings.ContainsKey(root.Id)))
        {
            token.ThrowIfCancellationRequested();
            var mapping = mappings[root.Id];
            if (root.RegistryContent is null)
            {
                if (manifest.State == BundleState.Complete) throw new InvalidDataException("注册表位置没有保存内容。");
                prepared.Issues.Add(new("RegistryContentMissing", root.Source.Path, "不完整备份中没有可恢复的注册表内容；已跳过该位置。"));
                continue;
            }
            if (root.RegistryContent.Length > RegistryDataStore.MaximumSnapshotBytes)
                throw new InvalidDataException("注册表快照超过当前恢复器的 64 MiB 上限。");
            using var memory = new MemoryStream();
            await BlobStore.CopyToAsync(root.RegistryContent, memory, bundle, token);
            memory.Position = 0;
            var snapshot = await JsonSerializer.DeserializeAsync<RegistrySnapshot>(memory, RuleCatalog.JsonOptions, token)
                ?? throw new InvalidDataException("注册表快照为空。");
            if (snapshot.Keys is null || snapshot.Issues is null ||
                !string.Equals(snapshot.RootPath, root.Source.Path, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(snapshot.View, root.Source.RegistryView, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("注册表快照与备份位置不一致。");
            if (snapshot.Keys.Count == 0)
            {
                if (manifest.State == BundleState.Complete || snapshot.Issues.Count == 0)
                    throw new InvalidDataException("注册表快照没有可恢复的键。");
                if (mapping.ApplyRegistry)
                {
                    prepared.Issues.Add(new("RegistryContentMissing", root.Source.Path, "此注册表快照未捕获可恢复键，已跳过实际写入。"));
                    prepared.Issues.AddRange(snapshot.Issues);
                    continue;
                }
            }
            else RegistryDataStore.ValidateSnapshot(snapshot, root.Source.Path, root.Source.RegistryView, true);
            RegistrySnapshot? previous = null;
            if (mapping.ApplyRegistry)
            {
                if (request.RemapRegistryPaths)
                {
                    snapshot = RegistryPathMapper.Remap(snapshot, root.ApplicationId, manifest, request.Mappings, out var changed);
                    if (changed > 0) prepared.Issues.Add(new("RegistryPathsRemapped", root.Source.Path,
                        $"已按该软件选定的文件目标调整 {changed} 个字符串设置中的路径前缀；原始快照保留在备份包。", TransferIssueLevel.Information));
                }
                RegistryDataStore.ValidateSnapshot(snapshot, mapping.TargetPath, root.Source.RegistryView, request.AllowMachineRegistry);
                previous = RegistryDataStore.Capture(mapping.TargetPath, root.Source.RegistryView, token);
                if (!RegistryDataStore.IsMissing(previous) && previous.Issues.Any(issue => issue.Level == TransferIssueLevel.Error))
                    throw new IOException($"无法完整保存目标注册表的旧数据，停止恢复：{mapping.TargetPath}");
            }
            else
            {
                var target = Path.GetFullPath(mapping.TargetPath);
                if (targets.ContainsKey(target) || !registryTargets.Add(target) || Directory.Exists(target))
                    throw new InvalidDataException($"注册表导出位置与其他目标冲突：{target}");
                for (var parent = Path.GetDirectoryName(target); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                    if (targets.TryGetValue(parent, out var ancestor) && !ancestor.Entry.IsDirectory || registryTargets.Contains(parent))
                        throw new InvalidDataException("注册表导出文件与其他恢复目标存在父子文件冲突。");
            }
            prepared.Registry.Add(new(root, mapping, snapshot, previous));
        }
        // Include registry exports in the same disk-path graph: an export is a file,
        // so it cannot simultaneously be the parent directory of another restored file.
        var diskKinds = targets.ToDictionary(pair => pair.Key, pair => pair.Value.Entry.IsDirectory, StringComparer.OrdinalIgnoreCase);
        foreach (var registry in prepared.Registry.Where(item => !item.Mapping.ApplyRegistry))
        {
            var target = Path.GetFullPath(registry.Mapping.TargetPath);
            if (!diskKinds.TryAdd(target, false)) throw new InvalidDataException("注册表导出与文件目标重叠。");
        }
        foreach (var target in diskKinds.Keys)
            for (var parent = Path.GetDirectoryName(target); !string.IsNullOrEmpty(parent); parent = Path.GetDirectoryName(parent))
                if (diskKinds.TryGetValue(parent, out var isDirectory) && !isDirectory)
                    throw new InvalidDataException($"恢复文件与上级文件目标冲突：{parent}");
        return prepared;
    }

    private static async Task<bool> MatchesExistingAsync(PreparedFile item, CancellationToken token)
    {
        static async Task<bool> Matches(string path, StoredContent content, CancellationToken token)
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
            return input.Length == content.Length && Convert.ToHexString(await SHA256.HashDataAsync(input, token)).Equals(content.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        if (!await Matches(item.Target, item.Entry.Content!, token)) return false;
        var streams = AlternateDataStreams.Enumerate(item.Target);
        if (streams.Count != item.Entry.AlternateStreams.Count) return false;
        foreach (var stream in item.Entry.AlternateStreams)
            if (!streams.Any(actual => actual.Name.Equals(stream.Name, StringComparison.OrdinalIgnoreCase) && actual.Length == stream.Content.Length) ||
                !await Matches(item.Target + stream.Name, stream.Content, token)) return false;
        return true;
    }

    private static async Task CommitFileAsync(PreparedFile item, OpenedBundle bundle, RestoreRequest request,
        string runDirectory, string journalPath, RestoreJournal journal, List<string> rollbacks, CancellationToken token)
    {
        EnsureSafePath(item.Target, bundle.Directory);
        var parent = Path.GetDirectoryName(item.Target) ?? throw new InvalidDataException("恢复目标缺少上级目录。");
        Directory.CreateDirectory(parent);
        EnsureSafePath(parent, bundle.Directory, ancestorOnly: true);
        var temporary = Path.Combine(parent, ".arca-restore-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await BlobStore.CopyToAsync(item.Entry.Content!, output, bundle, token);
                await output.FlushAsync(token);
                output.Flush(flushToDisk: true);
            }
            foreach (var stream in item.Entry.AlternateStreams)
            {
                await using var output = new FileStream(temporary + stream.Name, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                await BlobStore.CopyToAsync(stream.Content, output, bundle, token);
                await output.FlushAsync(token);
                output.Flush(flushToDisk: true);
            }
            token.ThrowIfCancellationRequested();
            EnsureSafePath(item.Target, bundle.Directory);
            var existed = File.Exists(item.Target);
            if (existed && request.ConflictPolicy == RestoreConflictPolicy.KeepExisting)
                throw new IOException("目标文件在恢复过程中出现，已保留该文件，未覆盖。");
            var record = new JournalEntry
            {
                Kind = "File", Target = item.Target, PreviousExisted = existed, Status = "Prepared",
                AppliedLength = item.Entry.Content!.Length, AppliedSha256 = item.Entry.Content.Sha256,
                AppliedStreams = item.Entry.AlternateStreams.Select(stream => new JournalStream
                {
                    Name = stream.Name, Length = stream.Content.Length, Sha256 = stream.Content.Sha256
                }).ToList()
            };
            if (existed)
            {
                var previous = Path.Combine(runDirectory, "files", Guid.NewGuid().ToString("N") + ".previous");
                await CopyPreviousFileAsync(item.Target, previous, token);
                record.PreviousCopy = previous;
                record.AtomicRollback = Path.Combine(parent, ".arca-rollback-" + Guid.NewGuid().ToString("N") + ".previous");
                rollbacks.Add(previous);
            }
            journal.Entries.Add(record);
            await SaveJournalAsync(journalPath, journal, CancellationToken.None);
            token.ThrowIfCancellationRequested();
            EnsureSafePath(item.Target, bundle.Directory);
            if (existed)
            {
                File.Replace(temporary, item.Target, record.AtomicRollback, ignoreMetadataErrors: false);
                rollbacks.Add(record.AtomicRollback!);
            }
            else File.Move(temporary, item.Target, overwrite: false);
            record.Status = "Applied";
            ApplyMetadata(item.Entry, item.Target, journal.Issues);
            await SaveJournalAsync(journalPath, journal, CancellationToken.None);
        }
        finally
        {
            // This exact GUID-owned staging file is never a user-selected target.
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static async Task CopyPreviousFileAsync(string source, string destination, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var beforeTime = File.GetLastWriteTimeUtc(source);
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        var length = input.Length;
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
        {
            await input.CopyToAsync(output, token);
            await output.FlushAsync(token);
            output.Flush(flushToDisk: true);
        }
        foreach (var stream in AlternateDataStreams.Enumerate(source))
        {
            if (!AlternateDataStreams.IsValidName(stream.Name)) throw new InvalidDataException("旧文件含无法安全保存的数据流。");
            await using var streamInput = new FileStream(source + stream.Name, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            await using var streamOutput = new FileStream(destination + stream.Name, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
            await streamInput.CopyToAsync(streamOutput, token);
            await streamOutput.FlushAsync(token);
            streamOutput.Flush(flushToDisk: true);
        }
        if (input.Length != length || File.GetLastWriteTimeUtc(source) != beforeTime)
            throw new IOException("旧目标在保存回退副本时发生变化，停止覆盖。");
        File.SetLastWriteTimeUtc(destination, beforeTime);
    }

    private static bool Equivalent(BackupFile first, BackupFile second)
    {
        if (first.IsDirectory != second.IsDirectory || first.LastWriteTimeUtc != second.LastWriteTimeUtc ||
            (first.Attributes & PortableAttributes) != (second.Attributes & PortableAttributes)) return false;
        if (first.IsDirectory) return true;
        if (first.Content?.Sha256 != second.Content?.Sha256 || first.Content?.Length != second.Content?.Length ||
            first.AlternateStreams.Count != second.AlternateStreams.Count) return false;
        var streams = second.AlternateStreams.ToDictionary(stream => stream.Name, StringComparer.OrdinalIgnoreCase);
        return first.AlternateStreams.All(stream => streams.TryGetValue(stream.Name, out var other) &&
            stream.Content.Sha256 == other.Content.Sha256 && stream.Content.Length == other.Content.Length);
    }

    private static void ValidateRelativePath(string relative)
    {
        if (relative is null || Path.IsPathRooted(relative) || relative.Contains(':') || relative.Contains('\0'))
            throw new InvalidDataException("备份中存在非法相对路径。");
        if (relative.Length == 0) return;
        foreach (var component in relative.Split(['\\', '/'])) ValidateComponent(component);
    }

    private static void ValidateComponent(string component)
    {
        if (component.Length == 0 || component is "." or ".." || component.EndsWith('.') || component.EndsWith(' ') ||
            component.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || component.Any(char.IsControl))
            throw new InvalidDataException("恢复路径含不合法或不明确的文件名。");
        var stem = component.Split('.')[0];
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem, StringComparer.OrdinalIgnoreCase))
            throw new InvalidDataException("恢复路径不能使用 Windows 设备名。");
    }

    internal static void EnsureSafePath(string path, string? bundleDirectory, bool ancestorOnly = false)
    {
        if (!PathPolicy.IsLocalAbsolute(path) || path.Contains('\0')) throw new InvalidDataException("恢复目标必须是本机的完整路径。");
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var isDriveRoot = full.Equals(Path.GetPathRoot(full), StringComparison.OrdinalIgnoreCase);
        if (isDriveRoot && !ancestorOnly) throw new InvalidDataException("不能恢复到盘符根目录。");
        if (!isDriveRoot)
            foreach (var component in full[Path.GetPathRoot(full)!.Length..].Split(['\\', '/'])) ValidateComponent(component);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length > 0 && PathPolicy.IsWithin(full, windows)) throw new InvalidDataException("恢复目标不能位于 Windows 系统目录。");
        if (bundleDirectory is not null)
        {
            var bundle = Path.GetFullPath(bundleDirectory);
            if (PathPolicy.IsWithin(full, bundle) || !ancestorOnly && PathPolicy.IsWithin(bundle, full))
                throw new InvalidDataException("恢复目标不能与备份包重叠。");
        }
        if (!ancestorOnly)
            foreach (var special in new PathPolicy().Roots.Values)
                if (full.Equals(special, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("请选择具体的软件目录，不能覆盖整个用户或系统已知目录。");
        var chain = new Stack<string>();
        for (var current = full; !string.IsNullOrEmpty(current); current = Path.GetDirectoryName(current)) chain.Push(current);
        while (chain.TryPop(out var current))
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(current); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { continue; }
            catch (Exception ex) when (IsFileFailure(ex))
            { throw new IOException($"无法检查恢复路径：{current}。{ex.GetType().Name} (0x{ex.HResult:X8})：{ex.Message}", ex); }
            if ((attributes & UnsafeAttributes) != 0) throw new IOException($"目标经过链接或云占位位置，已停止：{current}");
            if (current != full && (attributes & FileAttributes.Directory) == 0) throw new IOException($"目标的上级位置是文件：{current}");
        }
    }

    private static void ApplyMetadata(BackupFile entry, string target, List<TransferIssue> issues)
    {
        try
        {
            if (entry.LastWriteTimeUtc >= DateTime.FromFileTimeUtc(0))
            {
                if (entry.IsDirectory) Directory.SetLastWriteTimeUtc(target, entry.LastWriteTimeUtc);
                else File.SetLastWriteTimeUtc(target, entry.LastWriteTimeUtc);
            }
            var attributes = entry.Attributes & PortableAttributes;
            if (entry.IsDirectory) attributes |= FileAttributes.Directory;
            File.SetAttributes(target, attributes == 0 ? FileAttributes.Normal : attributes);
        }
        catch (Exception ex) when (IsFileFailure(ex))
        { issues.Add(new("MetadataRestoreFailed", target, $"内容已保留，但部分时间或属性未能应用：{ex.Message}")); }
    }

    private static int Depth(string path) => path.Count(character => character is '\\' or '/');
    private static bool IsFileFailure(Exception exception) => exception is IOException or InvalidDataException or
        UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException or JsonException;

    private static Task SaveJournalAsync(string path, RestoreJournal journal, CancellationToken token) => SaveJsonAsync(path, journal, token);

    internal static async Task SaveJsonAsync<T>(string path, T value, CancellationToken token)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await JsonSerializer.SerializeAsync(output, value, RuleCatalog.JsonOptions, token);
                await output.FlushAsync(token);
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception exception) when (IsFileFailure(exception))
        {
            throw new IOException($"无法原子保存恢复日志：{path}。{exception.GetType().Name} (0x{exception.HResult:X8})：{exception.Message}", exception);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    private sealed class PreparedPlan
    {
        public int UnselectedRoots { get; init; }
        public List<TransferIssue> Issues { get; } = [];
        public List<PreparedFile> Files { get; } = [];
        public List<PreparedRegistry> Registry { get; } = [];
    }
    private sealed record PreparedFile(BackupFile Entry, string Target);
    private sealed record PreparedRegistry(BackupRoot Root, RestoreMapping Mapping, RegistrySnapshot Snapshot, RegistrySnapshot? Previous);
    private sealed class RestoreJournal
    {
        public string BundleId { get; init; } = "";
        public DateTimeOffset CreatedAt { get; init; }
        public DateTimeOffset? FinishedAt { get; set; }
        public string ConflictPolicy { get; init; } = "";
        public bool Completed { get; set; }
        public long RestoredFiles { get; set; }
        public long BytesRestored { get; set; }
        public List<TransferIssue> Issues { get; init; } = [];
        public List<JournalEntry> Entries { get; } = [];
    }
    private sealed class JournalEntry
    {
        public string Kind { get; init; } = "";
        public string Target { get; init; } = "";
        public string? PreviousCopy { get; set; }
        public bool PreviousExisted { get; init; }
        public string? AtomicRollback { get; set; }
        public string? AppliedCopy { get; set; }
        public long AppliedLength { get; set; }
        public string AppliedSha256 { get; set; } = "";
        public List<JournalStream> AppliedStreams { get; init; } = [];
        public string? RegistryView { get; init; }
        public string Status { get; set; } = "";
    }

    private sealed class JournalStream
    {
        public string Name { get; init; } = "";
        public long Length { get; init; }
        public string Sha256 { get; init; } = "";
    }
}
