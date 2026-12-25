using AppPort.Core;
using Microsoft.Win32;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Every write belongs to this exact GUID-owned filesystem directory or HKCU test tree.
// These checks never scan real software or read real user configuration.
using var fixture = new OwnedFixture();
var tests = new TransferChecks();
const string password = "Arca-fixture-password-Only";
var registryView = Environment.Is64BitOperatingSystem ? "Registry64" : "Registry32";
var nativeView = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Registry32;
var registrySource = fixture.RegistryPath("Source");
var data = fixture.DirectoryFor("source", "软件资料");
Directory.CreateDirectory(Path.Combine(data, "空目录", "仍为空"));
Directory.CreateDirectory(Path.Combine(data, "配置"));
File.WriteAllText(Path.Combine(data, "配置", "设置.json"), "{\"theme\":\"fixture-dark\",\"note\":\"独立测试资料\"}", new UTF8Encoding(false));
File.WriteAllBytes(Path.Combine(data, "program.bin"), Enumerable.Range(0, 1024).Select(index => (byte)(index % 251)).ToArray());
File.WriteAllBytes(Path.Combine(data, "empty.bin"), []);
var large = new byte[BlobStore.ChunkSize + 65537];
new Random(93842).NextBytes(large);
File.WriteAllBytes(Path.Combine(data, "large.bin"), large);
var longDirectory = Directory.CreateDirectory(Path.Combine(data, "中文长路径", new string('a', 96), new string('b', 96))).FullName;
File.WriteAllText(Path.Combine(longDirectory, "文档.txt"), "long-path-fixture", new UTF8Encoding(false));

var adsBase = Path.Combine(data, "program.bin");
const string adsName = ":ArcaFixture:$DATA";
var adsBytes = Encoding.UTF8.GetBytes("fixture-named-stream-中文");
var adsSupported = false;
try
{
    await File.WriteAllBytesAsync(adsBase + adsName, adsBytes);
    adsSupported = AlternateDataStreams.Enumerate(adsBase).Any(stream => stream.Name == adsName && stream.Length == adsBytes.Length);
    if (!adsSupported) tests.Skip("ADS fixture", "文件系统未返回刚创建的命名数据流。");
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
{ tests.Skip("ADS fixture", "无法创建命名数据流：" + exception.GetType().Name); }

RegistrySnapshot? registrySnapshot = null;
var registryAvailable = false;
var typedSnapshot = new RegistrySnapshot
{
    RootPath = registrySource, View = registryView,
    Keys =
    [
        new("", [
            new("", "String", JsonSerializer.Serialize("fixture-default")),
            new("Empty", "String", JsonSerializer.Serialize("")),
            new("Expandable", "ExpandString", JsonSerializer.Serialize(@"%ARCA_TEST_VARIABLE%\资料")),
            new("Multiple", "MultiString", JsonSerializer.Serialize(new[] { "alpha", "", "中文" })),
            new("EmptyMultiple", "MultiString", JsonSerializer.Serialize(Array.Empty<string>())),
            new("Binary", "Binary", JsonSerializer.Serialize(new byte[] { 0, 128, 255, 0 })),
            new("None", "None", JsonSerializer.Serialize(new byte[] { 9, 0, 8 })),
            new("Dword", "DWord", JsonSerializer.Serialize(unchecked((int)0xfedcba98u))),
            new("Qword", "QWord", JsonSerializer.Serialize(unchecked((long)0xfedcba9876543210ul)))
        ]),
        new(@"Empty\Nested", []),
        new("中文设置", [new("路径", "String", JsonSerializer.Serialize("fixture-value"))])
    ]
};
tests.Run("Registry: logical types, default values, empty keys and merge round trip", () =>
{
    using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, nativeView);
    RegistryKey sourceKey;
    try { sourceKey = baseKey.CreateSubKey(fixture.RegistrySubKey("Source"), true); }
    catch (UnauthorizedAccessException) { throw new CheckSkippedException("沙箱拒绝创建本次 GUID 所有的 HKCU 测试键；未提升权限。实际注册表写入往返未在本次运行中验证。"); }
    using (var source = sourceKey)
    {
        source.SetValue("", "fixture-default", RegistryValueKind.String);
        source.SetValue("Empty", "", RegistryValueKind.String);
        source.SetValue("Expandable", @"%ARCA_TEST_VARIABLE%\资料", RegistryValueKind.ExpandString);
        source.SetValue("Multiple", new[] { "alpha", "", "中文" }, RegistryValueKind.MultiString);
        source.SetValue("EmptyMultiple", Array.Empty<string>(), RegistryValueKind.MultiString);
        source.SetValue("Binary", new byte[] { 0, 1, 127, 128, 255, 0 }, RegistryValueKind.Binary);
        source.SetValue("None", new byte[] { 9, 0, 8 }, RegistryValueKind.None);
        source.SetValue("Dword", unchecked((int)0xfedcba98u), RegistryValueKind.DWord);
        source.SetValue("Qword", unchecked((long)0xfedcba9876543210ul), RegistryValueKind.QWord);
        using var empty = source.CreateSubKey(@"Empty\Nested", true);
        using var unicode = source.CreateSubKey("中文设置", true);
        unicode.SetValue("路径", "fixture-value", RegistryValueKind.String);
    }
    registrySnapshot = RegistryDataStore.Capture(registrySource, registryView);
    Require(registrySnapshot.Issues.Count == 0, "注册表捕获存在问题。");
    Require(registrySnapshot.Keys.Any(key => key.RelativePath == @"Empty\Nested" && key.Values.Count == 0), "空注册表键未保留。");
    var root = registrySnapshot.Keys.Single(key => key.RelativePath.Length == 0);
    Require(root.Values.Any(value => value.Name.Length == 0 && value.Kind == "String"), "默认值未保留。");
    var expandable = root.Values.Single(value => value.Name == "Expandable");
    Require(JsonSerializer.Deserialize<string>(expandable.DataJson) == @"%ARCA_TEST_VARIABLE%\资料", "环境变量被意外展开。");
    using (var target = baseKey.CreateSubKey(fixture.RegistrySubKey("DirectRestore"), true))
        target.SetValue("KeepExtra", "existing-target-value", RegistryValueKind.String);
    RegistryDataStore.Apply(registrySnapshot, fixture.RegistryPath("DirectRestore"), registryView, false);
    RegistryDataStore.VerifyApplied(registrySnapshot, fixture.RegistryPath("DirectRestore"), registryView, false);
    var restored = RegistryDataStore.Capture(fixture.RegistryPath("DirectRestore"), registryView);
    Require(restored.Issues.Count == 0, "注册表恢复后不能完整读取。");
    CompareRegistry(registrySnapshot, restored);
    Require(restored.Keys.Single(key => key.RelativePath.Length == 0).Values.Any(value => value.Name == "KeepExtra"), "合并恢复删除了目标额外值。");
    registryAvailable = true;
});

