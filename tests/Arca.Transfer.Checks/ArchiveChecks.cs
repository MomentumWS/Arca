using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using AppPort.Core;

internal static class ArchiveChecks
{
    private const string Password = "Arca-archive-fixture-password";
    private const string AdsName = ":ArcaArchiveFixture:$DATA";
    private sealed record ArchiveCase(string Package, BackupManifest Manifest, string? Password);

    public static async Task RunAsync(OwnedFixture fixture, TransferChecks tests)
    {
        ArchiveCase? plain = null, encrypted = null;
        await tests.RunAsync("Archive: plain compressed file restores exact bytes and empty directories after package move and source removal", async () =>
        {
            plain = await RoundTripAsync(fixture, "archive-plain", null, tests);
        });
        await tests.RunAsync("Archive: encrypted file restores multi-chunk data and available ADS without the original source", async () =>
        {
            encrypted = await RoundTripAsync(fixture, "archive-encrypted", Password, tests);
        });
        await tests.RunAsync("Archive: missing or wrong password fails before target and journal writes", async () =>
        {
            Require(encrypted is not null, "Encrypted archive fixture was not created.");
            foreach (var wrongPassword in new string?[] { null, "wrong-archive-password" })
            {
                var tag = wrongPassword is null ? "missing-password" : "wrong-password";
                await RejectRestoreAsync(fixture, encrypted!, encrypted!.Package, tag, wrongPassword, typeof(CryptographicException));
            }
        });
        await tests.RunAsync("Archive: damaged referenced object and damaged manifest fail before all destination writes", async () =>
        {
            Require(plain is not null, "Plain archive fixture was not created.");
            var chunk = plain!.Manifest.Files.First(file => file.Content?.Length > 0).Content!.Chunks[0];
            var objectName = $"objects/{chunk.Sha256[..2]}/{chunk.Sha256}.arcblob";
            var corruptObject = fixture.PathFor("archive-corrupt-object.arca");
            Rewrite(plain.Package, corruptObject, objectName, bytes => { bytes[0] ^= 0x5A; return bytes; });
            await RejectRestoreAsync(fixture, plain, corruptObject, "damaged-object", null, typeof(InvalidDataException));
            var corruptManifest = fixture.PathFor("archive-corrupt-manifest.arca");
            Rewrite(plain.Package, corruptManifest, "bundle.json", _ => Encoding.UTF8.GetBytes("{\"format\":\"damaged\"}"));
            await RejectRestoreAsync(fixture, plain, corruptManifest, "damaged-manifest", null, typeof(InvalidDataException));
        });
        await tests.RunAsync("Archive: duplicate, alias, traversal, link, missing manifest and oversized members are rejected without extraction", async () =>
        {
            Require(plain is not null, "Plain archive fixture was not created.");
            byte[] envelope;
            using (var archive = ZipFile.OpenRead(plain!.Package))
            using (var stream = archive.GetEntry("bundle.json")!.Open())
            using (var memory = new MemoryStream()) { stream.CopyTo(memory); envelope = memory.ToArray(); }
            var hash = new string('a', 64);
            var objectName = $"objects/aa/{hash}.arcblob";
            var variants = new (string Tag, (string Name, byte[] Data, int Attributes)[] Entries)[]
            {
                ("duplicate", [("bundle.json", envelope, 0), ("bundle.json", envelope, 0)]),
                ("case-alias", [("bundle.json", envelope, 0), ("BUNDLE.JSON", envelope, 0)]),
                ("traversal", [("bundle.json", envelope, 0), ("objects/../unexpected.txt", [1], 0)]),
                ("backslash", [("bundle.json", envelope, 0), ("objects\\aa\\" + hash + ".arcblob", [1], 0)]),
                ("symlink", [("bundle.json", envelope, 0), (objectName, [1], unchecked((int)0xA1FF0000))]),
                ("missing-manifest", [(objectName, [1], 0)]),
                ("oversized-object", [("bundle.json", envelope, 0), (objectName, [], 0)]),
                ("oversized-manifest", [("bundle.json", envelope, 0)])
            };
            foreach (var variant in variants)
            {
                var malformed = fixture.PathFor("malformed-" + variant.Tag + ".arca");
                WriteZip(malformed, variant.Entries);
                if (variant.Tag == "oversized-object") SetDeclaredLength(malformed, objectName, BlobStore.ChunkSize + 29u);
                if (variant.Tag == "oversized-manifest") SetDeclaredLength(malformed, "bundle.json", 256u * 1024 * 1024);
                await RejectRestoreAsync(fixture, plain!, malformed, variant.Tag, null, typeof(InvalidDataException));
            }
            var notZip = fixture.PathFor("not-a-zip.arca");
            await File.WriteAllTextAsync(notZip, "not-an-Arca-or-ZIP-container");
            await RejectRestoreAsync(fixture, plain!, notZip, "not-zip", null, typeof(InvalidDataException));
            Require(!File.Exists(fixture.PathFor("unexpected.txt")), "An unsafe ZIP entry was extracted.");
        });
        await tests.RunAsync("Archive: pre-existing destination and destination race never overwrite existing bytes", async () =>
        {
            var parent = fixture.DirectoryFor("archive-collisions");
            var source = Directory.CreateDirectory(Path.Combine(parent, "source")).FullName;
            await File.WriteAllTextAsync(Path.Combine(source, "data.txt"), "source-must-survive");
            var plan = Plan(source);
            var sentinel = Encoding.UTF8.GetBytes("existing-destination-must-survive");
            var destination = Path.Combine(parent, "existing.arca");
            await File.WriteAllBytesAsync(destination, sentinel);
            await ExpectAsync(() => new BackupEngine().BackupAsync(Request(plan, destination)), typeof(IOException));
            Require((await File.ReadAllBytesAsync(destination)).SequenceEqual(sentinel), "A pre-existing destination was overwritten.");
            Require(!Directory.EnumerateDirectories(parent, ".arca-work-*").Any(), "A rejected existing destination created a workspace.");
            var raceDestination = Path.Combine(parent, "created-during-compression.arca");
            var collisionCreated = false;
            var progress = new InlineProgress<TransferProgress>(value =>
            {
                if (collisionCreated || value.Stage != "压缩数据包") return;
                File.WriteAllBytes(raceDestination, sentinel);
                collisionCreated = true;
            });
            await ExpectAsync(() => new BackupEngine().BackupAsync(Request(plan, raceDestination), progress), typeof(IOException));
            Require(collisionCreated && (await File.ReadAllBytesAsync(raceDestination)).SequenceEqual(sentinel), "Commit replaced a destination created during compression.");
            Require(!Directory.EnumerateFiles(parent, "*.partial").Any(), "Failed commit left a temporary archive.");
            Require(await File.ReadAllTextAsync(Path.Combine(source, "data.txt")) == "source-must-survive", "Collision handling changed source data.");
        });
        await tests.RunAsync("Archive: compression cancellation leaves no final file and retains only its named staging workspace", async () =>
        {
            var parent = fixture.DirectoryFor("archive-cancellation");
            var source = Directory.CreateDirectory(Path.Combine(parent, "source")).FullName;
            await File.WriteAllTextAsync(Path.Combine(source, "data.txt"), "cancel-source-must-survive");
            var destination = Path.Combine(parent, "canceled.arca");
            using var cancellation = new CancellationTokenSource();
            var reachedCompression = false;
            var progress = new InlineProgress<TransferProgress>(value =>
            {
                if (value.Stage != "压缩数据包") return;
                reachedCompression = true;
                cancellation.Cancel();
            });
            var exception = await ExpectAsync(() => new BackupEngine().BackupAsync(Request(Plan(source), destination), progress, cancellation.Token), typeof(OperationCanceledException));
            Require(reachedCompression, "Cancellation did not exercise the compression stage.");
            Require(!File.Exists(destination) && !Directory.Exists(destination), "Canceled backup published a final package.");
            Require(!Directory.EnumerateFiles(parent, "*.partial").Any(), "Canceled backup left a temporary archive file.");
            var workspace = Directory.EnumerateDirectories(parent, ".arca-work-*").Single();
            fixture.CheckOwned(workspace);
            Require(exception.Message.Contains(workspace, StringComparison.Ordinal), "Cancellation did not report the retained staging path.");
            using var opened = await BundleStore.OpenAsync(workspace);
            await BundleStore.VerifyAsync(opened);
            Require(await File.ReadAllTextAsync(Path.Combine(source, "data.txt")) == "cancel-source-must-survive", "Cancellation changed source data.");
        });
    }

