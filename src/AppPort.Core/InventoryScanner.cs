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

    private AppAssessment Assess(InstalledApp app, CandidateFinder? folders, RegistryCandidates? registry,
        CancellationToken cancellationToken)
    {
        var associations = new List<Association>();
        var notes = new List<string>();
        var matched = _catalog.Match(app).ToList();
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
            notes.Add($"规则 {rule.Id}@{rule.Version} 只用于位置发现，尚未验证版本兼容性或恢复流程。");
            foreach (var location in rule.Locations)
            {
                cancellationToken.ThrowIfCancellationRequested();
                associations.AddRange(new RuleLocationResolver(_paths).Resolve(app, rule, location, cancellationToken));
            }
        }
        if (folders is not null) associations.AddRange(folders.Find(app, cancellationToken));
        if (registry is not null) associations.AddRange(registry.Find(app));
        if (matched.Count == 0) notes.Add("尚无专用位置规则。候选项仅根据名称发现，可能遗漏或误判，请逐项确认。");
        notes.Add("当前阶段仅检查位置和元数据，未读取配置正文、密码或注册表值，也未发现配置内部引用的工程路径。");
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
