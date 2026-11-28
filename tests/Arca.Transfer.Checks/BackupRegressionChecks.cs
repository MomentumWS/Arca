using AppPort.Core;

internal static class BackupRegressionChecks
{
    public static async Task RunAsync(TransferChecks tests, OwnedFixture fixture)
    {
        await tests.RunAsync("Backup: duplicate source and application IDs fail before package creation", async () =>
        {
            var directory = fixture.DirectoryFor("backup-regressions", "duplicates");
            var first = Path.Combine(directory, "first.txt");
            var second = Path.Combine(directory, "second.txt");
            File.WriteAllText(first, "first fixture"); File.WriteAllText(second, "second fixture");
            var plan = Plan([Source("same-id", first), Source("same-id", second)]);
            foreach (var duplicateApps in new[] { false, true })
            {
                var invalid = duplicateApps ? plan with { Applications = [plan.Applications[0], plan.Applications[0]] } : plan;
                var destination = fixture.PathFor("backup-regressions", duplicateApps ? "duplicate-app.arca" : "duplicate-source.arca");
                var rejected = false;
                try { await Capture(invalid, destination); }
                catch (InvalidDataException) { rejected = true; }
                Require(rejected && !Directory.Exists(destination), "重复标识被静默跳过或已经创建了包。");
            }
        });

        await tests.RunAsync("Backup: a file changed after capture cannot report complete", async () =>
        {
            var source = fixture.PathFor("backup-regressions", "late-write.txt");
            File.WriteAllText(source, "before");
            var destination = fixture.PathFor("backup-regressions", "late-write.arca");
            var changed = false;
            var progress = new InlineProgress<TransferProgress>(value =>
            {
                if (changed || value.Stage != "备份数据" || value.CurrentItem != source || value.FilesCompleted != 1) return;
                changed = true;
                File.WriteAllText(source, "after!");
                File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(2));
            });
            var result = await new BackupEngine().BackupAsync(new BackupRequest
            { Plan = Plan([Source("late", source)]), DestinationDirectory = destination, ApplicationsClosed = true }, progress);
            Require(changed && !result.CaptureComplete && result.Issues.Any(issue => issue.Code == "SourceChangedAfterCapture"),
                "读取完成后变化的文件仍被报告为完整备份。");
            using var bundle = await BundleStore.OpenAsync(destination);
            await BundleStore.VerifyAsync(bundle);
        });

        await tests.RunAsync("Backup: full-scope paths normalize separators and discovery notices survive transfer", async () =>
        {
            var source = fixture.DirectoryFor("backup-regressions", "normalized-program");
            File.WriteAllText(Path.Combine(source, "program.txt"), "fixture program");
            var association = Source("program", source) with { Kind = AssociationKind.Directory };
            var plan = Plan([association]);
            plan = plan with
            {
                Applications = [plan.Applications[0] with { Application = plan.Applications[0].Application with { InstallLocation = source + "\\" } }],
                Warnings = ["扫描范围测试提示", "扫描范围测试提示"]
            };
            var destination = fixture.PathFor("backup-regressions", "normalized-program.arca");
            var result = await new BackupEngine().BackupAsync(new BackupRequest
            { Plan = plan, DestinationDirectory = destination, ApplicationsClosed = true, RequireFullKnownScope = true });
            Require(result.CaptureComplete && result.Issues.Count(issue => issue.Code == "DiscoveryNotice") == 1,
                "相同安装路径的末尾分隔符导致错误，或提示没有保存。");
            using var reopened = await BundleStore.OpenAsync(destination);
            Require(reopened.Manifest.Issues.Single().Message == "扫描范围测试提示" && reopened.Manifest.Issues.Single().Level == TransferIssueLevel.Information,
                "源扫描提示未保留在可迁移包中。");
        });
    }

    private static Task<BackupManifest> Capture(MigrationPlan plan, string destination) => new BackupEngine().BackupAsync(new BackupRequest
    { Plan = plan, DestinationDirectory = destination, ApplicationsClosed = true });
    private static MigrationPlan Plan(List<Association> sources) => new()
    { Applications = [new(new InstalledApp { Id = "backup-regression", Name = "Backup regression" }, "Isolated fixture", false, [], sources)] };
    private static Association Source(string id, string path) => new()
    { Id = id, Label = id, Path = path, PortablePath = path, Kind = AssociationKind.File, Availability = Availability.Present, Evidence = "Owned fixture" };
    private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
}