tests.Run("Registry: prevalidation rejects system paths, invalid types and relative escapes before writing", () =>
{
    foreach (var path in new[] { "HKCU", @"HKCU\Software", @"HKCU\Software\Policies\Arca", @"HKCU\Software\Classes\Arca", @"HKCU\Software\Microsoft\Windows\CurrentVersion\Run" })
        Throws(() => RegistryDataStore.ValidatePath(path), typeof(ArgumentException));
    Throws(() => RegistryDataStore.ValidatePath("HKLM\\Software\\ArcaTests_" + fixture.Id), typeof(UnauthorizedAccessException));
    RegistryDataStore.ValidateSnapshot(typedSnapshot, fixture.RegistryPath("ValidDto"), registryView, false);
    var invalid = typedSnapshot with
    {
        Keys = [new("", [new("ValidFirst", "String", "\"safe-fixture\""), new("InvalidLast", "UnknownKind", "1")])]
    };
    Throws(() => RegistryDataStore.ValidateSnapshot(invalid, fixture.RegistryPath("RejectedType"), registryView, false), typeof(InvalidDataException));
    var escaped = typedSnapshot with { Keys = [new(@"..\Outside", [])] };
    Throws(() => RegistryDataStore.ValidateSnapshot(escaped, fixture.RegistryPath("RejectedPath"), registryView, false), typeof(InvalidDataException));
    // Apply also validates the entire DTO before opening a writable registry handle.
    Throws(() => RegistryDataStore.Apply(invalid, fixture.RegistryPath("RejectedType"), registryView, false), typeof(InvalidDataException));
    Throws(() => RegistryDataStore.Apply(escaped, fixture.RegistryPath("RejectedPath"), registryView, false), typeof(InvalidDataException));
    using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, nativeView);
    using var typeTarget = baseKey.OpenSubKey(fixture.RegistrySubKey("RejectedType"));
    using var pathTarget = baseKey.OpenSubKey(fixture.RegistrySubKey("RejectedPath"));
    Require(typeTarget is null && pathTarget is null, "不合法快照在预检结束前写入了目标。");
    var missing = RegistryDataStore.Capture(fixture.RegistryPath("Absent"), registryView);
    Require(missing.Keys.Count == 0 && missing.Issues.Any(issue => issue.Level == TransferIssueLevel.Error), "缺失注册表源被报告为完整。");
});

tests.Run("Registry: canonical identities normalize hive aliases and shared HKCU views", () =>
{
    var shortPath = fixture.RegistryPath("Canonical");
    var longPath = shortPath.Replace("HKCU\\", "HKEY_CURRENT_USER\\", StringComparison.Ordinal);
    Require(RegistryDataStore.CanonicalTargetIdentity(shortPath, "Registry32") ==
        RegistryDataStore.CanonicalTargetIdentity(longPath, "Registry64"), "HKCU 别名或共享视图被视为不同目标。");
    var machinePath = @"HKLM\Software\ArcaTests_" + fixture.Id;
    var machineLongPath = machinePath.Replace("HKLM\\", "HKEY_LOCAL_MACHINE\\", StringComparison.Ordinal);
    Require(RegistryDataStore.CanonicalTargetIdentity(machinePath, registryView) ==
        RegistryDataStore.CanonicalTargetIdentity(machineLongPath, registryView), "HKLM 别名被视为不同目标。");
});

tests.Run("ADS: valid names and injection rejection", () =>
{
    Require(AlternateDataStreams.IsValidName(adsName), "标准 ADS 名称被拒绝。");
    foreach (var name in new[] { "::$DATA", ":x:y:$DATA", ":../outside:$DATA", ":x\\outside:$DATA", ":x:$INDEX_ALLOCATION", "x:$DATA", ":x\0y:$DATA" })
        Require(!AlternateDataStreams.IsValidName(name), "不安全 ADS 名称通过验证。");
    if (adsSupported)
    {
        var streams = AlternateDataStreams.Enumerate(adsBase);
        Require(streams.Count(stream => stream.Name == adsName) == 1, "ADS 枚举不准确。");
        Require(streams.All(stream => stream.Name != "::$DATA"), "默认数据流被重复列出。");
        Require((File.ReadAllBytes(adsBase + adsName)).SequenceEqual(adsBytes), "ADS fixture 内容不正确。");
    }
});

var directoryAssociation = new Association
{
    Id = "fixture-files", Label = "Fixture data", Path = data, PortablePath = @"{Documents}\ArcaFixture",
    Kind = AssociationKind.Directory, EvidenceKind = EvidenceKind.UserAdded,
    Evidence = "Isolated test fixture", Availability = Availability.Present
};
var registryAssociation = new Association
{
    Id = "fixture-registry", Label = "Fixture registry", Path = registrySource, PortablePath = registrySource,
    Kind = AssociationKind.Registry, RegistryView = registryView, EvidenceKind = EvidenceKind.UserAdded,
    Evidence = "Isolated test fixture", Availability = Availability.Present
};
var app = new InstalledApp { Id = "arca-fixture", Name = "Arca fixture application", InstallLocation = fixture.PathFor("unrelated-program-location") };
var plan = Plan(app, registryAvailable ? [directoryAssociation, registryAssociation] : [directoryAssociation]);
var bundlePath = fixture.PathFor("complete-bundle");
BackupManifest? completedManifest = null;
var sourceFileCount = Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories).Count();

await tests.RunAsync("Bundle: encrypted backup captures files, empty directories, long Unicode paths and chunked data", async () =>
{
    completedManifest = await new BackupEngine().BackupAsync(new BackupRequest
    {
        DestinationDirectory = bundlePath, Plan = plan, Password = password, ApplicationsClosed = true
    });
    Require(completedManifest.CaptureComplete && completedManifest.State == BundleState.Complete, "正常 fixture 备份未完成：" + Codes(completedManifest.Issues));
    Require(!completedManifest.ApplicationVerified, "文件备份不能宣称应用已验证。");
    Require(completedManifest.Files.Count(file => !file.IsDirectory) == sourceFileCount, "备份文件数与源不一致。");
    Require(completedManifest.Files.Any(file => file.IsDirectory && file.RelativePath == @"空目录\仍为空"), "空目录未捕获。");
    Require(completedManifest.Files.Single(file => file.RelativePath == "large.bin").Content!.Chunks.Count >= 2, "大文件未跨分块捕获。");
    var envelope = await File.ReadAllTextAsync(Path.Combine(bundlePath, "bundle.json"));
    Require(!envelope.Contains(data, StringComparison.Ordinal) && !envelope.Contains("fixture-default", StringComparison.Ordinal), "加密清单暴露了源元数据或配置。");
    using var opened = await BundleStore.OpenAsync(bundlePath, password);
    await BundleStore.VerifyAsync(opened);
    Require(opened.Crypto.Encrypted, "密码保护未启用。");
    if (adsSupported)
        Require(opened.Manifest.Files.Single(file => file.RelativePath == "program.bin").AlternateStreams.Any(stream => stream.Name == adsName), "备份遗漏了可读取 ADS。");
});

