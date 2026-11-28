using AppPort.Core;
using System.Text;

internal static class RestoreRegressionChecks
{
    public static async Task RunAsync(TransferChecks tests, OwnedFixture fixture)
    {
        fixture.DirectoryFor("restore-regressions");
        await tests.RunAsync("Restore planner: long single-file names retain leading spaces and extensions", async () =>
        {
            var sourceDirectory = fixture.DirectoryFor("restore-regressions", "names-source");
            var name = "  项目配置-" + new string('x', 80) + ".configuration.json";
            var source = Path.Combine(sourceDirectory, name);
            await File.WriteAllTextAsync(source, "{\"fixture\":\"exact name matters\"}", new UTF8Encoding(false));
            var (bundlePath, manifest) = await CaptureAsync(fixture, "names", [Source("single", source, AssociationKind.File)]);
            var mappings = RestorePlanner.CreateMappings(manifest, fixture.PathFor("restore-regressions", "names-target"));
            Require(Path.GetFileName(mappings.Single().TargetPath) == name, "默认恢复映射修改或截断了源文件名。");
            var restored = await new RestoreEngine().RestoreAsync(Request(bundlePath, mappings, fixture.PathFor("restore-regressions", "names-journal")));
            Require(restored.Completed && File.Exists(mappings[0].TargetPath), "长名称单文件没有完整恢复。");
            Require(File.ReadAllBytes(source).SequenceEqual(File.ReadAllBytes(mappings[0].TargetPath)), "长名称文件内容不一致。");
        });

        tests.Run("Restore planner: current-user mapping never remaps machine folder tokens in any casing", () =>
        {
            var paths = new PathPolicy(new Dictionary<string, string>
            {
                ["ProgramFiles"] = fixture.PathFor("restore-regressions", "machine-programs"),
                ["ProgramFilesX86"] = fixture.PathFor("restore-regressions", "machine-programs-x86"),
                ["ProgramData"] = fixture.PathFor("restore-regressions", "machine-data"),
                ["Documents"] = fixture.PathFor("restore-regressions", "current-documents")
            });
            var manifest = new BackupManifest
            {
                Applications = [new(new InstalledApp { Id = "mapping-app", Name = "Mapping fixture" }, [], [])],
                Roots = [.. new[] { "programfiles", "PROGRAMFILESX86", "ProgramData", "dOcUmEnTs" }.Select((token, index) =>
                    new BackupRoot
                    {
                        Id = "mapping-" + index, ApplicationId = "mapping-app",
                        Source = Source("source-" + index, @"D:\FormerMachine\App\Data", AssociationKind.Directory) with
                        { PortablePath = "{" + token + @"}\Vendor\App" }
                    })]
            };
            var extraction = fixture.PathFor("restore-regressions", "mapping-extraction");
            var mappings = RestorePlanner.CreateMappings(manifest, extraction, true, paths);
            Require(mappings.Take(3).All(mapping => PathPolicy.IsWithin(mapping.TargetPath, extraction)),
                "当前用户模式将机器级位置自动映射到了目标系统目录。");
            Require(mappings[3].TargetPath == Path.Combine(paths.Roots["Documents"], "Vendor", "App"),
                "用户目录 token 大小写处理不一致。");
        });

        await tests.RunAsync("Restore: existing directory attributes survive merge while new directories receive source metadata", async () =>
        {
            var source = fixture.DirectoryFor("restore-regressions", "directory-source");
            Directory.SetLastWriteTimeUtc(source, new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc));
            File.SetAttributes(source, FileAttributes.Directory | FileAttributes.Hidden);
            var (bundlePath, manifest) = await CaptureAsync(fixture, "directories", [Source("directory", source, AssociationKind.Directory)]);
            var target = fixture.DirectoryFor("restore-regressions", "directory-existing");
            var targetTime = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            Directory.SetLastWriteTimeUtc(target, targetTime);
            var targetAttributes = File.GetAttributes(target);
            var result = await new RestoreEngine().RestoreAsync(Request(bundlePath, [new(manifest.Roots.Single().Id, target)],
                fixture.PathFor("restore-regressions", "directory-existing-journal")));
            Require(result.Completed, "已有空目录的安全合并失败。");
            Require(File.GetAttributes(target) == targetAttributes && Directory.GetLastWriteTimeUtc(target) == targetTime,
                "保留模式覆盖了已有目录的属性或时间。");
            Require(result.Issues.Any(issue => issue.Code == "ExistingDirectoryMetadataKept" && issue.Level == TransferIssueLevel.Information),
                "没有记录保留目标目录元数据的行为。");

            var fresh = fixture.PathFor("restore-regressions", "directory-new");
            var freshResult = await new RestoreEngine().RestoreAsync(Request(bundlePath, [new(manifest.Roots.Single().Id, fresh)],
                fixture.PathFor("restore-regressions", "directory-new-journal")));
            Require(freshResult.Completed && (File.GetAttributes(fresh) & FileAttributes.Hidden) != 0 &&
                Directory.GetLastWriteTimeUtc(fresh) == Directory.GetLastWriteTimeUtc(source), "新建目录没有恢复源时间或属性。");
        });

