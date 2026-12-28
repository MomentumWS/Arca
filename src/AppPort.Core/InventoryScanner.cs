namespace AppPort.Core;

public sealed class InventoryScanner
{
    private readonly PathPolicy _paths;
    private readonly RuleCatalog _catalog;
    public IReadOnlyList<AdapterRule> Rules => _catalog.Rules;

    public InventoryScanner() : this(new PathPolicy(), new RuleCatalog()) { }
    public InventoryScanner(PathPolicy paths, RuleCatalog catalog) { _paths = paths; _catalog = catalog; }

    public Task<ScanSnapshot> ScanAsync(IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        var warnings = new List<string>(_catalog.Warnings);
        progress?.Report(new("正在读取当前用户和本机的软件安装记录…", 0, 0));
        var apps = InstalledAppsReader.Read(warnings, cancellationToken);
        var folders = new CandidateFinder(_paths, warnings, cancellationToken);
        var registry = new RegistryCandidates(warnings, cancellationToken);
        var assessments = new List<AppAssessment>();
        for (var i = 0; i < apps.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            assessments.Add(Assess(apps[i], folders, registry, cancellationToken));
            progress?.Report(new($"正在分析 {apps[i].Name}", i + 1, apps.Count));
        }
        return new ScanSnapshot
        {
            Applications = assessments,
            Warnings = warnings.Distinct().ToList()
        };
    }, cancellationToken);

    public AppAssessment InspectManualFolder(string path)
    {
        path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!PathPolicy.IsLocalAbsolute(path) || path == Path.GetPathRoot(path))
            throw new ArgumentException("请选择具体的软件文件夹，不能选择盘符根目录或网络位置。");
        if (_paths.Roots.Values.Any(root => path.Equals(root, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("请选择软件专用文件夹，不能选择整个系统或用户目录。");
        var probe = FileProbe.Inspect(path, true);
        if (probe.Status != Availability.Present) throw new ArgumentException(probe.Reason);
        var app = new InstalledApp
        {
            Id = InstalledAppsReader.StableId($"manual|{path.ToUpperInvariant()}"),
            Name = Path.GetFileName(path), InstallLocation = path,
            Source = "用户手动添加目录", ManuallyAdded = true
        };
        return Assess(app, null, null, CancellationToken.None);
    }

    // A rule can locate a user's settings even after the product has been uninstalled.
    // Never infer a program directory or a publisher from a manually selected rule.
    public AppAssessment InspectSettings(string ruleId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var rule = _catalog.Rules.SingleOrDefault(item => item.Id == ruleId)
            ?? throw new ArgumentException("请选择已载入的软件规则。", nameof(ruleId));
        var app = new InstalledApp
        {
            Id = InstalledAppsReader.StableId("settings|" + rule.Id),
            Name = rule.DisplayName.Length == 0 ? rule.Id : rule.DisplayName,
            Source = "从规则查找设置"
        };
        return Assess(app, null, null, cancellationToken, rule);
    }

    private AppAssessment Assess(InstalledApp app, CandidateFinder? folders, RegistryCandidates? registry,
        CancellationToken cancellationToken, AdapterRule? chosenRule = null)
    {
        var associations = new List<Association>();
        var notes = new List<string>();
        List<AdapterRule> matched = chosenRule is null ? _catalog.Match(app).ToList() : [chosenRule];
        if (!string.IsNullOrWhiteSpace(app.InstallLocation))
        {
            var probe = FileProbe.Inspect(app.InstallLocation, true);
            associations.Add(new Association
            {
                Id = InstalledAppsReader.StableId($"install|{app.InstallLocation}"),
                Label = app.ManuallyAdded ? "手动选择的软件目录" : "安装位置",
                Path = app.InstallLocation, PortablePath = _paths.ToPortable(app.InstallLocation),
                Kind = AssociationKind.Directory,
                EvidenceKind = app.ManuallyAdded ? EvidenceKind.UserAdded : EvidenceKind.InstallationMetadata,
                Evidence = (app.ManuallyAdded ? "用户添加的目录；是否为绿色软件及外部依赖仍需确认。" :
                    "来自安装记录的 InstallLocation 或 DisplayIcon 推导；不能据此保证直接复制后可运行。") + probe.Reason,
                Availability = probe.Status, Suggested = app.ManuallyAdded && probe.Status == Availability.Present,
                Category = "程序目录"
            });
        }
        foreach (var rule in matched)
        {
            notes.AddRange(rule.Notes);
            foreach (var location in rule.Locations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (chosenRule is not null && location.Path.StartsWith("{InstallDir}", StringComparison.OrdinalIgnoreCase))
                    continue;
                associations.AddRange(new RuleLocationResolver(_paths).Resolve(app, rule, location, cancellationToken));
            }
        }
        // A guessed parent directory could silently include the private contents a rule deliberately omits.
        if (matched.Count == 0)
        {
            if (folders is not null) associations.AddRange(folders.Find(app, cancellationToken));
            if (registry is not null) associations.AddRange(registry.Find(app));
            notes.Add("同名位置可能属于其他软件，请逐项核对。");
        }
        if (chosenRule is not null) notes.Add("这里只查找已保存的设置和资料。程序本体请通过官方渠道安装。");
        notes.Add("项目文件、素材和自定义路径需要另行添加。");
        return new AppAssessment
        {
            App = app, RuleIds = matched.Select(r => $"{r.Id}@{r.Version}").ToList(),
            Strategy = app.ManuallyAdded ? "已添加目录；需确认便携性和外部配置" :
                matched.Count > 0 ? matched[0].Strategy : "需要专用适配；优先评估重新安装后恢复数据",
            Associations = associations.GroupBy(a => $"{a.Kind}|{a.Path}|{a.RegistryView}", StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First()).ToList(),
            Notes = notes.Distinct().ToList()
        };
    }

}
