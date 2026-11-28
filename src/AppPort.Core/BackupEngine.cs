using System.Text.Json;

namespace AppPort.Core;

public sealed class BackupEngine
{
    public Task<BackupManifest> BackupAsync(BackupRequest request, IProgress<TransferProgress>? progress = null,
        CancellationToken cancellationToken = default) => Task.Run(() =>
        {
            ArgumentNullException.ThrowIfNull(request);
            return request.CreateArchive ? CaptureArchiveAsync(request, progress, cancellationToken) : CaptureAsync(request, progress, cancellationToken);
        });

    private static async Task<BackupManifest> CaptureArchiveAsync(BackupRequest request, IProgress<TransferProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sources = PrepareSources(request);
        var destination = ValidateDestination(request.DestinationDirectory, sources.Select(pair => pair.Source));
        var parent = Path.GetDirectoryName(destination)!;
        var workspace = Path.Combine(parent, ".arca-work-" + Guid.NewGuid().ToString("N"));
        BackupManifest manifest;
        try
        {
            manifest = await CaptureAsync(request with { DestinationDirectory = workspace, CreateArchive = false }, progress,
                cancellationToken, stagedArchive: true);
            cancellationToken.ThrowIfCancellationRequested();
            await BundleArchive.CreateAsync(workspace, destination, request.Password, progress, cancellationToken);
        }
        catch (OperationCanceledException exception)
        {
            throw new OperationCanceledException($"备份已取消，未提交压缩包。已捕获的不完整内容保留在：{workspace}", exception, cancellationToken);
        }
        catch (Exception exception)
        {
            throw new IOException($"未提交压缩包：{exception.Message}\n临时内容保留在：{workspace}", exception);
        }
        try
        {
            // Only remove the exact GUID workspace we created, after the final archive has passed verification.
            if (!Path.GetDirectoryName(workspace)!.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(workspace).StartsWith(".arca-work-", StringComparison.Ordinal))
                throw new IOException("临时目录身份不符。");
            var pending = new Stack<string>();
            pending.Push(workspace);
            while (pending.TryPop(out var current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("临时目录包含链接，已保留供人工清理。");
                if (Directory.Exists(current)) foreach (var child in Directory.EnumerateFileSystemEntries(current)) pending.Push(child);
            }
            Directory.Delete(workspace, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            manifest.Issues.Add(new("TemporaryWorkspaceKept", workspace,
                "压缩包已提交并校验，临时内容未能清理：" + exception.Message, TransferIssueLevel.Information));
        }
        progress?.Report(new(manifest.CaptureComplete ? "压缩备份并校验完成" : "压缩包已保存，备份范围不完整", destination,
            manifest.Files.LongCount(file => !file.IsDirectory), manifest.Files.Sum(file => file.Content?.Length ?? 0)));
        return manifest;
    }

    private static async Task<BackupManifest> CaptureAsync(BackupRequest request, IProgress<TransferProgress>? progress,
        CancellationToken cancellationToken, bool stagedArchive = false)
    {
        var sources = PrepareSources(request);
        var destination = ValidateDestination(request.DestinationDirectory, sources.Select(pair => pair.Source));
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destination);
        using var crypto = BundleCrypto.Create(request.Password);
        var manifest = new BackupManifest
        {
            Applications = request.Plan.Applications.Select(app => new BackupApplication(app.Application, app.RuleIds, app.Notes)).ToList()
        };
        foreach (var notice in request.Plan.Warnings.Where(notice => !string.IsNullOrWhiteSpace(notice)).Distinct())
            manifest.Issues.Add(new("DiscoveryNotice", "", notice, TransferIssueLevel.Information));
        foreach (var app in request.Plan.Applications.Where(app => app.SelectedAssociations.Count == 0))
            manifest.Issues.Add(new("NoSelectedSources", app.Application.Name, "此软件没有选中任何可备份内容，不能视为该软件已备份。"));
        if (request.RequireFullKnownScope)
            foreach (var app in request.Plan.Applications.Where(app => string.IsNullOrWhiteSpace(app.Application.InstallLocation) ||
                !app.SelectedAssociations.Any(source => source.Kind == AssociationKind.Directory &&
                    SamePath(source.Path, app.Application.InstallLocation))))
                manifest.Issues.Add(new("ProgramDirectoryNotCaptured", app.Application.Name, "完整已发现范围模式未包含可识别的程序目录，请补充后重新备份。"));
        var directoryTimes = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        long fileCount = 0, bytes = 0;
        await BundleStore.SaveAsync(destination, manifest, crypto, CancellationToken.None);
        try
        {
            foreach (var pair in sources)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var root = new BackupRoot
                {
                    Id = InstalledAppsReader.StableId(pair.App.Application.Id + "|" + pair.Source.Id),
                    ApplicationId = pair.App.Application.Id, Source = pair.Source
                };
                if (manifest.Roots.Any(existing => existing.Id == root.Id)) throw new InvalidDataException("备份位置标识重复，请重新生成计划。");
                manifest.Roots.Add(root);
                progress?.Report(new("备份数据", root.Source.Path, fileCount, bytes));
                if (root.Source.Kind == AssociationKind.Registry)
                {
                    try
                    {
                        var snapshot = RegistryDataStore.Capture(root.Source.Path, root.Source.RegistryView, cancellationToken);
                        manifest.Issues.AddRange(snapshot.Issues);
                        var serialized = JsonSerializer.SerializeToUtf8Bytes(snapshot, RuleCatalog.JsonOptions);
                        if (serialized.LongLength > RegistryDataStore.MaximumSnapshotBytes)
                        {
                            manifest.Issues.Add(new("RegistrySnapshotLimit", root.Source.Path,
                                "注册表快照超过当前版本的 64 MiB 备份与恢复上限，未保存此位置；请另行导出，备份不完整。"));
                        }
                        else
                        {
                            await using var stream = new MemoryStream(serialized, false);
                            root.RegistryContent = await BlobStore.CaptureAsync(stream, destination, crypto, cancellationToken, flushToDisk: !stagedArchive);
                            bytes += root.RegistryContent.Length;
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex) { manifest.Issues.Add(new("RegistryCaptureFailed", root.Source.Path, ex.Message)); }
                }
                else if (!SafeSource(root.Source.Path))
                    manifest.Issues.Add(new("SourceTooBroad", root.Source.Path, "源路径是系统或用户通用根目录，请选择具体软件目录。"));
                else
                {
                    var stack = new Stack<string>();
                    stack.Push(root.Source.Path);
                    while (stack.TryPop(out var current))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (manifest.Files.Count >= 500000) throw new InvalidDataException("已达到 500000 条文件记录上限，备份未完整完成。");
                        try
                        {
                            var attributes = File.GetAttributes(current);
                            var isDirectory = (attributes & FileAttributes.Directory) != 0;
                            if (current.Equals(root.Source.Path, StringComparison.OrdinalIgnoreCase) &&
                                isDirectory != (root.Source.Kind == AssociationKind.Directory))
                                throw new IOException("源位置的文件/目录类型已改变，请重新扫描后再备份。");
                            var probe = FileProbe.Inspect(current, isDirectory);
                            if (probe.Status != Availability.Present)
                            {
                                manifest.Issues.Add(new("SourceUnavailable", current, probe.Reason));
                                continue;
                            }
                            if ((attributes & FileAttributes.Encrypted) != 0)
                            {
                                manifest.Issues.Add(new("EfsExportRequired", current, "EFS 加密项需要先用原用户证书安全导出或解密，本次没有读取，备份不完整。"));
                                continue;
                            }
                            var relative = current.Equals(root.Source.Path, StringComparison.OrdinalIgnoreCase) ? "" : Path.GetRelativePath(root.Source.Path, current);
                            if (!BundleStore.SafeRelative(relative))
                            {
                                manifest.Issues.Add(new("UnsupportedFileName", current, "此文件名无法安全映射到目标 Windows 路径。"));
                                continue;
                            }
                            if (isDirectory)
                            {
                                directoryTimes.TryAdd(current, Directory.GetLastWriteTimeUtc(current));
                                if (AlternateDataStreams.Enumerate(current).Count > 0)
                                    manifest.Issues.Add(new("DirectoryStreamsUnsupported", current, "此目录含命名数据流，当前版本未保存这些目录数据流；备份不完整，请另行导出。"));
                                manifest.Files.Add(new BackupFile { RootId = root.Id, RelativePath = relative, IsDirectory = true, Attributes = attributes, LastWriteTimeUtc = Directory.GetLastWriteTimeUtc(current) });
                                foreach (var child in Directory.EnumerateFileSystemEntries(current))
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    stack.Push(child);
                                }
                                continue;
                            }
                            var before = new FileInfo(current);
                            var originalLength = before.Length;
                            var originalTime = before.LastWriteTimeUtc;
                            StoredContent content;
                            List<AlternateStreamInfo> originalStreams;
                            var alternate = new List<BackupStream>();
                            // Exclude concurrent writers for this file while copying its primary and alternate streams.
                            await using (var source = new FileStream(current, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true))
                            {
                                content = await BlobStore.CaptureAsync(source, destination, crypto, cancellationToken, flushToDisk: !stagedArchive);
                                originalStreams = AlternateDataStreams.Enumerate(current).ToList();
                                foreach (var streamInfo in originalStreams)
                                {
                                    try
                                    {
                                        if (!AlternateDataStreams.IsValidName(streamInfo.Name)) throw new InvalidDataException("备用数据流名称不受支持。");
                                        await using var ads = new FileStream(current + streamInfo.Name, FileMode.Open, FileAccess.Read, FileShare.Read, 131072, true);
                                        alternate.Add(new(streamInfo.Name, await BlobStore.CaptureAsync(ads, destination, crypto, cancellationToken, flushToDisk: !stagedArchive)));
                                    }
                                    catch (OperationCanceledException) { throw; }
                                    catch (Exception ex) { manifest.Issues.Add(new("AlternateStreamFailed", current + streamInfo.Name, ex.Message)); }
                                }
                            }
                            before.Refresh();
                            if (before.Length != originalLength || before.LastWriteTimeUtc != originalTime || content.Length != originalLength)
                                manifest.Issues.Add(new("SourceChanged", current, "文件在备份期间发生变化，请关闭相关软件后重新备份。"));
                            var afterStreams = AlternateDataStreams.Enumerate(current);
                            if (!originalStreams.OrderBy(stream => stream.Name).SequenceEqual(afterStreams.OrderBy(stream => stream.Name)))
                                manifest.Issues.Add(new("SourceStreamsChanged", current, "备用数据流在备份期间发生变化。"));
                            manifest.Files.Add(new BackupFile
                            {
                                RootId = root.Id, RelativePath = relative, IsDirectory = false,
                                Content = content, Attributes = attributes, LastWriteTimeUtc = originalTime, AlternateStreams = alternate
                            });
                            fileCount++;
                            bytes += content.Length + alternate.Sum(stream => stream.Content.Length);
                            progress?.Report(new("备份数据", current, fileCount, bytes));
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { manifest.Issues.Add(new("FileCaptureFailed", current, ex.Message)); }
                    }
                }
                await BundleStore.SaveAsync(destination, manifest, crypto, cancellationToken);
            }
            progress?.Report(new("复查源数据", destination, fileCount, bytes));
            var sourceRoots = manifest.Roots.ToDictionary(root => root.Id, root => root.Source.Path, StringComparer.Ordinal);
            foreach (var entry in manifest.Files.Where(entry => !entry.IsDirectory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var sourcePath = entry.RelativePath.Length == 0 ? sourceRoots[entry.RootId] : Path.Combine(sourceRoots[entry.RootId], entry.RelativePath);
                try
                {
                    var probe = FileProbe.Inspect(sourcePath, false);
                    if (probe.Status != Availability.Present) throw new IOException(probe.Reason);
                    var current = new FileInfo(sourcePath);
                    var streams = AlternateDataStreams.Enumerate(sourcePath);
                    if (current.Length != entry.Content!.Length || current.LastWriteTimeUtc != entry.LastWriteTimeUtc ||
                        !streams.OrderBy(stream => stream.Name, StringComparer.Ordinal).SequenceEqual(entry.AlternateStreams
                            .Select(stream => new AlternateStreamInfo(stream.Name, stream.Content.Length)).OrderBy(stream => stream.Name, StringComparer.Ordinal)))
                        manifest.Issues.Add(new("SourceChangedAfterCapture", sourcePath, "文件或命名流在读取完成后再次变化，请关闭相关软件后重新备份。"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                { manifest.Issues.Add(new("SourceRecheckFailed", sourcePath, ex.Message)); }
            }
            foreach (var directory in directoryTimes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Directory.Exists(directory.Key) || Directory.GetLastWriteTimeUtc(directory.Key) != directory.Value)
                    manifest.Issues.Add(new("SourceDirectoryChanged", directory.Key, "目录成员在备份期间发生变化，请关闭相关软件后重新备份。"));
            }
            progress?.Report(new("保存程序与开始菜单入口", destination, fileCount, bytes));
            WindowsIntegration.Capture(manifest, cancellationToken);
            manifest.State = manifest.Issues.Any(issue => issue.Level == TransferIssueLevel.Error) ? BundleState.Incomplete : BundleState.Complete;
            if (!stagedArchive)
            {
                progress?.Report(new("校验备份", destination, fileCount, bytes));
                await BundleStore.VerifyAsync(new OpenedBundle(destination, manifest, crypto), progress, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            manifest.State = BundleState.Incomplete;
            manifest.Issues.Add(new("Canceled", destination, "用户取消了备份；已读取的数据保留在此目录，不能视为完整备份。"));
        }
        catch (Exception ex)
        {
            manifest.State = BundleState.Incomplete;
            manifest.Issues.Add(new("BackupFailed", destination, ex.Message));
        }
        await BundleStore.SaveAsync(destination, manifest, crypto, CancellationToken.None);
        progress?.Report(new(stagedArchive ? "内容已捕获，准备压缩并校验" : manifest.CaptureComplete ? "已选范围备份并校验完成" : "备份不完整，请查看问题清单", destination, fileCount, bytes));
        return manifest;
    }

    private static List<(PlanApplication App, Association Source)> PrepareSources(BackupRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidatePlan(request.Plan);
        if (!request.ApplicationsClosed) throw new InvalidOperationException("请先关闭相关软件，再确认开始备份。数据库在线备份需要软件官方导出或一致性快照。");
        if (request.Plan.IsDemo) throw new InvalidOperationException("示例数据不能创建真实备份，请先扫描本机或添加真实目录。");
        if (request.Plan.Applications.Count == 0) throw new ArgumentException("请选择需要备份的软件。");
        var sources = request.Plan.Applications.SelectMany(app => app.SelectedAssociations.Select(source => (App: app, Source: source))).ToList();
        if (sources.Count == 0) throw new ArgumentException("未选择任何文件、目录或注册表内容。");
        return sources;
    }

    private static string ValidateDestination(string path, IEnumerable<Association> sources)
    {
        var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!PathPolicy.IsLocalAbsolute(destination) || Path.GetPathRoot(destination) == destination || File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("请选择一个尚不存在的新备份位置，不覆盖旧备份。");
        foreach (var source in sources.Where(source => source.Kind != AssociationKind.Registry))
            if (PathPolicy.IsWithin(destination, source.Path)) throw new IOException("备份位置不能位于任何已选源目录内部，否则会形成递归备份。");
        var probe = FileProbe.Inspect(Path.GetDirectoryName(destination)!, true);
        if (probe.Status != Availability.Present) throw new IOException("备份父目录不可写入或未准备好。" + probe.Reason);
        return destination;
    }

    private static void ValidatePlan(MigrationPlan? plan)
    {
        if (plan is null || plan.Kind != "AppPort.PreviewOnly" || plan.SchemaVersion != "1.0" || plan.Applications is null || plan.Warnings is null)
            throw new InvalidDataException("备份计划结构或版本无效。");
        var applications = new HashSet<string>(StringComparer.Ordinal);
        var roots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var app in plan.Applications)
        {
            if (app is null || app.Application is null || !BundleStore.SafeId(app.Application.Id) ||
                string.IsNullOrWhiteSpace(app.Application.Name) || app.Application.InstallLocation is null ||
                !applications.Add(app.Application.Id) || app.SelectedAssociations is null || app.RuleIds is null || app.Notes is null)
                throw new InvalidDataException("备份计划包含无效或重复的软件。");
            var associationIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var source in app.SelectedAssociations)
                if (source is null || string.IsNullOrWhiteSpace(source.Id) || !associationIds.Add(source.Id) ||
                    string.IsNullOrWhiteSpace(source.Path) || source.PortablePath is null || !Enum.IsDefined(source.Kind) ||
                    !roots.Add(InstalledAppsReader.StableId(app.Application.Id + "|" + source.Id)))
                    throw new InvalidDataException("备份计划包含无效或重复的源位置，未创建备份。");
        }
        if (roots.Count > 50000) throw new InvalidDataException("源位置数量超过当前版本上限。");
    }

    private static bool SamePath(string left, string right) => PathPolicy.IsLocalAbsolute(left) && PathPolicy.IsLocalAbsolute(right) &&
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)), StringComparison.OrdinalIgnoreCase);

    private static bool SafeSource(string path)
    {
        if (!PathPolicy.IsLocalAbsolute(path)) return false;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full == Path.GetPathRoot(full)) return false;
        var roots = new PathPolicy().Roots.Values;
        if (roots.Any(root => full.Equals(Path.TrimEndingDirectorySeparator(root), StringComparison.OrdinalIgnoreCase))) return false;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return windows.Length == 0 || !PathPolicy.IsWithin(full, windows);
    }
}