        await tests.RunAsync("Restore: same-byte file mappings with conflicting timestamps or attributes fail before writes", async () =>
        {
            foreach (var variant in new[] { "timestamp", "attributes" })
            {
                var sources = fixture.DirectoryFor("restore-regressions", "metadata-" + variant + "-source");
                var first = Path.Combine(sources, "first.txt");
                var second = Path.Combine(sources, "second.txt");
                await File.WriteAllTextAsync(first, "same fixture bytes");
                File.Copy(first, second);
                var time = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(first, time);
                File.SetLastWriteTimeUtc(second, variant == "timestamp" ? time.AddDays(1) : time);
                if (variant == "attributes") File.SetAttributes(second, File.GetAttributes(second) | FileAttributes.Hidden);
                var (bundlePath, manifest) = await CaptureAsync(fixture, "metadata-" + variant,
                    [Source("first", first, AssociationKind.File), Source("second", second, AssociationKind.File)]);
                var target = fixture.PathFor("restore-regressions", "metadata-" + variant + "-target", "shared.txt");
                var journal = fixture.PathFor("restore-regressions", "metadata-" + variant + "-journal");
                await RejectBeforeWritesAsync(Request(bundlePath, manifest.Roots.Select(root => new RestoreMapping(root.Id, target)).ToList(), journal),
                    Path.GetDirectoryName(target)!, journal);
            }
        });