    private static async Task<ArchiveCase> RoundTripAsync(OwnedFixture fixture, string name, string? password, TransferChecks tests)
    {
        var parent = fixture.DirectoryFor(name);
        var source = Directory.CreateDirectory(Path.Combine(parent, "源资料")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "空目录", "仍为空"));
        Directory.CreateDirectory(Path.Combine(source, "配置"));
        var large = new byte[BlobStore.ChunkSize + 4097];
        new Random(7910).NextBytes(large);
        var expected = new Dictionary<string, byte[]>
        {
            [Path.Combine("配置", "设置.json")] = Encoding.UTF8.GetBytes("{\"theme\":\"blue\",\"note\":\"隔离资料\"}"),
            ["random.bin"] = large,
            ["compressible.txt"] = Encoding.UTF8.GetBytes(new string('C', 512 * 1024)),
            ["empty.bin"] = []
        };
        foreach (var file in expected) await File.WriteAllBytesAsync(Path.Combine(source, file.Key), file.Value);
        var adsBytes = Encoding.UTF8.GetBytes("archive-owned-ADS-中文");
        var adsSupported = false;
        try
        {
            await File.WriteAllBytesAsync(Path.Combine(source, "random.bin") + AdsName, adsBytes);
            adsSupported = AlternateDataStreams.Enumerate(Path.Combine(source, "random.bin")).Any(item => item.Name == AdsName);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        { tests.Skip("Archive ADS fixture: " + name, exception.GetType().Name); }
        var package = Path.Combine(parent, "backup.arca");
        var manifest = await new BackupEngine().BackupAsync(Request(Plan(source), package) with { Password = password });
        Require(manifest.CaptureComplete && manifest.Issues.All(issue => issue.Level != TransferIssueLevel.Error), "Archive backup did not complete: " + string.Join(";", manifest.Issues.Select(issue => issue.Code + ": " + issue.Message)));
        Require(File.Exists(package) && !Directory.Exists(package), "Backup is still a directory instead of a single file.");
        using (var input = File.OpenRead(package))
        {
            var header = new byte[4]; input.ReadExactly(header);
            Require(header.SequenceEqual(new byte[] { 0x50, 0x4B, 0x03, 0x04 }), "Backup is not a ZIP-based compressed container.");
        }
        if (password is null) Require(new FileInfo(package).Length < expected.Values.Sum(bytes => (long)bytes.Length), "Compressible fixture was not compressed.");
        Require(!Directory.EnumerateDirectories(parent, ".arca-work-*").Any(), "Successful backup left its temporary workspace.");
        Require(!Directory.EnumerateFiles(parent, "*.partial").Any(), "Successful backup left a partial archive.");

        var inaccessibleSource = source + "-unavailable";
        fixture.CheckOwned(source); fixture.CheckOwned(inaccessibleSource);
        Directory.Move(source, inaccessibleSource);
        Require(!Directory.Exists(source), "Original source path is still available.");
        var receiver = fixture.DirectoryFor(name, "receiver");
        var movedPackage = Path.Combine(receiver, "重命名后的备份.arca");
        fixture.CheckOwned(package); fixture.CheckOwned(movedPackage);
        File.Move(package, movedPackage);
        using (var bundle = await BundleStore.OpenAsync(movedPackage, password))
        {
            Require(bundle.IsArchive && bundle.Directory == movedPackage, "Reader did not retain the original archive file identity.");
            await BundleStore.VerifyAsync(bundle);
        }
        var target = fixture.PathFor(name, "restored");
        var journal = fixture.PathFor(name, "journal");
        var mappings = RestorePlanner.CreateMappings(manifest, target);
        var result = await new RestoreEngine().RestoreAsync(new RestoreRequest
        {
            BundleDirectory = movedPackage, Password = password, Mappings = mappings, JournalDirectory = journal, ApplicationsClosed = true
        });
        Require(result.Completed, "Archive restore failed: " + string.Join(";", result.Issues.Select(issue => issue.Code + ": " + issue.Message)));
        var restored = mappings.Single().TargetPath;
        var actualPaths = Directory.EnumerateFiles(restored, "*", SearchOption.AllDirectories).Select(path => Path.GetRelativePath(restored, path)).ToHashSet(StringComparer.Ordinal);
        Require(actualPaths.SetEquals(expected.Keys), "Restored file set differs from the original fixture.");
        foreach (var file in expected)
            Require((await File.ReadAllBytesAsync(Path.Combine(restored, file.Key))).SequenceEqual(file.Value), "Restored bytes differ: " + file.Key);
        Require(Directory.Exists(Path.Combine(restored, "空目录", "仍为空")), "Empty directories were lost.");
        if (adsSupported)
        {
            var restoredAds = Path.Combine(restored, "random.bin") + AdsName;
            Require((await File.ReadAllBytesAsync(restoredAds)).SequenceEqual(adsBytes), "Named data stream bytes were lost.");
        }
        Require(!Directory.Exists(source), "Restore unexpectedly recreated or depended on the original source path.");
        return new(movedPackage, manifest, password);
    }

