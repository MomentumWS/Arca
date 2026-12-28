using System.Text.Json;
using AppPort.Core;

// An offline, dependency-free regression suite. All filesystem fixtures belong to this run;
// no installed-app registry enumeration or real user application data is read.
using var fixture = new TemporaryFixture();
var checks = new CheckRunner();

checks.Run("Paths: longest matching root and directory boundaries", () =>
{
    var profile = fixture.PathFor("profile");
    var roaming = Path.Combine(profile, "AppData", "Roaming");
    var policy = new PathPolicy(new Dictionary<string, string>
    {
        ["UserProfile"] = profile,
        ["RoamingAppData"] = roaming
    });
    Check.Equal(@"{RoamingAppData}\Editor\settings.json", policy.ToPortable(Path.Combine(roaming, "Editor", "settings.json")));
    Check.Equal("{RoamingAppData}", policy.ToPortable(roaming + Path.DirectorySeparatorChar));
    Check.Equal(@"{UserProfile}\AppData\RoamingExtra\Editor", policy.ToPortable(Path.Combine(profile, "AppData", "RoamingExtra", "Editor")));
    Check.False(PathPolicy.IsWithin(profile + "-other", profile), "A shared string prefix is not a directory boundary.");
    Check.True(PathPolicy.IsWithin(Path.Combine(profile, "child"), profile));
    Check.True(PathPolicy.IsWithin(profile.ToUpperInvariant(), profile));
});

checks.Run("Paths: redirected Documents round trip", () =>
{
    var redirected = fixture.PathFor("redirected-documents");
    var policy = new PathPolicy(new Dictionary<string, string> { ["Documents"] = redirected });
    var expected = Path.Combine(redirected, "项目", "draft.txt");
    Check.Equal(@"{Documents}\项目\draft.txt", policy.ToPortable(expected));
    Check.Equal(expected, policy.Expand(@"{Documents}\项目\draft.txt"));
    Check.Equal(expected, policy.Expand(@"{documents}\项目\draft.txt"));
});

checks.Run("Paths: reject traversal, absolute injection, invalid tokens and empty install root", () =>
{
    var policy = new PathPolicy(new Dictionary<string, string> { ["Documents"] = fixture.PathFor("documents") });
    foreach (var template in new[]
    {
        @"{Documents}\..\outside", @"{Documents}/../../outside",
        @"{Documents}\C:\outside", @"{Documents}\C:outside",
        @"{Documents}\child\..\..\outside", @"{Unknown}\data",
        @"{Documents}suffix", @"{Documents}\{UserProfile}\data",
        @"{InstallDir}\data", @"C:\absolute", @"relative\path", "{", "{}"
    })
        Check.Equal<string?>(null, policy.Expand(template), $"Unsafe template accepted: {template}");
    Check.Equal<string?>(null, policy.Expand(@"{InstallDir}\data", @"\\server\share"));
    Check.Equal<string?>(null, policy.Expand(@"{InstallDir}\data", "relative"));
    var install = fixture.PathFor("installation");
    Check.Equal(Path.Combine(install, "data"), policy.Expand(@"{InstallDir}\data", install));
});

checks.Run("Candidates: exact normalized name only, no substring or common names", () =>
{
    var root = fixture.MakeDirectory("candidates");
    foreach (var name in new[] { "Editor", "EditorPlus", "MyEditor", "Microsoft", "Software", "Tools", "Windows", "Documents" })
        Directory.CreateDirectory(Path.Combine(root, name));
    var warnings = new List<string>();
    var finder = new CandidateFinder(new PathPolicy(new Dictionary<string, string> { ["Documents"] = root }), warnings, default);
    var result = finder.Find(App("editor", "Editor 3.2.1 (x64)"), default).ToList();
    Check.Equal(1, result.Count);
    Check.Equal(Path.Combine(root, "Editor"), result[0].Path);
    Check.Equal(EvidenceKind.NameCandidate, result[0].EvidenceKind);
    Check.False(result[0].Suggested, "A name candidate must remain unconfirmed.");
    foreach (var name in new[] { "Edit", "Microsoft", "Software", "Tools", "Windows", "Documents", "Ed" })
        Check.Equal(0, finder.Find(App("candidate", name), default).Count(), $"False candidate for {name}");
    Check.Equal(0, warnings.Count);
});

checks.Run("Candidates: version suffix removal preserves product numbers and symbols", () =>
{
    Check.Equal("editor", CandidateFinder.Normalize("Editor v12.3.4 (x86)"));
    Check.Equal("editor", CandidateFinder.Normalize("Editor 12.3.4 (User)"));
    Check.Equal("7zip", CandidateFinder.Normalize("7-Zip 24.09 (x64)"));
    Check.Equal("notepad++", CandidateFinder.Normalize("Notepad++ 8.7 (64-bit)"));
    Check.Equal("product3d", CandidateFinder.Normalize("Product3D"));
});