await tests.RunAsync("Restore: remapped directory restores byte-identical files, empty directories, ADS and available registry sidecars", async () =>
{
    Require(completedManifest?.CaptureComplete == true, "完整备份 fixture 未准备成功。");
    var destination = fixture.PathFor("default-restore");
    var mappings = RestorePlanner.CreateMappings(completedManifest!, destination);
    Require(mappings.All(mapping => PathPolicy.IsWithin(mapping.TargetPath, destination)), "默认映射回用了源路径或越界。");
    var result = await new RestoreEngine().RestoreAsync(Request(bundlePath, mappings, fixture.PathFor("default-journal")));
    Require(result.Completed, "正常恢复存在问题：" + Codes(result.Issues));
    var fileRoot = completedManifest!.Roots.Single(root => root.Source.Kind == AssociationKind.Directory);
    var target = mappings.Single(mapping => mapping.RootId == fileRoot.Id).TargetPath;
    CompareFiles(data, target, adsSupported);
    Require(result.RestoredFiles == sourceFileCount + (registryAvailable ? 1 : 0), "恢复文件数量不正确。");
    if (registryAvailable)
    {
        var registryRoot = completedManifest.Roots.Single(root => root.Source.Kind == AssociationKind.Registry);
        var registryFile = mappings.Single(mapping => mapping.RootId == registryRoot.Id).TargetPath;
        var restoredSnapshot = JsonSerializer.Deserialize<RegistrySnapshot>(await File.ReadAllTextAsync(registryFile), RuleCatalog.JsonOptions);
        Require(restoredSnapshot is not null, "注册表快照导出为空。");
        CompareRegistry(registrySnapshot!, restoredSnapshot!);
    }
});

await tests.RunAsync("Restore: typed synthetic registry snapshot exports every type as byte-identical JSON without registry writes", async () =>
{
    Require(completedManifest is not null, "备份 fixture 未准备成功。");
    var sidecarBundle = fixture.PathFor("typed-sidecar-bundle");
    CopyOwnedTree(bundlePath, sidecarBundle);
    var expectedBytes = JsonSerializer.SerializeToUtf8Bytes(typedSnapshot, RuleCatalog.JsonOptions);
    BackupManifest sidecarManifest;
    using (var opened = await BundleStore.OpenAsync(bundlePath, password))
    {
        using var memory = new MemoryStream(expectedBytes, false);
        var stored = await BlobStore.CaptureAsync(memory, sidecarBundle, opened.Crypto);
        var roots = opened.Manifest.Roots.Where(root => root.Source.Kind != AssociationKind.Registry).ToList();
        roots.Add(new BackupRoot { Id = "typed-registry", ApplicationId = app.Id, Source = registryAssociation, RegistryContent = stored });
        sidecarManifest = opened.Manifest with { Roots = roots };
        await BundleStore.SaveAsync(sidecarBundle, sidecarManifest, opened.Crypto);
    }
    var mappings = RestorePlanner.CreateMappings(sidecarManifest, fixture.PathFor("typed-sidecar-target"));
    Require(mappings.All(mapping => !mapping.ApplyRegistry), "默认映射意外请求了实际注册表写入。");
    var result = await new RestoreEngine().RestoreAsync(Request(sidecarBundle, mappings, fixture.PathFor("typed-sidecar-journal")));
    Require(result.Completed, "类型化注册表快照导出失败：" + Codes(result.Issues));
    var exported = mappings.Single(mapping => mapping.RootId == "typed-registry").TargetPath;
    Require((await File.ReadAllBytesAsync(exported)).SequenceEqual(expectedBytes), "导出的注册表快照字节与备份不一致。");
    var actual = JsonSerializer.Deserialize<RegistrySnapshot>(await File.ReadAllBytesAsync(exported), RuleCatalog.JsonOptions)!;
    CompareRegistry(typedSnapshot, actual);
});

await tests.RunAsync("Restore: explicit isolated HKCU mapping applies typed settings with the complete file set", async () =>
{
    if (!registryAvailable) throw new CheckSkippedException("沙箱不允许创建 HKCU fixture；实际注册表写入恢复需要在允许的测试环境验证。");
    Require(completedManifest?.CaptureComplete == true, "完整备份 fixture 未准备成功。");
    var mappings = RestorePlanner.CreateMappings(completedManifest!, fixture.PathFor("registry-restore-files"));
    var registryRoot = completedManifest!.Roots.Single(root => root.Source.Kind == AssociationKind.Registry);
    mappings = mappings.Select(mapping => mapping.RootId == registryRoot.Id
        ? new RestoreMapping(mapping.RootId, fixture.RegistryPath("EngineRestore"), ApplyRegistry: true) : mapping).ToList();
    var result = await new RestoreEngine().RestoreAsync(Request(bundlePath, mappings, fixture.PathFor("registry-restore-journal")));
    Require(result.Completed, "注册表恢复存在问题：" + Codes(result.Issues));
    CompareRegistry(registrySnapshot!, RegistryDataStore.Capture(fixture.RegistryPath("EngineRestore"), registryView));
    var fileRoot = completedManifest.Roots.Single(root => root.Source.Kind == AssociationKind.Directory);
    CompareFiles(data, mappings.Single(mapping => mapping.RootId == fileRoot.Id).TargetPath, adsSupported);
    var undo = await RestoreRollback.RollbackAsync(result.JournalPath);
    Require(undo.Completed && RegistryDataStore.IsMissing(RegistryDataStore.Capture(fixture.RegistryPath("EngineRestore"), registryView)),
        "撤销后本次创建的键仍然存在：" + Codes(undo.Issues));
});