    private static MigrationPlan Plan(string source) => new()
    {
        Applications = [new(new InstalledApp { Id = "archive-fixture", Name = "Archive owned fixture", InstallLocation = source },
            "Isolated archive fixture", false, [], [new Association
            {
                Id = "archive-source", Label = "Owned source", Path = source, PortablePath = source,
                Kind = AssociationKind.Directory, Availability = Availability.Present, Evidence = "GUID-owned fixture"
            }])]
    };

    private static BackupRequest Request(MigrationPlan plan, string destination) => new()
    {
        Plan = plan, DestinationDirectory = destination, ApplicationsClosed = true, RequireFullKnownScope = true, CreateArchive = true
    };

    private static async Task RejectRestoreAsync(OwnedFixture fixture, ArchiveCase original, string package, string tag, string? password, params Type[] expected)
    {
        var target = fixture.PathFor("archive-rejected-" + tag + "-target");
        var journal = fixture.PathFor("archive-rejected-" + tag + "-journal");
        await ExpectAsync(() => new RestoreEngine().RestoreAsync(new RestoreRequest
        {
            BundleDirectory = package, Password = password, Mappings = RestorePlanner.CreateMappings(original.Manifest, target),
            JournalDirectory = journal, ApplicationsClosed = true
        }), expected);
        Require(!File.Exists(target) && !Directory.Exists(target) && !File.Exists(journal) && !Directory.Exists(journal),
            "Rejected package created a destination or journal: " + tag);
    }