checks.Run("Inventory: versions, installation scopes and registry views remain distinct", () =>
{
    var original = App("base", "Example Editor") with
    {
        Version = "1.0", Publisher = "Example", Source = @"HKCU\Software\Example",
        RegistryView = "Registry64", InstallLocation = fixture.PathFor("editor-install")
    };
    var newer = original with { Id = "newer", Version = "2.0" };
    var machine = original with { Id = "machine", Source = @"HKLM\Software\Example" };
    var view32 = original with { Id = "view32", RegistryView = "Registry32" };
    var result = InstalledAppsReader.Deduplicate([original, original with { }, newer, machine, view32]);
    Check.Equal(4, result.Count);
    Check.SetEqual(new[] { "base", "newer", "machine", "view32" }, result.Select(app => app.Id));
    var reordered = InstalledAppsReader.Deduplicate([view32, machine, newer, original, original with { }]);
    Check.SetEqual(result.Select(app => app.Id), reordered.Select(app => app.Id));
});

checks.Run("Inventory: IDs are deterministic and include source identity", () =>
{
    const string identity = @"HKCU|Registry64|Example";
    var id = InstalledAppsReader.StableId(identity);
    Check.Equal(id, InstalledAppsReader.StableId(identity));
    Check.False(id == InstalledAppsReader.StableId(@"HKCU|Registry32|Example"));
    Check.False(id == InstalledAppsReader.StableId(@"HKLM|Registry64|Example"));
    Check.True(id.Length > 0 && id.All(char.IsAsciiLetterOrDigit));
});

checks.Run("Size: exact single file and nested directory logical bytes", () =>
{
    var root = fixture.MakeDirectory("size-exact");
    File.WriteAllBytes(Path.Combine(root, "one.bin"), new byte[17]);
    var nested = Directory.CreateDirectory(Path.Combine(root, "nested", "deep")).FullName;
    File.WriteAllBytes(Path.Combine(nested, "two.bin"), new byte[4097]);
    File.WriteAllBytes(Path.Combine(nested, "empty.bin"), []);
    var single = SizeEstimator.Measure(Path.Combine(root, "one.bin"));
    Check.Equal(17L, single.Bytes);
    Check.Equal(1L, single.Files);
    Check.True(single.Complete);
    var total = SizeEstimator.Measure(root);
    Check.Equal(4114L, total.Bytes);
    Check.Equal(3L, total.Files);
    Check.Equal(0, total.Skipped);
    Check.True(total.Complete);
});

checks.Run("Size: entry and time budgets cannot claim completeness", () =>
{
    var root = fixture.MakeDirectory("size-budgets");
    for (var i = 0; i < 12; i++) File.WriteAllBytes(Path.Combine(root, $"{i}.bin"), new byte[16]);
    var entries = SizeEstimator.Measure(root, maxEntries: 3, timeBudget: TimeSpan.FromSeconds(10));
    Check.False(entries.Complete);
    Check.True(entries.Files <= 2 && entries.Bytes <= 32, "The root plus visited files must fit the entry budget.");
    Check.True(entries.Note.Length > 0);
    var timed = SizeEstimator.Measure(root, timeBudget: TimeSpan.Zero);
    Check.False(timed.Complete);
    Check.Equal(0L, timed.Bytes);
    Check.Throws<ArgumentOutOfRangeException>(() => SizeEstimator.Measure(root, maxEntries: 0));
});

checks.Run("Size: missing entries are incomplete and cancellation is honored", () =>
{
    var missing = fixture.PathFor("does-not-exist");
    var result = SizeEstimator.Measure(missing);
    Check.False(result.Complete);
    Check.Equal(0L, result.Bytes);
    Check.True(result.Skipped > 0);
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    Check.Throws<OperationCanceledException>(() => SizeEstimator.Measure(missing, cancellation.Token));
});