await tests.RunAsync("Rollback: restore prior HKCU values and remove only additions from the merge", async () =>
{
    if (!registryAvailable) throw new CheckSkippedException("无法创建 HKCU 测试设置。");
    using var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, nativeView);
    foreach (var edited in new[] { false, true })
    {
        var name = edited ? "UndoEdited" : "UndoExisting";
        var path = fixture.RegistryPath(name);
        using (var original = hive.CreateSubKey(fixture.RegistrySubKey(name)))
        {
            original.SetValue("", "原始默认值");
            original.SetValue("KeepExtra", 72, RegistryValueKind.DWord);
            original.SetValue("Dword", "原来是字符串");
            using var child = original.CreateSubKey("中文设置");
            child.SetValue("保留", "已有子项");
            using var empty = original.CreateSubKey("原有空键");
        }
        var before = RegistryDataStore.Capture(path, registryView);
        var root = completedManifest!.Roots.Single(item => item.Source.Kind == AssociationKind.Registry);
        var mappings = RestorePlanner.CreateMappings(completedManifest, fixture.PathFor(name + "-files"))
            .Select(mapping => mapping.RootId == root.Id ? new RestoreMapping(root.Id, path, true) : mapping).ToList();
        var restored = await new RestoreEngine().RestoreAsync(Request(bundlePath, mappings, fixture.PathFor(name + "-journal"))
            with { ConflictPolicy = RestoreConflictPolicy.ReplaceWithRollback });
        Require(restored.Completed, "合并恢复失败：" + Codes(restored.Issues));
        var merged = RegistryDataStore.Capture(path, registryView);
        CompareRegistry(registrySnapshot!, merged);
        Require(merged.Keys.Any(k => k.RelativePath == "原有空键"), "合并时丢失了原有空键。");
        if (edited)
        {
            using (var user = hive.OpenSubKey(fixture.RegistrySubKey(name), writable: true)!)
                user.SetValue("AfterRestore", "用户后续修改");
            var changed = RegistryDataStore.Capture(path, registryView);
            var conflict = await RestoreRollback.RollbackAsync(restored.JournalPath);
            Require(!conflict.Completed && conflict.Issues.Any(i => i.Code == "RollbackConflict") &&
                RegistryDataStore.SameState(changed, RegistryDataStore.Capture(path, registryView)),
                "变更后的用户设置没有完整保留。");
            continue;
        }
        var undo = await RestoreRollback.RollbackAsync(restored.JournalPath);
        Require(undo.Completed, "撤销合并失败：" + Codes(undo.Issues));
        var after = RegistryDataStore.Capture(path, registryView);
        CompareRegistry(before, after);
        Require(after.Keys.Count == before.Keys.Count &&
            after.Keys.Sum(k => k.Values.Count) == before.Keys.Sum(k => k.Values.Count), "撤销后仍有本次新增的值或子键。");
    }
});

await tests.RunAsync("Restore: wrong passwords fail before creating target or journal paths", async () =>
{
    Require(completedManifest is not null, "备份 fixture 未准备成功。");
    var destination = fixture.PathFor("wrong-password-target");
    var journal = fixture.PathFor("wrong-password-journal");
    var request = Request(bundlePath, RestorePlanner.CreateMappings(completedManifest!, destination), journal) with { Password = "incorrect-fixture-password" };
    await ThrowsAsync(() => new RestoreEngine().RestoreAsync(request), typeof(CryptographicException));
    Require(!Directory.Exists(destination) && !Directory.Exists(journal), "密码错误时产生了目标或日志写入。");
});