    private static void Rewrite(string source, string target, string changedName, Func<byte[], byte[]> mutation)
    {
        using var input = ZipFile.OpenRead(source);
        using var output = ZipFile.Open(target, ZipArchiveMode.Create);
        foreach (var entry in input.Entries)
        {
            var copy = output.CreateEntry(entry.FullName, CompressionLevel.Fastest);
            using var from = entry.Open(); using var to = copy.Open();
            if (entry.FullName != changedName) from.CopyTo(to);
            else
            {
                using var memory = new MemoryStream(); from.CopyTo(memory);
                to.Write(mutation(memory.ToArray()));
            }
        }
    }

    private static void WriteZip(string path, IEnumerable<(string Name, byte[] Data, int Attributes)> entries)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var item in entries)
        {
            var entry = archive.CreateEntry(item.Name, CompressionLevel.Fastest);
            entry.ExternalAttributes = item.Attributes;
            using var output = entry.Open(); output.Write(item.Data);
        }
    }

    private static void SetDeclaredLength(string path, string entryName, uint length)
    {
        var bytes = File.ReadAllBytes(path);
        var found = false;
        for (var index = 0; index + 46 < bytes.Length; index++)
        {
            if (BitConverter.ToUInt32(bytes, index) != 0x02014B50) continue;
            var nameLength = BitConverter.ToUInt16(bytes, index + 28);
            if (index + 46 + nameLength > bytes.Length) continue;
            if (Encoding.UTF8.GetString(bytes, index + 46, nameLength) != entryName) continue;
            BitConverter.GetBytes(length).CopyTo(bytes, index + 24); found = true; break;
        }
        Require(found, "Fixture could not patch its declared ZIP size.");
        File.WriteAllBytes(path, bytes);
    }

    private static async Task<Exception> ExpectAsync(Func<Task> action, params Type[] expected)
    {
        try { await action(); }
        catch (Exception exception) when (expected.Any(type => type.IsInstanceOfType(exception))) { return exception; }
        throw new InvalidOperationException("Expected failure did not occur.");
    }

    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}