checks.Run("Size: symbolic links and paths below links are not traversed", () =>
{
    var target = fixture.MakeDirectory("link-target");
    File.WriteAllBytes(Path.Combine(target, "payload.bin"), new byte[8192]);
    var root = fixture.MakeDirectory("link-scan");
    File.WriteAllBytes(Path.Combine(root, "local.bin"), new byte[7]);
    var link = Path.Combine(root, "redirected");
    try { Directory.CreateSymbolicLink(link, target); }
    catch (Exception exception) when (exception is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
    { throw new SkipCheckException($"Symbolic links unavailable: {exception.GetType().Name}"); }
    try
    {
        var total = SizeEstimator.Measure(root);
        Check.Equal(7L, total.Bytes);
        Check.Equal(1L, total.Files);
        Check.False(total.Complete);
        Check.True(total.Skipped > 0);
        var throughLink = SizeEstimator.Measure(Path.Combine(link, "payload.bin"));
        Check.Equal(0L, throughLink.Bytes);
        Check.False(throughLink.Complete);
        Check.Equal(Availability.Skipped, FileProbe.Inspect(Path.Combine(link, "payload.bin"), false).Status);
    }
    finally { Directory.Delete(link); }
    Check.True(File.Exists(Path.Combine(target, "payload.bin")), "Removing the link must preserve its target.");
});

var present = Association("present", Availability.Present);
var other = Association("other", Availability.Present);
var missingAssociation = Association("missing", Availability.Missing);
var skipped = Association("skipped", Availability.Skipped);
var inaccessible = Association("inaccessible", Availability.Inaccessible);
var assessment = new AppAssessment
{
    App = App("selected", "Fixture Editor"),
    Associations = [present, other, missingAssociation, skipped, inaccessible],
    Notes = ["Fixture assessment only."]
};
var unselected = new AppAssessment { App = App("unselected", "Unselected Editor"), Associations = [Association("unselected-item", Availability.Present)] };
var snapshot = new ScanSnapshot
{
    CreatedAt = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
    IsDemo = true, Applications = [assessment, unselected], Warnings = ["Fixture warning."]
};

checks.Run("Plan: exports only selected, available associations", () =>
{
    var plan = ReportWriter.CreatePlan(snapshot, [new(assessment, ["present", "missing", "skipped", "inaccessible"])]);
    Check.Equal(1, plan.Applications.Count);
    Check.Equal("selected", plan.Applications[0].Application.Id);
    Check.SetEqual(new[] { "present" }, plan.Applications[0].SelectedAssociations.Select(item => item.Id));
    Check.Equal(5, assessment.Associations.Count);
    Check.Equal(0, ReportWriter.CreatePlan(snapshot, []).Applications.Count);
});

checks.Run("Plan: rejects unknown software and association IDs", () =>
{
    Check.Throws<ArgumentException>(() => ReportWriter.CreatePlan(snapshot, [new(assessment, ["unknown"])]));
    var foreign = new AppAssessment { App = App("foreign", "Foreign"), Associations = [present] };
    Check.Throws<ArgumentException>(() => ReportWriter.CreatePlan(snapshot, [new(foreign, ["present"])]));
    Check.Throws<ArgumentException>(() => ReportWriter.CreatePlan(snapshot, [new(assessment, ["unselected-item"])]));
});

checks.Run("Plan: merges repeated selections using canonical snapshot metadata", () =>
{
    var altered = assessment with { Associations = [present with { Path = "injected-path" }] };
    var plan = ReportWriter.CreatePlan(snapshot,
        [new(assessment, ["present", "present"]), new(altered, ["other", "present"])]);
    Check.Equal(1, plan.Applications.Count);
    Check.Equal(2, plan.Applications[0].SelectedAssociations.Count);
    Check.SetEqual(new[] { "present", "other" }, plan.Applications[0].SelectedAssociations.Select(item => item.Id));
    Check.Equal(present.Path, plan.Applications[0].SelectedAssociations.Single(item => item.Id == "present").Path);
});

checks.Run("Plan: explicitly preview-only, no backed-up data or restore claim", () =>
{
    var plan = ReportWriter.CreatePlan(snapshot, [new(assessment, ["present"])]);
    Check.Equal("AppPort.PreviewOnly", plan.Kind);
    Check.False(plan.CanRestore);
    Check.False(plan.ContainsBackedUpData);
    Check.False(plan.Applications[0].MigrationVerified);
    Check.True(plan.IsDemo);
    Check.Equal(snapshot.CreatedAt, plan.ScannedAt);
    Check.True(plan.Warnings.Contains("Fixture warning."));
});

await checks.RunAsync("Report: JSON round trip contains selection metadata and no source contents", async () =>
{
    var source = fixture.PathFor("report-source.txt");
    const string payload = "fixture-source-contents-must-never-be-exported-819a469b";
    await File.WriteAllTextAsync(source, payload);
    var sourceAssessment = new AppAssessment
    {
        App = App("source", "Source fixture"),
        Associations = [present with { Path = source, Kind = AssociationKind.File }]
    };
    var sourceSnapshot = snapshot with { Applications = [sourceAssessment] };
    var plan = ReportWriter.CreatePlan(sourceSnapshot, [new(sourceAssessment, ["present"])]);
    var report = fixture.PathFor("reports", "plan.json");
    await ReportWriter.SavePlanAsync(report, plan);
    var json = await File.ReadAllTextAsync(report);
    Check.False(json.Contains(payload, StringComparison.Ordinal));
    using var document = JsonDocument.Parse(json);
    Check.Equal("AppPort.PreviewOnly", document.RootElement.GetProperty("kind").GetString());
    Check.False(document.RootElement.GetProperty("canRestore").GetBoolean());
    Check.False(document.RootElement.GetProperty("containsBackedUpData").GetBoolean());
    var restored = JsonSerializer.Deserialize<MigrationPlan>(json, RuleCatalog.JsonOptions)
        ?? throw new InvalidOperationException("Report did not deserialize.");
    Check.Equal(1, restored.Applications.Count);
    Check.Equal(source, restored.Applications[0].SelectedAssociations[0].Path);
    Check.Equal(payload, await File.ReadAllTextAsync(source));
    Check.Equal(0, Directory.EnumerateFiles(Path.GetDirectoryName(report)!, ".appport-*.tmp").Count());
});

await checks.RunAsync("Report: cancellation preserves an existing destination and removes temporary files", async () =>
{
    var directory = fixture.MakeDirectory("canceled-report");
    var report = Path.Combine(directory, "plan.json");
    const string previous = "existing-report-must-survive";
    await File.WriteAllTextAsync(report, previous);
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    await Check.ThrowsAsync<OperationCanceledException>(() =>
        ReportWriter.SavePlanAsync(report, ReportWriter.CreatePlan(snapshot, []), cancellation.Token));
    Check.Equal(previous, await File.ReadAllTextAsync(report));
    Check.Equal(1, Directory.EnumerateFiles(directory).Count());
});

checks.Run("Candidates: publisher-scoped child directories keep exact product matching", () =>
{
    var root = fixture.MakeDirectory("vendor-candidates");
    Directory.CreateDirectory(Path.Combine(root, "Acme", "Editor"));
    Directory.CreateDirectory(Path.Combine(root, "Acme", "EditorPlus"));
    Directory.CreateDirectory(Path.Combine(root, "Other", "Editor"));
    var warnings = new List<string>();
    var finder = new CandidateFinder(new PathPolicy(new Dictionary<string, string> { ["Documents"] = root }), warnings, default);
    var app = App("acme-editor", "Acme Editor 3.2") with { Publisher = "Acme Corporation" };
    var result = finder.Find(app, default).ToList();
    Check.Equal(1, result.Count);
    Check.Equal(Path.Combine(root, "Acme", "Editor"), result[0].Path);
    Check.False(result[0].Suggested);
    Check.Equal(0, finder.Find(app with { Publisher = "Other Publisher" }, default).Count());
    Check.Equal("adobe", CandidateFinder.NormalizePublisher("Adobe Inc."));
    Check.Equal("jetbrains", CandidateFinder.NormalizePublisher("JetBrains s.r.o."));
    Check.Equal("notepad++", CandidateFinder.Normalize("Notepad++ (64-bit x64)"));
});

checks.Run("Rules: all shipped software identities match only intended components", () =>
{
    var catalog = new RuleCatalog();
    Check.Equal(0, catalog.Warnings.Count, string.Join(" | ", catalog.Warnings));
    var examples = new (string Id, string Name, string Publisher)[]
    {
        ("igor-pavlov.7zip", "7-Zip 25.01 (x64)", "Igor Pavlov"),
        ("bandisoft.bandizip", "Bandizip", "Bandisoft.com"),
        ("voidtools.everything", "Everything 1.4.1.1032 (x64)", "voidtools"),
        ("martin-prikryl.winscp", "WinSCP 6.5.6", "Martin Prikryl"),
        ("irfan-skiljan.irfanview", "IrfanView 4.73 (64-bit)", "Irfan Skiljan"),
        ("obs.studio", "OBS Studio", "OBS Project"),
        ("videolan.vlc", "VLC media player", "VideoLAN"),
        ("adobe.after-effects", "Adobe After Effects 2022", "Adobe Inc."),
        ("adobe.illustrator", "Adobe Illustrator 2022", "Adobe Inc."),
        ("adobe.lightroom-classic", "Adobe Lightroom Classic", "Adobe Inc."),
        ("autodesk.autocad", "Autodesk AutoCAD 2024.1.2", "Autodesk, Inc."),
        ("google.chrome", "Google Chrome", "Google LLC"),
        ("microsoft.edge", "Microsoft Edge", "Microsoft Corporation"),
        ("mozilla.firefox", "Mozilla Firefox (x64 zh-CN)", "Mozilla"),
        ("git.windows", "Git", "The Git Development Community"),
        ("google.android-studio", "Android Studio", "Google LLC"),
        ("jetbrains.intellij-idea", "IntelliJ IDEA 2025.3.3", "JetBrains s.r.o."),
        ("microsoft.visual-studio-2026", "Visual Studio Professional 2026", "Microsoft Corporation"),
        ("valve.steam", "Steam", "Valve Corporation"),
        ("notepadplusplus", "Notepad++ (64-bit x64)", "Notepad++ Team"),
        ("microsoft.vscode", "Microsoft Visual Studio Code (User)", "Microsoft Corporation"),
        ("wondershare.pdfelement-9", "Wondershare PDFelement (Version 9.0.5)", "Wondershare"),
        ("jetbrains.pycharm", "PyCharm 2025.3", "JetBrains s.r.o."),
        ("jetbrains.webstorm", "WebStorm 2025.3.2", "JetBrains s.r.o."),
        ("jetbrains.phpstorm", "PhpStorm 2025.2", "JetBrains s.r.o."),
        ("jetbrains.goland", "GoLand 2025.2.3", "JetBrains s.r.o."),
        ("jetbrains.clion", "CLion 2025.3", "JetBrains s.r.o."),
        ("jetbrains.datagrip", "DataGrip 2025.2", "JetBrains s.r.o."),
        ("jetbrains.rubymine", "RubyMine 2025.3.1", "JetBrains s.r.o."),
        ("jetbrains.rider", "JetBrains Rider 2025.2.1", "JetBrains s.r.o."),
        ("jetbrains.dataspell", "DataSpell 2025.3", "JetBrains s.r.o."),
        ("blender.foundation", "Blender 4.5", "Blender Foundation"),
        ("kde.krita", "Krita (x64)", "Krita Foundation"),
        ("inkscape.project", "Inkscape 1.4.2", "Inkscape"),
        ("gimp.3", "GIMP 3.0.2", "The GIMP Team"),
        ("darktable.project", "darktable 5.2.1", "the darktable project"),
        ("kicad.eda", "KiCad 9.0", "KiCad"),
        ("dotpdn.paint-net", "paint.net 5.1.5", "dotPDN LLC"),
        ("audacity.team", "Audacity 3.7.2", "Audacity Team"),
        ("kde.kdenlive", "Kdenlive 25.08.2", "KDE e.V."),
        ("musescore.studio4", "MuseScore Studio 4.5.2", "MuseScore BVBA"),
        ("mpv.player", "mpv 0.39.0", "mpv developers"),
        ("posit.rstudio", "RStudio 2025.09.1+401", "Posit Software, PBC"),
        ("sublimehq.text", "Sublime Text (Build 4200)", "Sublime HQ Pty Ltd"),
        ("neovim.nvim", "Neovim 0.11.1", "Neovim"),
        ("microsoft.terminal", "Windows Terminal", "Microsoft Corporation"),
        ("microsoft.powertoys", "PowerToys (x64)", "Microsoft Corporation"),
        ("tdf.libreoffice", "LibreOffice 25.2.1.2", "The Document Foundation"),
        ("sumatra.pdf", "SumatraPDF 3.6.1", "Krzysztof Kowalczyk"),
        ("wube.factorio", "Factorio", "Wube Software LTD.")
    };
    Check.Equal(examples.Length, catalog.Rules.Count);
    foreach (var sample in examples)
    {
        var app = App("sample", sample.Name) with { Publisher = sample.Publisher };
        var matched = catalog.Match(app).ToList();
        Check.Equal(1, matched.Count, $"Expected one rule for {sample.Name}");
        Check.Equal(sample.Id, matched[0].Id, $"Wrong rule for {sample.Name}");
        Check.Equal(0, catalog.Match(app with { Name = sample.Name + " Helper Component" }).Count(), sample.Name + " matched a helper component");
        Check.True(matched[0].DisplayName.Length > 0);
        if (matched[0].PublisherPattern.Length > 0)
            Check.Equal(0, catalog.Match(app with { Publisher = "Unrelated Publisher" }).Count(), sample.Name + " matched another publisher");
    }
    foreach (var name in new[] { "Microsoft Edge WebView2 Runtime", "Visual Studio Installer", "AutoCAD LT 2024", "OBS Studio Plugin", "Google Chrome Beta", "Git Credential Manager" })
        Check.Equal(0, catalog.Match(App("negative", name) with { Publisher = "Microsoft Corporation" }).Count());
    foreach (var name in new[] { "Wondershare PDFelement 11", "Wondershare PDFelement (Version 11.0.0)", "Wondershare PDF Creator 9" })
        Check.Equal(0, catalog.Match(App("negative", name) with { Publisher = "Wondershare" }).Count());
});

checks.Run("Rules: settings discovery finds only explicit locations and isolates product versions", () =>
{
    var roaming = fixture.MakeDirectory("rule-scan", "Roaming");
    var local = fixture.MakeDirectory("rule-scan", "Local");
    var docs = fixture.MakeDirectory("rule-scan", "Documents");
    var paths = new PathPolicy(new Dictionary<string, string>
    {
        ["RoamingAppData"] = roaming, ["LocalAppData"] = local, ["Documents"] = docs
    });
    var scanner = new InventoryScanner(paths, new RuleCatalog());
    void Place(string root, string relative)
    {
        var file = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "test data");
    }
    Place(roaming, @"Blender Foundation\Blender\4.3\config\userpref.blend");
    Place(roaming, @"Blender Foundation\Blender\4.3\config\startup.blend");
    Place(roaming, @"Blender Foundation\Blender\4.2-old\config\userpref.blend");
    Place(local, @"Microsoft\PowerToys\FancyZones\custom-layouts.json");
    Place(local, @"Microsoft\PowerToys\FancyZones\app-zone-history.json");
    Place(docs, @"MuseScore4\Templates\example.txt");
    Place(roaming, @"JetBrains\PyCharm2025.1\keymaps\key.xml");
    Place(roaming, @"JetBrains\PyCharm2025.1\plugins\example.txt");
    Place(roaming, @"JetBrains\GoLand2025.1\keymaps\key.xml");
    var blender = scanner.InspectSettings("blender.foundation");
    Check.Equal(2, blender.Associations.Count);
    Check.Equal(1, blender.Associations.Count(item => item.Suggested));
    Check.True(blender.Associations.All(item => item.PortablePath.StartsWith(@"{RoamingAppData}\Blender Foundation\Blender\4.3\config\")));
    var power = scanner.InspectSettings("microsoft.powertoys");
    Check.Equal(1, power.Associations.Count);
    Check.True(power.Associations.Single().Path.EndsWith("custom-layouts.json"));
    Check.Equal("", power.App.InstallLocation);
    var template = scanner.InspectSettings("musescore.studio4").Associations.Single();
    Check.True(template.Suggested && template.Path == Path.Combine(docs, @"MuseScore4\Templates"));
    var pycharm = scanner.InspectSettings("jetbrains.pycharm");
    var keys = pycharm.Associations.Single(item => item.Availability == Availability.Present);
    Check.Equal(Path.Combine(roaming, @"JetBrains\PyCharm2025.1\keymaps"), keys.Path);
    Check.True(pycharm.Associations.All(item => item.EvidenceKind == EvidenceKind.DocumentedRule));
    Check.Equal(0, scanner.InspectSettings("valve.steam").Associations.Count);
    Check.Throws<ArgumentException>(() => scanner.InspectSettings("nonexistent"));
    Check.Throws<OperationCanceledException>(() => scanner.InspectSettings("kde.krita", new CancellationToken(true)));
});

checks.Run("Plan: omit empty software and unsafe implicit selections from a suggested backup", () =>
{
    var example = DemoData.Create();
    var recommended = ReportWriter.CreateSuggestedPlan(example);
    Check.True(recommended.Applications.All(app => app.SelectedAssociations.Count > 0));
    Check.SetEqual(["demo-code", "demo-portable"], recommended.Applications.Select(app => app.Application.Id));
    var sample = example.Applications[0].Associations[0];
    Check.False((sample with { EvidenceKind = EvidenceKind.NameCandidate }).IsRecommended);
    Check.False((sample with { EvidenceKind = EvidenceKind.InstallationMetadata }).IsRecommended);
    Check.False((sample with { Kind = AssociationKind.Registry }).IsRecommended);
    Check.False((sample with { PortablePath = @"{InstallDir}\profile" }).IsRecommended);
    Check.False((sample with { Availability = Availability.Missing }).IsRecommended);
    Check.True((sample with { Suggested = false, EvidenceKind = EvidenceKind.UserAdded }).IsRecommended);
});

checks.Run("Rules: defaults avoid applications, credentials and guessed parent directories", () =>
{
    var catalog = new RuleCatalog();
    foreach (var rule in catalog.Rules)
    {
        Check.True(rule.Sources.Count > 0 && rule.Sources.All(url => Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == "https"));
        Check.True(rule.Locations.All(l => !l.Suggested || (l.Kind != AssociationKind.Registry &&
            !l.Path.StartsWith("{InstallDir}", StringComparison.OrdinalIgnoreCase))), rule.Id);
    }
    AdapterRule Find(string id) => catalog.Rules.Single(item => item.Id == id);
    Check.True(Find("obs.studio").Locations.All(l => !l.Path.EndsWith(@"\profiles", StringComparison.OrdinalIgnoreCase)));
    Check.True(Find("martin-prikryl.winscp").Locations.All(l => l.Path.EndsWith(@"\Configuration\Interface")));
    Check.True(Find("valve.steam").Locations.All(l => !l.Path.EndsWith(@"\steamapps")));
    Check.True(Find("wondershare.pdfelement-9").Locations.All(l => !l.Suggested));
});

checks.Run("Rules: bounded profile expansion isolates multiple users and missing files", () =>
{
    var root = fixture.MakeDirectory("browser-profiles");
    foreach (var name in new[] { "Default", "Profile 1", "Profile 2", "ProfileBackup", "System Profile" })
        Directory.CreateDirectory(Path.Combine(root, "Browser", name));
    File.WriteAllText(Path.Combine(root, "Browser", "Default", "Bookmarks"), "private-bookmark-sentinel");
    File.WriteAllText(Path.Combine(root, "Browser", "Profile 1", "Bookmarks"), "second-bookmark-sentinel");
    var location = new RuleLocation
    {
        Label = "Bookmarks", Path = @"{LocalAppData}\Browser", Kind = AssociationKind.File,
        ChildNamePattern = "^(?:Default|Profile [0-9]+)$", ChildRelativePath = "Bookmarks", Suggested = true
    };
    var rule = new AdapterRule { Id = "test-browser", Version = "0.2.0", NamePattern = "^Browser$" };
    var resolver = new RuleLocationResolver(new PathPolicy(new Dictionary<string, string> { ["LocalAppData"] = root }));
    var results = resolver.Resolve(App("browser", "Browser"), rule, location);
    Check.Equal(3, results.Count);
    Check.Equal(2, results.Count(item => item.Availability == Availability.Present && item.Suggested));
    Check.Equal(1, results.Count(item => item.Availability == Availability.Missing && !item.Suggested));
    Check.Equal(3, results.Select(item => item.Id).Distinct().Count());
    Check.True(results.Any(item => item.PortablePath == @"{LocalAppData}\Browser\Profile 1\Bookmarks"));
    Check.False(JsonSerializer.Serialize(results, RuleCatalog.JsonOptions).Contains("private-bookmark-sentinel"));
});

checks.Run("Rules: no matching version is missing, budgets and cancellation are explicit", () =>
{
    var root = fixture.MakeDirectory("ide-versions");
    foreach (var version in new[] { "2024.1", "2025.2", "2026.1", "cache" }) Directory.CreateDirectory(Path.Combine(root, version));
    var rule = new AdapterRule { Id = "test-ide", Version = "0.2.0", NamePattern = "^IDE$" };
    var location = new RuleLocation { Label = "IDE", Path = "{LocalAppData}", Kind = AssociationKind.Directory, ChildNamePattern = "^20[0-9]{2}\\.[0-9]+$" };
    var paths = new PathPolicy(new Dictionary<string, string> { ["LocalAppData"] = root });
    var results = new RuleLocationResolver(paths, maxMatches: 1).Resolve(App("ide", "IDE"), rule, location);
    Check.Equal(1, results.Count(item => item.Availability == Availability.Present));
    Check.True(results.Any(item => item.Availability == Availability.Skipped && !item.Suggested));
    var limited = new RuleLocationResolver(paths, maxChildEntries: 1).Resolve(App("ide", "IDE"), rule, location);
    Check.True(limited.Any(item => item.Availability == Availability.Skipped));
    var absent = new RuleLocationResolver(paths).Resolve(App("ide", "IDE"), rule, location with { ChildNamePattern = "^NoSuchVersion$" });
    Check.Equal(Availability.Missing, absent.Single().Availability);
    using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
    Check.Throws<OperationCanceledException>(() => new RuleLocationResolver(paths).Resolve(App("ide", "IDE"), rule, location, cancellation.Token));
});

checks.Run("Rules: invalid child traversal and unanchored expressions never enumerate", () =>
{
    var location = new RuleLocation { Label = "test", Path = "{Documents}", Kind = AssociationKind.File, ChildNamePattern = "^Profile [0-9]+$" };
    foreach (var relative in new[] { @"..\outside", @"x\..\outside", @"C:\outside", @"\outside", @"x\*", @"x\\double" })
        Check.False(RuleLocationResolver.IsValidChildRule(location with { ChildRelativePath = relative }));
    Check.False(RuleLocationResolver.IsValidChildRule(location with { ChildNamePattern = "Profile" }));
    Check.False(RuleLocationResolver.IsValidChildRule(location with { ChildNamePattern = "^($" }));
    Check.False(RuleLocationResolver.IsValidChildRule(location with { Kind = AssociationKind.Registry }));
    Check.True(RuleLocationResolver.IsValidChildRule(location with { ChildRelativePath = @"nested\settings.json" }));
    var directory = fixture.MakeDirectory("invalid-rules");
    var invalidRule = new AdapterRule { Id = "invalid", Version = "0.2.0", NamePattern = "^Test$", Locations = [location with { ChildRelativePath = @"..\outside" }] };
    File.WriteAllText(Path.Combine(directory, "invalid.json"), JsonSerializer.Serialize(invalidRule, RuleCatalog.JsonOptions));
    var catalog = new RuleCatalog(directory);
    Check.Equal(0, catalog.Rules.Count); Check.Equal(1, catalog.Warnings.Count);
    var paths = new PathPolicy(new Dictionary<string, string> { ["Documents"] = fixture.MakeDirectory("invalid-template") });
    Check.Equal<string?>(null, paths.Expand("{Documents}\\bad\0path"));
    var malformedPath = invalidRule with { Id = "bad-path", Locations = [location with { Path = "{Documents}\\bad\0path" }] };
    File.WriteAllText(Path.Combine(directory, "invalid-path.json"), JsonSerializer.Serialize(malformedPath, RuleCatalog.JsonOptions));
    Check.Equal(2, new RuleCatalog(directory).Warnings.Count);
});

checks.Run("Rules: alternative patterns still require the complete child name", () =>
{
    var root = fixture.MakeDirectory("profile-alternatives");
    foreach (var name in new[] { "Default", "DefaultBackup", "Profile 1", "BackupProfile 1" }) Directory.CreateDirectory(Path.Combine(root, name));
    var location = new RuleLocation { Label = "profile", Path = "{Documents}", Kind = AssociationKind.Directory, ChildNamePattern = "^Default|Profile [0-9]+$" };
    var rule = new AdapterRule { Id = "alternatives", Version = "0.2.0", NamePattern = "^Browser$" };
    var results = new RuleLocationResolver(new PathPolicy(new Dictionary<string, string> { ["Documents"] = root })).Resolve(App("browser", "Browser"), rule, location);
    Check.Equal(2, results.Count);
    Check.SetEqual([Path.Combine(root, "Default"), Path.Combine(root, "Profile 1")], results.Select(item => item.Path));
});

return checks.Finish();

InstalledApp App(string id, string name) => new() { Id = id, Name = name };
Association Association(string id, Availability availability) => new()
{
    Id = id, Label = id, Path = fixture.PathFor("associations", id), Kind = AssociationKind.Directory,
    Availability = availability, EvidenceKind = EvidenceKind.UserAdded, Evidence = "Test fixture."
};

internal sealed class CheckRunner
{
    private int _passed, _failed, _skipped;
    public void Run(string name, Action test) => RunAsync(name, () => { test(); return Task.CompletedTask; }).GetAwaiter().GetResult();
    public async Task RunAsync(string name, Func<Task> test)
    {
        try { await test(); _passed++; Console.WriteLine($"PASS {name}"); }
        catch (SkipCheckException exception) { _skipped++; Console.WriteLine($"SKIP {name}: {exception.Message}"); }
        catch (Exception exception) { _failed++; Console.Error.WriteLine($"FAIL {name}\n{exception}"); }
    }
    public int Finish()
    {
        Console.WriteLine($"\n{_passed} passed; {_failed} failed; {_skipped} skipped.");
        return _failed == 0 ? 0 : 1;
    }
}

internal static class Check
{
    public static void True(bool actual, string message = "Expected true.")
    { if (!actual) throw new InvalidOperationException(message); }
    public static void False(bool actual, string message = "Expected false.") => True(!actual, message);
    public static void Equal<T>(T expected, T actual, string? message = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException(message ?? $"Expected <{expected}>; actual <{actual}>.");
    }
    public static void SetEqual(IEnumerable<string> expected, IEnumerable<string> actual) =>
        True(expected.ToHashSet(StringComparer.Ordinal).SetEquals(actual), "Expected equal ID sets.");
    public static void Throws<TException>(Action action) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
    public static async Task ThrowsAsync<TException>(Func<Task> action) where TException : Exception
    {
        try { await action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
    }
}

internal sealed class SkipCheckException(string message) : Exception(message);

internal sealed class TemporaryFixture : IDisposable
{
    private readonly string _temporaryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
    private readonly string _name = $"AppPort.Checks_{Guid.NewGuid():N}";
    private readonly string _root;
    public TemporaryFixture()
    {
        _root = Path.GetFullPath(Path.Combine(_temporaryRoot, _name));
        Directory.CreateDirectory(_root);
    }
    public string PathFor(params string[] parts)
    {
        var path = Path.GetFullPath(Path.Combine(new[] { _root }.Concat(parts).ToArray()));
        if (!path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Fixture path escaped its owned directory.");
        return path;
    }
    public string MakeDirectory(params string[] parts) => Directory.CreateDirectory(PathFor(parts)).FullName;
    public void Dispose()
    {
        // Resolve and check the exact owned temp child before any recursive removal.
        var resolved = Path.GetFullPath(_root);
        if (!resolved.Equals(Path.Combine(_temporaryRoot, _name), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(Path.GetDirectoryName(resolved), _temporaryRoot, StringComparison.OrdinalIgnoreCase) ||
            !resolved.StartsWith(_temporaryRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Refusing to clean an unowned fixture path.");
        if (!Directory.Exists(resolved)) return;
        if ((File.GetAttributes(resolved) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Refusing to recursively clean a redirected fixture root.");
        Directory.Delete(resolved, recursive: true);
    }
}