await tests.RunAsync("Restore: corrupted encrypted objects fail before any destination or journal writes", async () =>
{
    Require(completedManifest is not null, "备份 fixture 未准备成功。");
    var damaged = fixture.PathFor("damaged-bundle");
    CopyOwnedTree(bundlePath, damaged);
    var objectFile = Directory.EnumerateFiles(Path.Combine(damaged, "objects"), "*.arcblob", SearchOption.AllDirectories).First();
    using (var stream = new FileStream(objectFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        var value = stream.ReadByte(); stream.Position = 0; stream.WriteByte((byte)(value ^ 0x40));
    }
    var destination = fixture.PathFor("damaged-target");
    var journal = fixture.PathFor("damaged-journal");
    await ThrowsAsync(() => new RestoreEngine().RestoreAsync(Request(damaged, RestorePlanner.CreateMappings(completedManifest!, destination), journal)),
        typeof(CryptographicException), typeof(InvalidDataException), typeof(IOException));
    Require(!Directory.Exists(destination) && !Directory.Exists(journal), "损坏对象在预检结束前写入了目标。");
});

await tests.RunAsync("Backup: missing and locked sources cannot claim a complete capture", async () =>
{
    var missing = directoryAssociation with { Id = "missing-source", Path = fixture.PathFor("missing-source"), Kind = AssociationKind.File };
    var missingResult = await new BackupEngine().BackupAsync(new BackupRequest
    {
        DestinationDirectory = fixture.PathFor("missing-source-bundle"), Plan = Plan(app, [missing]), ApplicationsClosed = true
    });
    Require(!missingResult.CaptureComplete && missingResult.State == BundleState.Incomplete && missingResult.Issues.Any(issue => issue.Level == TransferIssueLevel.Error), "缺失源被报告为完整。");
    var lockedPath = fixture.PathFor("locked-source.bin");
    await File.WriteAllBytesAsync(lockedPath, [1, 3, 5, 7]);
    await using var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    var lockedSource = missing with { Id = "locked-source", Path = lockedPath };
    var lockedResult = await new BackupEngine().BackupAsync(new BackupRequest
    {
        DestinationDirectory = fixture.PathFor("locked-source-bundle"), Plan = Plan(app, [lockedSource]), ApplicationsClosed = true
    });
    Require(!lockedResult.CaptureComplete && lockedResult.Issues.Any(issue => issue.Level == TransferIssueLevel.Error), "锁定源被报告为完整。");
});

await tests.RunAsync("Backup: full known scope requires the program directory and every included app needs captured sources", async () =>
{
    var missingProgram = await new BackupEngine().BackupAsync(new BackupRequest
    {
        DestinationDirectory = fixture.PathFor("full-scope-missing-program"), Plan = Plan(app, [directoryAssociation]),
        ApplicationsClosed = true, RequireFullKnownScope = true
    });
    Require(!missingProgram.CaptureComplete && missingProgram.Issues.Any(issue => issue.Code == "ProgramDirectoryNotCaptured"), "未保存程序目录却被报告为完整已发现范围。");
    var programApp = app with { InstallLocation = data };
    var knownComplete = await new BackupEngine().BackupAsync(new BackupRequest
    {
        DestinationDirectory = fixture.PathFor("full-scope-included-program"), Plan = Plan(programApp, [directoryAssociation]),
        ApplicationsClosed = true, RequireFullKnownScope = true
    });
    Require(knownComplete.CaptureComplete, "明确包含程序目录的已发现范围备份未完成：" + Codes(knownComplete.Issues));
    var emptyApp = app with { Id = "arca-empty-fixture", Name = "App with no selected sources" };
    var mixed = new MigrationPlan { Applications = [new(app, "fixture", false, [], [directoryAssociation]), new(emptyApp, "fixture", false, [], [])] };
    var emptyResult = await new BackupEngine().BackupAsync(new BackupRequest
    {
        DestinationDirectory = fixture.PathFor("unselected-app-bundle"), Plan = mixed, ApplicationsClosed = true
    });
    Require(!emptyResult.CaptureComplete && emptyResult.Issues.Any(issue => issue.Code == "NoSelectedSources" && issue.Path == emptyApp.Name), "包含未选择内容的软件时被报告为完整。");
});

await tests.RunAsync("Backup: directory ADS is explicitly incomplete instead of silently omitted", async () =>
{
    var directory = fixture.DirectoryFor("directory-ads-source");
    var streamPath = directory + ":ArcaDirectoryFixture:$DATA";
    try
    {
        await File.WriteAllBytesAsync(streamPath, Encoding.UTF8.GetBytes("directory-stream-fixture"));
        if (!AlternateDataStreams.Enumerate(directory).Any(stream => stream.Name == ":ArcaDirectoryFixture:$DATA"))
            throw new CheckSkippedException("文件系统未返回测试目录命名数据流。");
    }
    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
    { throw new CheckSkippedException("测试环境无法创建目录命名数据流：" + exception.GetType().Name); }
    var source = directoryAssociation with { Id = "directory-ads-fixture", Path = directory };
    var result = await new BackupEngine().BackupAsync(new BackupRequest
    {
        DestinationDirectory = fixture.PathFor("directory-ads-bundle"), Plan = Plan(app, [source]), ApplicationsClosed = true
    });
    Require(!result.CaptureComplete && result.Issues.Any(issue => issue.Code == "DirectoryStreamsUnsupported"), "目录命名数据流被静默遗漏且被报告为完整。");
});

await tests.RunAsync("Backup: cancellation after package creation persists an incomplete readable manifest", async () =>
{
    using var cancellation = new CancellationTokenSource();
    var destination = fixture.PathFor("canceled-bundle");
    var progress = new InlineProgress<TransferProgress>(_ => { if (Directory.Exists(destination)) cancellation.Cancel(); });
    var result = await new BackupEngine().BackupAsync(new BackupRequest
    {
        DestinationDirectory = destination, Plan = Plan(app, [directoryAssociation]), Password = password, ApplicationsClosed = true
    }, progress, cancellation.Token);
    Require(!result.CaptureComplete && result.State == BundleState.Incomplete && result.Issues.Any(issue => issue.Code == "Canceled"), "取消未保留不完整状态。");
    using var opened = await BundleStore.OpenAsync(destination, password);
    Require(opened.Manifest.State == BundleState.Incomplete, "取消清单未持久保存。");
});

await tests.RunAsync("Restore: KeepExisting retains target bytes and ReplaceWithRollback preserves old data", async () =>
{
    Require(completedManifest is not null, "备份 fixture 未准备成功。");
    var mappings = RestorePlanner.CreateMappings(completedManifest!, fixture.PathFor("conflict-target"));
    var fileRoot = completedManifest!.Roots.Single(root => root.Source.Kind == AssociationKind.Directory);
    var targetRoot = mappings.Single(mapping => mapping.RootId == fileRoot.Id).TargetPath;
    Directory.CreateDirectory(targetRoot);
    var target = Path.Combine(targetRoot, "program.bin");
    var previous = Encoding.UTF8.GetBytes("previous-target-fixture-content");
    await File.WriteAllBytesAsync(target, previous);
    if (adsSupported) await File.WriteAllBytesAsync(target + adsName, Encoding.UTF8.GetBytes("previous-ads-fixture"));
    var keep = await new RestoreEngine().RestoreAsync(Request(bundlePath, mappings, fixture.PathFor("keep-journal")));
    Require(!keep.Completed && keep.Issues.Any(issue => issue.Code == "ExistingFileKept"), "保留策略未记录未恢复项目。");
    Require((await File.ReadAllBytesAsync(target)).SequenceEqual(previous), "保留策略覆盖了目标数据。");
    var replaceMappings = RestorePlanner.CreateMappings(completedManifest!, fixture.PathFor("conflict-replace-target"));
    var replaceTargetRoot = replaceMappings.Single(mapping => mapping.RootId == fileRoot.Id).TargetPath;
    Directory.CreateDirectory(replaceTargetRoot);
    var replaceTarget = Path.Combine(replaceTargetRoot, "program.bin");
    await File.WriteAllBytesAsync(replaceTarget, previous);
    if (adsSupported) await File.WriteAllBytesAsync(replaceTarget + adsName, Encoding.UTF8.GetBytes("previous-ads-fixture"));
    var replace = await new RestoreEngine().RestoreAsync(Request(bundlePath, replaceMappings, fixture.PathFor("replace-journal")) with { ConflictPolicy = RestoreConflictPolicy.ReplaceWithRollback });
    Require(replace.Completed, "覆盖恢复存在问题：" + Codes(replace.Issues));
    CompareFiles(data, replaceTargetRoot, adsSupported);
    var priorHash = Hash(previous);
    var rollback = replace.RollbackLocations.Where(File.Exists).FirstOrDefault(path => Hash(File.ReadAllBytes(path)) == priorHash);
    Require(rollback is not null, "旧目标数据没有可读取回退副本。");
    if (adsSupported)
        Require((await File.ReadAllBytesAsync(rollback! + adsName)).SequenceEqual(Encoding.UTF8.GetBytes("previous-ads-fixture")), "回退副本遗漏旧 ADS。");
    var rollbackResult = await RestoreRollback.RollbackAsync(replace.JournalPath);
    Require(rollbackResult.Completed && rollbackResult.FilesRolledBack >= 1, "恢复日志回滚未完成：" + Codes(rollbackResult.Issues));
    Require((await File.ReadAllBytesAsync(replaceTarget)).SequenceEqual(previous), "一键回滚没有恢复覆盖前的目标内容。");
    if (adsSupported)
        Require((await File.ReadAllBytesAsync(replaceTarget + adsName)).SequenceEqual(Encoding.UTF8.GetBytes("previous-ads-fixture")), "一键回滚遗漏覆盖前 ADS。");
    Require(!File.Exists(Path.Combine(replaceTargetRoot, "large.bin")) && !File.Exists(Path.Combine(replaceTargetRoot, "配置", "设置.json")),
        "一键回滚没有删除本次新建的文件：" + string.Join(",", Directory.EnumerateFiles(replaceTargetRoot, "*", SearchOption.AllDirectories).Select(Path.GetFileName)));

    var conflictMappings = RestorePlanner.CreateMappings(completedManifest!, fixture.PathFor("rollback-conflict-target"));
    var conflict = await new RestoreEngine().RestoreAsync(Request(bundlePath, conflictMappings, fixture.PathFor("rollback-conflict-journal")) with
    { ConflictPolicy = RestoreConflictPolicy.ReplaceWithRollback });
    Require(conflict.Completed, "回滚冲突样本恢复失败：" + Codes(conflict.Issues));
    var conflictTarget = Path.Combine(conflictMappings.Single(mapping => mapping.RootId == fileRoot.Id).TargetPath, "program.bin");
    await File.WriteAllTextAsync(conflictTarget, "user-edited-after-restore");
    var conflictRollback = await RestoreRollback.RollbackAsync(conflict.JournalPath);
    Require(!conflictRollback.Completed && conflictRollback.Issues.Any(issue => issue.Code == "RollbackConflict") &&
        await File.ReadAllTextAsync(conflictTarget) == "user-edited-after-restore", "用户修改后的目标被回滚覆盖。");
});

await tests.RunAsync("Restore: cancellation after a committed replacement retains old bytes and a readable journal", async () =>
{
    Require(completedManifest is not null, "备份 fixture 未准备成功。");
    var mappings = RestorePlanner.CreateMappings(completedManifest!, fixture.PathFor("canceled-restore-target"));
    var fileRoot = completedManifest!.Roots.Single(root => root.Source.Kind == AssociationKind.Directory);
    var targetRoot = mappings.Single(mapping => mapping.RootId == fileRoot.Id).TargetPath;
    var oldBytes = Encoding.UTF8.GetBytes("old-target-before-canceled-restore");
    foreach (var source in Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories))
    {
        var target = Path.Combine(targetRoot, Path.GetRelativePath(data, source));
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllBytesAsync(target, oldBytes);
    }
    using var cancellation = new CancellationTokenSource();
    var progress = new InlineProgress<TransferProgress>(value =>
    {
        if (value.Stage == "恢复文件" && value.FilesCompleted >= 1) cancellation.Cancel();
    });
    var result = await new RestoreEngine().RestoreAsync(Request(bundlePath, mappings, fixture.PathFor("canceled-restore-journal")) with
    { ConflictPolicy = RestoreConflictPolicy.ReplaceWithRollback }, progress, cancellation.Token);
    Require(!result.Completed && result.RestoredFiles >= 1 && result.Issues.Any(issue => issue.Code == "Canceled"), "已提交文件后取消恢复没有保存不完整状态。");
    Require(File.Exists(result.JournalPath) && JsonDocument.Parse(await File.ReadAllTextAsync(result.JournalPath)).RootElement.ValueKind == JsonValueKind.Object,
        "取消恢复后没有保留可读取日志。");
    foreach (var source in Directory.EnumerateFiles(data, "*", SearchOption.AllDirectories))
    {
        var target = Path.Combine(targetRoot, Path.GetRelativePath(data, source));
        Require(File.Exists(target), "取消恢复丢失了原目标文件。");
        var bytes = await File.ReadAllBytesAsync(target);
        Require(bytes.SequenceEqual(oldBytes) || Hash(bytes) == Hash(await File.ReadAllBytesAsync(source)), "取消恢复留下了损坏或中间状态的目标文件。");
    }
    Require(result.RollbackLocations.Where(File.Exists).Any(path => File.ReadAllBytes(path).SequenceEqual(oldBytes)), "取消恢复未保留被替换目标的旧字节。");
    using var bundle = await BundleStore.OpenAsync(bundlePath, password);
    await BundleStore.VerifyAsync(bundle);
});