        await tests.RunAsync("Restore: conflicting directory metadata cannot silently collapse into one target", async () =>
        {
            var first = fixture.DirectoryFor("restore-regressions", "directory-conflict-source-a");
            var second = fixture.DirectoryFor("restore-regressions", "directory-conflict-source-b");
            Directory.SetLastWriteTimeUtc(first, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Directory.SetLastWriteTimeUtc(second, new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            var (bundlePath, manifest) = await CaptureAsync(fixture, "directory-conflict",
                [Source("first", first, AssociationKind.Directory), Source("second", second, AssociationKind.Directory)]);
            var target = fixture.PathFor("restore-regressions", "directory-conflict-target");
            var journal = fixture.PathFor("restore-regressions", "directory-conflict-journal");
            await RejectBeforeWritesAsync(Request(bundlePath, manifest.Roots.Select(root => new RestoreMapping(root.Id, target)).ToList(), journal), target, journal);
        });

        await tests.RunAsync("Restore: identical directory and single-file overlap restores once without losing data", async () =>
        {
            var source = fixture.DirectoryFor("restore-regressions", "identical-overlap-source");
            var file = Path.Combine(source, "settings.json");
            await File.WriteAllTextAsync(file, "{\"fixture\":1}");
            var (bundlePath, manifest) = await CaptureAsync(fixture, "identical-overlap",
                [Source("directory", source, AssociationKind.Directory), Source("file", file, AssociationKind.File)]);
            var target = fixture.PathFor("restore-regressions", "identical-overlap-target");
            var mappings = manifest.Roots.Select(root => new RestoreMapping(root.Id,
                root.Source.Kind == AssociationKind.Directory ? target : Path.Combine(target, "settings.json"))).ToList();
            var result = await new RestoreEngine().RestoreAsync(Request(bundlePath, mappings, fixture.PathFor("restore-regressions", "identical-overlap-journal")));
            Require(result.Completed && result.RestoredFiles == 1 && File.ReadAllText(Path.Combine(target, "settings.json")) == File.ReadAllText(file),
                "相同内容的重叠关联没有正确去重恢复。");
        });

        await tests.RunAsync("Restore access: read-only replacements stop before writes and kept identical files remain valid", async () =>
        {
            var source = Path.Combine(fixture.DirectoryFor("restore-regressions", "access-source"), "settings.txt");
            await File.WriteAllTextAsync(source, "preserved fixture data");
            var (bundlePath, manifest) = await CaptureAsync(fixture, "access-readonly", [Source("file", source, AssociationKind.File)]);
            var target = Path.Combine(fixture.DirectoryFor("restore-regressions", "access-target"), "settings.txt");
            await File.WriteAllTextAsync(target, "existing user data");
            File.SetAttributes(target, FileAttributes.ReadOnly);
            var journal = fixture.PathFor("restore-regressions", "access-journal");
            var request = Request(bundlePath, [new(manifest.Roots.Single().Id, target)], journal) with
            { ConflictPolicy = RestoreConflictPolicy.ReplaceWithRollback };
            var result = await new RestoreEngine().RestoreAsync(request);
            Require(!result.Completed && result.RestoredFiles == 0 && result.JournalPath.Length == 0 && !Directory.Exists(journal),
                "权限预检失败后仍开始写入恢复目标或日志。");
            Require(result.Issues.Any(issue => issue.Code == "ReadOnlyTarget" && issue.Path == target) &&
                result.Issues.Any(issue => issue.Code == "RestorePreflightFailed") && File.ReadAllText(target) == "existing user data",
                "只读目标未给出具体路径，或修改了原有数据。");
            File.SetAttributes(target, FileAttributes.Normal);
            File.Copy(source, target, true);
            File.SetAttributes(target, FileAttributes.ReadOnly);
            var kept = await new RestoreEngine().RestoreAsync(request with { ConflictPolicy = RestoreConflictPolicy.KeepExisting });
            Require(kept.Completed && kept.Issues.Any(issue => issue.Code == "ExistingFileVerified"),
                "保留策略下的相同只读文件被误判为必须写入。");
        });

        await tests.RunAsync("Restore access: lost journal write access reports exact stage and preserves prior data", async () =>
        {
            var source = Path.Combine(fixture.DirectoryFor("restore-regressions", "journal-access-source"), "state.txt");
            await File.WriteAllTextAsync(source, "original backup bytes");
            var (bundlePath, manifest) = await CaptureAsync(fixture, "journal-access", [Source("file", source, AssociationKind.File)]);
            var target = Path.Combine(fixture.DirectoryFor("restore-regressions", "journal-access-target"), "state.txt");
            await File.WriteAllTextAsync(target, "existing target bytes");
            var journal = fixture.PathFor("restore-regressions", "journal-access-journal");
            string? actualJournal = null;
            var progress = new InlineProgress<TransferProgress>(item =>
            {
                if (item.Stage != "恢复文件" || actualJournal is not null) return;
                actualJournal = Directory.EnumerateFiles(journal, "restore-journal.json", SearchOption.AllDirectories).Single();
                File.SetAttributes(actualJournal, FileAttributes.ReadOnly);
            });
            var result = await new RestoreEngine().RestoreAsync(Request(bundlePath,
                [new(manifest.Roots.Single().Id, target)], journal) with { ConflictPolicy = RestoreConflictPolicy.ReplaceWithRollback }, progress);
            Require(!result.Completed && result.RestoredFiles == 0 && File.ReadAllText(target) == "existing target bytes",
                "日志不可写时仍提交目标文件，或误报成功。");
            Require(actualJournal is not null && result.Issues.Any(issue => issue.Code == "RestoreInterrupted" &&
                issue.Path == actualJournal && issue.Message.Contains("保存文件恢复日志", StringComparison.Ordinal) && issue.Message.Contains("0x", StringComparison.Ordinal)),
                "阶段中断仍缺少日志的具体路径和异常代码。");
            Require(result.Issues.Any(issue => issue.Code == "RestoreJournalWriteFailed" && issue.Path == actualJournal),
                "最终日志写入失败没有记录在返回结果中。");
        });

        tests.Run("Restore integration: independent applications are isolated while unknown failures remain fail-closed", () =>
        {
            var first = fixture.PathFor("restore-regressions", "app-a");
            var second = fixture.PathFor("restore-regressions", "app-b");
            var manifest = new BackupManifest
            {
                Roots = [new() { Id = "a", ApplicationId = "app-a", Source = Source("a", first + "-source", AssociationKind.Directory) },
                    new() { Id = "b", ApplicationId = "app-b", Source = Source("b", second + "-source", AssociationKind.Directory) }]
            };
            var mappings = new List<RestoreMapping> { new("a", first), new("b", second) };
            var entries = new List<WindowsApplicationEntry>
            {
                new("app-a", "A", "1", "fixture", first, [], "unused-a"),
                new("app-b", "B", "1", "fixture", second, [], "unused-b")
            };
            var eligible = RestoreEngine.EligibleIntegrationApplications(manifest, mappings, entries,
                [new("FileRestoreFailed", Path.Combine(first, "state.txt"), "fixture denied")]);
            Require(eligible.Count == 1 && eligible[0].ApplicationId == "app-b", "一个软件的失败阻止了独立软件登记，或错误软件被登记。");
            Require(RestoreEngine.EligibleIntegrationApplications(manifest, mappings, entries,
                [new("RestoreJournalWriteFailed", fixture.PathFor("restore-regressions", "unknown-journal"), "fixture denied")]).Count == 0,
                "未知范围错误仍继续创建系统入口。");
            var unselected = RestoreEngine.EligibleIntegrationApplications(manifest, [mappings[1]], entries,
                [new("UnselectedRoots", "bundle", "fixture omitted root")]);
            Require(unselected.Count == 1 && unselected[0].ApplicationId == "app-b", "未选择的位置没有按软件限制入口登记。");
        });
    }

    private static Association Source(string id, string path, AssociationKind kind) => new()
    {
        Id = id, Label = id, Path = path, PortablePath = path, Kind = kind,
        Evidence = "Owned restore regression fixture", EvidenceKind = EvidenceKind.UserAdded, Availability = Availability.Present
    };

    private static async Task<(string BundlePath, BackupManifest Manifest)> CaptureAsync(OwnedFixture fixture, string name, List<Association> sources)
    {
        var destination = fixture.PathFor("restore-regressions", name + ".arca");
        var application = new InstalledApp { Id = "regression-app", Name = "Restore regression fixture" };
        var manifest = await new BackupEngine().BackupAsync(new BackupRequest
        {
            DestinationDirectory = destination, ApplicationsClosed = true,
            Plan = new MigrationPlan { Applications = [new(application, "Isolated test", false, [], sources)] }
        });
        Require(manifest.CaptureComplete, "隔离数据备份没有完成：" + string.Join(", ", manifest.Issues.Select(issue => issue.Code)));
        return (destination, manifest);
    }

    private static RestoreRequest Request(string bundle, List<RestoreMapping> mappings, string journal) => new()
    {
        BundleDirectory = bundle, Mappings = mappings, JournalDirectory = journal, ApplicationsClosed = true
    };

    private static async Task RejectBeforeWritesAsync(RestoreRequest request, string target, string journal)
    {
        var rejected = false;
        try { await new RestoreEngine().RestoreAsync(request); }
        catch (InvalidDataException) { rejected = true; }
        Require(rejected, "冲突的恢复映射没有在写入前被拒绝。");
        Require(!Directory.Exists(target) && !File.Exists(target) && !Directory.Exists(journal), "映射冲突时创建了目标或日志。");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