await tests.RunAsync("Paths: recursive backups and malicious relative restore paths are rejected before writing", async () =>
{
    var recursive = Path.Combine(data, "recursive-bundle");
    await ThrowsAsync(() => new BackupEngine().BackupAsync(new BackupRequest
    {
        DestinationDirectory = recursive, Plan = Plan(app, [directoryAssociation]), ApplicationsClosed = true
    }), typeof(IOException));
    Require(!Directory.Exists(recursive), "递归备份目标被创建。");
    Require(completedManifest is not null, "备份 fixture 未准备成功。");
    var badBundle = fixture.PathFor("traversal-bundle");
    CopyOwnedTree(bundlePath, badBundle);
    using (var opened = await BundleStore.OpenAsync(bundlePath, password))
    {
        var first = opened.Manifest.Files.First(file => !file.IsDirectory);
        var malformed = opened.Manifest with { Files = opened.Manifest.Files.Select(file => ReferenceEquals(file, first) ? file with { RelativePath = @"..\escape.bin" } : file).ToList() };
        await BundleStore.SaveAsync(badBundle, malformed, opened.Crypto);
    }
    var destination = fixture.PathFor("traversal-target");
    var journal = fixture.PathFor("traversal-journal");
    await ThrowsAsync(() => new RestoreEngine().RestoreAsync(Request(badBundle, RestorePlanner.CreateMappings(completedManifest!, destination), journal)), typeof(InvalidDataException));
    Require(!Directory.Exists(destination) && !Directory.Exists(journal) && !File.Exists(fixture.PathFor("escape.bin")), "恶意相对路径造成写入。");
});

await tests.RunAsync("Restore: invalid registry data blocks every target before journal creation", async () =>
{
    Require(completedManifest is not null, "备份 fixture 未准备成功。");
    var invalidBundle = fixture.PathFor("invalid-registry-bundle");
    CopyOwnedTree(bundlePath, invalidBundle);
    BackupManifest? invalidManifest = null;
    using (var opened = await BundleStore.OpenAsync(bundlePath, password))
    {
        var malformed = new RegistrySnapshot { RootPath = registrySource, View = registryView, Keys = [new("", [new("Invalid", "NotAKind", "0")])] };
        using var bytes = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(malformed, RuleCatalog.JsonOptions));
        var content = await BlobStore.CaptureAsync(bytes, invalidBundle, opened.Crypto);
        var roots = opened.Manifest.Roots.Where(root => root.Source.Kind != AssociationKind.Registry).ToList();
        roots.Add(new BackupRoot { Id = "malformed-registry", ApplicationId = app.Id, Source = registryAssociation, RegistryContent = content });
        var manifest = opened.Manifest with { Roots = roots };
        invalidManifest = manifest;
        await BundleStore.SaveAsync(invalidBundle, manifest, opened.Crypto);
    }
    var destination = fixture.PathFor("invalid-registry-target");
    var journal = fixture.PathFor("invalid-registry-journal");
    await ThrowsAsync(() => new RestoreEngine().RestoreAsync(Request(invalidBundle, RestorePlanner.CreateMappings(invalidManifest!, destination), journal)), typeof(InvalidDataException));
    Require(!Directory.Exists(destination) && !Directory.Exists(journal), "非法注册表数据在全包预检之前产生了文件写入。");
});

await tests.RunAsync("Restore: registry hive aliases and parent-child target overlaps are rejected before all writes", async () =>
{
    Require(completedManifest is not null, "备份 fixture 未准备成功。");
    var overlapBundle = fixture.PathFor("overlap-registry-bundle");
    CopyOwnedTree(bundlePath, overlapBundle);
    BackupManifest overlapManifest;
    using (var opened = await BundleStore.OpenAsync(bundlePath, password))
    {
        var roots = opened.Manifest.Roots.Where(root => root.Source.Kind != AssociationKind.Registry).ToList();
        for (var index = 0; index < 2; index++)
        {
            var source = registryAssociation with
            {
                Id = "overlap-source-" + index, Path = fixture.RegistryPath("OverlapSource" + index),
                RegistryView = index == 0 ? registryView : (registryView == "Registry64" ? "Registry32" : "Registry64")
            };
            var snapshot = typedSnapshot with { RootPath = source.Path, View = source.RegistryView };
            using var memory = new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(snapshot, RuleCatalog.JsonOptions), false);
            var stored = await BlobStore.CaptureAsync(memory, overlapBundle, opened.Crypto);
            roots.Add(new BackupRoot { Id = "overlap-registry-" + index, ApplicationId = app.Id, Source = source, RegistryContent = stored });
        }
        overlapManifest = opened.Manifest with { Roots = roots };
        await BundleStore.SaveAsync(overlapBundle, overlapManifest, opened.Crypto);
    }
    for (var variant = 0; variant < 3; variant++)
    {
        var destination = fixture.PathFor("overlap-target-" + variant);
        var journal = fixture.PathFor("overlap-journal-" + variant);
        var rootTarget = fixture.RegistryPath("OverlapTarget" + variant);
        var aliasTarget = rootTarget.Replace("HKCU\\", "HKEY_CURRENT_USER\\", StringComparison.Ordinal);
        var firstTarget = variant == 2 ? rootTarget + "\\Child" : rootTarget;
        var secondTarget = variant == 1 ? aliasTarget + "\\Child" : aliasTarget;
        var mappings = RestorePlanner.CreateMappings(overlapManifest, destination).Select(mapping => mapping.RootId switch
        {
            "overlap-registry-0" => new RestoreMapping(mapping.RootId, firstTarget, ApplyRegistry: true),
            "overlap-registry-1" => new RestoreMapping(mapping.RootId, secondTarget, ApplyRegistry: true),
            _ => mapping
        }).ToList();
        await ThrowsAsync(() => new RestoreEngine().RestoreAsync(Request(overlapBundle, mappings, journal)), typeof(InvalidDataException));
        Require(!Directory.Exists(destination) && !Directory.Exists(journal), "注册表目标重叠时仍写入了文件目标或日志。");
        using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, nativeView);
        using var targetKey = baseKey.OpenSubKey(fixture.RegistrySubKey("OverlapTarget" + variant));
        Require(targetKey is null, "注册表目标重叠时写入了测试目标键。");
    }
});

await tests.RunAsync("Restore: oversized registry snapshot is rejected before parsing or destination writes", async () =>
{
    Require(completedManifest is not null, "备份 fixture 未准备成功。");
    Require(RegistryDataStore.MaximumSnapshotBytes == 64L * 1024 * 1024, "注册表备份与恢复预期上限发生变化，请更新此边界测试。");
    var oversizedBundle = fixture.PathFor("oversized-registry-bundle");
    CopyOwnedTree(bundlePath, oversizedBundle);
    BackupManifest oversizedManifest;
    using (var opened = await BundleStore.OpenAsync(bundlePath, password))
    {
        // Repeated chunks deduplicate on disk; no real registry is read or enlarged.
        using var memory = new MemoryStream(new byte[checked((int)RegistryDataStore.MaximumSnapshotBytes + 1)], false);
        var content = await BlobStore.CaptureAsync(memory, oversizedBundle, opened.Crypto);
        var roots = opened.Manifest.Roots.Where(root => root.Source.Kind != AssociationKind.Registry).ToList();
        roots.Add(new BackupRoot { Id = "oversized-registry", ApplicationId = app.Id, Source = registryAssociation, RegistryContent = content });
        oversizedManifest = opened.Manifest with { Roots = roots };
        await BundleStore.SaveAsync(oversizedBundle, oversizedManifest, opened.Crypto);
    }
    var destination = fixture.PathFor("oversized-registry-target");
    var journal = fixture.PathFor("oversized-registry-journal");
    await ThrowsAsync(() => new RestoreEngine().RestoreAsync(Request(oversizedBundle,
        RestorePlanner.CreateMappings(oversizedManifest, destination), journal)), typeof(InvalidDataException));
    Require(!Directory.Exists(destination) && !Directory.Exists(journal), "超过注册表快照上限时写入了目标或日志。");
});

await RestoreRegressionChecks.RunAsync(tests, fixture);
await EnvironmentRestoreChecks.RunAsync(tests, fixture);
StreamRegressionChecks.Run(tests, fixture);
await BackupRegressionChecks.RunAsync(tests, fixture);
Console.WriteLine("All artifacts and registry data belonged to an isolated GUID-owned fixture; cleanup follows.");
await ArchiveChecks.RunAsync(fixture, tests);
return tests.Finish();

MigrationPlan Plan(InstalledApp application, List<Association> associations) => new()
{
    Applications = [new(application, "Isolated test fixture", false, [], associations)]
};
RestoreRequest Request(string directory, List<RestoreMapping> mappings, string journal) => new()
{
    BundleDirectory = directory, Password = password, Mappings = mappings,
    JournalDirectory = journal, ApplicationsClosed = true
};
void CompareFiles(string source, string target, bool compareAds)
{
    var sourceFiles = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(source, path)).ToHashSet(StringComparer.Ordinal);
    var targetFiles = Directory.EnumerateFiles(target, "*", SearchOption.AllDirectories)
        .Where(path => !Path.GetFileName(path).StartsWith(".arca-rollback-", StringComparison.Ordinal))
        .Select(path => Path.GetRelativePath(target, path)).ToHashSet(StringComparer.Ordinal);
    Require(sourceFiles.SetEquals(targetFiles), "恢复后的文件集合与源不一致。");
    foreach (var relative in sourceFiles)
    {
        var sourcePath = Path.Combine(source, relative); var targetPath = Path.Combine(target, relative);
        Require(Hash(File.ReadAllBytes(sourcePath)) == Hash(File.ReadAllBytes(targetPath)), "恢复后的文件内容哈希不一致。");
        if (!compareAds) continue;
        var sourceStreams = AlternateDataStreams.Enumerate(sourcePath);
        var targetStreams = AlternateDataStreams.Enumerate(targetPath);
        Require(sourceStreams.Select(stream => stream.Name).ToHashSet(StringComparer.Ordinal).SetEquals(targetStreams.Select(stream => stream.Name)), "恢复后的 ADS 集合不一致。");
        foreach (var stream in sourceStreams)
            Require(Hash(File.ReadAllBytes(sourcePath + stream.Name)) == Hash(File.ReadAllBytes(targetPath + stream.Name)), "恢复后的 ADS 内容哈希不一致。");
    }
    foreach (var sourceDirectory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        Require(Directory.Exists(Path.Combine(target, Path.GetRelativePath(source, sourceDirectory))), "恢复后缺少源目录。");
}
void CompareRegistry(RegistrySnapshot expected, RegistrySnapshot actual)
{
    Require(actual.Issues.Count == 0, "恢复后注册表读取存在问题。");
    var keys = actual.Keys.ToDictionary(key => key.RelativePath, StringComparer.OrdinalIgnoreCase);
    foreach (var key in expected.Keys)
    {
        Require(keys.TryGetValue(key.RelativePath, out var other), "恢复后缺少注册表键。");
        var values = other!.Values.ToDictionary(value => value.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var value in key.Values)
        {
            Require(values.TryGetValue(value.Name, out var restored), "恢复后缺少注册表值。");
            Require(restored!.Kind == value.Kind && restored.DataJson == value.DataJson, "恢复后的注册表类型或数据不一致。");
        }
    }
}
void CopyOwnedTree(string source, string destination)
{
    fixture.CheckOwned(source); fixture.CheckOwned(destination);
    Directory.CreateDirectory(destination);
    foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        File.Copy(file, Path.Combine(destination, Path.GetRelativePath(source, file)), overwrite: false);
}
static string Codes(IEnumerable<TransferIssue> issues) => string.Join("; ", issues.Select(issue =>
    issue.Code == "MetadataRestoreFailed" ? issue.Code + ": " + issue.Message : issue.Code).Distinct());
static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static void Throws(Action action, params Type[] allowed)
{
    try { action(); }
    catch (Exception exception) when (allowed.Any(type => type.IsInstanceOfType(exception))) { return; }
    throw new InvalidOperationException("预期异常未发生，或异常类型不正确。");
}
static async Task ThrowsAsync(Func<Task> action, params Type[] allowed)
{
    try { await action(); }
    catch (Exception exception) when (allowed.Any(type => type.IsInstanceOfType(exception))) { return; }
    throw new InvalidOperationException("预期异常未发生，或异常类型不正确。");
}

internal sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
internal sealed class TransferChecks
{
    private int _passed, _failed, _skipped;
    public void Run(string name, Action action) => RunAsync(name, () => { action(); return Task.CompletedTask; }).GetAwaiter().GetResult();
    public async Task RunAsync(string name, Func<Task> action)
    {
        try { await action(); _passed++; Console.WriteLine("PASS " + name); }
        catch (CheckSkippedException exception) { Skip(name, exception.Message); }
        catch (Exception exception) { _failed++; Console.Error.WriteLine($"FAIL {name}: {exception.GetType().Name}: {exception.Message}"); }
    }
    public void Skip(string name, string reason) { _skipped++; Console.WriteLine($"SKIP {name}: {reason}"); }
    public int Finish() { Console.WriteLine($"{_passed} passed; {_failed} failed; {_skipped} skipped."); return _failed == 0 ? 0 : 1; }
}
internal sealed class CheckSkippedException(string reason) : Exception(reason);
internal sealed class OwnedFixture : IDisposable
{
    private static readonly string Artifacts = Path.GetFullPath("artifacts");
    private readonly string _root;
    private readonly string _registrySubKey;
    public string Id { get; } = Guid.NewGuid().ToString("N");
    public OwnedFixture()
    {
        _root = Path.GetFullPath(Path.Combine(Artifacts, "transfer-checks_" + Id));
        _registrySubKey = @"Software\ArcaTests_" + Id;
        CheckOwned(_root);
        if (Directory.Exists(_root)) throw new IOException("测试目录应当是全新的 GUID 目录。");
        Directory.CreateDirectory(_root);
    }
    public string PathFor(params string[] parts)
    {
        var result = Path.GetFullPath(Path.Combine(new[] { _root }.Concat(parts).ToArray()));
        CheckOwned(result); return result;
    }
    public string DirectoryFor(params string[] parts) => Directory.CreateDirectory(PathFor(parts)).FullName;
    public string RegistrySubKey(string child) => _registrySubKey + "\\" + child;
    public string RegistryPath(string child) => @"HKCU\" + RegistrySubKey(child);
    public void CheckOwned(string path)
    {
        var resolved = Path.GetFullPath(path);
        if (!Path.GetDirectoryName(_root)!.Equals(Path.GetFullPath(Artifacts), StringComparison.OrdinalIgnoreCase) ||
            !Path.GetFileName(_root).Equals("transfer-checks_" + Id, StringComparison.Ordinal) ||
            !PathPolicy.IsWithin(resolved, _root))
            throw new InvalidOperationException("拒绝访问非本次测试所有的路径。");
    }
    public void Dispose()
    {
        CheckOwned(_root);
        if (Directory.Exists(_root))
        {
            if ((File.GetAttributes(_root) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("拒绝清理发生重定向的测试根目录。");
            foreach (var path in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
            {
                CheckOwned(path);
                File.SetAttributes(path, FileAttributes.Normal);
            }
            Directory.Delete(_root, recursive: true);
        }
        if (!_registrySubKey.Equals(@"Software\ArcaTests_" + Id, StringComparison.Ordinal) || Id.Length != 32 || !Id.All(Uri.IsHexDigit))
            throw new InvalidOperationException("拒绝清理非本次所有的注册表树。");
        foreach (var view in Environment.Is64BitOperatingSystem ? new[] { RegistryView.Registry64, RegistryView.Registry32 } : new[] { RegistryView.Registry32 })
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, view);
            key.DeleteSubKeyTree(_registrySubKey, throwOnMissingSubKey: false);
        }
    }
}
